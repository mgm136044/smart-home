using System.Globalization;
using System.Text.Json;
using SmartHome.Hub.Core;

namespace SmartHome.Hub.Briefing;

/// <summary>브리핑 설정 (hubsettings.json의 "Briefing")</summary>
public sealed class BriefingSettings
{
    public string LocationName { get; set; } = "천안 병천면";
    public double Latitude { get; set; } = 36.7637;    // 한국기술교육대학교
    public double Longitude { get; set; } = 127.2817;

    /// <summary>
    /// 기상청 단기예보 키. 비워두면 Open-Meteo(키 필요 없음)를 써요.
    /// 키는 깃에 올리지 말고 hubsettings.local.json에 넣으세요.
    /// </summary>
    public string KmaKey { get; set; } = "";

    /// <summary>"apihub" = 기상청 API허브 authKey, "datagokr" = 공공데이터포털 서비스키(Decoding)</summary>
    public string KmaSource { get; set; } = "apihub";

    public string ScheduleFile { get; set; } = "schedule.json";
    public int WeatherCacheMinutes { get; set; } = 10;
}

public sealed record WeatherReport(
    string Source,
    string Location,
    double? Temp,
    double? Humidity,
    string Condition,
    double? WindMs,
    double? TodayMin,
    double? TodayMax,
    int? PrecipProb,
    bool PrecipNow,
    DateTime FetchedAt)
{
    public bool NeedUmbrella => PrecipNow || PrecipProb >= 50;
}

/// <summary>날씨 가져오기: 기상청 키가 있으면 기상청, 없거나 실패하면 Open-Meteo. 10분 동안 재사용해요.</summary>
public sealed class WeatherService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    readonly BriefingSettings _settings;
    readonly HubLog _log;
    readonly SemaphoreSlim _gate = new(1, 1);
    WeatherReport? _cache;

    public WeatherService(BriefingSettings settings, HubLog log)
    {
        _settings = settings;
        _log = log;
    }

    public async Task<WeatherReport> GetAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache is { } c && DateTime.Now - c.FetchedAt < TimeSpan.FromMinutes(_settings.WeatherCacheMinutes))
                return c;

            WeatherReport report;
            if (!string.IsNullOrWhiteSpace(_settings.KmaKey))
            {
                try
                {
                    report = await FromKmaAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _log.Write("WARN", $"기상청 날씨를 못 가져와서 Open-Meteo로 대신해요: {ex.Message}");
                    report = await FromOpenMeteoAsync(ct);
                }
            }
            else
            {
                report = await FromOpenMeteoAsync(ct);
            }
            _cache = report;
            return report;
        }
        finally
        {
            _gate.Release();
        }
    }

    async Task<WeatherReport> FromOpenMeteoAsync(CancellationToken ct)
    {
        var json = await Http.GetStringAsync(OpenMeteo.Url(_settings.Latitude, _settings.Longitude), ct);
        return OpenMeteo.Parse(json, _settings.LocationName, DateTime.Now);
    }

    async Task<WeatherReport> FromKmaAsync(CancellationToken ct)
    {
        var now = DateTime.Now;
        var (nx, ny) = Kma.ToGrid(_settings.Latitude, _settings.Longitude);
        var (nd, nt) = Kma.NcstBase(now);
        var (fd, ft) = Kma.DailyBase(now);
        var ncstTask = Http.GetStringAsync(Kma.Url(_settings.KmaSource, _settings.KmaKey, "getUltraSrtNcst", nd, nt, nx, ny, 50), ct);
        var fcstTask = Http.GetStringAsync(Kma.Url(_settings.KmaSource, _settings.KmaKey, "getVilageFcst", fd, ft, nx, ny, 1000), ct);
        await Task.WhenAll(ncstTask, fcstTask);
        return Kma.Combine(Kma.ParseItems(ncstTask.Result), Kma.ParseItems(fcstTask.Result), _settings.LocationName, now);
    }
}

