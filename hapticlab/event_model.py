from dataclasses import asdict, dataclass
import json
from pathlib import Path

import numpy as np

from .event_data import BOARD_SENSORS, EVENTS
from .schema import DatasetConfig


MODEL_KIND = 'event_conditioned_spectral_model'


@dataclass
class EventModel:
    power: np.ndarray
    metadata: dict

    @property
    def config(self):
        return DatasetConfig(**self.metadata['config'])


def fit_event_model(windows, config, provenance):
    train = [window for window in windows if window.split == 'train']
    if not train:
        raise ValueError('동작 모델 학습에 사용할 train 구간이 없습니다.')
    sources = {window.source_sha256 for window in train}
    recordings = {window.recording_id for window in train}
    if any(window.split != 'train' and
           (window.source_sha256 in sources or window.recording_id in recordings) for window in windows):
        raise ValueError('동작 모델의 학습 및 평가 기록이 겹칩니다.')
    groups = sorted({(window.sensor, window.event) for window in train})
    spectra, templates = [], []
    for sensor, event in groups:
        group = [window for window in train if (window.sensor, window.event) == (sensor, event)]
        group_ids = sorted({window.recording_id for window in group})
        # Fit the expected spectrum for each condition, weighting recordings equally.
        recording_means = [np.mean([window.power for window in group if window.recording_id == name], axis=0)
                           for name in group_ids]
        spectra.append(np.mean(recording_means, axis=0))
        templates.append({'sensor': sensor, 'event': event, 'window_count': len(group),
                          'recording_ids': group_ids})
    model = EventModel(np.stack(spectra), {
        'schema_version': 1, 'kind': MODEL_KIND, 'config': asdict(config),
        'conditioner_fields': ['event'], 'templates': templates,
        'train_windows': len(train), 'training_recordings': sorted(recordings),
        'sources': provenance,
    })
    model.metadata['validation'] = evaluate_events(model, windows)
    return model


def evaluate_events(model, windows):
    width = round(model.config.window_s * model.config.sample_rate_hz)
    df = model.config.sample_rate_hz / width
    lookup = {(item['sensor'], item['event']): spectrum
              for item, spectrum in zip(model.metadata['templates'], model.power)}
    errors = []
    validation = [window for window in windows if window.split == 'validation']
    for window in validation:
        predicted = lookup.get((window.sensor, window.event))
        if predicted is None:
            continue
        target_rms = np.sqrt(df * window.power.sum())
        predicted_rms = np.sqrt(df * predicted.sum())
        errors.append(abs(predicted_rms - target_rms))
    return {
        'scope': 'held-out recording; not an independent driver, road, or game validation',
        'recordings': sorted({window.recording_id for window in validation}),
        'windows': len(validation), 'evaluated_windows': len(errors),
        'unsupported_windows': len(validation) - len(errors),
        'rms_mae_adc': float(np.mean(errors)) if errors else None,
    }


def save_event_model(path, model):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('xb') as output:
        try:
            np.savez_compressed(output, power=model.power, metadata=json.dumps(model.metadata, allow_nan=False))
        except Exception:
            output.close()
            path.unlink()
            raise


def load_event_model(path):
    with np.load(path, allow_pickle=False) as data:
        power = data['power'].copy()
        metadata = json.loads(str(data['metadata']))
    model = EventModel(power, metadata)
    config = model.config
    expected_bins = round(config.window_s * config.sample_rate_hz) // 2 + 1
    templates = metadata['templates']
    keys = [(item['sensor'], item['event']) for item in templates]
    sensors = {name for board in BOARD_SENSORS.values() for name in board}
    if (metadata.get('schema_version') != 1 or metadata.get('kind') != MODEL_KIND or
            not keys or len(set(keys)) != len(keys) or power.shape != (len(keys), expected_bins) or
            power.dtype.kind != 'f' or not np.all(np.isfinite(power)) or np.any(power < 0) or
            any(sensor not in sensors or event not in EVENTS for sensor, event in keys)):
        raise ValueError('지원하지 않거나 손상된 동작 스펙트럼 모델입니다.')
    return model
