from pathlib import Path
import wave

import numpy as np

from .schema import finite_number


class HapticRenderer:
    """Loop measured clips at their recorded time scale; crossfade profile changes."""

    def __init__(self, bank, sensors=('sensor1',), sample_rate=48000, gain=0.1, peak_limit=0.25, fade_ms=20):
        if sample_rate < 8000 or not sensors:
            raise ValueError('오디오 샘플링 주파수와 출력 센서를 확인하세요.')
        for name, value in (('gain', gain), ('peak_limit', peak_limit), ('fade_ms', fade_ms)):
            finite_number(value, name, 0)
        if gain > 1 or not 0 < peak_limit <= 1 or fade_ms > 500:
            raise ValueError('오디오 gain/peak_limit/fade_ms 범위를 확인하세요.')
        available = {item['sensor'] for item in bank.metadata['templates']}
        if any(sensor not in available for sensor in sensors):
            raise ValueError(f'학습된 센서를 선택하세요: {sorted(available)}')
        self.bank, self.sensors, self.sample_rate = bank, tuple(sensors), int(sample_rate)
        self.gain, self.peak_limit = float(gain), float(peak_limit)
        self.fade_frames = max(1, round(fade_ms * sample_rate / 1000))
        self.positions = [0.0] * len(sensors)
        self.weights = [{} for _ in self.sensors]
        self.targets = [{} for _ in self.sensors]
        self.fade_remaining = [0] * len(self.sensors)
        self.clips = bank.waveforms.astype(np.float64) / bank.metadata['normalization_peak']
        self.clips -= self.clips.mean(axis=1, keepdims=True)
        taper = min(round(bank.sample_rate_hz * 0.005), self.clips.shape[1] // 4)
        if taper > 1:
            ramp = np.sin(np.linspace(0, np.pi / 2, taper)) ** 2
            self.clips[:, :taper] *= ramp
            self.clips[:, -taper:] *= ramp[::-1]
        self.clips -= self.clips.mean(axis=1, keepdims=True)

    def _sample(self, index, positions):
        clip = self.clips[index]
        before = np.floor(positions).astype(np.int64) % len(clip)
        fraction = positions - np.floor(positions)
        return clip[before] * (1 - fraction) + clip[(before + 1) % len(clip)] * fraction

    def render(self, speed_kmh, frames):
        if not isinstance(frames, int) or frames < 1:
            raise ValueError('오디오 블록 길이는 양의 정수여야 합니다.')
        output = np.zeros((frames, len(self.sensors)), dtype=np.float64)
        steps = np.arange(1, frames + 1)
        step_size = self.bank.sample_rate_hz / self.sample_rate
        for channel, sensor in enumerate(self.sensors):
            target = self.bank.blend(sensor, speed_kmh) if speed_kmh is not None else {}
            if target != self.targets[channel]:
                self.targets[channel] = target
                self.fade_remaining[channel] = self.fade_frames

            positions = (self.positions[channel] + (steps - 1) * step_size) % self.clips.shape[1]
            remaining = self.fade_remaining[channel]
            if remaining:
                # Continue from the last rendered mix even if speed changed mid-fade.
                alpha = np.minimum(1, steps / remaining)
                previous = self.weights[channel]
                updated = {}
                for index in previous.keys() | target.keys():
                    start = previous.get(index, 0.0)
                    end = target.get(index, 0.0)
                    weight = start * (1 - alpha) + end * alpha
                    output[:, channel] += self._sample(index, positions) * weight
                    if weight[-1] > 0:
                        updated[index] = weight[-1]
                self.weights[channel] = updated
                self.fade_remaining[channel] = max(0, remaining - frames)
            else:
                for index, weight in target.items():
                    output[:, channel] += self._sample(index, positions) * weight
            self.positions[channel] = (positions[-1] + step_size) % self.clips.shape[1]
        return np.clip(output * self.gain, -self.peak_limit, self.peak_limit).astype(np.float32)


class WavSink:
    def __init__(self, path, sample_rate, channels):
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        self.file = path.open('xb')
        self.writer = wave.open(self.file, 'wb')
        self.writer.setnchannels(channels)
        self.writer.setsampwidth(2)
        self.writer.setframerate(sample_rate)
        self.channels = channels

    def write(self, samples):
        samples = np.asarray(samples)
        if samples.ndim != 2 or samples.shape[1] != self.channels or not np.all(np.isfinite(samples)):
            raise ValueError('오디오 블록 형식이 잘못됐습니다.')
        self.writer.writeframesraw((np.clip(samples, -1, 1) * 32767).round().astype('<i2').tobytes())

    def close(self):
        try:
            self.writer.close()
        finally:
            self.file.close()


class NullSink:
    def write(self, samples):
        pass

    def close(self):
        pass


class DeviceSink:
    def __init__(self, device, sample_rate, channels):
        if device is None:
            raise ValueError('실제 출력은 --audio-device로 장치를 명시해야 합니다.')
        try:
            import sounddevice as sd
        except ImportError as error:
            raise RuntimeError('실제 오디오 출력에는 pip install ".[audio]"가 필요합니다.') from error
        sd.check_output_settings(device=device, channels=channels, dtype='float32', samplerate=sample_rate)
        self.stream = sd.OutputStream(device=device, samplerate=sample_rate, channels=channels, dtype='float32')
        self.stream.start()

    def write(self, samples):
        self.stream.write(samples)

    def close(self):
        try:
            self.stream.stop()
        finally:
            self.stream.close()
