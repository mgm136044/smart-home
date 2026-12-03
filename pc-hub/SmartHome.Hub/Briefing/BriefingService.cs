using System.Globalization;
using System.Text;
using SmartHome.Hub.Core;

namespace SmartHome.Hub.Briefing;

public sealed record BriefingEvent(string? Time, string Title, string? Place);

public sealed record BriefingResult(
    string Title,
    DateTime GeneratedAt,
    string Source,
    WeatherReport? Weather,
    string? WeatherError,
    double? IndoorTemp,
    double? IndoorHum,
    IReadOnlyList<BriefingEvent> Today,
    BriefingEvent? Next,
    string? NextDate,
    int? NextInDays,
    string Speech);

/// <summary>
/// 일정(schedule.json) + 날씨 + 실내 온습도를 한 번에 묶어서 브리핑을 만들어요.
/// 손모양(아이러브유), 대시보드, WinForms 버튼에서 부르면 대시보드에 카드가 뜨고 소리로 읽어줘요.
/// </summary>
public sealed class BriefingService
{
    readonly BriefingSettings _settings;
    readonly WeatherService _weather;
    readonly HomeState _state;
    readonly HubLog _log;
    readonly string _baseDir;

    public BriefingService(BriefingSettings settings, WeatherService weather, HomeState state, HubLog log, string baseDir)
    {
        _settings = settings;
        _weather = weather;
        _state = state;
        _log = log;
        _baseDir = baseDir;
    }

    public event Action<BriefingResult>? Published;

    public string SchedulePath => Path.IsPathRooted(_settings.ScheduleFile)
        ? _settings.ScheduleFile
        : Path.Combine(_baseDir, _settings.ScheduleFile);

    public ScheduleFile LoadSchedule()
    {
        try { return Schedule.Load(SchedulePath); }
        catch (Exception ex)
        {
            _log.Write("WARN", $"일정 파일을 읽지 못했어요 ({SchedulePath}): {ex.Message}");
            return new ScheduleFile();
        }
    }

    public async Task<BriefingResult> BuildAsync(DateTime now, string source, CancellationToken ct = default)
    {
        WeatherReport? weather = null;
        string? weatherError = null;
        try { weather = await _weather.GetAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            weatherError = "날씨 정보를 가져오지 못했어요";
            _log.Write("WARN", $"날씨 오류: {ex.Message}");
        }

        var schedule = LoadSchedule();
        var today = DateOnly.FromDateTime(now);
        var events = Schedule.On(schedule, today);
        var next = Schedule.Next(schedule, today);
        var sensors = _state.Snapshot().Sensors;
        double? inT = sensors is { Hum: > 0 } ? sensors.Temp : null;
        double? inH = sensors is { Hum: > 0 } ? sensors.Hum : null;

        return new BriefingResult(
            Title: $"{now.Month}월 {now.Day}일 ({Weekday(now)}) 브리핑",
            GeneratedAt: now,
            Source: source,
            Weather: weather,
            WeatherError: weatherError,
            IndoorTemp: inT,
            IndoorHum: inH,
            Today: events.Select(ToEvent).ToList(),
            Next: next is null ? null : ToEvent(next),
            NextDate: next is null ? null : $"{next.Date.Month}월 {next.Date.Day}일",
            NextInDays: next is null ? null : next.Date.DayNumber - today.DayNumber,
            Speech: Compose(now, weather, inT, inH, events, next));
    }

    public async Task<BriefingResult> PublishAsync(string source, CancellationToken ct = default)
    {
        var b = await BuildAsync(DateTime.Now, source, ct);
        var w = b.Weather is { } wr ? $"{wr.Condition} {wr.Temp:0.#}°C" : "날씨 없음";
        _log.Write("EVT", $"{source}: 브리핑 · {w} · 오늘 일정 {b.Today.Count}개");
        Published?.Invoke(b);
        return b;
    }

    // ───────────── 말로 읽을 문장 ─────────────

