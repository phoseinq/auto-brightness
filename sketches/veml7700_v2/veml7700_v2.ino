// VEML7700 telemetry v2: auto-range + host-set period. Serial protocol v1 frames (see PROTOCOL.md).
// NodeMCU 1.0: SDA = D2 (GPIO4), SCL = D1 (GPIO5). 115200 baud.
// Safe for 24/7: WiFi off, nothing is ever written to flash at runtime (settings live in RAM only).
#include <ESP8266WiFi.h>
#include <Wire.h>
#include <Adafruit_VEML7700.h>

const uint8_t VEML_ADDR = 0x10;
// ponytail: MAX_RES 0.0036 (library / older datasheet) kept so lux stays comparable with learned points;
// newer datasheet says 0.0042 (+17 %). The absolute scale is the host's "lux correction" setting.
const float MAX_RES = 0.0036f;

struct Range { uint8_t gain, it; float gainVal; uint16_t itMs; const char *gs; };
// most sensitive first: (2, 800 ms) 0.0036 lx/count ... (1/8, 25 ms) 1.84 lx/count (~120 k lx full scale)
const Range RANGES[] = {
  {VEML7700_GAIN_2,   VEML7700_IT_800MS, 2.0f,   800, "2"},
  {VEML7700_GAIN_2,   VEML7700_IT_400MS, 2.0f,   400, "2"},
  {VEML7700_GAIN_2,   VEML7700_IT_200MS, 2.0f,   200, "2"},
  {VEML7700_GAIN_2,   VEML7700_IT_100MS, 2.0f,   100, "2"},
  {VEML7700_GAIN_1,   VEML7700_IT_100MS, 1.0f,   100, "1"},
  {VEML7700_GAIN_1_4, VEML7700_IT_100MS, 0.25f,  100, "1/4"},
  {VEML7700_GAIN_1_8, VEML7700_IT_100MS, 0.125f, 100, "1/8"},
  {VEML7700_GAIN_1_8, VEML7700_IT_50MS,  0.125f,  50, "1/8"},
  {VEML7700_GAIN_1_8, VEML7700_IT_25MS,  0.125f,  25, "1/8"},
};
const uint8_t NR = sizeof(RANGES) / sizeof(RANGES[0]);
const uint16_t LOW_COUNTS = 100, HIGH_COUNTS = 20000;   // step more / less sensitive outside this band

Adafruit_VEML7700 veml;
uint16_t bootId;
uint32_t seq = 0, nextAt = 0, validFrom = 0, periodMs = 200;
uint8_t r = 6;                                          // start at (1/8, 100 ms), the v1 setting
char rx[16];
uint8_t rxLen = 0;

uint16_t crc16(const char *s) {                         // CRC-16/CCITT-FALSE
  uint16_t c = 0xFFFF;
  while (*s) {
    c ^= (uint16_t)(uint8_t)*s++ << 8;
    for (uint8_t i = 0; i < 8; i++) c = (c & 0x8000) ? (c << 1) ^ 0x1021 : c << 1;
  }
  return c;
}

bool sensorOk() {
  Wire.beginTransmission(VEML_ADDR);
  return Wire.endTransmission() == 0;
}

void setRange(uint8_t i) {
  r = i;
  veml.setGain(RANGES[r].gain);
  veml.setIntegrationTime(RANGES[r].it, false);
  validFrom = millis() + 2UL * RANGES[r].itMs + 10;      // first full conversion with the new setting
}

float luxFrom(uint16_t als) {
  float res = MAX_RES * (800.0f / RANGES[r].itMs) * (2.0f / RANGES[r].gainVal);
  float lux = res * als;
  if (RANGES[r].gainVal <= 0.25f)                       // Vishay: non-linear correction at gain 1/8 and 1/4
    lux = (((6.0135e-13 * lux - 9.3924e-9) * lux + 8.1488e-5) * lux + 1.0023) * lux;
  return lux;
}

void sendFrame(uint32_t t, uint16_t als, uint16_t white, float lux, uint8_t st) {
  char body[72], frame[84];
  snprintf(body, sizeof body, "V1,%04X,%lu,%lu,%u,%u,%.2f,%s,%u,%02X",
           bootId, (unsigned long)seq++, (unsigned long)t, als, white, lux, RANGES[r].gs, RANGES[r].itMs, st);
  snprintf(frame, sizeof frame, "$%s*%04X\r\n", body, crc16(body));
  Serial.print(frame);
}

void readHost() {                                       // "P<ms>\n": frame period 100..2000 ms (RAM only)
  while (Serial.available()) {
    char c = Serial.read();
    if (c == '\n' || c == '\r') {
      rx[rxLen] = 0;
      if (rxLen > 1 && rx[0] == 'P') {
        long ms = atol(rx + 1);
        if (ms >= 100 && ms <= 2000) periodMs = ms;
      }
      rxLen = 0;
    } else if (rxLen < sizeof(rx) - 1) {
      rx[rxLen++] = c;
    } else {
      rxLen = 0;                                        // overlong line: drop it
    }
  }
}

void setup() {
  WiFi.mode(WIFI_OFF);
  WiFi.forceSleepBegin();
  Serial.begin(115200);
  Wire.begin(D2, D1);
  bootId = ESP.random() & 0xFFFF;
  if (veml.begin()) setRange(r);
  nextAt = millis() + 300;
}

void loop() {
  readHost();
  uint32_t now = millis();
  if ((int32_t)(now - nextAt) < 0) { delay(2); return; }
  uint32_t step = periodMs > RANGES[r].itMs ? periodMs : RANGES[r].itMs;
  nextAt = ((int32_t)(now - nextAt) > (int32_t)step) ? now + step : nextAt + step;   // resync if far behind

  if (!sensorOk()) { sendFrame(now, 0, 0, 0, 0x01); return; }
  if ((int32_t)(now - validFrom) < 0) return;           // settling after a range change: no frame

  uint16_t als = veml.readALS(), white = veml.readWhite();
  if ((als >= HIGH_COUNTS || als == 65535) && r + 1 < NR) {   // too bright: less sensitive, skip this one
    setRange(r + 1);
    return;
  }
  uint8_t st = (als == 65535) ? 0x02 : 0x00;            // saturated even at the least sensitive range
  sendFrame(now, als, white, luxFrom(als), st);
  if (als < LOW_COUNTS && r > 0) setRange(r - 1);       // valid but coarse: more sensitive from now on
}
