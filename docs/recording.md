# Windows에서 CSV 저장

펌웨어를 업로드한 뒤 Arduino 시리얼 모니터와 플로터를 닫습니다. 이 프로젝트 README가 있는 폴더에서 PowerShell을 엽니다.

## 1000 Hz 목표로 약 10초 기록

```powershell
$captureScript = (Resolve-Path '.\tools\CSV_저장.ps1').Path
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $captureScript -Port COM7 -Rates 1000 -Seconds 10 -OutputPath '.\manual_1000hz.csv'
```

CSV를 받은 뒤 `1000hz : ... received rows`와 `Saved: ...`가 출력됩니다. 출력 경로의 상위 폴더는 미리 존재해야 합니다. 같은 파일 이름으로 다시 실행하면 기존 파일을 덮어쓰므로 별도 이름을 사용하세요.

`RemoteSigned`는 위 PowerShell 프로세스에서 사용하는 실행 정책입니다. 웹에서 내려받은 파일에 실행 차단 표시가 있으면 내용을 검토한 후 `Unblock-File -LiteralPath $captureScript`로 해당 파일만 해제합니다. 그룹 정책이 실행을 제한하는 PC에서는 관리자 정책이 우선합니다.

## 다른 조건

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

기록기는 먼저 보드에 시작 명령을 보내고 PC 타이머를 시작합니다. 첫 데이터 행을 수신하면 그 PC 시각부터 `-Seconds` 동안 수신합니다. 보드의 시작 시각과 PC가 첫 행을 처리하는 시각에는 USB 버퍼와 프로그램 실행 지연이 있습니다. 종료도 PC의 수신 루프가 판단합니다.

따라서 현재 방식은 정확한 행 수나 보드의 정확한 10초 경계를 강제하지 않습니다. `-Seconds 10`은 PC 수신 기준의 약 10초 기록이며, 측정 시간과 평균 Hz는 CSV의 `device_us`로 계산해야 합니다. 이 동작은 원래 사용한 기록기와 같습니다.

첫 데이터가 오지 않으면 타임아웃 후 오류를 출력합니다. 수신 누락 여부는 저장된 CSV를 [분석기](analysis.md)로 확인합니다.