    public static string Compose(DateTime now, WeatherReport? w, double? inT, double? inH,
                                 IReadOnlyList<ScheduledItem> today, ScheduledItem? next)
    {
        var sb = new StringBuilder();
        sb.Append($"{now.Month}월 {now.Day}일 {Weekday(now)}요일, {KoreanTime(TimeOnly.FromDateTime(now))} 브리핑이에요. ");

        if (w is not null)
        {
            sb.Append($"지금 {w.Location}{Josa(w.Location, "은", "는")} {w.Condition}");
            if (w.Temp is { } t) sb.Append($", 기온 {Deg(t)}");
            if (w.Humidity is { } h) sb.Append(CultureInfo.InvariantCulture, $", 습도 {h:0}퍼센트");
            sb.Append("예요. ");

            var range = w.TodayMin is { } mn && w.TodayMax is { } mx ? $"오늘 최저 {Deg(mn)}, 최고 {Deg(mx)}" : null;
            var pop = w.PrecipProb is { } p ? $"강수확률은 {p}퍼센트" : null;
            if (range is not null && pop is not null) sb.Append($"{range}이고 {pop}예요. ");
            else if (range is not null) sb.Append($"{range}예요. ");
            else if (pop is not null) sb.Append($"오늘 {pop}예요. ");
            if (w.NeedUmbrella) sb.Append("우산을 챙기세요. ");
        }
        else
        {
            sb.Append("날씨 정보는 지금 가져오지 못했어요. ");
        }

        if (inT is { } it)
        {
            sb.Append($"실내는 {Deg(it)}");
            if (inH is { } ih) sb.Append(CultureInfo.InvariantCulture, $", 습도 {ih:0}퍼센트");
            sb.Append("예요. ");
        }

        if (today.Count == 0)
        {
            sb.Append("오늘은 등록된 일정이 없어요. ");
        }
        else
        {
            sb.Append($"오늘 일정은 {today.Count}개예요. ");
            foreach (var e in today)
            {
                if (e.Time is { } tt) sb.Append(KoreanTime(tt)).Append(' ');
                sb.Append(e.Title);
                if (!string.IsNullOrWhiteSpace(e.Place)) sb.Append(", ").Append(e.Place);
                sb.Append(". ");
            }
        }

        if (next is not null)
        {
            var days = next.Date.DayNumber - DateOnly.FromDateTime(now).DayNumber;
            sb.Append($"다음 일정은 {next.Date.Month}월 {next.Date.Day}일 {next.Title}, {(days == 1 ? "내일이에요" : $"{days}일 남았어요")}.");
        }
        return sb.ToString().Trim();
    }

    static BriefingEvent ToEvent(ScheduledItem i) =>
        new(i.Time?.ToString("HH:mm", CultureInfo.InvariantCulture), i.Title, i.Place);

    public static string Weekday(DateTime d) => "일월화수목금토"[(int)d.DayOfWeek].ToString();

    /// <summary>3.6 → "4도", -1.2 → "영하 1도"</summary>
    public static string Deg(double t)
    {
        var r = (int)Math.Round(t, MidpointRounding.AwayFromZero);
        return r < 0 ? $"영하 {-r}도" : $"{r}도";
    }

    /// <summary>09:00 → "오전 9시", 14:30 → "오후 2시 30분", 12:00 → "낮 12시", 00:10 → "밤 12시 10분"</summary>
    public static string KoreanTime(TimeOnly t)
    {
        var h = t.Hour;
        var head = h switch
        {
            0 => "밤 12시",
            < 12 => $"오전 {h}시",
            12 => "낮 12시",
            _ => $"오후 {h - 12}시",
        };
        return t.Minute > 0 ? $"{head} {t.Minute}분" : head;
    }

    /// <summary>받침이 있으면 withFinal(은/이), 없으면 withoutFinal(는/가)</summary>
    public static string Josa(string word, string withFinal, string withoutFinal)
    {
        var last = word.TrimEnd().LastOrDefault();
        if (last < '가' || last > '힣') return withFinal;
        return (last - '가') % 28 > 0 ? withFinal : withoutFinal;
    }
}
