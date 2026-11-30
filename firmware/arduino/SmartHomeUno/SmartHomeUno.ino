// SmartHomeUno.ino
// Arduino 제어부: ESP32에서 받은 명령으로 팬, 전등(릴레이), 커튼(스텝모터), 문(서보)을 움직이고,
// 1초마다 센서값(온습도, 조도, 초음파 거리)을 ESP32로 보내요.
// 규격: docs/protocol.md   배선: docs/wiring.md
//
// 핀은 노션 '텀프로젝트 > 설계'의 "Arduino Uno 최종 핀 배정표"(11/23)와 배선도 기준이에요.
// 필요한 라이브러리: Servo, Stepper, DHT sensor library (Adafruit) + Adafruit Unified Sensor
//
// USB 시리얼 모니터(115200)에서도 같은 명령을 직접 쳐서 시험할 수 있어요. 예: @1,FAN,ON

#include <SoftwareSerial.h>
#include <Servo.h>
#include <Stepper.h>
#include <DHT.h>

// ═══════════════════ 설정 (최종 핀 배정표) ═══════════════════
// ESP32 연결 (SoftwareSerial)
#define ESP_RX_PIN          2      // D2 ← ESP32 TX
#define ESP_TX_PIN          3      // D3 → ESP32 RX   ※ 5V 신호! 분압(1kΩ/2kΩ)이나 레벨 시프터 필수
#define ESP_BAUD            9600

// 커튼: 28BYJ-48 + ULN2003
#define STEPPER_IN1         4      // D4
#define STEPPER_IN2         5      // D5
#define STEPPER_IN3         6      // D6
#define STEPPER_IN4         7      // D7
#define STEPPER_STEPS_REV   2048
#define STEPPER_RPM         12
#define CURTAIN_FULL_STEPS  4096L  // 완전히 닫힘(0%) → 열림(100%)까지 걸음 수. 실측해서 바꾸세요
#define CURTAIN_REVERSE     0      // 방향이 반대로 돌면 1
// 전원을 켤 때 커튼이 닫힌 상태(0%)라고 가정해요.

// 문: SG90 서보
#define DOOR_SERVO_PIN      8      // D8
#define DOOR_OPEN_ANGLE     90
#define DOOR_CLOSE_ANGLE    0

// 전등: 5V 릴레이 모듈
#define LIGHT_RELAY_PIN     9      // D9
#define LIGHT_ACTIVE_LOW    1      // 릴레이 모듈은 대부분 LOW에서 켜져요. 반대로 동작하면 0

// 사람 감지: HC-SR04 초음파
#define US_TRIG_PIN         10     // D10
#define US_ECHO_PIN         11     // D11
#define PRESENCE_CM         30     // 이 거리(cm)보다 가까우면 '사람 감지'
#define US_INTERVAL_MS      250

// 온습도: DHT11
#define USE_DHT             1
#define DHT_PIN             12     // D12
#define DHT_TYPE            DHT11

// 조도 센서 (10kΩ 분압)
#define LDR_PIN             A0
#define LDR_INVERT          0      // 밝을수록 값이 작아지는 배선이면 1

// 냉각팬: A1 → 1kΩ → 트랜지스터(2N3904) 또는 MOSFET 게이트 (HIGH = 켜짐)
#define FAN_PIN             A1
#define FAN_ACTIVE_LOW      0

// 상태 LED
#define LED_LINK_PIN        A2     // LED 1: ESP32와 통신 중이면 켜짐 (3초 동안 아무것도 안 오면 꺼짐)
#define LED_CMD_PIN         A3     // LED 2: 명령을 처리할 때 잠깐 깜빡
#define LINK_TIMEOUT_MS     3000
#define CMD_BLINK_MS        200

#define SENSOR_INTERVAL_MS  1000
#define DHT_INTERVAL_MS     2000
// ═══════════════════════════════════════════════════════════

SoftwareSerial esp(ESP_RX_PIN, ESP_TX_PIN);
Servo door;
// Stepper 라이브러리는 IN1, IN3, IN2, IN4 순서로 넣어야 28BYJ-48이 제대로 돌아요
Stepper curtainMotor(STEPPER_STEPS_REV, STEPPER_IN1, STEPPER_IN3, STEPPER_IN2, STEPPER_IN4);
#if USE_DHT
DHT dht(DHT_PIN, DHT_TYPE);
#endif

bool fanOn = false, lightOn = false, doorOpen = false;
int curtainPercent = 0;               // 목표 위치 (%)
long curtainPos = 0, curtainGoal = 0; // 걸음 수
bool curtainMoving = false;
float lastTemp = NAN, lastHum = NAN;
int lastDistance = -1;                // cm, 측정 실패면 -1
bool presence = false;
unsigned long lastSensor = 0, lastDht = 0, lastUs = 0, lastEspRx = 0, cmdBlinkUntil = 0;

