from dataclasses import asdict, dataclass, field
import math


def finite_number(value, name, minimum=None):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        raise ValueError(f'{name}: 유한한 숫자가 필요합니다.')
    if minimum is not None and value < minimum:
        raise ValueError(f'{name}: {minimum} 이상이어야 합니다.')
    return float(value)


@dataclass(frozen=True)
class SpeedLabel:
    start_s: float
    end_s: float
    speed_kmh: float
    rpm: float | None = None
    surface: str = 'unspecified'
    source: str = 'manual'

    def __post_init__(self):
        finite_number(self.start_s, 'start_s', 0)
        finite_number(self.end_s, 'end_s', 0)
        finite_number(self.speed_kmh, 'speed_kmh', 0)
        if self.end_s <= self.start_s:
            raise ValueError('라벨 종료 시각은 시작보다 커야 합니다.')
        if self.rpm is not None:
            finite_number(self.rpm, 'rpm', 0)
        if not self.source.strip():
            raise ValueError('라벨 출처를 기록해야 합니다.')


@dataclass(frozen=True)
class CsvSource:
    path: str
    sensors: dict[str, str]

    def __post_init__(self):
        if not self.path or not self.sensors:
            raise ValueError('CSV 경로와 센서 열 매핑이 필요합니다.')
        if len(set(self.sensors.values())) != len(self.sensors):
            raise ValueError('한 CSV의 센서 이름이 중복됩니다.')
        if any(not k.endswith('_dft321') or not v for k, v in self.sensors.items()):
            raise ValueError('센서 매핑은 DFT321 열과 센서 이름으로 지정하세요.')


@dataclass(frozen=True)
class Recording:
    recording_id: str
    session_id: str
    split: str
    sources: list[CsvSource]
    labels: list[SpeedLabel]

    def __post_init__(self):
        if not self.recording_id or not self.session_id:
            raise ValueError('기록 ID와 실제 주행 세션 ID가 필요합니다.')
        if self.split not in ('train', 'validation', 'test'):
            raise ValueError('split: train, validation, test 중 하나를 지정하세요.')
        if not self.sources or not self.labels:
            raise ValueError('CSV와 실제 속도 라벨을 모두 지정하세요.')
        sensor_names = [name for source in self.sources for name in source.sensors.values()]
        if len(sensor_names) != len(set(sensor_names)):
            raise ValueError('기록 내 센서 이름이 중복됩니다.')
        ordered = sorted(self.labels, key=lambda label: label.start_s)
        if any(a.end_s > b.start_s for a, b in zip(ordered, ordered[1:])):
            raise ValueError('속도 라벨 구간이 겹칩니다.')


@dataclass(frozen=True)
class DatasetConfig:
    sample_rate_hz: int = 1000
    window_s: float = 1.0
    stride_s: float = 0.5
    low_hz: float = 10.0
    high_hz: float = 200.0

    def __post_init__(self):
        if isinstance(self.sample_rate_hz, bool) or not isinstance(self.sample_rate_hz, int) or self.sample_rate_hz < 100:
            raise ValueError('sample_rate_hz는 100 이상의 정수여야 합니다.')
        for name in ('window_s', 'stride_s', 'low_hz', 'high_hz'):
            finite_number(getattr(self, name), name, 0)
        if self.window_s <= 0 or self.stride_s <= 0 or self.stride_s > self.window_s:
            raise ValueError('0 < stride_s <= window_s가 필요합니다.')
        if not 0 < self.low_hz < self.high_hz < self.sample_rate_hz / 2:
            raise ValueError('0 < low_hz < high_hz < Nyquist가 필요합니다.')


@dataclass
class WindowDataset:
    samples: object
    items: list[dict]
    config: DatasetConfig
    provenance: list[dict] = field(default_factory=list)


def recording_from_dict(raw):
    return Recording(raw['recording_id'], raw['session_id'], raw['split'],
                     [CsvSource(**source) for source in raw['sources']],
                     [SpeedLabel(**label) for label in raw['labels']])


def recording_to_dict(recording):
    return asdict(recording)
