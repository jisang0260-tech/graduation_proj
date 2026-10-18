# CSV 열과 Hz·누락 확인

2+1 모드에서는 `_board1_2sensors.csv`와 `_board2_1sensor.csv`를 각각 분석하고 결과 폴더도 다르게 지정합니다. 두 파일의 동일한 `run` 값을 묶어 한 스트림처럼 분석하지 않습니다. 보드 1의 `s1_*`·`s2_*`는 화면 센서 1·2이며, 보드 2의 `s1_*`가 화면 센서 3입니다. 나머지 센서 열의 0은 빈자리입니다. PC 수신 시간 `pc_rx_us`는 같은 Record 기준이지만 물리적 샘플 시각이 아닙니다. 보드의 `device_us`는 서로 독립적입니다.

```powershell
python '.\tools\CSV_분석.py' '.\manual_1000hz.csv' --output-dir '.\results'
```

Python 표준 라이브러리만 사용합니다. 입력 CSV는 수정하지 않습니다.

## 생성 파일

| 파일 | 내용 |
|---|---|
| `sampling_summary.csv` | 테스트 조건별 평균 Hz, 누락, 시간 간격 통계 |
| `sampling_intervals.csv` | 입력 행별 시간 간격, 순번 차이와 진단 표시 |
| `sampling_results.json` | 조건별 요약과 형식 오류 행 수 |
| `invalid_rows.json` | 잘못된 행이 있을 때 행 번호·사유·내용 |

## 입력 CSV의 18개 열

| 열 | 의미 |
|---|---|
| `run` | 테스트 조건: `500hz`, `1000hz`, `max`. 가상 데이터에는 `demo_` 접두사 |
| `pc_rx_us` | PC가 행을 처리한 시각. 새 파형 프로그램에서는 해당 Record 시작 후 µs |
| `seq` | 실제로 9개 ADC 값을 읽은 프레임 순번. 연결 스트림은 0부터 시작하며 Record 첫 행은 0이 아닐 수 있음 |
| `tick` | 목표 주기 순번. 건너뛴 목표 주기도 포함 |
| `device_us` | 보드의 연결 스트림 시작 후 프레임 읽기 시작 시각, µs. Record마다 초기화하지 않음 |
| `acq_us` | 9개 ADC 값을 순서대로 읽는 데 걸린 시간, µs |
| `missed_ticks` | 늦어서 건너뛴 목표 주기의 누적 수 |
| `short_writes` | 보드가 CSV 행을 끝까지 쓰지 못한 누적 수 |
| `target_hz` | 목표 프레임 Hz. `0`은 제한 없는 모드 |
| `s1_x`, `s1_y`, `s1_z` | 센서 1의 X/Y/Z ADC 원시값 |
| `s2_x`, `s2_y`, `s2_z` | 센서 2의 X/Y/Z ADC 원시값 |
| `s3_x`, `s3_y`, `s3_z` | 센서 3의 X/Y/Z ADC 원시값 |

CSV 한 행은 센서 3개·9개 축을 한 번씩 읽은 프레임입니다. 각 채널이 초당 1000회 읽히면 1000 프레임 Hz이며 9개 채널의 총 읽기 수는 초당 약 9000회입니다.

## Hz 계산

```text
측정 구간(초) = (마지막 device_us − 첫 device_us) / 1,000,000
received_hz = (수신한 행 수 − 1) / 측정 구간
acquisition_hz = (마지막 seq − 첫 seq) / 측정 구간
```

프레임 N개 사이의 간격은 N−1개입니다. 누락이 없으면 두 Hz는 같습니다. 수신 중간에 프레임이 빠지면 `received_hz`가 낮아질 수 있습니다. USB와 운영체제 버퍼링 영향을 받는 `pc_rx_us`로 ADC 샘플링 주파수를 추정하지 않습니다.

## 누락과 시간 간격

- `missing_received_frames_between_first_last`: 수신된 첫 행과 마지막 행 사이에서 `seq`가 건너뛴 수. 수신 시작 전과 종료 후의 프레임은 이 집계에서 확인하지 않습니다.
- `missed_scheduled_ticks`: 보드가 목표 시각을 따라가지 못하고 건너뛴 주기 수. `seq` 누락과 의미가 다릅니다.

새 파형 프로그램의 Record CSV에서는 `missed_scheduled_ticks`와 `short_writes`가 연결 스트림 시작부터 누적한 값입니다. Record 이전의 횟수도 포함될 수 있습니다. Record 내 첫·마지막 행 사이의 수신 누락과 평균 Hz는 해당 CSV 범위로 계산합니다.
- `duplicate_or_reversed_sequence` / `nonmonotonic_device_time`: 순번 또는 보드 시각이 증가하지 않은 구간 수.
- `dt_median_us`, `dt_p99_us`, `dt_max_us`: 일반적인 간격, 상위 1% 경계 간격과 최대 간격.
- 상세 데이터의 `receive_gap`: 연속 수신 행 사이에 실제 읽기 순번이 빠짐.
- 상세 데이터의 `interval_over_1.5_target_period`: 해당 간격이 목표 주기의 1.5배 초과. 예를 들어 1000 Hz에서는 1500 µs 초과.

펌웨어는 128프레임마다 `delay(1)`로 백그라운드 작업 시간을 줍니다. 이 휴지는 CSV 시간 간격에 포함됩니다. 평균 1000 Hz가 모든 간격이 정확히 1 ms라는 의미는 아닙니다.

세 센서가 함께 기울어지면 중력의 축별 성분이 달라져 ADC 값이 변합니다. 움직이는 동안에는 동적 가속도도 섞입니다. 현재 값은 감도·영점 보정을 하지 않았으므로 가속도 g, 정확한 회전각이나 변위를 직접 계산할 수 없습니다.

`g0`의 Hz는 현재 코드의 ADC 읽기·CSV 변환·USB 전송·휴지를 포함한 처리 속도입니다. 센서 자체의 대역폭이나 ADC 하드웨어의 절대 최대 속도를 나타내지 않습니다.

## 분석기 검사

```powershell
python '.\tests\test_csv_analysis.py'
```

임시 CSV를 사용해 수신 프레임 누락, 목표 주기 건너뜀, 평균 Hz, 잘못된 행과 원본 보존을 확인합니다. 실제 센서 값을 담은 CSV를 저장소에 추가할 필요는 없습니다.
