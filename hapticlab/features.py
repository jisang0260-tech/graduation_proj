import numpy as np


FEATURE_NAMES = ('rms', 'std', 'peak', 'crest_factor', 'dominant_hz', 'spectral_centroid_hz',
                 'power_10_40', 'power_40_80', 'power_80_160', 'power_160_300')


def vibration_features(samples, sample_rate_hz):
    x = np.asarray(samples, dtype=np.float64)
    if x.ndim != 1 or len(x) < 2 or not np.all(np.isfinite(x)):
        raise ValueError('특징 계산에는 유효한 1차원 파형이 필요합니다.')
    x = x - x.mean()
    rms = float(np.sqrt(np.mean(x * x)))
    peak = float(np.max(np.abs(x)))
    power = np.abs(np.fft.rfft(x * np.hanning(len(x)))) ** 2
    freq = np.fft.rfftfreq(len(x), 1 / sample_rate_hz)
    total = power.sum()
    dominant = float(freq[np.argmax(power)]) if total > 1e-20 else 0.0
    centroid = float(np.sum(freq * power) / total) if total > 1e-20 else 0.0
    bands = [float(power[(freq >= low) & (freq < high)].sum() / total) if total > 1e-20 else 0.0
             for low, high in ((10, 40), (40, 80), (80, 160), (160, 300))]
    return np.array([rms, x.std(), peak, peak / rms if rms > 1e-12 else 0,
                     dominant, centroid, *bands], dtype=np.float64)
