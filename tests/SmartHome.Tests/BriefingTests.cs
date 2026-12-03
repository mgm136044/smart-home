using SmartHome.Hub.Briefing;

namespace SmartHome.Tests;

public class WeatherTests
{
    [Theory]
    [InlineData(37.5663, 126.9779, 60, 127)]   // 서울시청: 기상청 활용가이드 예시 격자
    [InlineData(35.1796, 129.0756, 98, 76)]    // 부산시청
    public void Kma_grid_conversion_matches_known_points(double lat, double lon, int nx, int ny)
    {
        Assert.Equal((nx, ny), Kma.ToGrid(lat, lon));
    }

    [Fact]
    public void Kma_base_times()
    {
        Assert.Equal(("20261203", "1000"), Kma.NcstBase(new DateTime(2026, 12, 3, 10, 45, 0)));
        Assert.Equal(("20261203", "0900"), Kma.NcstBase(new DateTime(2026, 12, 3, 10, 20, 0)));   // 10시 자료는 40분쯤 올라와요
        Assert.Equal(("20261203", "0200"), Kma.DailyBase(new DateTime(2026, 12, 3, 9, 0, 0)));
        Assert.Equal(("20261202", "2300"), Kma.DailyBase(new DateTime(2026, 12, 3, 1, 0, 0)));
    }

    [Fact]
    public void Kma_combines_nowcast_and_forecast()
    {
        const string ncst = """
        {"response":{"header":{"resultCode":"00","resultMsg":"NORMAL_SERVICE"},"body":{"dataType":"JSON","items":{"item":[
          {"baseDate":"20261203","baseTime":"1000","category":"T1H","nx":63,"ny":110,"obsrValue":"-1.4"},
          {"baseDate":"20261203","baseTime":"1000","category":"REH","nx":63,"ny":110,"obsrValue":"80"},
          {"baseDate":"20261203","baseTime":"1000","category":"PTY","nx":63,"ny":110,"obsrValue":"0"},
          {"baseDate":"20261203","baseTime":"1000","category":"WSD","nx":63,"ny":110,"obsrValue":"2.1"}]}}}}
        """;
        const string fcst = """
        {"response":{"header":{"resultCode":"00","resultMsg":"NORMAL_SERVICE"},"body":{"dataType":"JSON","items":{"item":[
          {"category":"TMN","fcstDate":"20261203","fcstTime":"0600","fcstValue":"-3.0"},
          {"category":"TMX","fcstDate":"20261203","fcstTime":"1500","fcstValue":"6.0"},
          {"category":"POP","fcstDate":"20261203","fcstTime":"1000","fcstValue":"20"},
          {"category":"POP","fcstDate":"20261203","fcstTime":"1800","fcstValue":"60"},
          {"category":"SKY","fcstDate":"20261203","fcstTime":"0900","fcstValue":"1"},
          {"category":"SKY","fcstDate":"20261203","fcstTime":"1000","fcstValue":"4"},
          {"category":"SKY","fcstDate":"20261204","fcstTime":"1000","fcstValue":"1"}]}}}}
        """;
        var w = Kma.Combine(Kma.ParseItems(ncst), Kma.ParseItems(fcst), "천안 병천면", new DateTime(2026, 12, 3, 10, 50, 0));
        Assert.Equal("기상청", w.Source);
        Assert.Equal(-1.4, w.Temp);
        Assert.Equal(80, w.Humidity);
        Assert.Equal("흐림", w.Condition);       // 10시 SKY=4
        Assert.Equal((-3.0, 6.0), (w.TodayMin, w.TodayMax));
        Assert.Equal(60, w.PrecipProb);
        Assert.True(w.NeedUmbrella);
    }

    [Fact]
    public void Kma_error_code_throws()
    {
        const string err = """{"response":{"header":{"resultCode":"30","resultMsg":"SERVICE_KEY_IS_NOT_REGISTERED_ERROR"}}}""";
        var ex = Assert.Throws<InvalidOperationException>(() => Kma.ParseItems(err));
        Assert.Contains("30", ex.Message);
    }

    [Fact]
    public void OpenMeteo_parses_current_and_daily()
    {
        const string json = """
        {"current":{"time":"2026-12-03T11:00","temperature_2m":10.0,"relative_humidity_2m":98,"weather_code":61,"wind_speed_10m":1.9,"precipitation":0.4},
         "daily":{"time":["2026-12-03"],"weather_code":[63],"temperature_2m_max":[12.2],"temperature_2m_min":[1.8],"precipitation_probability_max":[100]}}
        """;
        var w = OpenMeteo.Parse(json, "천안 병천면", new DateTime(2026, 12, 3, 11, 0, 0));
        Assert.Equal("Open-Meteo", w.Source);
        Assert.Equal(10.0, w.Temp);
        Assert.Equal("비", w.Condition);
        Assert.Equal((1.8, 12.2), (w.TodayMin, w.TodayMax));
        Assert.Equal(100, w.PrecipProb);
        Assert.True(w.PrecipNow);
    }
}

