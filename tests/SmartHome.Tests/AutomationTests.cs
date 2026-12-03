using SmartHome.Hub.Core;

namespace SmartHome.Tests;

/// <summary>자동 제어 규칙: 1초마다 센서값이 들어오는 상황을 흉내 내요.</summary>
public class AutomationTests
{
    static readonly DateTime T0 = new(2026, 12, 3, 12, 0, 0);

    static HomeSnapshot State(bool fan = false, bool light = false, int curtain = 0, bool door = false) =>
        new(fan, light, curtain, door, null, true, "가상 장치", null);

    static SensorSample Sample(DateTime t, double temp = 24, double hum = 45, double lux = 450, int ir = 0, double? dist = 150) =>
        new(t, temp, hum, lux, ir, dist);

    /// <summary>같은 센서값/상태로 seconds초 동안 돌린 뒤 나온 명령 전부</summary>
    static List<AutoAction> Run(AutomationEngine e, HomeSnapshot st, int seconds, Func<DateTime, SensorSample> sample, DateTime? start = null)
    {
        var all = new List<AutoAction>();
        var t = start ?? T0;
        for (var i = 0; i <= seconds; i++) all.AddRange(e.Evaluate(sample(t.AddSeconds(i)), st, t.AddSeconds(i)));
        return all;
    }

    static AutomationEngine Engine(Action<AutomationSettings>? tweak = null)
    {
        var s = new AutomationSettings();
        tweak?.Invoke(s);
        return new AutomationEngine(s);
    }

    [Fact]
    public void Hot_turns_fan_on_once()
    {
        var acts = Run(Engine(), State(), 5, t => Sample(t, temp: 29));
        var fan = Assert.Single(acts, a => a.Device == Devices.Fan);
        Assert.Equal("on", fan.Action);
        Assert.Contains("29.0°C", fan.Reason);
    }

    [Fact]
    public void Humid_turns_fan_on()
    {
        var acts = Run(Engine(), State(), 1, t => Sample(t, temp: 24, hum: 75));
        Assert.Equal("on", Assert.Single(acts).Action);
    }

    [Fact]
    public void Fan_stays_on_between_thresholds()
    {
        // 27°C는 켜는 기준(28) 아래지만 끄는 기준(26) 위라서 그대로 둬요 (히스테리시스)
        Assert.Empty(Run(Engine(), State(fan: true), 5, t => Sample(t, temp: 27)));
        Assert.Empty(Run(Engine(), State(fan: false), 5, t => Sample(t, temp: 27)));
    }

    [Fact]
    public void Cool_turns_fan_off()
    {
        var acts = Run(Engine(), State(fan: true), 1, t => Sample(t, temp: 25, hum: 50));
        Assert.Equal("off", Assert.Single(acts).Action);
    }

    [Fact]
    public void Missing_dht_does_not_touch_fan()
    {
        Assert.Empty(Run(Engine(), State(fan: true), 3, t => Sample(t, temp: 0, hum: 0)));
    }

    [Fact]
    public void Manual_override_blocks_then_expires()
    {
        var e = Engine();
        e.NoteManual(Devices.Fan, T0);
        Assert.Empty(Run(e, State(fan: true), 20, t => Sample(t, temp: 25, hum: 50)));   // 30초 안
        Assert.Equal(10, e.ManualRemainingSec(Devices.Fan, T0.AddSeconds(20)));
        var later = Run(e, State(fan: true), 1, t => Sample(t, temp: 25, hum: 50), T0.AddSeconds(31));
        Assert.Equal("off", Assert.Single(later).Action);
    }

    [Fact]
    public void Same_command_is_not_repeated_within_10s()
    {
        // 장치가 오프라인이라 상태가 안 바뀌어도 10초에 한 번만 다시 시도
        var acts = Run(Engine(), State(), 25, t => Sample(t, temp: 30));
        Assert.Equal(3, acts.Count(a => a.Device == Devices.Fan)); // 0초, 10초, 20초
    }

    [Fact]
    public void Dark_for_hold_time_closes_curtain_and_turns_light_on()
    {
        var e = Engine(s => s.Fan = false);
        Assert.Empty(Run(e, State(curtain: 100), 8, t => Sample(t, lux: 120)));   // 아직 10초 안 됨
        var acts = Run(e, State(curtain: 100), 3, t => Sample(t, lux: 120), T0.AddSeconds(9));
        Assert.Contains(acts, a => a.Device == Devices.Curtain && a.Action == "close");
        Assert.Contains(acts, a => a.Device == Devices.Light && a.Action == "on");
    }

    [Fact]
    public void Bright_opens_curtain_and_turns_light_off()
    {
        var e = Engine(s => s.Fan = false);
        var acts = Run(e, State(light: true, curtain: 0), 12, t => Sample(t, lux: 900));
        Assert.Contains(acts, a => a.Device == Devices.Curtain && a.Action == "open");
        Assert.Contains(acts, a => a.Device == Devices.Light && a.Action == "off");
    }

    [Fact]
    public void Light_from_lamp_does_not_count_as_daylight()
    {
        // 전등이 켜져 있으면 '밝음' 기준이 600 + 150 = 750으로 올라가요 → 700은 전등 빛으로 보고 그대로 둬요
        var e = Engine(s => s.Fan = false);
        Assert.Empty(Run(e, State(light: true, curtain: 0), 15, t => Sample(t, lux: 700)));
    }

    [Fact]
    public void Brief_dark_flicker_does_nothing()
    {
        var e = Engine(s => s.Fan = false);
        // 5초 평균이라 손으로 잠깐 가린 정도(2초)로는 어두움이 10초 이어지지 않아요
        Assert.Empty(Run(e, State(curtain: 100), 15, t => Sample(t, lux: (t - T0).TotalSeconds is >= 3 and < 5 ? 50 : 500)));
    }

    [Fact]
    public void Presence_opens_door_and_absence_closes_after_delay()
    {
        var e = Engine(s => { s.Fan = false; s.Light = false; });
        var open = Run(e, State(), 0, t => Sample(t, ir: 1, dist: 22));
        Assert.Equal("open", Assert.Single(open).Action);
        Assert.Contains("22cm", open[0].Reason);

        Assert.Empty(Run(e, State(door: true), 4, t => Sample(t, ir: 0), T0.AddSeconds(1)));   // 4초: 아직
        var close = Run(e, State(door: true), 2, t => Sample(t, ir: 0), T0.AddSeconds(6));
        Assert.Equal("close", Assert.Single(close).Action);
    }

    [Fact]
    public void Disabled_rules_do_nothing()
    {
        var e = Engine(s => s.Enabled = false);
        Assert.Empty(Run(e, State(), 15, t => Sample(t, temp: 35, lux: 50, ir: 1)));
        var e2 = Engine(s => { s.Fan = false; s.Light = false; s.Door = false; });
        Assert.Empty(Run(e2, State(), 15, t => Sample(t, temp: 35, lux: 50, ir: 1)));
    }
}
