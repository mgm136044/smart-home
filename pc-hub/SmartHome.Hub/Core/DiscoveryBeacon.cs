using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace SmartHome.Hub.Core;

/// <summary>
/// 2초마다 같은 네트워크에 "허브 여기 있어요"를 UDP 브로드캐스트로 알려요 (기본 포트 5002).
/// ESP32와 라즈베리파이 제스처 앱이 이걸 듣고 허브 IP를 스스로 찾아요.
/// 그래서 네트워크가 바뀌어도(학교 Wi-Fi, 핫스팟, 랜선 직결) 기기마다 IP를 다시 입력할 필요가 없어요.
/// 메시지: "SMARTHOME_HUB v1 web=5000 tcp=5001"
/// </summary>
public sealed class DiscoveryBeacon
{
    readonly int _port;
    readonly byte[] _message;

    public DiscoveryBeacon(int port, int webPort, int tcpPort)
    {
        _port = port;
        _message = Encoding.ASCII.GetBytes($"SMARTHOME_HUB v1 web={webPort} tcp={tcpPort}");
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            foreach (var (local, broadcast) in Targets())
            {
                try
                {
                    using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
                    await udp.SendAsync(_message, new IPEndPoint(broadcast, _port), ct);
                }
                catch (SocketException) { /* 해당 네트워크가 막 끊긴 경우 */ }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>켜져 있는 네트워크마다 (내 IP, 그 네트워크의 브로드캐스트 주소)</summary>
    static IEnumerable<(IPAddress Local, IPAddress Broadcast)> Targets()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up
                || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null) continue;
                var ip = ua.Address.GetAddressBytes();
                var mask = ua.IPv4Mask.GetAddressBytes();
                if (ip[0] == 169 && ip[1] == 254) continue;           // 주소를 못 받은 상태(링크 로컬)
                if (mask.All(b => b == 255)) continue;                 // VPN(/32)은 이웃이 없어요
                var b = new byte[4];
                for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                yield return (ua.Address, new IPAddress(b));
            }
        }
    }
}
