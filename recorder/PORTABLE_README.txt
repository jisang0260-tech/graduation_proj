Sensor Wave - Windows 실시간 센서 파형 및 CSV 기록

1. 압축을 풀고 SensorCsvRecorder.exe를 더블클릭합니다.
2. Arduino 시리얼 모니터/플로터를 닫습니다.
3. 두 ESP32에 동봉한 firmware/GY61CsvTest/GY61CsvTest.ino를 각각 업로드합니다.
4. 보드 2대: 센서 2개 + 1개를 유지하고, 서로 다른 COM 포트와 보드별 목표 속도를 고른 뒤 연결합니다.
5. 센서 1~3의 XYZ 파형을 확인합니다.
6. 경로 선택 -> Record -> 원하는 때 기록 종료 / 저장을 누릅니다.
7. 지정한 폴더에 이름_board1_2sensors.csv와 이름_board2_1sensor.csv 두 개가 완성됩니다.
   파형은 계속 표시되고 다시 기록할 수 있습니다.

기본 저장 위치: 실행 파일 옆 captures 폴더.
센서 없이 시험하려면 데모 모드(가상 센서)를 체크하고 데모 연결을 누릅니다.
DEMO 파형과 demo_로 시작하는 CSV는 실제 센서 측정이 아닙니다.

필요 환경: Windows와 .NET Framework 4 계열.
펌웨어: 동봉한 최신 GY61CsvTest를 두 보드에 각각 업로드. 같은 코드입니다.
기본 배선: 보드 1 센서 1=GPIO4/5/6, 센서 2=GPIO7/8/9.
           보드 2 센서 3=GPIO4/5/6 (보드 2의 로컬 센서 1).
센서 VCC/GND는 자기가 연결된 보드의 3V3/GND에 연결합니다.
두 보드의 3V3 출력끼리는 연결하지 마세요. 상세 내용은 WIRING.md.
기존 보드 1대 구성은 체크를 해제합니다. 이때 센서 3=GPIO10/1/2이고 CSV 한 개입니다.
축 값은 가속도 g가 아닌 보정 전 ADC 원시값입니다.

보드 1 CSV는 s1/s2만 유효하고, 보드 2 CSV는 s1이 화면 센서 3입니다.
사용하지 않는 센서 열은 0이며 측정값이 아닙니다.
두 CSV의 pc_rx_us는 같은 Record 시작 기준의 PC 수신 시간입니다.
device_us, 순번, Hz는 보드별입니다. 두 보드의 같은 행이 같은 측정 순간을 의미하지 않습니다.
Record 하나로 제어하지만 하드웨어 시각 동기화를 수행하지 않습니다.

연결 해제나 창 닫기 때도 진행 중인 기록을 마무리합니다.
비정상 종료 때 .csv.partial이 남으면 원본을 보존하고 다른 CSV 이름으로 복사해 확인하세요.
원본 소스와 배선 안내: https://github.com/jisang0260-tech/graduation_proj
