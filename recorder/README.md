# CSV 기록 엔진

사용자가 실행할 때는 프로젝트 루트의 `OpenRecorder.cmd`를 더블클릭합니다. 포트·속도·시간·CSV 경로를 고르고 저장·중지 버튼으로 조작하는 화면은 `RecorderWindow.cs`에 있습니다. [사용 안내](../docs/recording.md)를 참고하세요.

Windows .NET Framework의 `System.IO.Ports.SerialPort`로 기존 GY61CsvTest 펌웨어의 16개 데이터 열을 받아 분석기와 호환되는 18개 열의 CSV를 저장합니다.

`CaptureEngine.Run`에 포트·목표 Hz·시간·저장 경로와 취소 콜백을 전달합니다. 실제 포트 구현은 `SerialConnection`, 단조 증가 시계는 `CaptureClock`입니다. 엔진은 시작·중지 명령과 포트 해제를 처리하며 기존 파일을 덮어쓰지 않습니다.

기록 구간은 기존 PowerShell 기록기와 같이 첫 유효 데이터 수신 후 PC 시간 기준입니다. 따라서 정확한 행 수를 강제하지 않습니다. 평균 Hz는 보드의 `device_us`로 계산합니다.

초기 대기 시간은 8초입니다. 시작이 실패하거나 포트가 끊겨도 생성된 부분 CSV는 닫고 센서에 중지 명령을 시도합니다. 잘못된 행은 저장하지 않고 개수를 보고합니다. 수신 순번 누락·역순과 보드 시각 역순도 구분합니다.

`tests\run_recorder_tests.cmd`를 더블클릭하면 하드웨어 없이 기록·취소·오류·원본 보존 테스트를 실행합니다. Windows 기본 .NET Framework C# 컴파일러를 사용합니다.
