using System.Globalization;

namespace SmartHome.Hub.Core;

/// <summary>
/// ESP32 + Arduino 동작을 흉내 내는 가상 장치.
/// 허브의 "가상 장치" 모드와 tools/Esp32Sim 콘솔 앱이 같은 코드를 써요.
/// </summary>
public sealed class DeviceSimulator
{
    readonly object _gate = new();
    readonly Random _rnd = new();
    bool _fan, _light, _door;
    int _curtain;
    double _temp = 24.0, _hum = 45.0, _lux = 420;
    double? _tempFix, _humFix, _luxFix;   // 테스트/시연용으로 고정한 센서값 (POST /api/sim/sensors)
    bool _presence;

    /// <summary>PC가 보낸 명령 한 줄을 처리하고, 장치가 돌려줄 응답 줄들을 반환해요.</summary>
    public IReadOnlyList<string> Handle(string line)
    {
        var cmd = Protocol.ParseCommand(line);
        if (cmd is null) return [];

        lock (_gate)
        {
            if (cmd.Device == "PING") return [StateLine()];

            switch (cmd.Device, cmd.Action)
            {
                case (Devices.Fan, "ON"): _fan = true; break;
                case (Devices.Fan, "OFF"): _fan = false; break;
                case (Devices.Light, "ON"): _light = true; break;
                case (Devices.Light, "OFF"): _light = false; break;
                case (Devices.Curtain, "SET") when cmd.Value is >= 0 and <= 100: _curtain = cmd.Value.Value; break;
                case (Devices.Door, "OPEN"): _door = true; break;
                case (Devices.Door, "CLOSE"): _door = false; break;
                default: return [$"#ERR,{cmd.Id},{cmd.Device},BAD_COMMAND"];
            }
            return [$"#ACK,{cmd.Id},{cmd.Device},{StateOf(cmd.Device)}"];
        }
    }

    public string StateLine()
    {
        lock (_gate)
            return string.Create(CultureInfo.InvariantCulture,
                $"#STATE,FAN={B(_fan)},LIGHT={B(_light)},CURTAIN={_curtain},DOOR={B(_door)}");
    }

    /// <summary>1초마다 호출: 센서값을 조금씩 바꿔서 SENS 줄을 만들어요. 팬을 켜면 온습도가 내려가요.</summary>
    public string NextSensorLine()
    {
        lock (_gate)
        {
            _temp = Math.Clamp(_temp + (_rnd.NextDouble() - 0.5) * 0.2 + (_fan ? -0.04 : 0.02), 18, 32);
            _hum = Math.Clamp(_hum + (_rnd.NextDouble() - 0.5) * 0.6 + (_fan ? -0.08 : 0.03), 30, 80);
            _lux = Math.Clamp(_lux + (_rnd.NextDouble() - 0.5) * 25 + (_light ? 2 : -1), 50, 1000);
            var t = _tempFix ?? _temp;
            var h = _humFix ?? _hum;
            var l = _luxFix ?? _lux;
            var ir = _presence ? 1 : 0;   // 사람 감지는 고정값으로만 (임의로 문이 열리지 않게)
            var d = _presence ? 20 : 150;
            return string.Create(CultureInfo.InvariantCulture,
                $"#SENS,T={t:F1},H={h:F1},L={l:F0},IR={ir},D={d}");
        }
    }

    /// <summary>센서값 고정 (자동 제어 테스트/시연용). clear면 전부 풀어요.</summary>
    public void SetSensors(double? temp, double? hum, double? lux, bool? presence, bool clear = false)
    {
        lock (_gate)
        {
            if (clear)
            {
                _tempFix = _humFix = _luxFix = null;
                _presence = false;
            }
            if (temp is { } t) { _tempFix = t; _temp = t; }
            if (hum is { } h) { _humFix = h; _hum = h; }
            if (lux is { } l) { _luxFix = l; _lux = l; }
            if (presence is { } p) _presence = p;
        }
    }

    /// <summary>ESP32가 2초마다 보내는 상태 줄 흉내 (신호 세기는 -45~-60dBm 사이에서 흔들려요)</summary>
    public string StatusLine(TimeSpan uptime, bool arduino = true)
    {
        lock (_gate)
            return string.Create(CultureInfo.InvariantCulture,
                $"#STATUS,ARDUINO={B(arduino)},RSSI={_rnd.Next(-60, -44)},UP={(long)uptime.TotalSeconds}");
    }

    string StateOf(string device) => device switch
    {
        Devices.Fan => _fan ? "ON" : "OFF",
        Devices.Light => _light ? "ON" : "OFF",
        Devices.Curtain => _curtain.ToString(CultureInfo.InvariantCulture),
        Devices.Door => _door ? "OPEN" : "CLOSED",
        _ => "?",
    };

    static int B(bool b) => b ? 1 : 0;
}