char espLine[64];
uint8_t espLen = 0;
char usbLine[64];
uint8_t usbLen = 0;

// ─────────────────────── 출력 ───────────────────────

// ESP32로 보내고, 디버그용으로 USB에도 똑같이 찍어요
void sendLine(const char* s) {
  esp.print(s);
  esp.print('\n');
  Serial.println(s);
}

void setOutput(uint8_t pin, bool on, bool activeLow) {
  digitalWrite(pin, (on != activeLow) ? HIGH : LOW);
}

void releaseStepper() {  // 멈춰 있을 때 코일 전류를 끊어서 발열 방지
  digitalWrite(STEPPER_IN1, LOW);
  digitalWrite(STEPPER_IN2, LOW);
  digitalWrite(STEPPER_IN3, LOW);
  digitalWrite(STEPPER_IN4, LOW);
}

void sendState() {
  char out[64];
  snprintf(out, sizeof(out), "#STATE,FAN=%d,LIGHT=%d,CURTAIN=%d,DOOR=%d",
           fanOn ? 1 : 0, lightOn ? 1 : 0, curtainPercent, doorOpen ? 1 : 0);
  sendLine(out);
}

void upper(char* s) {
  for (; *s; s++) *s = toupper((unsigned char)*s);
}

// ─────────────────────── 명령 처리 ───────────────────────
// @id,DEVICE,ACTION[,VALUE]

void handleLine(char* line) {
  if (line[0] != '@') return;

  char* idStr = strtok(line + 1, ",");
  char* dev = strtok(NULL, ",");
  char* act = strtok(NULL, ",");
  char* valStr = strtok(NULL, ",");
  if (!idStr || !dev) return;

  int id = atoi(idStr);
  upper(dev);
  if (act) upper(act);

  if (!strcmp(dev, "PING")) {
    sendState();
    return;
  }

  cmdBlinkUntil = millis() + CMD_BLINK_MS;
  char out[64];
  if (!act) {
    snprintf(out, sizeof(out), "#ERR,%d,%s,BAD_COMMAND", id, dev);
  } else if (!strcmp(dev, "FAN") && (!strcmp(act, "ON") || !strcmp(act, "OFF"))) {
    fanOn = !strcmp(act, "ON");
    setOutput(FAN_PIN, fanOn, FAN_ACTIVE_LOW);
    snprintf(out, sizeof(out), "#ACK,%d,FAN,%s", id, fanOn ? "ON" : "OFF");
  } else if (!strcmp(dev, "LIGHT") && (!strcmp(act, "ON") || !strcmp(act, "OFF"))) {
    lightOn = !strcmp(act, "ON");
    setOutput(LIGHT_RELAY_PIN, lightOn, LIGHT_ACTIVE_LOW);
    snprintf(out, sizeof(out), "#ACK,%d,LIGHT,%s", id, lightOn ? "ON" : "OFF");
  } else if (!strcmp(dev, "DOOR") && (!strcmp(act, "OPEN") || !strcmp(act, "CLOSE"))) {
    doorOpen = !strcmp(act, "OPEN");
    door.write(doorOpen ? DOOR_OPEN_ANGLE : DOOR_CLOSE_ANGLE);
    snprintf(out, sizeof(out), "#ACK,%d,DOOR,%s", id, doorOpen ? "OPEN" : "CLOSED");
  } else if (!strcmp(dev, "CURTAIN") && !strcmp(act, "SET") && valStr) {
    int v = atoi(valStr);
    if (v < 0 || v > 100) {
      snprintf(out, sizeof(out), "#ERR,%d,CURTAIN,BAD_VALUE", id);
    } else {
      // 커튼은 다 움직이는 데 몇 초 걸려서, 목표를 받으면 바로 ACK하고 다 움직이면 #EVT,CURTAIN,DONE
      curtainPercent = v;
      curtainGoal = CURTAIN_FULL_STEPS * v / 100;
      curtainMoving = (curtainGoal != curtainPos);
      snprintf(out, sizeof(out), "#ACK,%d,CURTAIN,%d", id, v);
    }
  } else {
    snprintf(out, sizeof(out), "#ERR,%d,%s,BAD_COMMAND", id, dev);
  }
  sendLine(out);
}

void readInto(Stream& s, char* buf, uint8_t& len, uint8_t cap, bool fromEsp) {
  while (s.available()) {
    char c = (char)s.read();
    if (fromEsp) lastEspRx = millis();
    if (c == '\r') continue;
    if (c == '\n') {
      buf[len] = '\0';
      if (len > 0) handleLine(buf);
      len = 0;
    } else if (len < cap - 1) {
      buf[len++] = c;
    } else {
      len = 0;  // 너무 긴 줄은 버려요
    }
  }
}

// ─────────────────────── 커튼 (멈추지 않게 한 걸음씩) ───────────────────────

