# 배선과 Arduino 업로드

센서 보드의 라벨은 `VCC / X-OUT / Y-OUT / Z-OUT / GND`이며 GY-61 아날로그 가속도 센서입니다. 정확한 칩 모델은 칩 표기로 별도 확인해야 합니다. 이 코드는 센서 라이브러리 없이 아날로그 출력을 읽습니다.

## 배선

USB 전원을 뺀 상태에서 연결합니다.

### 기본 구성: ESP32 2대, 센서 2개 + 1개

| 화면 센서 | 연결할 보드 | X-OUT | Y-OUT | Z-OUT |
|---|---|---|---|---|
| 센서 1 | 보드 1 | GPIO4 (`04`) | GPIO5 (`05`) | GPIO6 (`06`) |
| 센서 2 | 보드 1 | GPIO7 (`07`) | GPIO8 (`08`) | GPIO9 (`09`) |
| 센서 3 | 보드 2 | GPIO4 (`04`) | GPIO5 (`05`) | GPIO6 (`06`) |

**기존 센서 3을 보드 2로 옮길 때는 GPIO10/1/2가 아니라 보드 2의 GPIO4/5/6에 연결합니다.**

각 센서의 VCC와 GND는 **자기가 연결된 보드**의 3V3와 GND에 연결합니다. 빵판 전원 레일도 보드별로 분리해서 쓰세요. 보드 1과 보드 2의 3V3 출력끼리는 연결하지 않습니다. 두 보드는 각각 USB 데이터 케이블로 같은 PC에 연결하고, 서로 다른 COM 포트를 프로그램에 지정합니다.

**두 보드에 아래의 같은 최신 `GY61CsvTest.ino`를 각각 한 번씩 업로드합니다.** 코드를 보드별로 수정할 필요는 없습니다. 프로그램이 연결할 때 보드 1에는 `c2`, 보드 2에는 `c1`을 보내 활성 센서 수를 설정한 뒤 측정합니다. 사용하지 않는 축은 ADC를 읽지 않고 CSV에 0을 채웁니다. 이 0은 측정값이 아닙니다.

두 보드는 독립적인 타이머로 측정합니다. USB 연결과 Record를 함께 눌러도 두 보드의 샘플 시각이 하드웨어로 동기화되는 것은 아닙니다.

### 기존 구성: ESP32 1대, 센서 3개

프로그램에서 **보드 2대: 센서 2개 + 1개** 체크를 해제하면 아래 기존 배선을 사용합니다.

| 센서 | X-OUT | Y-OUT | Z-OUT | VCC | GND |
|---|---|---|---|---|---|
| 센서 1 | GPIO4 (`04`) | GPIO5 (`05`) | GPIO6 (`06`) | 3.3V 공통 | GND 공통 |
| 센서 2 | GPIO7 (`07`) | GPIO8 (`08`) | GPIO9 (`09`) | 3.3V 공통 | GND 공통 |
| 센서 3 | GPIO10 (`10`) | GPIO1 (`01`) | GPIO2 (`02`) | 3.3V 공통 | GND 공통 |

ESP32의 `3V3`을 빵판의 `+` 레일에, `GND`를 `-` 레일에 연결합니다. 각 센서의 VCC/GND도 그 레일에 연결합니다. 센서 전원은 3.3V를 사용합니다. 전원 레일이 중간에서 끊어진 빵판이라면 사용하는 두 구간을 점퍼로 이어야 합니다.

사진처럼 USB 단자가 아래로 향한 기준에서 보드의 왼쪽 단자는 `UART`, 오른쪽 단자는 `USB`입니다. 이 펌웨어는 오른쪽 `USB`의 네이티브 USB CDC를 사용합니다. GPIO 번호는 USB 단자가 아닌 핀 옆에 인쇄된 라벨로 확인합니다.

9개 GPIO는 ADC1에 해당합니다. 9개 축은 순서대로 읽으므로 같은 순간에 동시 변환되는 것은 아닙니다.

## Arduino 설정

보드 매니저에서 `esp32 by Espressif Systems`를 설치합니다. 환경설정의 추가 보드 매니저 URL은 다음과 같습니다.

```text
https://espressif.github.io/arduino-esp32/package_esp32_index.json
```

| 항목 | 설정 |
|---|---|
| 보드 | ESP32S3 Dev Module / 버전에 따라 ESP32-S3 Dev Board |
| 포트 | ESP32의 실제 COM 포트, 확인한 PC에서는 COM7 |
| USB Mode | Hardware CDC and JTAG |
| USB CDC On Boot | Enabled |
| Upload Mode | UART0 / Hardware CDC |
| Flash Size | 16MB, 사용한 보드에서 통신으로 확인 |
| Flash Mode | QIO 80MHz |
| PSRAM | Disabled |
| Upload Speed | 115200 |
| USB DFU On Boot / USB Firmware MSC On Boot | Disabled |

