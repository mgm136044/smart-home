using System.Globalization;

namespace SmartHome.Hub.Core;

/// <summary>자동 제어 설정 (hubsettings.json의 "Automation")</summary>
public sealed class AutomationSettings
{
    public bool Enabled { get; set; } = true;   // 전체
    public bool Fan { get; set; } = true;       // 온습도 → 팬
    public bool Light { get; set; } = true;     // 조도 → 커튼 + 전등
    public bool Door { get; set; } = true;      // 초음파 사람 감지 → 자동문

    // 팬: 켜는 기준과 끄는 기준을 다르게 둬서(히스테리시스) 기준값 근처에서 계속 켜졌다 꺼지지 않게
    public double FanOnTemp { get; set; } = 28;
    public double FanOffTemp { get; set; } = 26;
    public double FanOnHum { get; set; } = 70;
    public double FanOffHum { get; set; } = 65;

    // 조도(0~1023, 밝을수록 큼): 5초 평균이 LightHoldSec 동안 계속 기준을 넘어야 움직여요
    public int DarkBelow { get; set; } = 300;
    public int BrightAbove { get; set; } = 600;
    public int LightHoldSec { get; set; } = 10;
    public int LightOnBoost { get; set; } = 150;  // 전등이 켜져 있으면 그 빛만큼 '밝음' 기준을 올려요 (전등 빛에 속지 않게)

    // 자동문: 사람이 없어진 뒤 몇 초 뒤에 닫을지
    public int DoorCloseAfterSec { get; set; } = 5;

    // 사람이 직접 조작한 장치는 이 시간 동안 자동 제어가 건드리지 않아요 (안전 > 수동 > 제스처 > 자동)
    public int ManualOverrideSec { get; set; } = 30;
}

public sealed record AutoAction(string Device, string Action, int? Value, string Reason);

public sealed record AutomationUpdate(bool? Enabled, bool? Fan, bool? Light, bool? Door);

/// <summary>
/// 자동 제어 규칙 (판단만 해요, 명령은 AutomationService가 보내요).
/// 센서값이 들어올 때마다 Evaluate를 부르면 보내야 할 명령 목록을 돌려줘요.
/// </summary>
public sealed class AutomationEngine
{
    static readonly TimeSpan LuxWindow = TimeSpan.FromSeconds(5);
    static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);  // 같은 명령은 10초에 한 번만 (장치가 오프라인이어도 로그가 넘치지 않게)

    readonly Dictionary<string, DateTime> _manualUntil = new();
    readonly Dictionary<string, (string Key, DateTime At)> _lastIssued = new();
    readonly Queue<(DateTime Time, double Lux)> _lux = new();
    DateTime? _darkSince, _brightSince, _absentSince;

    public AutomationEngine(AutomationSettings settings) => Settings = settings;

    public AutomationSettings Settings { get; }

    /// <summary>사람이 직접 조작한 장치 (휴대폰, PC, 제스처, 영역전개 등)</summary>
    public void NoteManual(string device, DateTime now)
    {
        if (Settings.ManualOverrideSec > 0)
            _manualUntil[device.ToUpperInvariant()] = now.AddSeconds(Settings.ManualOverrideSec);
    }

    /// <summary>수동 조작 때문에 자동 제어를 쉬는 남은 시간(초). 0이면 자동 제어 중</summary>
    public int ManualRemainingSec(string device, DateTime now) =>
        _manualUntil.TryGetValue(device.ToUpperInvariant(), out var until) && until > now
            ? (int)Math.Ceiling((until - now).TotalSeconds)
            : 0;

    public List<AutoAction> Evaluate(SensorSample s, HomeSnapshot state, DateTime now)
    {
        var actions = new List<AutoAction>();
        if (!Settings.Enabled) return actions;
        if (Settings.Fan) EvaluateFan(s, state, now, actions);
        if (Settings.Light) EvaluateLight(s, state, now, actions);
        if (Settings.Door) EvaluateDoor(s, state, now, actions);
        return actions;
    }

    void EvaluateFan(SensorSample s, HomeSnapshot st, DateTime now, List<AutoAction> list)
    {
        if (s.Hum <= 0) return; // 온습도 센서 값이 아직 없음
        var c = Settings;
        if (!st.Fan)
        {
            if (s.Temp >= c.FanOnTemp)
                Add(list, Devices.Fan, "on", null, F($"온도 {s.Temp:0.0}°C ≥ {c.FanOnTemp:0.#}°C → 팬 켜기"), now);
            else if (s.Hum >= c.FanOnHum)
                Add(list, Devices.Fan, "on", null, F($"습도 {s.Hum:0}% ≥ {c.FanOnHum:0}% → 팬 켜기"), now);
        }
        else if (s.Temp <= c.FanOffTemp && s.Hum <= c.FanOffHum)
        {
            Add(list, Devices.Fan, "off", null, F($"온도 {s.Temp:0.0}°C, 습도 {s.Hum:0}%로 내려감 → 팬 끄기"), now);
        }
    }

    void EvaluateLight(SensorSample s, HomeSnapshot st, DateTime now, List<AutoAction> list)
    {
        _lux.Enqueue((now, s.Lux));
        while (_lux.Count > 0 && now - _lux.Peek().Time > LuxWindow) _lux.Dequeue();
        var avg = _lux.Average(x => x.Lux);
        var c = Settings;

        var dark = avg < c.DarkBelow;
        var bright = avg > c.BrightAbove + (st.Light ? c.LightOnBoost : 0);
        _darkSince = dark ? _darkSince ?? now : null;
        _brightSince = bright ? _brightSince ?? now : null;
        var hold = TimeSpan.FromSeconds(c.LightHoldSec);

        if (_darkSince is { } ds && now - ds >= hold)
        {
            if (st.Curtain != 0) Add(list, Devices.Curtain, "close", null, F($"어두움(조도 {avg:0}) → 커튼 닫기"), now);
            if (!st.Light) Add(list, Devices.Light, "on", null, F($"어두움(조도 {avg:0}) → 전등 켜기"), now);
        }
        else if (_brightSince is { } bs && now - bs >= hold)
        {
            if (st.Curtain != 100) Add(list, Devices.Curtain, "open", null, F($"밝음(조도 {avg:0}) → 커튼 열기"), now);
            if (st.Light) Add(list, Devices.Light, "off", null, F($"밝음(조도 {avg:0}) → 전등 끄기"), now);
        }
    }

    void EvaluateDoor(SensorSample s, HomeSnapshot st, DateTime now, List<AutoAction> list)
    {
        if (s.Ir == 1)
        {
            _absentSince = null;
            if (!st.Door)
                Add(list, Devices.Door, "open", null, s.Dist is { } d ? F($"사람 감지({d:0}cm) → 문 열기") : "사람 감지 → 문 열기", now);
        }
        else
        {
            _absentSince ??= now;
            if (st.Door && now - _absentSince.Value >= TimeSpan.FromSeconds(Settings.DoorCloseAfterSec))
                Add(list, Devices.Door, "close", null, $"{Settings.DoorCloseAfterSec}초 동안 사람 없음 → 문 닫기", now);
        }
    }

    void Add(List<AutoAction> list, string device, string action, int? value, string reason, DateTime now)
    {
        if (ManualRemainingSec(device, now) > 0) return;
        var key = action + value;
        if (_lastIssued.TryGetValue(device, out var last) && last.Key == key && now - last.At < RetryAfter) return;
        _lastIssued[device] = (key, now);
        list.Add(new AutoAction(device, action, value, reason));
    }

    static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>센서값이 들어올 때마다 규칙을 돌리고, 필요한 명령을 "auto" 출처로 보내요.</summary>
