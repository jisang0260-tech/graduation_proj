from dataclasses import asdict
import json
from pathlib import Path

import numpy as np

from .manifest import read_manifest
from .recordings import read_source
from .schema import DatasetConfig, WindowDataset


def prepare_signal(signal, time_s, source_rate_hz, config):
    if config.high_hz >= source_rate_hz / 2:
        raise ValueError('통과 대역 상한이 원본 샘플링 Nyquist 이상입니다.')
    centered = signal - np.mean(signal)
    spectrum = np.fft.rfft(centered)
    frequencies = np.fft.rfftfreq(len(centered), 1 / source_rate_hz)
    spectrum[(frequencies < config.low_hz) | (frequencies > config.high_hz)] = 0
    filtered = np.fft.irfft(spectrum, n=len(centered))
    uniform_time = np.arange(int(np.floor(time_s[-1] * config.sample_rate_hz)) + 1) / config.sample_rate_hz
    # Band limiting occurs before any downsampling. Never alter the source CSV.
    return np.interp(uniform_time, time_s, filtered)


def build_dataset(manifest_path, config=None, allow_demo=False):
    config = config or DatasetConfig()
    records = read_manifest(manifest_path)
    if not records:
        raise ValueError('실제 속도 라벨이 붙은 CSV를 먼저 등록하세요.')
    width = round(config.window_s * config.sample_rate_hz)
    stride = round(config.stride_s * config.sample_rate_hz)
    if width < 16 or stride < 1:
        raise ValueError('윈도 크기는 최소 16샘플이어야 합니다.')
    windows, items, provenance = [], [], []
    seen_sources = {}
    for record in records:
        for source in record.sources:
            raw = read_source(source, Path(manifest_path).resolve().parent, allow_demo)
            owner = seen_sources.setdefault(raw.sha256, (record.recording_id, record.session_id, record.split))
            if owner != (record.recording_id, record.session_id, record.split):
                raise ValueError('같은 원본 CSV가 다른 기록/세션/분할로 중복 등록됐습니다.')
            provenance.append({'path': str(raw.path), 'sha256': raw.sha256, 'demo': raw.demo,
                               'recording_id': record.recording_id, 'session_id': record.session_id, 'split': record.split})
            for label in record.labels:
                if label.end_s > raw.time_s[-1] + 1 / raw.sample_rate_hz + 1e-6:
                    raise ValueError(f'{record.recording_id}: 라벨 구간이 CSV보다 깁니다.')
            for sensor, signal in raw.signals.items():
                values = prepare_signal(signal, raw.time_s, raw.sample_rate_hz, config)
                for label in record.labels:
                    first = int(np.ceil(label.start_s * config.sample_rate_hz - 1e-9))
                    stop = min(len(values), int(np.floor(label.end_s * config.sample_rate_hz + 1e-9)))
                    for begin in range(first, stop - width + 1, stride):
                        block = values[begin:begin + width].copy()
                        block -= block.mean()
                        windows.append(block)
                        items.append({'recording_id': record.recording_id, 'session_id': record.session_id,
                                      'split': record.split, 'sensor': sensor, 'speed_kmh': label.speed_kmh,
                                      'rpm': label.rpm, 'surface': label.surface, 'label_source': label.source,
                                      'start_s': begin / config.sample_rate_hz,
                                      'end_s': (begin + width) / config.sample_rate_hz, 'source_sha256': raw.sha256})
    if not windows:
        raise ValueError('라벨 구간에 완전한 학습 윈도가 없습니다.')
    return WindowDataset(np.stack(windows), items, config, provenance)


def save_dataset(path, dataset):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    metadata = {'schema_version': 1, 'items': dataset.items, 'config': asdict(dataset.config), 'provenance': dataset.provenance}
    with path.open('xb') as output:
        np.savez_compressed(output, samples=dataset.samples, metadata=json.dumps(metadata, allow_nan=False))


def load_dataset(path):
    with np.load(path, allow_pickle=False) as data:
        metadata = json.loads(str(data['metadata']))
        samples = data['samples'].copy()
    if metadata.get('schema_version') != 1 or samples.ndim != 2 or len(samples) != len(metadata['items']) or not np.all(np.isfinite(samples)):
        raise ValueError('데이터셋 파일 형식이 맞지 않습니다.')
    config = DatasetConfig(**metadata['config'])
    if samples.shape[1] != round(config.window_s * config.sample_rate_hz):
        raise ValueError('윈도 길이가 설정과 다릅니다.')
    # Validate leakage even for an independently supplied dataset file.
    sessions, sources = {}, {}
    for item in metadata['items']:
        if item['split'] not in ('train', 'validation', 'test'):
            raise ValueError('잘못된 데이터 분할입니다.')
        for registry, key in ((sessions, item['session_id']), (sources, item['source_sha256'])):
            if registry.setdefault(key, item['split']) != item['split']:
                raise ValueError('학습/평가에 같은 세션 또는 원본이 섞여 있습니다.')
    return WindowDataset(samples, metadata['items'], config, metadata['provenance'])
