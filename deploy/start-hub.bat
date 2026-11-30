@echo off
rem PC 허브 실행 (시연용: 가상 장치 끄고 실제 ESP32만 사용)
rem 처음 한 번은 deploy\setup-laptop.ps1 을 관리자 권한으로 실행해서 방화벽을 열어두세요.
rem 개인 설정(USB 백업 COM 포트, 토큰 등)은 pc-hub\SmartHome.Hub\hubsettings.local.json 에 두면 먼저 읽어요.
chcp 65001 >nul
cd /d "%~dp0.."
echo SmartHome Hub 시작 중... (처음엔 빌드 때문에 30초쯤 걸려요)
dotnet run --project pc-hub\SmartHome.Hub -c Release -- --no-fake %*