/// <summary>Open-Meteo (https://open-meteo.com): 키 없이 쓰는 무료 날씨 API</summary>
public static class OpenMeteo
{
    public static string Url(double lat, double lon) =>
        "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString(CultureInfo.InvariantCulture) +
        "&longitude=" + lon.ToString(CultureInfo.InvariantCulture) +
        "&current=temperature_2m,relative_humidity_2m,weather_code,wind_speed_10m,precipitation" +
        "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
        "&timezone=Asia%2FSeoul&forecast_days=1&wind_speed_unit=ms";

    public static WeatherReport Parse(string json, string location, DateTime now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var cur = root.GetProperty("current");
        var daily = root.TryGetProperty("daily", out var d) ? d : default;

        double? Cur(string name) =>
            cur.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        double? Day(string name) =>
            daily.ValueKind == JsonValueKind.Object && daily.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            && arr.GetArrayLength() > 0 && arr[0].ValueKind == JsonValueKind.Number ? arr[0].GetDouble() : null;

        var code = (int)(Cur("weather_code") ?? Day("weather_code") ?? -1);
        var precipNow = (Cur("precipitation") ?? 0) > 0 || code is >= 51 and <= 99;
        return new WeatherReport(
            "Open-Meteo", location, Cur("temperature_2m"), Cur("relative_humidity_2m"), Describe(code), Cur("wind_speed_10m"),
            Day("temperature_2m_min"), Day("temperature_2m_max"),
            Day("precipitation_probability_max") is { } p ? (int)Math.Round(p) : null, precipNow, now);
    }

    /// <summary>WMO 날씨 코드 → 한국어</summary>
    public static string Describe(int code) => code switch
    {
        0 => "맑음",
        1 => "대체로 맑음",
        2 => "구름 조금",
        3 => "흐림",
        45 or 48 => "안개",
        >= 51 and <= 57 => "이슬비",
        >= 61 and <= 67 => "비",
        >= 71 and <= 77 => "눈",
        >= 80 and <= 82 => "소나기",
        85 or 86 => "눈 소나기",
        >= 95 and <= 99 => "뇌우",
        _ => "알 수 없음",
    };
}

/// <summary>기상청 단기예보 조회서비스 (API허브 또는 공공데이터포털)</summary>
public static class Kma
{
    public sealed record Item(string Category, string Value, string? FcstDate, string? FcstTime);

    /// <summary>위경도 → 단기예보 격자(nx, ny). 기상청 활용가이드의 LCC 변환식 그대로예요.</summary>
    public static (int Nx, int Ny) ToGrid(double lat, double lon)
    {
        const double re0 = 6371.00877, grid = 5.0, slat1Deg = 30.0, slat2Deg = 60.0, olonDeg = 126.0, olatDeg = 38.0, xo = 43, yo = 136;
        const double degrad = Math.PI / 180.0;
        var re = re0 / grid;
        double slat1 = slat1Deg * degrad, slat2 = slat2Deg * degrad, olon = olonDeg * degrad, olat = olatDeg * degrad;
        var sn = Math.Tan(Math.PI * 0.25 + slat2 * 0.5) / Math.Tan(Math.PI * 0.25 + slat1 * 0.5);
        sn = Math.Log(Math.Cos(slat1) / Math.Cos(slat2)) / Math.Log(sn);
        var sf = Math.Pow(Math.Tan(Math.PI * 0.25 + slat1 * 0.5), sn) * Math.Cos(slat1) / sn;
        var ro = re * sf / Math.Pow(Math.Tan(Math.PI * 0.25 + olat * 0.5), sn);
        var ra = re * sf / Math.Pow(Math.Tan(Math.PI * 0.25 + lat * degrad * 0.5), sn);
        var theta = lon * degrad - olon;
        if (theta > Math.PI) theta -= 2.0 * Math.PI;
        if (theta < -Math.PI) theta += 2.0 * Math.PI;
        theta *= sn;
        return ((int)Math.Floor(ra * Math.Sin(theta) + xo + 0.5), (int)Math.Floor(ro - ra * Math.Cos(theta) + yo + 0.5));
    }

