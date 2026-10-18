#include <Arduino.h>
#include <esp_timer.h>

// Sensor 1 XYZ, sensor 2 XYZ, sensor 3 XYZ.
constexpr uint8_t PINS[9] = {4, 5, 6, 7, 8, 9, 10, 1, 2};
uint16_t values[9];
uint8_t sensorCount = 3;
bool running = false;
uint32_t targetHz = 500, periodUs = 2000;
uint32_t sequence = 0, tick = 0, missedTicks = 0, shortWrites = 0;
int64_t startedUs = 0, nextDueUs = 0;
char command[20];
uint8_t commandLength = 0;

void readFrame() {
  for (uint8_t i = 0; i < 9; ++i)
    values[i] = i < sensorCount * 3 ? analogRead(PINS[i]) : 0;
}

void startRun(uint32_t hz) {
  targetHz = hz;
  periodUs = hz ? 1000000UL / hz : 0;
  sequence = tick = missedTicks = shortWrites = 0;
  Serial.printf("# sensors=%u\n", sensorCount);
  Serial.println("# seq,tick,device_us,acq_us,missed_ticks,short_writes,target_hz,s1_x,s1_y,s1_z,s2_x,s2_y,s2_z,s3_x,s3_y,s3_z");
  startedUs = esp_timer_get_time();
  nextDueUs = startedUs;
  running = true;
}

void handleCommand() {
  command[commandLength] = '\0';
  if (command[0] == 'g') {
    const long hz = strtol(command + 1, nullptr, 10);
    if (hz >= 0 && hz <= 10000) startRun(static_cast<uint32_t>(hz));
  } else if (command[0] == 'c' && !running) {
    const long count = strtol(command + 1, nullptr, 10);
    if (count >= 1 && count <= 3) sensorCount = static_cast<uint8_t>(count);
  } else if (command[0] == 's') {
    running = false;
    Serial.println("# stopped");
  }
  commandLength = 0;
}

void setup() {
  Serial.begin(115200);
  analogReadResolution(12);
  for (uint8_t pin : PINS) {
    pinMode(pin, INPUT);
    analogSetPinAttenuation(pin, ADC_11db);
  }
  for (uint8_t i = 0; i < 8; ++i) readFrame();
}

void loop() {
  if (!Serial) {
    running = false;
    delay(10);
    return;
  }
  while (Serial.available()) {
    const char c = Serial.read();
    if (c == '\n') handleCommand();
    else if (c != '\r' && commandLength < sizeof(command) - 1) command[commandLength++] = c;
  }
  if (!running) { delay(1); return; }
  const int64_t nowUs = esp_timer_get_time();
  if (periodUs && nowUs < nextDueUs) return;
  if (periodUs) {
    const uint32_t skipped = static_cast<uint32_t>((nowUs - nextDueUs) / periodUs);
    missedTicks += skipped;
    tick += skipped;
    nextDueUs += static_cast<int64_t>(skipped + 1) * periodUs;
  }
  const int64_t capturedUs = esp_timer_get_time();
  readFrame();
  const uint32_t acquisitionUs = static_cast<uint32_t>(esp_timer_get_time() - capturedUs);
  char line[192];
  const int length = snprintf(line, sizeof(line),
      "%lu,%lu,%llu,%lu,%lu,%lu,%lu,%u,%u,%u,%u,%u,%u,%u,%u,%u\n",
      static_cast<unsigned long>(sequence), static_cast<unsigned long>(tick),
      static_cast<unsigned long long>(capturedUs - startedUs),
      static_cast<unsigned long>(acquisitionUs), static_cast<unsigned long>(missedTicks),
      static_cast<unsigned long>(shortWrites), static_cast<unsigned long>(targetHz),
      values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8]);
  if (length > 0 && length < static_cast<int>(sizeof(line))) {
    if (Serial.write(reinterpret_cast<const uint8_t *>(line), length) != static_cast<size_t>(length)) ++shortWrites;
  } else { ++shortWrites; }
  ++sequence;
  ++tick;
  // This pause is included in recorded timing and missed-tick diagnostics.
  if (sequence % 128 == 0) delay(1);
}
