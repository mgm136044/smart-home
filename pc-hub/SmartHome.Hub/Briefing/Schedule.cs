using System.Globalization;
using System.Text.Json;

namespace SmartHome.Hub.Briefing;

/// <summary>
/// 일정 한 개 (schedule.json). date(특정 날짜) 또는 weekdays(매주 반복) 중 하나를 써요.
///   { "date": "2026-12-07", "time": "10:00", "title": "텀프로젝트 발표", "place": "강의실" }
///   { "weekdays": ["월", "수"], "time": "09:00", "title": "지능형 인터페이스 수업" }
/// time을 빼면 하루 종일 일정이에요.
/// </summary>
public sealed class ScheduleEvent
{
    public string? Date { get; set; }
    public List<string>? Weekdays { get; set; }
    public string? Time { get; set; }
    public string Title { get; set; } = "";
    public string? Place { get; set; }
}

public sealed class ScheduleFile
{
    public List<ScheduleEvent> Events { get; set; } = [];
}

public sealed record ScheduledItem(DateOnly Date, TimeOnly? Time, string Title, string? Place);

public static class Schedule
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ScheduleFile Load(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<ScheduleFile>(File.ReadAllText(path), Options) ?? new ScheduleFile()
            : new ScheduleFile();

    public static ScheduleFile Parse(string json) =>
        JsonSerializer.Deserialize<ScheduleFile>(json, Options) ?? new ScheduleFile();

    /// <summary>그날의 일정 (시간 순, 하루 종일 일정이 먼저)</summary>
    public static List<ScheduledItem> On(ScheduleFile file, DateOnly day) =>
        file.Events
            .Where(e => !string.IsNullOrWhiteSpace(e.Title) && Matches(e, day))
            .Select(e => new ScheduledItem(day, ParseTime(e.Time), e.Title, e.Place))
            .OrderBy(i => i.Time ?? TimeOnly.MinValue)
            .ToList();

    /// <summary>오늘 이후 withinDays일 안의 가장 가까운 날짜 지정 일정 (매주 반복 일정은 빼요)</summary>
    public static ScheduledItem? Next(ScheduleFile file, DateOnly today, int withinDays = 30) =>
        file.Events
            .Where(e => !string.IsNullOrWhiteSpace(e.Title) && ParseDate(e.Date) is { } d && d > today && d.DayNumber - today.DayNumber <= withinDays)
            .Select(e => new ScheduledItem(ParseDate(e.Date)!.Value, ParseTime(e.Time), e.Title, e.Place))
            .OrderBy(i => i.Date).ThenBy(i => i.Time ?? TimeOnly.MinValue)
            .FirstOrDefault();

    static bool Matches(ScheduleEvent e, DateOnly day)
    {
        if (ParseDate(e.Date) is { } d) return d == day;
        return e.Weekdays is { Count: > 0 } w && w.Any(x => ParseWeekday(x) == day.DayOfWeek);
    }

    static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static TimeOnly? ParseTime(string? s) =>
        TimeOnly.TryParseExact(s?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    static DayOfWeek? ParseWeekday(string s) => s.Trim().ToLowerInvariant() switch
    {
        "일" or "일요일" or "sun" or "sunday" => DayOfWeek.Sunday,
        "월" or "월요일" or "mon" or "monday" => DayOfWeek.Monday,
        "화" or "화요일" or "tue" or "tuesday" => DayOfWeek.Tuesday,
        "수" or "수요일" or "wed" or "wednesday" => DayOfWeek.Wednesday,
        "목" or "목요일" or "thu" or "thursday" => DayOfWeek.Thursday,
        "금" or "금요일" or "fri" or "friday" => DayOfWeek.Friday,
        "토" or "토요일" or "sat" or "saturday" => DayOfWeek.Saturday,
        _ => null,
    };
}