public sealed class AutomationService
{
    readonly HomeState _state;
    readonly CommandService _commands;
    readonly HubLog _log;
    int _busy;

    public AutomationService(AutomationSettings settings, HomeState state, CommandService commands, HubLog log)
    {
        Engine = new AutomationEngine(settings);
        _state = state;
        _commands = commands;
        _log = log;
        state.SensorUpdated += OnSensor;
        commands.Executed += r =>
        {
            if (r.Source == "auto") return;
            lock (Engine) Engine.NoteManual(r.Device, DateTime.Now);
            Changed?.Invoke(Status());
        };
    }

    public AutomationEngine Engine { get; }

    /// <summary>설정이 바뀌거나 수동 조작으로 쉬기 시작할 때 (대시보드에 알림)</summary>
    public event Action<object>? Changed;

    public void Update(AutomationUpdate u)
    {
        var s = Engine.Settings;
        lock (Engine)
        {
            if (u.Enabled is { } e) s.Enabled = e;
            if (u.Fan is { } f) s.Fan = f;
            if (u.Light is { } l) s.Light = l;
            if (u.Door is { } d) s.Door = d;
        }
        _log.Write("SYS", $"자동 제어 {(s.Enabled ? "켜짐" : "꺼짐")} · 팬 {OnOff(s.Fan)} · 커튼/전등 {OnOff(s.Light)} · 자동문 {OnOff(s.Door)}");
        Changed?.Invoke(Status());
    }

    public object Status()
    {
        var now = DateTime.Now;
        var s = Engine.Settings;
        lock (Engine)
        {
            return new
            {
                enabled = s.Enabled,
                fan = s.Fan,
                light = s.Light,
                door = s.Door,
                manual = new
                {
                    fan = Engine.ManualRemainingSec(Devices.Fan, now),
                    light = Engine.ManualRemainingSec(Devices.Light, now),
                    curtain = Engine.ManualRemainingSec(Devices.Curtain, now),
                    door = Engine.ManualRemainingSec(Devices.Door, now),
                },
                rules = new
                {
                    s.FanOnTemp, s.FanOffTemp, s.FanOnHum, s.FanOffHum,
                    s.DarkBelow, s.BrightAbove, s.LightHoldSec, s.DoorCloseAfterSec, s.ManualOverrideSec,
                },
            };
        }
    }

    void OnSensor(SensorSample sample)
    {
        List<AutoAction> actions;
        lock (Engine) actions = Engine.Evaluate(sample, _state.Snapshot(), DateTime.Now);
        if (actions.Count == 0 || Interlocked.Exchange(ref _busy, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var a in actions)
                {
                    _log.Write("AUTO", a.Reason);
                    await _commands.ExecuteAsync(a.Device, a.Action, a.Value, "auto");
                }
            }
            catch (Exception ex)
            {
                _log.Write("ERROR", $"자동 제어 오류: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        });
    }

    static string OnOff(bool b) => b ? "켜짐" : "꺼짐";
}
