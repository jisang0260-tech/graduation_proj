from dataclasses import dataclass
import json
from pathlib import Path

import numpy as np

from .dataset import prepare_signal
from .recordings import read_columns
from .schema import DatasetConfig, finite_number


EVENTS = ('idle', 'straight', 'acceleration', 'braking', 'cornering')
BOARD_SENSORS = {'board1': ('sensor1', 'sensor2'), 'board2': ('sensor3',)}


@dataclass(frozen=True)
class SpectralWindow:
    recording_id: str
    split: str
    sensor: str
    event: str
    source_sha256: str
    power: np.ndarray


def _segments(record):
    segments = []
    for item in record['segments']:
        event = item['event']
        start = finite_number(item['start_s'], 'start_s', 0)
        end = finite_number(item['end_s'], 'end_s', 0)
        if event not in EVENTS or end <= start:
            raise ValueError('동작 라벨과 시작·종료 시각을 확인하세요.')
        segments.append((start, end, event))
    segments.sort()
    if not segments or any(left[1] > right[0] for left, right in zip(segments, segments[1:])):
        raise ValueError('비어 있거나 겹치는 동작 구간이 있습니다.')
    return segments


def read_event_windows(manifest, config):
    """Calculate per-window XYZ power from measured, labelled recorder CSVs."""
    manifest = Path(manifest).resolve()
    data = json.loads(manifest.read_text(encoding='utf-8-sig'))
    if data.get('schema_version') != 1 or not data.get('recordings'):
        raise ValueError('동작 라벨 파일의 버전과 recordings를 확인하세요.')
    width = round(config.window_s * config.sample_rate_hz)
    stride = round(config.stride_s * config.sample_rate_hz)
    if width < 16 or stride < 1:
        raise ValueError('윈도와 이동 간격이 너무 짧습니다.')
    taper = np.hanning(width + 1)[:-1]
    frequencies = np.fft.rfftfreq(width, 1 / config.sample_rate_hz)
    band = (frequencies >= config.low_hz) & (frequencies <= config.high_hz)
    if not np.any(band):
        raise ValueError('학습 윈도가 선택한 주파수 대역을 분해하기에는 너무 짧습니다.')
    windows, provenance = [], []
    ids, hashes = set(), set()
    for record in data['recordings']:
        recording_id, split = record['recording_id'], record['split']
        if not recording_id or recording_id in ids or split not in ('train', 'validation'):
            raise ValueError('기록 ID가 중복되었거나 분할 이름이 잘못되었습니다.')
        ids.add(recording_id)
        segments = _segments(record)
        boards = record['boards']
        if not boards or set(boards) - BOARD_SENSORS.keys():
            raise ValueError('board1 또는 board2의 CSV 경로가 필요합니다.')
        for board, relative_path in boards.items():
            sensors = BOARD_SENSORS[board]
            columns = {f's{i}_{axis}': f'{sensor}_{axis}'
                       for i, sensor in enumerate(sensors, 1) for axis in 'xyz'}
            raw = read_columns(manifest.parent / relative_path, columns)
            if raw.sha256 in hashes:
                raise ValueError('같은 원본 CSV가 동작 학습에 중복 등록되었습니다.')
            hashes.add(raw.sha256)
            if segments[-1][1] > raw.time_s[-1] + 1 / raw.sample_rate_hz + 1e-6:
                raise ValueError(f'{recording_id}: 동작 라벨이 CSV 길이를 초과합니다.')
            provenance.append({'recording_id': recording_id, 'split': split, 'board': board,
                               'file': raw.path.name, 'sha256': raw.sha256})
            for sensor in sensors:
                xyz = np.column_stack([
                    prepare_signal(raw.signals[f'{sensor}_{axis}'], raw.time_s, raw.sample_rate_hz, config)
                    for axis in 'xyz'
                ])
                for start, end, event in segments:
                    first = int(np.ceil(start * config.sample_rate_hz - 1e-9))
                    last = min(len(xyz), int(np.floor(end * config.sample_rate_hz + 1e-9)))
                    if last - first < width:
                        raise ValueError(f'{recording_id}: {event} 구간에 완전한 윈도가 없습니다.')
                    for offset in range(first, last - width + 1, stride):
                        block = xyz[offset:offset + width]
                        spectrum = np.fft.rfft((block - block.mean(axis=0)) * taper[:, None], axis=0)
                        # DFT321's magnitude squared is the sum of XYZ magnitude squares.
                        power = np.sum(np.abs(spectrum) ** 2, axis=1)
                        power /= config.sample_rate_hz * np.sum(taper * taper)
                        power[1:] *= 2
                        if width % 2 == 0:
                            power[-1] /= 2
                        power[~band] = 0
                        windows.append(SpectralWindow(recording_id, split, sensor, event, raw.sha256, power))
    return windows, provenance