void updateCurtain() {
  if (curtainPos == curtainGoal) {
    if (curtainMoving) {
      curtainMoving = false;
      releaseStepper();
      sendLine("#EVT,CURTAIN,DONE");
    }
    return;
  }
  int dir = curtainGoal > curtainPos ? 1 : -1;
  curtainMotor.step(CURTAIN_REVERSE ? -dir : dir);  // 한 걸음 (약 2.4ms)
  curtainPos += dir;
}

// ─────────────────────── 센서 ───────────────────────

int readDistanceCm() {
  digitalWrite(US_TRIG_PIN, LOW);
  delayMicroseconds(2);
  digitalWrite(US_TRIG_PIN, HIGH);
  delayMicroseconds(10);
  digitalWrite(US_TRIG_PIN, LOW);
  unsigned long us = pulseIn(US_ECHO_PIN, HIGH, 25000UL);  // 최대 약 4m
  if (us == 0) return -1;
  return (int)(us / 58);
}

void updateSensors() {
  unsigned long now = millis();

#if USE_DHT
  if (now - lastDht >= DHT_INTERVAL_MS) {
    lastDht = now;
    float t = dht.readTemperature();
    float h = dht.readHumidity();
    if (!isnan(t)) lastTemp = t;
    if (!isnan(h)) lastHum = h;
  }
#endif

  // 초음파는 측정에 최대 25ms 걸려서, 커튼이 움직이는 동안은 쉬어요 (모터가 끊기지 않게)
  if (!curtainMoving && now - lastUs >= US_INTERVAL_MS) {
    lastUs = now;
    lastDistance = readDistanceCm();
    bool near = lastDistance > 0 && lastDistance < PRESENCE_CM;
    if (near && !presence) sendLine("#EVT,IR,DETECTED");  // 허브는 '사람 감지' 이벤트로 받아요
    presence = near;
  }

  if (now - lastSensor >= SENSOR_INTERVAL_MS) {
    lastSensor = now;
    int light = analogRead(LDR_PIN);
    if (LDR_INVERT) light = 1023 - light;
    char out[72];
    if (isnan(lastTemp) || isnan(lastHum)) {
      snprintf(out, sizeof(out), "#SENS,L=%d,IR=%d,D=%d", light, presence ? 1 : 0, lastDistance);
    } else {
      char t[8], h[8];
      dtostrf(lastTemp, 0, 1, t);  // Arduino의 snprintf는 %f를 못 써서 dtostrf 사용
      dtostrf(lastHum, 0, 1, h);
      snprintf(out, sizeof(out), "#SENS,T=%s,H=%s,L=%d,IR=%d,D=%d", t, h, light, presence ? 1 : 0, lastDistance);
    }
    sendLine(out);
  }
}

void updateLeds() {
  unsigned long now = millis();
  digitalWrite(LED_LINK_PIN, (lastEspRx != 0 && now - lastEspRx < LINK_TIMEOUT_MS) ? HIGH : LOW);
  digitalWrite(LED_CMD_PIN, (long)(cmdBlinkUntil - now) > 0 ? HIGH : LOW);
}

// ─────────────────────── setup / loop ───────────────────────

void setup() {
  Serial.begin(115200);
  esp.begin(ESP_BAUD);

  pinMode(FAN_PIN, OUTPUT);
  pinMode(LIGHT_RELAY_PIN, OUTPUT);
  pinMode(US_TRIG_PIN, OUTPUT);
  pinMode(US_ECHO_PIN, INPUT);
  pinMode(LED_LINK_PIN, OUTPUT);
  pinMode(LED_CMD_PIN, OUTPUT);
  pinMode(STEPPER_IN1, OUTPUT);
  pinMode(STEPPER_IN2, OUTPUT);
  pinMode(STEPPER_IN3, OUTPUT);
  pinMode(STEPPER_IN4, OUTPUT);
  setOutput(FAN_PIN, false, FAN_ACTIVE_LOW);
  setOutput(LIGHT_RELAY_PIN, false, LIGHT_ACTIVE_LOW);
  releaseStepper();

  door.attach(DOOR_SERVO_PIN);
  door.write(DOOR_CLOSE_ANGLE);
  curtainMotor.setSpeed(STEPPER_RPM);
#if USE_DHT
  dht.begin();
#endif

  // 부팅 표시: LED 두 개 잠깐 켜기
  digitalWrite(LED_LINK_PIN, HIGH);
  digitalWrite(LED_CMD_PIN, HIGH);
  delay(300);

  Serial.println(F("// SmartHome Arduino 시작"));
  sendState();
}

void loop() {
  readInto(esp, espLine, espLen, sizeof(espLine), true);
  readInto(Serial, usbLine, usbLen, sizeof(usbLine), false);
  updateCurtain();
  updateSensors();
  updateLeds();
}