`firmware/GY61CsvTest/GY61CsvTest.ino`를 열고 업로드합니다. 파일을 열기만 해서는 보드에서 실행되지 않습니다. 처음 업로드할 때는 보드와 포트를 해당 IDE 창에서 선택해야 합니다. 이미 업로드한 뒤에는 같은 펌웨어를 다시 업로드하지 않고 시리얼 명령으로 실행할 수 있습니다.

2+1 구성으로 처음 바꿀 때는 두 보드 모두 최신 펌웨어로 갱신해야 합니다. 업로드할 때마다 대상 보드의 COM 포트를 선택하고 업로드 후 Arduino 시리얼 모니터를 닫습니다. 기록 프로그램은 센서 수 확인 응답이 없는 예전 펌웨어를 2+1 모드에서 거부하고 갱신 안내를 표시합니다.

## 시리얼 모니터에서 검사

115200 baud와 줄 끝 `Newline`을 선택합니다.

| 전송할 명령 | 동작 |
|---|---|
| `c1` / `c2` / `c3` | 정지 상태에서 활성 센서 수 지정. 보드 1은 `c2`, 보드 2는 `c1` |
| `g10` | 초당 10세트 목표. 연결과 기울임 반응 검사에 적합 |
| `g500` | 초당 500세트 목표 |
| `g1000` | 초당 1000세트 목표 |
| `g0` | 주기 제한 없이 현재 코드가 낼 수 있는 속도 |
| `s` | 측정 중지 |

9개 축의 숫자는 12비트 ADC 원시값 0~4095입니다. 보정한 가속도 g 또는 전압 mV가 아닙니다. 센서를 가만히 놓고 값이 안정되는지, 천천히 기울였다가 원래 방향으로 돌아왔을 때 재현 가능한 변화가 나오는지 확인합니다. 연결되지 않은 ADC 핀에서도 숫자가 나올 수 있습니다.

센서 수 명령은 `s`로 멈춘 뒤 전송하고 `g10` 등으로 시작합니다. 시작 시 `# sensors=2`처럼 활성 센서 수를 알려줍니다. 전원을 다시 켜면 기본값은 3이며 실행 프로그램이 연결 때 매번 올바른 수로 설정합니다.

## 연결 문제

- `Not connected`: 해당 Arduino 창에서 ESP32-S3 보드와 COM 포트를 선택하고 USB CDC 설정을 확인합니다.
- COM 포트가 없거나 업로드가 `Connecting...`에서 멈춤: USB 케이블을 유지하고 `BOOT`을 누른 채 `RESET`을 한 번 눌렀다 뗍니다. 약 1초 후 `BOOT`을 뗍니다. 사진 방향 기준 왼쪽 버튼이 BOOT, 오른쪽 버튼이 RESET입니다. 새로 나타난 COM 포트를 선택하고 업로드합니다.
- 업로드 후 출력 없음: BOOT을 누르지 않은 채 RESET을 한 번 누르고, 포트가 달라졌으면 다시 선택합니다. `g10`으로 측정을 시작합니다.
- 포트가 사용 중: 시리얼 모니터/플로터와 CSV 기록기는 같은 포트를 동시에 열 수 없으므로 하나만 실행합니다.
- 첫 연결은 되지만 재연결에서 ROM 메시지만 나오거나 8초 수신 중단이 발생하면 최신 실행 파일을 사용합니다. 기록기는 DTR을 켜고 RTS는 끈 상태로 데이터를 수신합니다. 이전 버전이 보드를 부트로더 상태로 남겼다면 BOOT을 누르지 않고 RESET만 한 번 누른 뒤 연결하세요. USB Serial/JTAG 제어 신호의 리셋 동작은 [ESP32-S3 기술 문서의 USB Serial/JTAG 장](https://documentation.espressif.com/esp32-s3_technical_reference_manual_en.pdf)을 참고하세요.
- 센서 출력이 최솟값·최댓값에 붙거나 움직여도 반응하지 않음: 전원을 빼고 핀 라벨, 공통 GND와 빵판 접점을 확인합니다.

공식 자료: [개발보드 핀 기능](https://docs.espressif.com/projects/esp-dev-kits/en/latest/esp32s3/esp32-s3-devkitc-1/user_guide_v1.0.html), [ADC API](https://docs.espressif.com/projects/arduino-esp32/en/latest/api/adc.html), [USB CDC 설정](https://docs.espressif.com/projects/arduino-esp32/en/latest/tutorials/cdc_dfu_flash.html).