public class ScheduleTests
{
    const string Json = """
    {
      // 주석도 괜찮아요
      "events": [
        { "date": "2026-12-07", "time": "10:00", "title": "텀프로젝트 발표" },
        { "date": "2026-12-03", "time": "18:00", "title": "통합 테스트", "place": "실습실" },
        { "date": "2026-12-03", "title": "하루 종일 일정" },
        { "weekdays": ["목", "Fri"], "time": "09:00", "title": "수업" },
        { "weekdays": ["월"], "time": "09:00", "title": "월요 수업" },
      ]
    }
    """;

    [Fact]
    public void Today_includes_dated_and_weekly_sorted()
    {
        var f = Schedule.Parse(Json);
        var today = Schedule.On(f, new DateOnly(2026, 12, 3)); // 목요일
        Assert.Equal(["하루 종일 일정", "수업", "통합 테스트"], today.Select(i => i.Title));
        Assert.Null(today[0].Time);
    }

    [Fact]
    public void Next_skips_weekly_and_past()
    {
        var next = Schedule.Next(Schedule.Parse(Json), new DateOnly(2026, 12, 3));
        Assert.NotNull(next);
        Assert.Equal("텀프로젝트 발표", next!.Title);
        Assert.Null(Schedule.Next(Schedule.Parse(Json), new DateOnly(2026, 12, 7)));
    }
}

public class BriefingTextTests
{
    [Theory]
    [InlineData(9, 0, "오전 9시")]
    [InlineData(14, 30, "오후 2시 30분")]
    [InlineData(12, 0, "낮 12시")]
    [InlineData(0, 10, "밤 12시 10분")]
    public void Korean_time(int h, int m, string expected) => Assert.Equal(expected, BriefingService.KoreanTime(new TimeOnly(h, m)));

    [Theory]
    [InlineData(3.6, "4도")]
    [InlineData(-1.2, "영하 1도")]
    [InlineData(-0.4, "0도")]
    public void Degrees(double t, string expected) => Assert.Equal(expected, BriefingService.Deg(t));

    [Theory]
    [InlineData("천안 병천면", "은")]
    [InlineData("서울", "은")]
    [InlineData("부산 해운대", "는")]
    public void Josa(string word, string expected) => Assert.Equal(expected, BriefingService.Josa(word, "은", "는"));

    [Fact]
    public void Compose_full_briefing()
    {
        var now = new DateTime(2026, 12, 3, 11, 14, 0);
        var w = new WeatherReport("Open-Meteo", "천안 병천면", 10.0, 98, "비", 1.9, -1.0, 12.2, 100, true, now);
        var today = new List<ScheduledItem> { new(new DateOnly(2026, 12, 3), new TimeOnly(18, 0), "통합 테스트", "실습실") };
        var next = new ScheduledItem(new DateOnly(2026, 12, 7), new TimeOnly(10, 0), "텀프로젝트 발표", null);
        var s = BriefingService.Compose(now, w, 23.9, 44.6, today, next);
        Assert.StartsWith("12월 3일 목요일, 오전 11시 14분 브리핑이에요.", s);
        Assert.Contains("지금 천안 병천면은 비, 기온 10도, 습도 98퍼센트예요.", s);
        Assert.Contains("오늘 최저 영하 1도, 최고 12도이고 강수확률은 100퍼센트예요.", s);
        Assert.Contains("우산을 챙기세요.", s);
        Assert.Contains("실내는 24도, 습도 45퍼센트예요.", s);
        Assert.Contains("오늘 일정은 1개예요. 오후 6시 통합 테스트, 실습실.", s);
        Assert.EndsWith("다음 일정은 12월 7일 텀프로젝트 발표, 4일 남았어요.", s);
    }

    [Fact]
    public void Compose_without_weather_or_events()
    {
        var s = BriefingService.Compose(new DateTime(2026, 12, 6, 9, 0, 0), null, null, null, [],
            new ScheduledItem(new DateOnly(2026, 12, 7), null, "발표", null));
        Assert.Contains("날씨 정보는 지금 가져오지 못했어요.", s);
        Assert.Contains("오늘은 등록된 일정이 없어요.", s);
        Assert.EndsWith("다음 일정은 12월 7일 발표, 내일이에요.", s);
    }
}
