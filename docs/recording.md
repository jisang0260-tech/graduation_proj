# Windows에서 CSV 저장

펌웨어를 업로드한 뒤 Arduino 시리얼 모니터와 플로터를 닫습니다. CSV 저장은 Windows 프로그램의 버튼으로 할 수 있습니다.

## 명령어 입력 없이 저장

1. 프로젝트 폴더에서 `OpenRecorder.cmd`를 더블클릭합니다. Windows 기본 C# 컴파일러로 `bin/SensorCsvRecorder.exe`를 만들고 창을 엽니다.
2. **연결 포트**에서 ESP32를 선택합니다. 이 PC에서 사용한 포트는 COM7이지만 재연결하면 번호가 바뀔 수 있습니다.
3. **목표 속도**에서 500 Hz, 1000 Hz, 최대 속도 중 하나를 고릅니다. 기본값은 1000 Hz입니다.
4. **기록 시간**을 설정합니다. 기본값은 10초이고, 1~3600초를 설정할 수 있습니다.
5. 기본 저장 경로를 쓰거나 **파일 선택**으로 새 CSV 파일을 지정합니다.
6. **저장 시작**을 누릅니다. 완료 후 **저장 폴더 열기**로 파일을 확인합니다.

처음 보드와 연결할 때 약 1.35초 기다린 뒤 측정을 시작합니다. 8초 동안 유효 센서 데이터를 받지 못하면 오류를 보여 줍니다. 포트가 전혀 보이지 않으면 USB를 연결하고 **새로고침**을 누르세요.

기본 파일 이름은 `manual_1000hz_날짜_시간.csv`처럼 생성됩니다. 파일은 프로젝트의 `captures` 폴더에 저장하며, 창에서 목표 속도를 바꾸면 자동 파일 이름에도 반영합니다. 기존 파일을 덮어쓰지 않습니다.

**중지**를 누르거나 기록 중 창을 닫으면 받은 데이터까지 저장하고 보드에 중지 명령을 보내 포트를 닫습니다. USB 오류가 발생해도 이미 기록한 행은 부분 CSV에 보존합니다. 그 파일을 다시 저장 경로로 선택하면 덮어쓰지 않고 다른 이름을 요청합니다.

완료 화면의 평균 Hz는 CSV 행 사이의 보드 시각(`device_us`)으로 계산한 수신 프레임 Hz입니다. 수신 누락이 있으면 보드의 실제 읽기 속도보다 낮게 나올 수 있습니다. 전체 간격·형식 오류·보드 주기 건너뜀은 [분석기](analysis.md)로 확인합니다.

실행 파일을 만든 뒤에는 `bin/SensorCsvRecorder.exe`만 더블클릭해도 창을 열 수 있습니다. 프로그램 소스를 업데이트했으면 기존 창을 닫고 `OpenRecorder.cmd`로 다시 만듭니다. 관리자 권한이나 Python 설치, PowerShell 실행 정책 변경은 CSV 저장 프로그램에 필요하지 않습니다.

## 기존 PowerShell 기록기 사용 (선택)

기존 명령 방식이 필요한 경우 이 프로젝트 README가 있는 폴더에서 PowerShell을 열고 아래 방법을 사용할 수 있습니다. 이 스크립트는 GUI와 달리 같은 출력 파일을 덮어쓰므로 파일 이름에 주의하세요.

### 1000 Hz 목표로 약 10초 기록

```powershell
$captureScript = (Resolve-Path '.\tools\CSV_저장.ps1').Path
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Rates 1000 -Seconds 10 -OutputPath '.\manual_1000hz.csv'
```

CSV를 받은 뒤 `1000hz : ... received rows`와 `Saved: ...`가 출력됩니다. 출력 경로의 상위 폴더는 미리 존재해야 합니다. 같은 파일 이름으로 다시 실행하면 기존 파일을 덮어쓰므로 별도 이름을 사용하세요.

`RemoteSigned`는 위 PowerShell 프로세스에서 사용하는 실행 정책입니다. 웹에서 내려받은 파일에 실행 차단 표시가 있으면 내용을 검토한 후 `Unblock-File -LiteralPath $captureScript`로 해당 파일만 해제합니다. 그룹 정책이 실행을 제한하는 PC에서는 관리자 정책이 우선합니다.

### 다른 조건

```powershell
# 500 Hz 목표
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Rates 500 -Seconds 10 -OutputPath '.\manual_500hz.csv'

# 현재 처리 흐름의 최대 속도
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Rates 0 -Seconds 10 -OutputPath '.\manual_max.csv'

# 기본 조건 500, 1000, 최대 속도를 각각 약 10초씩 기록
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Seconds 10 -OutputPath '.\sensor_samples.csv'
```

`-Rates`는 목표 프레임 Hz이고 `0`은 제한 없는 모드입니다. 파일 이름이 샘플링 속도를 결정하지 않습니다.

## 왜 1000 Hz·10초인데 정확히 10,000행이 아닐 수 있나

기록기는 보드에 시작 명령을 보내고 PC 타이머를 사용합니다. GUI는 첫 유효 데이터 행을 수신한 PC 시각부터 설정한 시간 동안 수신합니다. 보드의 시작 시각과 PC가 첫 행을 처리하는 시각에는 USB 버퍼와 프로그램 실행 지연이 있습니다. 종료도 PC의 수신 루프가 판단합니다.

따라서 GUI의 10초 설정과 기존 기록기의 `-Seconds 10`은 모두 PC 수신 기준의 약 10초 기록입니다. 정확한 행 수나 보드의 정확한 10초 경계를 강제하지 않으며 측정 시간과 평균 Hz는 CSV의 `device_us`로 계산해야 합니다.

첫 데이터가 오지 않으면 타임아웃 후 오류를 출력합니다. 수신 누락 여부는 저장된 CSV를 [분석기](analysis.md)로 확인합니다.
