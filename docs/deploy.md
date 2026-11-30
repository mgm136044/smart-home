# 배포 (시연 준비) 가이드

노트북(PC 허브) 하나를 중심으로 ESP32, 라즈베리파이, 휴대폰/아이패드가 붙는 구성이에요.
**기기마다 허브 IP를 입력할 필요가 없어요.** 허브가 2초마다 "여기 있어요" 신호(UDP 5002)를 보내고,
ESP32와 라즈베리파이가 그걸 듣고 스스로 찾아요. 라즈베리파이 카메라도 허브에 자동으로 등록돼요.

```text
                  ┌──────────── Wi-Fi (공유기 또는 핫스팟, 2.4GHz) ────────────┐
                  │                                                              │
 [아이패드/휴대폰] ─┤                                                              ├─ [ESP32] ─UART─ [Arduino] ─ 센서/모터
                  │                                                              │
                  └──────────────── [노트북: PC 허브 :5000/:5001] ───────────────┘
                                              │ 랜선 직결 (인터넷 연결 공유, 192.168.137.x)
                                       [라즈베리파이 + USB 카메라]
```

라즈베리파이도 공유기에 연결해도 돼요(랜선/Wi-Fi). 그때는 인터넷 연결 공유가 필요 없어요.

---

## 1. 처음 한 번만 (설치)

### 1-1. 노트북
1. .NET 10 SDK(또는 Visual Studio 2026) 설치, 레포 받기: `git clone https://github.com/mgm136044/smart-home`
2. PowerShell을 **관리자로 실행**해서:
   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\경로\smart-home\deploy\setup-laptop.ps1 -SharePi
   ```
   - 방화벽: 같은 네트워크에서만 TCP 5000(대시보드), 5001(ESP32) 허용
   - `-SharePi`: Wi-Fi 인터넷을 유선 랜으로 공유 → 라즈베리파이가 `192.168.137.x` 주소와 인터넷을 받아요.
     라즈베리파이를 공유기에 연결할 거면 빼도 돼요.
3. (선택) 개인 설정: `pc-hub/SmartHome.Hub/hubsettings.local.json`을 만들면 `hubsettings.json`보다 먼저 읽어요(깃에 안 올라감).
   - `"SerialPort": "COM4"` → ESP32를 USB로도 꽂아두면 Wi-Fi가 끊겨도 USB로 자동 전환
   - `"Token"`, `"EffectScene"` 등

### 1-2. Arduino
1. `firmware/arduino/SmartHomeUno/SmartHomeUno.ino` 맨 위 설정을 실제 배선에 맞게 고치기 (`docs/wiring.md`)
2. 라이브러리: Servo, Stepper, DHT sensor library, Adafruit Unified Sensor → 업로드
3. 시리얼 모니터(115200)에서 `@1,FAN,ON` → `#ACK,1,FAN,ON`, 1초마다 `#SENS,...` 확인

### 1-3. ESP32
1. 라이브러리: WiFiManager(tzapu 2.x). 보드: ESP32 Dev Module
2. `config.h`의 `HUB_TOKEN`이 허브 설정 `Token`과 같은지 확인 → USB로 업로드
3. 처음 켜면 ESP32가 **`SmartHome-Setup`** Wi-Fi를 열어요(비밀번호 `smarthome`).
   폰으로 접속 → 공유기(또는 핫스팟) SSID/비밀번호 입력. **허브 IP 칸은 비워둬도 돼요**(자동으로 찾음).
4. 이후 펌웨어는 Arduino IDE 포트 목록의 `smarthome-esp32`(네트워크 포트, 비밀번호 `smarthome-ota`)로 무선 업로드 가능
5. 다른 Wi-Fi로 바꿀 때: 전원 켜고 **2초 안에 BOOT 버튼** → 설정 화면이 다시 열려요

### 1-4. 라즈베리파이 (Raspberry Pi OS 64비트, SSH 켜기)
```bash
git clone https://github.com/mgm136044/smart-home ~/smart-home
bash ~/smart-home/rpi/install_pi4.sh
```
Python 3.12 + mediapipe 0.10.18 설치, 테스트, **부팅 시 자동 실행(systemd)**까지 해요.
허브 주소는 `auto`(자동 찾기)라 따로 설정할 게 없어요.

