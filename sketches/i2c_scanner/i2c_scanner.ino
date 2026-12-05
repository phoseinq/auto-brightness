// I2C bus scanner for ESP8266 NodeMCU 1.0 — hardware validation step B3.
// SDA = D2 (GPIO4), SCL = D1 (GPIO5). Expect VEML7700 at 0x10.
#include <Wire.h>

void scan() {
  Serial.println("Scanning I2C bus...");
  uint8_t found = 0;
  for (uint8_t addr = 1; addr < 127; addr++) {
    Wire.beginTransmission(addr);
    uint8_t err = Wire.endTransmission();
    if (err == 0) {
      Serial.printf("Device found at 0x%02X\n", addr);
      found++;
    } else if (err == 4) {
      Serial.printf("Unknown error at 0x%02X\n", addr);
    }
  }
  Serial.println("Scan completed.");
  Serial.printf("Devices found: %u\n\n", found);
}

void setup() {
  Serial.begin(115200);
  delay(200);
  Serial.println();
  Wire.begin(D2, D1);  // SDA, SCL
}

void loop() {
  scan();
  delay(3000);  // re-scan so a reset/late serial open still sees a full result
}
