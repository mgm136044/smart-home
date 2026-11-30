# 배선 (최종)

기준: 노션 **텀프로젝트 > 설계**의 "Arduino Uno 최종 핀 배정표"와 배선도 (2026-11-23).
펌웨어(`firmware/arduino/SmartHomeUno/SmartHomeUno.ino`) 맨 위 설정이 이 표와 같아요. 배선을 바꾸면 거기만 고치면 돼요.

## Arduino Uno 핀

| 핀 | 연결 부품 | 용도 | 펌웨어 설정 |
|---|---|---|---|
| D2 | ESP32 TX → Uno RX | UART 수신 (SoftwareSerial 9600) | `ESP_RX_PIN` |
| D3 | Uno TX → ESP32 RX | UART 송신 **(5V → 3.3V 분압 필수)** | `ESP_TX_PIN` |
| D4~D7 | ULN2003 IN1~IN4 | 28BYJ-48 스텝모터 (커튼) | `STEPPER_IN1~4` |
| D8 | SG90 신호 | 자동문 서보 (열림 90°, 닫힘 0°) | `DOOR_SERVO_PIN` |
| D9 | 릴레이 IN | 전등 | `LIGHT_RELAY_PIN`, `LIGHT_ACTIVE_LOW` |
| D10 | HC-SR04 TRIG | 초음파 발신 | `US_TRIG_PIN` |
| D11 | HC-SR04 ECHO | 거리 측정 → 30cm 안이면 '사람 감지' | `US_ECHO_PIN`, `PRESENCE_CM` |
| D12 | DHT11 DATA | 온습도 | `DHT_PIN` |
| A0 | 조도 센서 (10kΩ 분압) | 밝기 | `LDR_PIN` |
| A1 | 1kΩ → 2N3904(또는 MOSFET) | 냉각팬 (HIGH = 켜짐) | `FAN_PIN` |
| A2 | 초록 LED 1 (220Ω) | ESP32와 통신 중이면 켜짐 | `LED_LINK_PIN` |
| A3 | 초록 LED 2 (220Ω) | 명령 처리 때 깜빡 | `LED_CMD_PIN` |

D0/D1(USB 시리얼)은 업로드와 디버그용으로 비워둬요.

## ESP32 쪽

| ESP32 | 방향 | Uno | 주의 |
|---|---|---|---|
| GPIO17 (TX2) | → | D2 | 3.3V 신호, 그대로 연결 |
| GPIO16 (RX2) | ← | D3 | **5V 신호라 분압 필수** (배선도에는 빠져 있어요) |
| GND | — | GND | 반드시 공통 |

ESP32 핀은 `firmware/esp32/SmartHomeEsp32/config.h`의 `ARDUINO_RX_PIN`/`ARDUINO_TX_PIN`으로 바꿀 수 있어요.

분압 예시 (Uno D3 5V → ESP32 GPIO16 3.3V):

```text
Uno D3 ──[1kΩ]──┬── ESP32 GPIO16
                [2kΩ]
                 │
                GND
```

## 전원

- 스텝모터, 서보, 팬, 릴레이는 **외부 5V(3A 권장)**에서 받고, GND는 Uno와 공통으로 묶어요.
- 팬은 1N4148(또는 1N4007) 역방향 다이오드를 달아요 (배선도대로).
- ESP32는 5V 2A 어댑터(USB)로 따로. Wi-Fi 송신 순간 전류가 커서 약한 전원이면 재부팅(brownout)돼요.
- 커튼은 전원을 켤 때 **닫힘(0%) 상태**라고 가정해요.

## 배선도와 다르거나 확인이 필요한 것

1. **Uno TX(D3) → ESP32 RX: 분압/레벨 시프터가 배선도에 없어요.** ESP32 핀은 5V를 견디지 못해요. 위 분압을 꼭 넣어주세요.
2. **팬 트랜지스터**: 표에는 MOSFET, 배선도에는 2N3904(최대 200mA)예요. 팬 전류가 150mA를 넘으면 2N3904가 뜨거워지니, 라벨의 전류를 확인하고 크면 로직 레벨 MOSFET(또는 2N2222/TIP120)을 써주세요.
3. **릴레이 동작 레벨**: 대부분 LOW에서 켜지는 모듈이라 `LIGHT_ACTIVE_LOW 1`로 뒀어요. 켜고 끄기가 반대로 되면 0으로 바꾸세요.
4. **ESP32 보드 종류**: 배선도는 "ESP32", 설계(임시) 문서는 "ESP32-S3"예요. 펌웨어는 둘 다 컴파일돼요(보드 설정만 다름: ESP32 Dev Module / ESP32S3 Dev Module).
5. **적외선 센서 → 초음파(HC-SR04)**: 최종 설계에서 바뀌었어요. 펌웨어는 거리를 재서 30cm 안이면 '사람 감지'(IR=1)로 보내고, 거리값도 `D=cm`로 같이 보내요.

## 시험 순서

1. **Arduino 단독**: USB 연결, 시리얼 모니터 115200에서 `@1,FAN,ON` → `#ACK,1,FAN,ON`, 1초마다 `#SENS,T=..,H=..,L=..,IR=..,D=..`
   - 손을 초음파 센서 앞 30cm 안에 → `#EVT,IR,DETECTED`
   - `@2,CURTAIN,SET,100` → 커튼이 다 움직이면 `#EVT,CURTAIN,DONE`
2. **ESP32 단독 모드**: `config.h`에서 `BRIDGE_TO_ARDUINO 0` → 허브 화면에 "ESP32 단독 모드"
3. **연결**: `BRIDGE_TO_ARDUINO 1` + UART 배선 → 허브 화면의 "Arduino 응답 없음"이 사라지고 LED 1이 켜짐