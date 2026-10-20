from dataclasses import asdict, dataclass
import json
from pathlib import Path

import numpy as np

from .features import FEATURE_NAMES, vibration_features
from .schema import DatasetConfig, finite_number


@dataclass
class TemplateBank:
    waveforms: np.ndarray
    metadata: dict

    @property
    def sample_rate_hz(self):
        return self.metadata['config']['sample_rate_hz']

    def select(self, sensor, speed_kmh, max_distance_kmh=5.0):
        speed_kmh = finite_number(speed_kmh, 'speed_kmh', 0)
        finite_number(max_distance_kmh, 'max_distance_kmh', 0)
        candidates = [(i, item) for i, item in enumerate(self.metadata['templates']) if item['sensor'] == sensor]
        if not candidates:
            raise ValueError(f'학습된 센서가 없습니다: {sensor}')
        minimum = min(item['speed_kmh'] for _, item in candidates)
        maximum = max(item['speed_kmh'] for _, item in candidates)
        if not minimum <= speed_kmh <= maximum:
            return None
        index, item = min(candidates, key=lambda pair: (abs(pair[1]['speed_kmh'] - speed_kmh), pair[1]['speed_kmh']))
        return index if abs(item['speed_kmh'] - speed_kmh) <= max_distance_kmh else None


def fit_bank(dataset):
    train = [i for i, item in enumerate(dataset.items) if item['split'] == 'train']
    if not train:
        raise ValueError('학습용(train) 윈도가 없습니다.')
    sessions = {dataset.items[i]['session_id'] for i in train}
    sources = {dataset.items[i]['source_sha256'] for i in train}
    if any(item['split'] != 'train' and (item['session_id'] in sessions or item['source_sha256'] in sources)
           for item in dataset.items):
        raise ValueError('학습/평가 세션 또는 원본이 겹칩니다.')
    features = np.stack([vibration_features(dataset.samples[i], dataset.config.sample_rate_hz) for i in train])
    scale = np.maximum(features.std(axis=0), 1e-9)
    groups = sorted({(dataset.items[i]['sensor'], dataset.items[i]['speed_kmh']) for i in train})
    waves, templates = [], []
    for sensor, speed in groups:
        positions = [p for p, i in enumerate(train) if dataset.items[i]['sensor'] == sensor and dataset.items[i]['speed_kmh'] == speed]
        group_features = features[positions]
        center = group_features.mean(axis=0)
        selected = positions[int(np.argmin(np.sum(((group_features - center) / scale) ** 2, axis=1)))]
        index = train[selected]
        waves.append(dataset.samples[index].copy())
        templates.append({'sensor': sensor, 'speed_kmh': speed, 'window_count': len(positions),
                          'representative': dataset.items[index], 'mean_features': center.tolist()})
    metadata = {'schema_version': 1, 'kind': 'speed_conditioned_measured_template_bank',
                'conditioner_fields': ['speed_kmh'],
                'config': asdict(dataset.config), 'feature_names': list(FEATURE_NAMES), 'templates': templates,
                'training_sessions': sorted(sessions), 'training_sources': sorted(sources),
                'normalization_peak': max(float(np.max(np.abs(dataset.samples[train]))), 1e-9),
                'note': 'Measured-window retrieval baseline; no high-speed extrapolation or generative-model claim.'}
    return TemplateBank(np.stack(waves), metadata)


def save_bank(path, bank):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('xb') as output:
        np.savez_compressed(output, waveforms=bank.waveforms, metadata=json.dumps(bank.metadata, allow_nan=False))


def load_bank(path):
    with np.load(path, allow_pickle=False) as data:
        waves = data['waveforms'].copy()
        metadata = json.loads(str(data['metadata']))
    config = DatasetConfig(**metadata['config'])
    if (metadata.get('schema_version') != 1 or metadata.get('kind') != 'speed_conditioned_measured_template_bank' or
            waves.ndim != 2 or len(waves) != len(metadata['templates']) or not len(waves) or
            waves.shape[1] != round(config.window_s * config.sample_rate_hz) or not np.all(np.isfinite(waves))):
        raise ValueError('지원하지 않거나 손상된 파형 모델입니다.')
    finite_number(metadata['normalization_peak'], 'normalization_peak', 1e-12)
    for item in metadata['templates']:
        finite_number(item['speed_kmh'], 'speed_kmh', 0)
    return TemplateBank(waves, metadata)


def evaluate_bank(bank, dataset, split='validation'):
    if split not in ('validation', 'test'):
        raise ValueError('평가는 validation 또는 test만 허용합니다.')
    if bank.metadata['config'] != asdict(dataset.config):
        raise ValueError('모델과 평가 데이터의 전처리 설정이 다릅니다.')
    indices = [i for i, item in enumerate(dataset.items) if item['split'] == split]
    if not indices:
        raise ValueError(f'{split} 세션이 없습니다. 학습 데이터로 대신 평가하지 않습니다.')
    errors, unsupported = [], 0
    for i in indices:
        item = dataset.items[i]
        if item['session_id'] in bank.metadata['training_sessions'] or item['source_sha256'] in bank.metadata['training_sources']:
            raise ValueError('평가 데이터가 학습 원본/세션과 겹칩니다.')
        index = bank.select(item['sensor'], item['speed_kmh'])
        if index is None:
            unsupported += 1
            continue
        actual = vibration_features(dataset.samples[i], dataset.config.sample_rate_hz)
        predicted = vibration_features(bank.waveforms[index], bank.sample_rate_hz)
        errors.append(np.abs(actual - predicted))
    mean = np.mean(errors, axis=0) if errors else None
    return {'split': split, 'total_windows': len(indices), 'evaluated_windows': len(errors),
            'unsupported_speed_windows': unsupported,
            'feature_mae': dict(zip(FEATURE_NAMES, mean.tolist())) if mean is not None else None,
            'limits': 'Held-out vibration-feature error only; not subjective haptic fidelity or synchronized waveform accuracy.'}