    /// <summary>초단기실황: 매시 정각 자료가 40분쯤 올라와요</summary>
    public static (string Date, string Time) NcstBase(DateTime now)
    {
        var t = now.AddMinutes(-40);
        return (t.ToString("yyyyMMdd", CultureInfo.InvariantCulture), t.ToString("HH", CultureInfo.InvariantCulture) + "00");
    }

    /// <summary>오늘 최저/최고가 들어 있는 02시 발표 단기예보 (02:15 전이면 전날 23시)</summary>
    public static (string Date, string Time) DailyBase(DateTime now) =>
        now.TimeOfDay >= new TimeSpan(2, 15, 0)
            ? (now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "0200")
            : (now.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture), "2300");

    public static string Url(string source, string key, string op, string date, string time, int nx, int ny, int rows) =>
        source.Equals("datagokr", StringComparison.OrdinalIgnoreCase)
            ? $"https://apis.data.go.kr/1360000/VilageFcstInfoService_2.0/{op}?serviceKey={Uri.EscapeDataString(key)}&pageNo=1&numOfRows={rows}&dataType=JSON&base_date={date}&base_time={time}&nx={nx}&ny={ny}"
            : $"https://apihub.kma.go.kr/api/typ02/openApi/VilageFcstInfoService_2.0/{op}?pageNo=1&numOfRows={rows}&dataType=JSON&base_date={date}&base_time={time}&nx={nx}&ny={ny}&authKey={Uri.EscapeDataString(key)}";

    public static List<Item> ParseItems(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var resp = doc.RootElement.GetProperty("response");
        var header = resp.GetProperty("header");
        var code = header.GetProperty("resultCode").GetString();
        if (code != "00")
            throw new InvalidOperationException($"기상청 응답 오류 {code}: {header.GetProperty("resultMsg").GetString()}");

        var list = new List<Item>();
        foreach (var it in resp.GetProperty("body").GetProperty("items").GetProperty("item").EnumerateArray())
        {
            string? S(string name) => it.TryGetProperty(name, out var v)
                ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
                : null;
            list.Add(new Item(S("category") ?? "", S("obsrValue") ?? S("fcstValue") ?? "", S("fcstDate"), S("fcstTime")));
        }
        return list;
    }

    public static WeatherReport Combine(List<Item> ncst, List<Item> fcst, string location, DateTime now)
    {
        static double? Num(string? s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        double? N(string cat) => Num(ncst.FirstOrDefault(i => i.Category == cat)?.Value);

        var today = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var todays = fcst.Where(i => i.FcstDate == today).ToList();
        var temps = todays.Where(i => i.Category == "TMP").Select(i => Num(i.Value)).OfType<double>().ToList();
        var min = Num(todays.FirstOrDefault(i => i.Category == "TMN")?.Value) ?? (temps.Count > 0 ? temps.Min() : null);
        var max = Num(todays.FirstOrDefault(i => i.Category == "TMX")?.Value) ?? (temps.Count > 0 ? temps.Max() : null);
        var pops = todays.Where(i => i.Category == "POP").Select(i => Num(i.Value)).OfType<double>().ToList();
        int? pop = pops.Count > 0 ? (int)pops.Max() : null;

        // 지금 시각(또는 바로 다음) 하늘 상태
        var hour = now.ToString("HH", CultureInfo.InvariantCulture) + "00";
        var sky = todays.Where(i => i.Category == "SKY").OrderBy(i => string.CompareOrdinal(i.FcstTime, hour) < 0 ? 1 : 0)
                        .ThenBy(i => i.FcstTime).FirstOrDefault()?.Value;

        var pty = (int)(N("PTY") ?? 0);
        var condition = pty switch
        {
            1 => "비",
            2 => "비/눈",
            3 => "눈",
            4 => "소나기",
            5 => "빗방울",
            6 => "빗방울/눈날림",
            7 => "눈날림",
            _ => sky switch { "1" => "맑음", "3" => "구름많음", "4" => "흐림", _ => "알 수 없음" },
        };
        return new WeatherReport("기상청", location, N("T1H"), N("REH"), condition, N("WSD"), min, max, pop, pty > 0, now);
    }
}
