# CSV에서 속도별 햅틱 파형으로

이 모듈은 측정 프로그램과 독립적으로 동작합니다. 입력은 기존 `날짜_시간_board1.csv`와 `_board2.csv`이며 센서별 DFT321 열을 사용합니다. 원본 CSV와 측정 EXE는 수정하지 않습니다.

## 현재 구현 범위

```mermaid
flowchart LR
    A[DFT321 CSV] --> B[구간별 속도 라벨]
    B --> C[주행 세션별 train / validation / test]
    C --> D[전처리와 고정 길이 윈도]
    D --> E[속도별 대표 실측 파형 학습]
    E --> F[WAV 파일 또는 오디오 출력]
    G[Forza Horizon 5 UDP 속도·RPM] --> E
```

첫 기준 모델은 **속도별 실측 파형 템플릿 모델**입니다. 각 센서·속도 그룹에서 진동 특징의 중심에 가까운 실제 학습 윈도를 대표 파형으로 저장합니다. 실행 시 입력 속도에 가까운 그룹의 파형을 선택합니다. 임의의 사인파로 대체하지 않습니다. 신경망이나 생성 모델은 아직 구현하지 않았습니다.

현재 조건 입력은 **속도(km/h)** 하나입니다. RPM·노면은 라벨 메타데이터와 UDP 수신 값으로 보관하고 후속 모델 확장에 사용합니다. 같은 속도에서도 RPM·기어·노면·센서 위치에 따라 진동이 달라질 수 있으므로, 속도만으로 모든 주행 상태를 재현한다고 가정하지 않습니다.

학습 범위 밖의 속도는 고속 진동을 임의로 외삽하지 않고 무음으로 처리합니다. F1의 200km/h를 실차의 20km/h에 자동으로 대응시키는 변환은 없습니다. 실제 수집 범위를 확보한 뒤 별도의 대응 규칙이나 도메인 정렬을 검증해야 합니다.

## 데이터와 라벨

| 입력 열 | 센서 이름 |
|---|---|
| board1 `s1_dft321` | `sensor1` |
| board1 `s2_dft321` | `sensor2` |
| board2 `s1_dft321` | `sensor3` |

속도는 CSV의 진동값이나 파일 이름으로 추정해 붙이지 않습니다. 해당 시간에 실제로 유지한 속도를 직접 등록합니다. 라벨은 원본 옆 열을 덮어쓰는 대신 `data/labels.json`에 기록합니다.

- `recording_id`: Record 한 번의 ID. 같은 기록의 보드 1·2 파일은 함께 등록합니다.
- `session_id`: 실제 주행 한 세션의 ID. 같은 주행에서 여러 번 기록해도 같은 세션 ID를 사용합니다.
- `split`: `train`, `validation`, `test`. 같은 세션과 같은 원본 CSV는 서로 다른 분할에 들어갈 수 없습니다.
- `start_s`, `end_s`: CSV의 첫 보드 샘플을 0초로 한 구간. 종료는 제외하며, 구간이 겹치면 거부합니다.
- `speed_kmh`: 해당 구간의 실제 속도. `rpm`, `surface`도 선택적으로 기록합니다.

보드별 시간은 독립적입니다. 세 센서를 같은 행으로 합쳐 동시 측정으로 취급하지 않고, 각 센서의 파형을 따로 학습합니다. 동일 CSV에 여러 속도 구간을 넣으려면 같은 `recording_id`·세션·분할·파일로 `label`을 다시 실행해 겹치지 않는 구간을 추가합니다.

DFT321은 Record 전체에 대해 이미 계산된 값이므로, 같은 Record를 작은 윈도로 나누어 무작위로 train/test에 섞으면 평가가 낙관적일 수 있습니다. 이 모듈은 세션과 원본 해시로 이를 차단합니다.

## 실행 준비와 데모

저장소 루트에서 Python 3.10 이상을 사용합니다.

```powershell
python -m pip install -e .
python -m hapticlab --help
python -m hapticlab demo --output-dir exports/demo_01
```

