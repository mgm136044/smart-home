using System.Text.Json;
using SmartHome.Hub.Briefing;

namespace SmartHome.Hub.Core;

/// <summary>hubsettings.json (또는 hubsettings.local.json) 설정값</summary>
public sealed class HubSettings
{
    public int WebPort { get; set; } = 5000;
    public int TcpPort { get; set; } = 5001;
    public string ListenAddress { get; set; } = "0.0.0.0";
    public string Token { get; set; } = "change-me";
    public string SerialPort { get; set; } = "";
    public int SerialBaud { get; set; } = 115200;
    public bool UseFakeDevice { get; set; } = true;
    public int CommandTimeoutMs { get; set; } = 2000;
    public int CommandRetries { get; set; } = 1;

    /// <summary>
    /// 라즈베리파이 제스처 앱 미리보기 주소 (예: http://192.168.137.44:8080).
    /// 비워두면 제스처 앱이 스스로 등록해요 (POST /api/camera/register).
    /// </summary>
    public string CameraUrl { get; set; } = "";

    /// <summary>허브 자동 찾기 신호(UDP) 포트. 0이면 끄기</summary>
    public int DiscoveryPort { get; set; } = 5002;

    /// <summary>자동 제어 규칙 (온습도 → 팬, 조도 → 커튼/전등, 초음파 → 자동문)</summary>
    public AutomationSettings Automation { get; set; } = new();

    /// <summary>일정/날씨 브리핑</summary>
    public BriefingSettings Briefing { get; set; } = new();

    /// <summary>영역전개(무량공처) 효과가 나오면 커튼을 닫고 전등을 꺼서 방을 어둡게 만들지</summary>
    public bool EffectScene { get; set; } = true;

    public static HubSettings Load(string path)
    {
        if (!File.Exists(path)) return new HubSettings();
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        return JsonSerializer.Deserialize<HubSettings>(File.ReadAllText(path), options) ?? new HubSettings();
    }
}