### 1-5. 아이패드/휴대폰
노트북과 같은 Wi-Fi에 연결 → 허브 창 위쪽 주소(`http://노트북IP:5000`) 열기 → 공유 → **홈 화면에 추가**

---

## 2. 매번 켜는 순서

| 순서 | 할 일 | 확인 |
|---|---|---|
| 1 | 노트북을 시연용 Wi-Fi에 연결하고 `deploy\start-hub.bat` 실행 (방화벽 창이 뜨면 "허용") | 허브 창이 뜨고 위쪽에 대시보드 주소가 보임 |
| 2 | Arduino + ESP32 전원 (5V 어댑터) | 허브 창: `● 연결됨: Wi-Fi TCP esp32-01 · 신호 -50dBm` (주황색 "Arduino 응답 없음"이 없어야 함) |
| 3 | 라즈베리파이 전원 + USB 카메라 + 랜선 | 30~60초 뒤 허브 로그 `제스처 카메라 등록`, 대시보드에 "제스처 카메라" 칸 |
| 4 | 아이패드에서 홈 화면 아이콘 열기 | 상단 초록 점, 센서값 1초마다 바뀜 |

## 3. 동작 확인 (리허설 체크리스트)

- [ ] 대시보드 버튼으로 팬/전등/커튼/문 → 실제로 움직이고 화면 상태가 바뀜 (응답 ms 표시)
- [ ] WinForms 버튼 → 아이패드 화면도 같이 바뀜
- [ ] 손바닥 1초 → 엄지 위 = 전등 켜짐 (제스처 표는 `rpi/README.md`)
- [ ] 검지+중지 꼬기 0.8초 → 영역전개 연출 + 커튼 닫힘 + 전등 꺼짐
- [ ] 온습도 그래프가 WinForms와 대시보드에 그려짐
- [ ] ESP32 전원을 껐다 켜기 → 10초 안에 다시 "연결됨"
- [ ] (USB 백업을 쓰면) Wi-Fi 공유기를 끄기 → "연결됨: USB COMx"로 자동 전환

## 4. 문제 해결

| 증상 | 확인할 것 |
|---|---|
| 아이패드에서 대시보드가 안 열림 | 같은 Wi-Fi인지, `setup-laptop.ps1`을 실행했는지, 학교 Wi-Fi는 기기끼리 통신을 막는 경우가 많아요 → 핫스팟/공유기 사용 |
| ESP32가 Wi-Fi에 안 붙음 | 2.4GHz인지(아이폰 핫스팟은 '호환성 최대화'), WPA3 전용이 아닌지. 시리얼 모니터 115200에 `//` 디버그 출력이 나와요 |
| ESP32는 Wi-Fi에 붙었는데 허브에 안 붙음 | 노트북과 같은 네트워크인지. 시리얼 모니터에 `CFG,SHOW` → 허브 주소 확인, `CFG,HUB,IP,5001`로 직접 지정 가능 |
| 허브 창 "Arduino 응답 없음" | ESP32 GPIO16/17 ↔ Uno D5/D4 배선, GND 공통, 분압 저항 |
| 라즈베리파이 주소를 못 받음 (랜선 직결) | 노트북 인터넷 연결 공유 켜짐 확인 후 **라즈베리파이 랜선을 뺐다 꽂기** |
| 대시보드에 카메라 칸이 없음 | 라즈베리파이 `journalctl -u smarthome-gesture -f` → "카메라를 열 수 없어요"면 USB 카메라 연결 확인 |
| 제스처가 잘 안 먹음 | 카메라 칸 아래 글자(인식 이름/점수/손가락 수) 확인, 조명 밝게, 50cm~1m 거리 |

## 5. 끄는 순서

1. 라즈베리파이: `ssh smarthome-pi 'sudo shutdown -h now'` (또는 라즈베리파이에서 직접) → 초록 LED가 멈추면 전원 분리
2. Arduino/ESP32 전원 분리
3. 허브 창 닫기
