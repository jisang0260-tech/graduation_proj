from dataclasses import dataclass

import numpy as np

from .audio import HapticRenderer


@dataclass
class DecodedEventBank:
    waveforms: np.ndarray
    metadata: dict
    sample_rate_hz: int

    def select(self, sensor, event):
        return next((i for i, item in enumerate(self.metadata['templates'])
                     if item['sensor'] == sensor and item['event'] == event), None)


def decode_events(model, seed=0):
    """Synthesize a periodic waveform from each learned one-sided PSD."""
    config = model.config
    rate = config.sample_rate_hz
    trained_width = round(config.window_s * rate)
    width = max(8 * rate, trained_width)
    # Use an even width so DC and Nyquist are both real-only FFT bins.
    width += width % 2
    source_f = np.fft.rfftfreq(trained_width, 1 / rate)
    output_f = np.fft.rfftfreq(width, 1 / rate)
    active = (output_f >= config.low_hz) & (output_f <= config.high_hz)
    rng = np.random.default_rng(seed)
    waves = []
    for spectrum in model.power:
        power = np.interp(output_f, source_f, spectrum)
        power[~active] = 0
        magnitude = np.sqrt(power * rate * width / 2)
        phase = rng.uniform(0, 2 * np.pi, len(magnitude))
        bins = magnitude * np.exp(1j * phase)
        bins[0] = bins[-1] = 0
        wave = np.fft.irfft(bins, n=width)
        rms = np.sqrt(np.mean(wave ** 2))
        if rms > 0:
            wave *= np.sqrt(spectrum.sum() * rate / trained_width) / rms
        waves.append(wave)
    waveforms = np.stack(waves)
    metadata = dict(model.metadata, normalization_peak=max(float(np.max(np.abs(waveforms))), 1e-9))
    return DecodedEventBank(waveforms, metadata, rate)


def event_from_telemetry(sample):
    """Initial game-to-road condition mapping; thresholds are not fitted."""
    if sample is None or sample.rpm == 0:
        return None
    if sample.speed_kmh <= 1:
        return 'idle'
    if sample.brake >= 0.2:
        return 'braking'
    if abs(sample.steer) >= 0.18:
        return 'cornering'
    if sample.throttle >= 0.55:
        return 'acceleration'
    return 'straight'


class EventRenderer(HapticRenderer):
    def condition_for_telemetry(self, sample):
        return event_from_telemetry(sample)
