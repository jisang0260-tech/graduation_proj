Sensor Wave - Windows 실시간 센서 파형 및 CSV 기록

1. 압축을 풀고 SensorCsvRecorder.exe를 더블클릭합니다.
2. Arduino 시리얼 모니터/플로터를 닫습니다.
3. ESP32의 COM 포트와 목표 속도를 고르고 연결을 누릅니다.
4. 센서 1~3의 XYZ 파형을 확인합니다.
5. 경로 선택 -> Record -> 원하는 때 기록 종료 / 저장을 누릅니다.
6. 지정한 CSV가 완성됩니다. 파형은 계속 표시되고 다시 기록할 수 있습니다.

기본 저장 위치: 실행 파일 옆 captures 폴더.
센서 없이 시험하려면 데모 모드(가상 센서)를 체크하고 데모 연결을 누릅니다.
DEMO 파형과 demo_로 시작하는 CSV는 실제 센서 측정이 아닙니다.

필요 환경: Windows와 .NET Framework 4 계열.
펌웨어: graduation_proj의 GY61CsvTest (센서 3개, XYZ 아날로그 9채널).
센서 핀: 1번=GPIO4/5/6, 2번=GPIO7/8/9, 3번=GPIO10/1/2.
축 값은 가속도 g가 아닌 보정 전 ADC 원시값입니다.

연결 해제나 창 닫기 때도 진행 중인 기록을 마무리합니다.
비정상 종료 때 .csv.partial이 남으면 원본을 보존하고 다른 CSV 이름으로 복사해 확인하세요.
원본 소스와 배선 안내: https://github.com/jisang0260-tech/graduation_proj