데모는 **합성 20·30km/h 데이터**로 라벨, 데이터셋, 모델, 평가 JSON과 WAV를 만듭니다. 실제 속도 학습 성능을 의미하지 않으며 소리를 자동으로 재생하지 않습니다. 데모 기록은 `run=demo_*`로 표시하고 실제 데이터셋 구성에서는 기본적으로 거부합니다. `--allow-demo`는 데모 검사에만 사용하세요. 출력 폴더는 새 빈 폴더를 지정합니다.

## 실제 CSV에 속도 라벨 붙이기

아래 파일명은 예시입니다. 실제 속도를 알고 있는 파일과 시간 구간으로 바꿔서 사용합니다. 측정 프로그램에서 나온 CSV를 그대로 지정할 수 있고, 파일을 따로 옮길 필요는 없습니다.

```powershell
python -m hapticlab label --manifest data/labels.json --recording-id run20_a --session-id drive_a --split train --board1 data/raw/20_a_board1.csv --board2 data/raw/20_a_board2.csv --speed-kmh 20 --start-s 1 --end-s 10 --surface asphalt
python -m hapticlab label --manifest data/labels.json --recording-id run30_a --session-id drive_a --split train --board1 data/raw/30_a_board1.csv --board2 data/raw/30_a_board2.csv --speed-kmh 30 --start-s 1 --end-s 10 --surface asphalt
python -m hapticlab label --manifest data/labels.json --recording-id run20_b --session-id drive_b --split validation --board1 data/raw/20_b_board1.csv --board2 data/raw/20_b_board2.csv --speed-kmh 20 --start-s 1 --end-s 10 --surface asphalt
```

같은 `drive_a`를 validation/test로 다시 등록하면 거부합니다. 기존 라벨 파일을 잘못 바꾸려 한 경우 이전 파일은 보존합니다. 일정 속도가 유지된 유효 구간을 골라 기록 시작·종료와 변속 과도 구간을 피하는 것은 라벨 작성자의 판단입니다.

## 전처리, 학습과 평가

```powershell
python -m hapticlab build --manifest data/labels.json --dataset data/windows.npz
python -m hapticlab fit --dataset data/windows.npz --model models/speed_bank.npz
python -m hapticlab evaluate --dataset data/windows.npz --model models/speed_bank.npz --split validation --report exports/validation.json
```

기본 설정은 1000샘플/초, 1초 윈도, 0.5초 간격, 10–200Hz 대역입니다. `build --help`에서 변경할 수 있습니다. 원본 DFT321에 영점 보정과 FFT 대역 제한을 적용하고, 다운샘플링 전에 대역을 제한한 뒤 균일한 시간축으로 보간합니다. 원본 샘플링 Nyquist를 넘는 대역은 거부합니다. 순번 누락·시간 역행·큰 시간 공백을 임의로 숨기지 않고 오류로 알립니다.

센서별 RMS, 표준편차, 최대 진폭, crest factor, 우세 주파수, 스펙트럼 중심과 주파수 대역별 에너지 비율을 계산합니다. 정규화 크기는 학습 세션으로만 결정해 센서·속도 간 상대 진폭을 유지합니다. 이는 ADC 기반 상대 진폭이며 가속도 g나 실제 진동기의 힘으로 보정된 값은 아닙니다.

평가 결과는 **보지 않은 세션의 진동 특징 오차**입니다. 위상 정렬되지 않은 두 파형의 샘플별 오차를 정확도처럼 제시하지 않습니다. 검증/테스트 세션이 없으면 학습 데이터로 대신 평가하지 않고 오류를 냅니다. 최종 조건 일반화 평가는 별도 조건을 통째로 제외하는 leave-one-condition-out cross-validation (LOCO-CV)로 확장할 수 있습니다.

