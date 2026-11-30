# 노트북(PC 허브) 처음 설정 - 관리자 권한으로 한 번만 실행
#   PowerShell을 관리자로 실행한 뒤:
#     powershell -ExecutionPolicy Bypass -File <레포 폴더>\deploy\setup-laptop.ps1            방화벽만
#     powershell -ExecutionPolicy Bypass -File <레포 폴더>\deploy\setup-laptop.ps1 -SharePi   + 라즈베리파이 랜선 직결용 인터넷 공유
#
# 하는 일
#   1) 방화벽: 같은 네트워크(공유기/핫스팟/랜선)의 기기만 허브에 접속하게 열어요
#        TCP 5000  웹 대시보드, REST (휴대폰/아이패드, 라즈베리파이)
#        TCP 5001  ESP32 Wi-Fi 접속
#      허브 자동 찾기 신호(UDP 5002)는 노트북이 보내기만 해서 따로 열 필요가 없어요.
#   2) -SharePi: Wi-Fi 인터넷을 유선 랜으로 공유(인터넷 연결 공유). 라즈베리파이가 192.168.137.x 주소와 인터넷을 받아요.
param(
    [switch]$SharePi,
    [string]$PiAdapter = ''   # 비우면 유선 랜 어댑터를 자동으로 골라요 (예: '이더넷 2')
)

$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "관리자 권한으로 실행해 주세요 (PowerShell 우클릭 → 관리자로 실행)." -ForegroundColor Red
    exit 1
}

# 1) 방화벽
Get-NetFirewallRule -DisplayName 'SmartHome Hub*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName 'SmartHome Hub (TCP 5000-5001)' `
    -Direction Inbound -Protocol TCP -LocalPort 5000, 5001 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Any | Out-Null
Write-Host "1) 방화벽 규칙 추가: TCP 5000, 5001 (같은 네트워크에서만)" -ForegroundColor Green

# 2) 라즈베리파이 랜선 직결용 인터넷 연결 공유
if ($SharePi) {
    $wifi = Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and ($_.PhysicalMediaType -eq 'Native 802.11' -or $_.InterfaceDescription -match 'Wi-?Fi|Wireless|802\.11') } | Select-Object -First 1
    $eth = if ($PiAdapter) { Get-NetAdapter -Name $PiAdapter -ErrorAction SilentlyContinue } else {
        Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceDescription -match 'GbE|Ethernet|Realtek|Intel.*Connection' -and
            $_.InterfaceDescription -notmatch 'KM-TEST|Loopback|Hyper-V|Virtual|Tailscale|VPN|Wi-?Fi|Wireless' } | Select-Object -First 1 }
    if (-not $wifi -or -not $eth) {
        Write-Host "2) Wi-Fi 또는 유선 랜 어댑터를 못 찾았어요. 랜선을 꽂고 -PiAdapter '이더넷 2' 처럼 이름을 지정해 보세요." -ForegroundColor Red
    } else {
        $m = New-Object -ComObject HNetCfg.HNetShare
        $conns = foreach ($c in $m.EnumEveryConnection) {
            [pscustomobject]@{ Name = $m.NetConnectionProps.Invoke($c).Name; Cfg = $m.INetSharingConfigurationForINetConnection.Invoke($c) }
        }
        foreach ($c in $conns) { if ($c.Cfg.SharingEnabled) { $c.Cfg.DisableSharing() } }
        ($conns | Where-Object Name -eq $wifi.Name).Cfg.EnableSharing(0)
        ($conns | Where-Object Name -eq $eth.Name).Cfg.EnableSharing(1)
        Set-Service SharedAccess -StartupType Automatic
        Start-Service SharedAccess
        Write-Host "2) 인터넷 연결 공유: $($wifi.Name) → $($eth.Name) (라즈베리파이는 192.168.137.x 주소를 받아요)" -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "이 노트북의 주소 (허브 창 위쪽에도 나와요):"
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notmatch '^(127\.|169\.254\.)' -and $_.PrefixLength -lt 32 } |
    ForEach-Object { "  {0,-28} http://{1}:5000" -f $_.InterfaceAlias, $_.IPAddress }