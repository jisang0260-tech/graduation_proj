# ESP32-S3 + GY-61 센서 3개 샘플링 테스트

GY-61 아날로그 가속도 센서 3개의 X/Y/Z, 총 9개 ADC 값을 ESP32-S3에서 읽고 Windows에서 CSV로 저장합니다. Python 분석기로 실제 샘플링 Hz, 수신 누락, 목표 주기 건너뜀과 시간 간격을 확인합니다.

## 필요한 환경

- HG-ESP32-S3-DevKitC-1, GY-61 센서 3개, USB 데이터 케이블과 점퍼선
- Arduino IDE와 `esp32 by Espressif Systems` 보드 패키지. 이 코드에서 확인한 버전은 IDE 2.3.10 / ESP32 3.3.12입니다.
- Windows PowerShell 5.1 이상: CSV 저장용
- Python 3.9 이상: CSV 분석용. 추가 Python 패키지나 센서 라이브러리는 필요하지 않습니다.

## 실행 순서

1. [배선과 업로드 설정](docs/wiring.md)을 확인합니다. 세 센서는 3.3V와 GND를 공유합니다.
2. `firmware/GY61CsvTest/GY61CsvTest.ino`를 Arduino IDE에서 엽니다. ESP32-S3 보드와 해당 COM 포트를 선택한 뒤 업로드합니다.
3. 시리얼 모니터를 115200 baud, 줄 끝 `Newline`으로 열고 `g10`을 보내 센서 출력과 기울임 반응을 확인합니다. `s`로 중지합니다.
4. 시리얼 모니터와 플로터를 닫습니다. 이 README가 있는 폴더에서 PowerShell을 열고 아래 명령을 실행합니다.

```powershell
$captureScript = (Resolve-Path '.\tools\CSV_저장.ps1').Path
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Rates 1000 -Seconds 10 -OutputPath '.\manual_1000hz.csv'
python '.\tools\CSV_분석.py' '.\manual_1000hz.csv' --output-dir '.\results'
```

COM 번호가 달라졌으면 `COM7`을 실제 포트 번호로 바꿉니다. Python 설치 후 `python`이 실행되지 않으면 같은 명령에서 `python` 대신 `py -3`을 사용합니다.

`RemoteSigned`는 위 명령으로 실행하는 PowerShell 프로세스에 적용됩니다. 인터넷에서 내려받은 스크립트가 차단되면 내용을 검토한 후 해당 파일에만 `Unblock-File -LiteralPath $captureScript`를 실행합니다.

- [CSV 저장 명령과 약 10초 기록의 의미](docs/recording.md)
- [CSV 열, Hz 계산과 누락 판정](docs/analysis.md)

기록 시간은 PC가 첫 데이터 행을 수신한 시점부터 계산합니다. `1000 Hz × 10초 = 정확히 10,000행`을 강제하지 않으므로 기록 경계에서 행 수가 조금 달라질 수 있습니다. 실제 Hz는 보드의 `device_us`로 계산합니다.

## 파일

| 경로 | 역할 |
|---|---|
| `firmware/GY61CsvTest/GY61CsvTest.ino` | 센서 3개를 읽고 명령에 따라 CSV 출력 |
| `firmware/SerialTest/SerialTest.ino` | USB 연결만 확인하는 선택적 진단 스케치 |
| `tools/CSV_저장.ps1` | COM 포트에서 CSV 저장 |
| `tools/CSV_분석.py` | 샘플링 Hz, 누락, 시간 간격 분석 |
| `tests/test_csv_analysis.py` | 하드웨어 없이 분석기의 누락·지연 판정 검사 |

CSV, 분석 결과와 그래프는 실행한 PC에 생성하며 Git에 포함하지 않습니다.

## 검증

현재 펌웨어는 ESP32-S3에서 컴파일·업로드 및 센서 3개 CSV 수신을 확인한 코드입니다. 정적인 배치 상태와 빵판 전체를 기울였을 때의 ADC 변화가 관측되었습니다. 센서의 감도나 축별 영점은 보정하지 않았습니다.

```powershell
python '.\tests\test_csv_analysis.py'
```

평균 샘플링 Hz와 모든 샘플 사이의 일정한 간격은 다릅니다. 최대 속도 모드의 결과는 ADC 읽기, CSV 직렬화, USB 전송과 현재 코드의 휴지를 포함한 값입니다.
