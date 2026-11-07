# 실측 CSV에서 F1 햅틱까지

동작 라벨이 붙은 실측 XYZ로 센서별 진동 스펙트럼을 학습합니다. 플레이어의 F1 UDP 패킷으로 동작을 선택하고, 학습한 스펙트럼을 파형으로 디코딩해 WAV 또는 베이스 셰이커용 오디오로 내보냅니다.

## 실측 데이터 학습

저장소 루트에서 실행합니다. 아래 가상환경 명령은 초기 설정에 한 번 사용합니다.

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e ".[audio]"
.\.venv\Scripts\python.exe -m hapticlab fit-events --manifest configs/road_events_20261023.json --model models/road_events_v1.npz
```

`configs/road_events_20261023.json`은 14:42 측정을 학습에, 14:48 측정을 검증에 사용합니다. CSV 경로는 라벨 파일 기준이며 `dist/captures`에 실제 기록이 있어야 합니다. 영상에서 지정한 구간의 경계 일부를 제외하고, 14:48 기록은 49초 이후만 검증에 사용합니다. 정지 조향 실험과 방지턱 구간은 이 다섯 동작의 학습에서 제외했습니다.

기본 학습 설정은 초당 1,000 샘플, 1초 윈도, 0.5초 이동 간격, 5–200 Hz입니다. 원본 XYZ를 축별로 대역 제한한 뒤, Hann 윈도의 세 축 FFT 파워를 합칩니다. 이 합은 DFT321 크기의 제곱에 해당합니다. 모델은 각 동작의 평균 스펙트럼을 추정하고, 디코더는 무작위 위상과 역 FFT로 재생 파형을 합성합니다. 5–200 Hz는 첫 실험의 FFT 대역 제한 설정입니다. `--low-hz`, `--high-hz`로 바꾸어 비교할 수 있습니다.

이 모델은 동작을 조건으로 하는 통계 모델입니다. 수집된 CSV에 속도와 RPM의 연속 라벨이 없으므로 속도나 RPM에 따른 진동 변화는 학습하지 않습니다. 검증 수치는 보류한 기록의 진동 RMS 오차입니다. 다른 차량, 게임 주행, 실제 셰이커 응답은 별도로 검증해야 합니다. 재학습할 때는 새 모델 파일명을 사용하세요.

## F1 텔레메트리 설정

같은 PC에서 실행할 경우 게임의 **Telemetry Settings**에서 **UDP Telemetry**를 켜고 **UDP IP Address**에 `127.0.0.1`, **UDP Port**에 `20777`을 입력합니다. **UDP Format**은 `2025` 또는 `2026`을 사용합니다. 지원하는 입력은 플레이어 차량의 Car Telemetry packet 6, version 1입니다. [EA 공식 UDP 명세](https://forums.ea.com/blog/f1-games-game-info-hub-en/ea-sports%E2%84%A2-f1%C2%AE25-2026-season-pack-udp-specification/12187347)

```powershell
.\.venv\Scripts\python.exe -m hapticlab listen --model models/road_events_v1.npz --sink none
```

주행 중 화면에서 `accepted`가 증가하고 `condition`이 바뀌는지 확인합니다. 이 출력에서는 차량이 멈춰 있고 RPM이 있으면 정차, 브레이크가 0.2 이상이면 제동, 조향 입력의 절댓값이 0.18 이상이면 코너링, 스로틀이 0.55 이상이면 가속, 나머지는 직진으로 연결합니다. 이 순서와 경계값은 게임 상태를 실측 라벨에 연결하기 위해 정한 초기 규칙입니다. 기본 수신 제한 시간인 0.5초를 넘으면 출력을 짧게 줄여 무음으로 전환합니다.

## WAV 확인과 장치 출력

```powershell
.\.venv\Scripts\python.exe -m hapticlab render --model models/road_events_v1.npz --event acceleration --wav exports/acceleration.wav
.\.venv\Scripts\python.exe -m hapticlab devices
```

학습된 센서 3이 있으면 시트 뒤 센서 모델을 기본으로 출력합니다. 셰이커 앰프가 연결된 장치 번호를 확인한 뒤 아래 예시의 `3`을 해당 번호로 바꿉니다.

```powershell
.\.venv\Scripts\python.exe -m hapticlab listen --model models/road_events_v1.npz --sink audio --audio-device 3 --gain 0.05
```

기본 출력은 48 kHz이고 디지털 peak를 제한합니다. 실제 앰프와 장착된 셰이커의 주파수 응답은 별도입니다. 구성을 점검할 때는 `--sink wav --wav exports/udp_capture.wav --seconds 30`으로 UDP에 반응하는 신호를 파일로 먼저 저장할 수 있습니다.
