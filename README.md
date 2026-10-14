# ESP32-S3 + GY-61 센서 3개 샘플링 테스트

GY-61 아날로그 가속도 센서 3개의 X/Y/Z, 총 9개 ADC 값을 ESP32-S3에서 읽고 Windows에서 CSV로 저장합니다. Python 분석기로 실제 샘플링 Hz, 수신 누락, 목표 주기 건너뜀과 시간 간격을 확인합니다.

## 필요한 환경

- HG-ESP32-S3-DevKitC-1, GY-61 센서 3개, USB 데이터 케이블과 점퍼선
- Arduino IDE와 `esp32 by Espressif Systems` 보드 패키지. 이 코드에서 확인한 버전은 IDE 2.3.10 / ESP32 3.3.12입니다.
- Windows와 .NET Framework 4 계열: 버튼으로 CSV 저장. 이 PC의 기본 C# 컴파일러로 실행 파일 생성을 확인했습니다.
- Python 3.9 이상: 상세 CSV 분석을 사용할 때만 필요합니다. CSV 저장 프로그램에는 Python이나 추가 패키지가 필요하지 않습니다.

## 실행 순서

1. [배선과 업로드 설정](docs/wiring.md)을 확인합니다. 세 센서는 3.3V와 GND를 공유합니다.
2. `firmware/GY61CsvTest/GY61CsvTest.ino`를 Arduino IDE에서 엽니다. ESP32-S3 보드와 해당 COM 포트를 선택한 뒤 업로드합니다.
3. 시리얼 모니터를 115200 baud, 줄 끝 `Newline`으로 열고 `g10`을 보내 센서 출력과 기울임 반응을 확인합니다. `s`로 중지합니다.
4. 시리얼 모니터와 플로터를 닫고, 이 폴더의 **OpenRecorder.cmd를 더블클릭**합니다. 코드에서 실행 파일을 만들고 CSV 저장 창을 엽니다.
5. 창에서 ESP32의 포트(이전에 COM7), 목표 속도 **1000 Hz**, 기록 시간 **10초**를 선택합니다. 저장 위치를 바꾸려면 **파일 선택**을 누릅니다.
6. **저장 시작**을 누릅니다. 완료하면 수신 행 수, 보드 시각 기준 평균 Hz와 수신 누락 수를 보여 줍니다. **저장 폴더 열기**로 CSV를 확인합니다.

CSV는 기본적으로 `captures` 폴더에 날짜·시간을 포함한 새 파일 이름으로 저장합니다. 기존 CSV를 덮어쓰지 않습니다. 중간에 **중지**를 누르면 받은 데이터까지 보존합니다. 매번 명령어를 입력할 필요가 없습니다.

이미 만든 실행 파일은 `bin/SensorCsvRecorder.exe`를 더블클릭해 바로 실행할 수 있습니다. 소스를 업데이트한 뒤에는 열려 있는 기록 창을 닫고 `OpenRecorder.cmd`를 다시 실행합니다. 실행 파일은 해당 PC에서 만들며 Git에 포함하지 않습니다.

COM 번호가 바뀌면 창에서 새 포트를 선택합니다. 포트가 안 보이면 USB를 연결하고 **새로고침**을 누릅니다. 현재 보드의 GY61CsvTest 펌웨어는 이 프로그램에서 그대로 사용합니다.

- [CSV 저장 창과 약 10초 기록의 의미](docs/recording.md)
- [CSV 열, Hz 계산과 누락 판정](docs/analysis.md)

기록 시간은 PC가 첫 데이터 행을 수신한 시점부터 계산합니다. `1000 Hz × 10초 = 정확히 10,000행`을 강제하지 않으므로 기록 경계에서 행 수가 조금 달라질 수 있습니다. 실제 Hz는 보드의 `device_us`로 계산합니다.

## 파일

| 경로 | 역할 |
|---|---|
| `firmware/GY61CsvTest/GY61CsvTest.ino` | 센서 3개를 읽고 명령에 따라 CSV 출력 |
| `firmware/SerialTest/SerialTest.ino` | USB 연결만 확인하는 선택적 진단 스케치 |
| `OpenRecorder.cmd` | 더블클릭으로 실행 파일을 만들고 저장 창 열기 |
| `recorder/RecorderWindow.cs` | 포트·속도·시간 설정, 저장·중지 버튼과 수신 상태 화면 |
| `recorder/CaptureEngine.cs` | 보드를 제어하고 CSV를 기록하는 코드 |
| `recorder/CaptureModels.cs` | 시리얼 연결, 데이터 형식과 수신 진단 |
| `tools/CSV_저장.ps1` | 기존 PowerShell 기록기, 선택적 사용 |
| `tools/CSV_분석.py` | 샘플링 Hz, 누락, 시간 간격 분석 |
| `tests/test_csv_analysis.py` | 하드웨어 없이 분석기의 누락·지연 판정 검사 |
| `tests/run_recorder_tests.cmd` | 더블클릭으로 Windows 기록기 테스트 실행 |

CSV, 분석 결과와 그래프는 실행한 PC에 생성하며 Git에 포함하지 않습니다.

## 검증

현재 펌웨어는 ESP32-S3에서 컴파일·업로드 및 센서 3개 CSV 수신을 확인한 코드입니다. 정적인 배치 상태와 빵판 전체를 기울였을 때의 ADC 변화가 관측되었습니다. 센서의 감도나 축별 영점은 보정하지 않았습니다.

Windows 저장 창은 컴파일하고 화면 배치를 확인했습니다. 가상 시리얼 데이터로 CSV 형식, Hz 계산, 수신 누락, 중지, USB 오류, 데이터 없음과 기존 파일 보존을 테스트했습니다. GUI를 만드는 시점에는 연결된 COM 포트가 없어 실제 보드와 GUI를 연결한 수신 테스트는 하지 못했습니다.

```powershell
python '.\tests\test_csv_analysis.py'
```

평균 샘플링 Hz와 모든 샘플 사이의 일정한 간격은 다릅니다. 최대 속도 모드의 결과는 ADC 읽기, CSV 직렬화, USB 전송과 현재 코드의 휴지를 포함한 값입니다.