모델은 NumPy 숫자 배열과 JSON 메타데이터로 저장하며 pickle을 사용하지 않습니다. 학습 원본 해시, 센서, 실제 속도, 세션, 사용한 대표 윈도와 전처리 설정을 추적할 수 있습니다. 기존 데이터셋·모델·WAV 파일은 덮어쓰지 않습니다.

## 오디오형 베이스 셰이커 출력

먼저 WAV 파일로 확인합니다. 이 명령은 오디오 장치를 재생하지 않습니다.

```powershell
python -m hapticlab render --model models/speed_bank.npz --speed-kmh 20 --sensor sensor1 --seconds 5 --wav exports/20kmh.wav
```

기본 출력은 48kHz, 16비트 PCM, gain 0.1, 디지털 peak 제한 ±0.25입니다. 입력 파형의 원래 시간 비율을 유지하며 속도에 따라 파형을 무작정 빨리 돌리지 않습니다. 반복 경계와 속도 프로필 변경은 짧게 완화하고, telemetry가 없거나 지원 속도 범위를 벗어나면 무음으로 전환합니다.

`--sensor sensor1 --sensor sensor2`처럼 반복 지정하면 해당 순서의 오디오 채널로 내보냅니다. 기본은 sensor1 한 채널입니다. 세 센서를 모두 출력하려면 세 채널 이상의 오디오 인터페이스와 진동기 구성이 필요합니다. 서로 다른 보드의 위상 동기화를 보장하지 않습니다.

실제 장치 출력은 선택 기능입니다.

```powershell
python -m pip install ".[audio]"
python -m hapticlab devices
python -m hapticlab listen --model models/speed_bank.npz --sink audio --audio-device 3 --sensor sensor1 --gain 0.05
```

장치 번호 3은 예시이며 실제 베이스 셰이커용 오디오 장치를 명시해야 합니다. 이 코드를 작성할 때 실제 앰프·진동기의 출력 응답은 검증하지 않았습니다. 디지털 gain과 실제 증폭기 볼륨·물리 진동 크기는 별도입니다.

## Forza Horizon 5 UDP 입력

파서는 **Forza Horizon 5 Data Out (Dash, 324바이트 little-endian)** 형식을 지원합니다. `IsRaceOn`(0), `TimestampMS`(4), `EngineMaxRpm`(8), `EngineIdleRpm`(12), `CurrentEngineRpm`(16), `Speed`(256, m/s → km/h 환산), `Accel`(315), `Brake`(316), `Gear`(319), `Steer`(320)을 읽습니다. Sled(232B)나 Forza Motorsport(311B/331B) 등 길이가 다른 패킷은 거부합니다. 메뉴·일시정지(`IsRaceOn=0`) 패킷을 받으면 즉시 무음으로 전환하고, 중복·역순 `TimestampMS`는 무시하며, 0.5초 동안 유효 telemetry가 없으면 출력이 무음으로 전환됩니다.

게임 내 **설정(Settings) → HUD 및 게임플레이(HUD and Gameplay)**에서 **Data Out: 켜기(On)**, **Data Out IP Address: `127.0.0.1`**, **Data Out IP Port: `5300`**으로 설정합니다. 먼저 장치 출력 없이 수신을 확인합니다.

```powershell
python -m hapticlab listen --model models/speed_bank.npz --sink none --seconds 30
python -m hapticlab listen --model models/speed_bank.npz --sink wav --wav exports/udp_capture.wav --seconds 30
```

### 다른 PC(같은 Wi-Fi)에서 FH5 UDP 텔레메트리를 CSV로 저장하기

포르자를 실행하는 PC와 수신 노트북이 같은 Wi-Fi/공유기에 연결되어 있으면, 포르자 PC에 별도 프로그램을 설치하지 않고 노트북에서 바로 CSV로 녹화할 수 있습니다.

