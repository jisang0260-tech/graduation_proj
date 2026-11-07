import csv
import hashlib
import io
from dataclasses import dataclass
from pathlib import Path

import numpy as np


@dataclass
class RecordedSignals:
    time_s: np.ndarray
    signals: dict[str, np.ndarray]
    sample_rate_hz: float
    sha256: str
    path: Path
    demo: bool


def read_source(source, base_dir, allow_demo=False):
    path = (Path(base_dir) / source.path).resolve()
    return read_columns(path, source.sensors, allow_demo)


def read_columns(path, columns, allow_demo=False):
    """Read named sensor channels and verify the recorder's sample clock."""
    path = Path(path).resolve()
    content = path.read_bytes()
    reader = csv.DictReader(io.StringIO(content.decode('utf-8-sig')))
    required = {'device_us', 'seq', 'run', *columns}
    if not reader.fieldnames or not required.issubset(reader.fieldnames):
        raise ValueError(f'{path.name}: 필요한 센서/시간 열이 없습니다.')
    rows = list(reader)
    if len(rows) < 2:
        raise ValueError(f'{path.name}: 측정 행이 부족합니다.')
    if any(None in row or any(value is None for value in row.values()) for row in rows):
        raise ValueError(f'{path.name}: CSV 열 수가 맞지 않습니다.')
    times = np.array([int(row['device_us']) for row in rows], dtype=np.int64)
    seq = np.array([int(row['seq']) for row in rows], dtype=np.int64)
    delta = np.diff(times)
    if np.any(times < 0) or np.any(delta <= 0) or np.any(np.diff(seq) != 1):
        raise ValueError(f'{path.name}: 순번 누락/역행 또는 시간 역행이 있습니다. 유효한 연속 기록을 사용하세요.')
    if np.max(delta) > 3 * np.median(delta):
        raise ValueError(f'{path.name}: 큰 시간 공백이 있어 자동 보간하지 않습니다.')
    signals = {name: np.array([float(row[column]) for row in rows], dtype=np.float64)
               for column, name in columns.items()}
    if any(not np.all(np.isfinite(values)) for values in signals.values()):
        raise ValueError(f'{path.name}: 유효하지 않은 센서 값이 있습니다.')
    demo = any(row['run'].startswith('demo_') for row in rows)
    if demo and not allow_demo:
        raise ValueError('가상 센서 기록입니다. 실제 학습에 섞지 마세요. 데모 검사에는 --allow-demo를 사용하세요.')
    t = (times - times[0]) / 1_000_000
    return RecordedSignals(t, signals, (len(t) - 1) / t[-1], hashlib.sha256(content).hexdigest(), path, demo)
