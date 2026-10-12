#include <Arduino.h>

void setup() {
  Serial.begin(115200);
  delay(1500);
}

void loop() {
  static unsigned long count = 0;
  Serial.print("ESP32-S3 connected! count=");
  Serial.println(++count);
  delay(1000);
}