1. **수신 노트북에서 녹화 시작** (기본 바인딩 `0.0.0.0:5300`, 실행 직후 `local_ips`로 내 노트북 IP 표시):
   ```powershell
   .\.venv\Scripts\python.exe -m hapticlab record-fh5 --out captures/fh5_asphalt.csv
   ```
   - `--out`을 생략하면 `captures/fh5_YYYYMMDD_HHMMSS.csv`에 자동 저장되며 기존 파일은 덮어쓰지 않습니다.
   - 원본 324바이트 패킷까지 함께 백업하려면 `--raw-bin captures/fh5_asphalt.bin`을 추가합니다.
   - 메뉴/일시정지(`IsRaceOn=0`) 패킷은 기본적으로 제외하며, 필요 시 `--include-paused`로 포함할 수 있습니다.
   - 녹화를 끝내려면 터미널에서 `Ctrl+C`를 누릅니다.
2. **수신 노트북 Windows 방화벽 허용** (최초 1회, 관리자 PowerShell):
   ```powershell
   New-NetFirewallRule -DisplayName "FH5 UDP Telemetry 5300" -Direction Inbound -Protocol UDP -LocalPort 5300 -Action Allow
   ```
3. **포르자 PC 인게임 설정**:
   - **설정 → HUD 및 게임플레이 → Data Out: 켜기(On)**
   - **Data Out IP Address**: 1단계에서 표시된 수신 노트북 IP (예: `192.168.0.15`)
   - **Data Out IP Port**: `5300`

CSV에는 `pc_rx_us`, `sender_ip`, `timestamp_ms`, `speed_kmh`, `rpm`, `accel_x/y/z`, 4바퀴 `norm_susp_*`, `susp_m_*`, `surface_rumble_*`, `rumble_strip_*`, `puddle_*`, `throttle`, `brake`, `steer`, `gear` 등이 함께 기록됩니다.

로컬 UDP 324바이트 패킷으로 파싱·일시정지·타임아웃 무음을 검사했습니다. 실제 Forza Horizon 5 게임과 연결한 수신·출력 검증이 추가로 필요합니다. 속도 라벨 없이 영상에서 구분한 동작으로 시작하려면 [동작별 스펙트럼 모델](event_haptics.md)을 사용하세요.

참고 자료:

- Forza Horizon 5 Data Out (Dash 324B, little-endian) UDP 패킷 구조 (`IsRaceOn`, `TimestampMS`, `Speed` m/s @ offset 256, `Accel`/`Brake`/`Gear`/`Steer` @ offset 315–320)
- [sounddevice 공식 문서](https://python-sounddevice.readthedocs.io/), 선택한 장치의 OutputStream 출력

## 구성과 검사

| 모듈 | 역할 |
|---|---|
| `schema.py`, `manifest.py` | 속도 구간·세션·분할·센서 라벨 관리 |
| `recordings.py` | 기존 DFT321 CSV 읽기와 품질 검사 |
| `dataset.py`, `features.py` | 전처리, 윈도와 진동 특징 |
| `model.py` | 실측 파형 템플릿 학습·추론·평가 |
| `telemetry.py`, `runtime.py` | Forza Horizon 5 UDP 해석과 출력 연결 |
| `audio.py` | WAV와 선택한 오디오 장치 출력 |
| `demo.py`, `tests/test_hapticlab.py` | 합성 전체 흐름과 회귀 검사 |

저장소 루트에서 Python 의존성을 설치한 환경으로 실행합니다. 다음 명령은 속도 기반 파이프라인과 동작별 햅틱 모델의 테스트를 함께 실행합니다.

```powershell
python -m unittest discover -s tests -p "test_*.py" -v
```

CSV 분석 검사는 독립 실행 함수이므로 `unittest` 검색으로 실행되지 않습니다. 별도로 실행합니다.

```powershell
python tests/test_csv_analysis.py
```

검사는 합성 CSV, 라벨 분할 누수 방지, 대역 제한, 모델 선택, PCM 출력, 실제 로컬 UDP 소켓의 입력→렌더링→timeout 무음을 포함합니다. 합성 검사 통과를 실제 주행 학습·게임 수신·물리 햅틱 품질 검증으로 해석하지 않습니다.
