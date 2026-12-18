import csv
from dataclasses import dataclass
import json
import math
from pathlib import Path
import socket
import struct
import time
import wave

import numpy as np

from .schema import finite_number
from .telemetry import (
    FH5_DASH,
    FH5_DASH_OFFSET,
    FH5_PACKET_SIZE,
    FH5_SLED,
    parse_fh5_frame,
)


LOOKUP_SENSORS = ('handle_left', 'handle_right', 'seat')
DEFAULT_HIGHPASS_HZ = {
    'handle_left': 20.0,
    'handle_right': 20.0,
    'seat': 5.0,
}


@dataclass(frozen=True)
class LookupBin:
    lower_kmh: int
    upper_kmh: int
    name: str
    recording: str
    window_id: str
    confidence: str


@dataclass
class LookupClipsBank:
    bins: tuple
    clips: dict  # sensor -> ndarray (num_bins, sample_rate) float64 in [-1, 1]
    sample_rate_hz: int

    def select_index(self, speed_kmh, clamp_high_speed=False):
        if speed_kmh is None or not math.isfinite(speed_kmh) or speed_kmh < 0:
            return None
        for idx, item in enumerate(self.bins):
            if item.lower_kmh <= speed_kmh < item.upper_kmh:
                return idx
        if clamp_high_speed and self.bins and speed_kmh >= self.bins[-1].upper_kmh:
            return len(self.bins) - 1
        return None


def _read_mono_wav(path, expected_rate=48000):
    with wave.open(str(path), 'rb') as source:
        nframes = source.getnframes()
        if (source.getnchannels() != 1 or source.getsampwidth() != 2 or
                source.getframerate() != expected_rate or nframes < expected_rate):
            raise ValueError(f'48 kHz 16비트 모노 WAV(1초 이상)가 필요합니다: {path}')
        raw = source.readframes(nframes)
    return np.frombuffer(raw, dtype='<i2').astype(np.float64) / 32767.0


def load_lookup_clips(clips_dir, sample_rate_hz=48000):
    root = Path(clips_dir)
    manifest_path = root / 'clips.tsv'
    if not manifest_path.is_file():
        raise ValueError(f'룩업 테이블 clips.tsv를 찾을 수 없습니다: {manifest_path}')

    bins = []
    previous_upper = 0
    per_sensor = {sensor: [] for sensor in LOOKUP_SENSORS}
    for line in manifest_path.read_text(encoding='utf-8').splitlines():
        if not line.strip():
            continue
        fields = line.split('\t')
        if len(fields) != 9 or fields[2] != Path(fields[2]).name:
            raise ValueError('clips.tsv 형식이 올바르지 않습니다.')
        lower, upper = int(fields[0]), int(fields[1])
        if lower < previous_upper or upper <= lower:
            raise ValueError(f'속도 구간 순서가 올바르지 않습니다: {lower}-{upper}')
        name = fields[2]
        bins.append(LookupBin(lower, upper, name, fields[3], fields[4], fields[8]))
        for sensor in LOOKUP_SENSORS:
            wav_path = root / f'{sensor}_{name}.wav'
            if not wav_path.is_file():
                raise ValueError(f'측정 WAV 클립이 없습니다: {wav_path}')
            per_sensor[sensor].append(_read_mono_wav(wav_path, sample_rate_hz))
        previous_upper = upper

    if not bins:
        raise ValueError('재생할 측정 클립이 없습니다.')
    clips = {sensor: np.stack(waves) for sensor, waves in per_sensor.items()}
    return LookupClipsBank(tuple(bins), clips, sample_rate_hz)


def _highpass_clip(wave_1d, sample_rate, cutoff_hz):
    if cutoff_hz <= 0:
        return wave_1d - np.mean(wave_1d)
    centered = wave_1d - np.mean(wave_1d)
    spec = np.fft.rfft(centered)
    freqs = np.fft.rfftfreq(len(centered), 1.0 / sample_rate)
    # Smooth raised-cosine roll-off around cutoff_hz to avoid ringing.
    low = cutoff_hz * 0.75
    high = cutoff_hz * 1.25
    gain = np.where(
        freqs <= low,
        0.0,
        np.where(
            freqs >= high,
            1.0,
            0.5 * (1.0 - np.cos(np.pi * (freqs - low) / max(high - low, 1e-6))),
        ),
    )
    return np.fft.irfft(spec * gain, n=len(centered))


def _preprocess_sensor_clips(clips_2d, sample_rate, highpass_hz, target_rms, monotonic_speed):
    processed = np.array([_highpass_clip(row, sample_rate, highpass_hz) for row in clips_2d], dtype=np.float64)
    rms_values = np.sqrt(np.mean(processed ** 2, axis=1))
    if monotonic_speed and len(rms_values) > 1:
        # Preserve each bin's measured spectral texture while preventing speed-inversion dips
        # (e.g. measured 45-50 km/h bin recorded on smoother pavement than 35-40 km/h).
        target_curve = np.maximum.accumulate(rms_values)
        for i in range(len(rms_values)):
            if rms_values[i] > 1e-9 and target_curve[i] > rms_values[i]:
                processed[i] *= target_curve[i] / rms_values[i]
        rms_values = np.sqrt(np.mean(processed ** 2, axis=1))
    ref_rms = float(np.max(rms_values))
    if target_rms > 0 and ref_rms > 1e-9:
        processed *= target_rms / ref_rms
    return processed


class LookupSurfaceRenderer:
    """Stream real measured speed-lookup clips modulated by live FH5 road/surface telemetry."""

    def __init__(
        self,
        bank,
        sensors=('seat',),
        gain=1.0,
        peak_limit=0.85,
        fade_ms=50.0,
        loop_overlap_ms=20.0,
        surface_strength=0.85,
        clamp_high_speed=False,
        target_rms=0.20,
        highpass_hz=None,
        monotonic_speed=True,
        soft_limit=True,
    ):
        if not sensors or any(sensor not in LOOKUP_SENSORS for sensor in sensors):
            raise ValueError(f'지원 센서를 선택하세요: {LOOKUP_SENSORS}')
        if highpass_hz is None:
            sensor_highpass = {s: DEFAULT_HIGHPASS_HZ[s] for s in sensors}
        elif isinstance(highpass_hz, dict):
            sensor_highpass = {}
            for s in sensors:
                val = highpass_hz.get(s, DEFAULT_HIGHPASS_HZ[s])
                finite_number(val, f'highpass_hz[{s}]', 0)
                sensor_highpass[s] = float(val)
        else:
            finite_number(highpass_hz, 'highpass_hz', 0)
            sensor_highpass = {s: float(highpass_hz) for s in sensors}
        for name, value in (
            ('gain', gain),
            ('peak_limit', peak_limit),
            ('fade_ms', fade_ms),
            ('loop_overlap_ms', loop_overlap_ms),
            ('surface_strength', surface_strength),
            ('target_rms', target_rms),
        ):
            finite_number(value, name, 0)
        if not 0 < peak_limit <= 1:
            raise ValueError('peak_limit은 (0, 1] 범위여야 합니다.')
        self.bank = bank
        self.sensors = tuple(sensors)
        self.sample_rate = bank.sample_rate_hz
        self.gain = float(gain)
        self.peak_limit = float(peak_limit)
        self.surface_strength = float(surface_strength)
        self.clamp_high_speed = bool(clamp_high_speed)
        self.soft_limit = bool(soft_limit)
        self.fade_frames = max(1, round(fade_ms * self.sample_rate / 1000.0))
        self.loop_overlap = max(2, round(loop_overlap_ms * self.sample_rate / 1000.0))
        self._clips = {
            sensor: _preprocess_sensor_clips(
                bank.clips[sensor],
                self.sample_rate,
                highpass_hz=sensor_highpass[sensor],
                target_rms=target_rms,
                monotonic_speed=monotonic_speed,
            )
            for sensor in self.sensors
        }

        n_bins = len(bank.bins)
        self._gains = np.zeros(n_bins, dtype=np.float64)
        self._from = np.zeros(n_bins, dtype=np.float64)
        self._target_bin = -1
        self._fade_pos = self.fade_frames
        self._position = self.loop_overlap

        self._prev_ts = None
        self._prev_susp = None
        self._smooth_mult = np.ones(len(self.sensors), dtype=np.float64)
        self._kerb_phase = np.zeros(len(self.sensors), dtype=np.float64)

    @staticmethod
    def _surface_material_score(rumble_value):
        val = abs(rumble_value)
        if val >= 0.30:
            return 1.0   # Rough off-road / heavy gravel (FH5 0.6 tier)
        if val >= 0.05:
            return 0.45  # Dirt / unpaved road (FH5 0.12 tier)
        return 0.0       # Smooth asphalt (FH5 0.0 tier)

    def _channel_excitation(self, sample, bin_idx=None):
        # Compute per-wheel suspension velocity (m/s) when consecutive FH5 frames exist.
        susp_vel = [0.0, 0.0, 0.0, 0.0]
        if self._prev_ts is not None and self._prev_susp is not None:
            dt_ms = (sample.timestamp_ms - self._prev_ts) & 0xFFFFFFFF
            if 1 <= dt_ms <= 250:
                dt_s = dt_ms / 1000.0
                susp_vel = [abs(cur - prev) / dt_s for cur, prev in zip(sample.susp_m, self._prev_susp)]
        self._prev_ts = sample.timestamp_ms
        self._prev_susp = sample.susp_m

        # Speed gate prevents static off-road SurfaceRumble=0.12 from shaking while stopped.
        move_gate = min(1.0, max(0.0, (sample.speed_kmh - 1.5) / 8.5))
        max_upper = float(self.bank.bins[-1].upper_kmh)
        if bin_idx is not None and 0 <= bin_idx < len(self.bank.bins) and sample.speed_kmh >= 5.0 and sample.speed_kmh < max_upper:
            bin_mid = 0.5 * (self.bank.bins[bin_idx].lower_kmh + self.bank.bins[bin_idx].upper_kmh)
            speed_scale = min(1.10, max(0.90, math.sqrt(sample.speed_kmh / max(bin_mid, 1e-6))))
        elif self.clamp_high_speed and sample.speed_kmh >= max_upper:
            speed_scale = min(1.96, math.sqrt(sample.speed_kmh / max(max_upper, 1e-6)))
        else:
            speed_scale = 1.0

        wheel_excite = []
        for i in range(4):
            mat_score = self._surface_material_score(sample.surface_rumble[i])
            susp_score = math.tanh(susp_vel[i] / 0.35)
            wheel_excite.append(move_gate * min(1.0, 0.55 * mat_score + 0.65 * susp_score))

        # 4-wheel -> 3-sensor spatial mapping: FL->handle_left, FR->handle_right, RL/RR+AccelY->seat.
        accel_score = move_gate * math.tanh(abs(sample.accel_y) / 10.0)
        per_sensor_excite = {
            'handle_left': wheel_excite[0],
            'handle_right': wheel_excite[1],
            'seat': min(1.0, 0.5 * (wheel_excite[2] + wheel_excite[3]) + 0.45 * accel_score),
        }
        per_sensor_kerb = {
            'handle_left': int(sample.rumble_strip[0] != 0),
            'handle_right': int(sample.rumble_strip[1] != 0),
            'seat': int(sample.rumble_strip[2] != 0 or sample.rumble_strip[3] != 0),
        }
        return (
            [round(speed_scale * (1.0 + self.surface_strength * per_sensor_excite[s]), 4) for s in self.sensors],
            [per_sensor_kerb[s] for s in self.sensors],
        )

    def condition_for_telemetry(self, sample):
        if sample is None:
            self._prev_ts = None
            self._prev_susp = None
            return None
        bin_idx = self.bank.select_index(sample.speed_kmh, self.clamp_high_speed)
        multipliers, kerbs = self._channel_excitation(sample, bin_idx)
        if bin_idx is None:
            return {
                'bin_index': -1,
                'bin': None,
                'speed_kmh': sample.speed_kmh,
                'speed_mps': sample.speed_mps,
                'surface_gain': multipliers,
                'kerb': kerbs,
            }
        return {
            'bin_index': bin_idx,
            'bin': self.bank.bins[bin_idx].name,
            'speed_kmh': sample.speed_kmh,
            'speed_mps': sample.speed_mps,
            'surface_gain': multipliers,
            'kerb': kerbs,
        }

    def render(self, condition, frames):
        if not isinstance(frames, int) or frames < 1:
            raise ValueError('오디오 블록 길이는 양의 정수여야 합니다.')
        next_bin = condition['bin_index'] if condition is not None else -1
        if next_bin != self._target_bin:
            self._from[:] = self._gains
            self._target_bin = next_bin
            self._fade_pos = 0

        rate = self.sample_rate
        clip_len = self._clips[self.sensors[0]].shape[1]
        overlap = self.loop_overlap
        period = clip_len - overlap
        idx_arr = np.arange(frames, dtype=np.int64)
        positions = overlap + ((self._position - overlap) + idx_arr) % period
        self._position = int(overlap + ((self._position - overlap) + frames) % period)

        # Compute smooth bin crossfade weights across the block.
        n_bins = len(self.bank.bins)
        weights = np.empty((frames, n_bins), dtype=np.float64)
        if self._fade_pos < self.fade_frames:
            steps = np.minimum(self.fade_frames, self._fade_pos + idx_arr + 1)
            prog = (steps / float(self.fade_frames))[:, None]
            target_vec = np.zeros((1, n_bins), dtype=np.float64)
            if self._target_bin >= 0:
                target_vec[0, self._target_bin] = 1.0
            weights = (1.0 - prog) * self._from[None, :] + prog * target_vec
            self._fade_pos = int(steps[-1])
            self._gains[:] = weights[-1]
        else:
            weights[:] = self._gains[None, :]

        # Loop-overlap blend near the tail of the 1s clip for click-free looping.
        head = positions - period
        in_overlap = head >= 0
        mix = np.where(in_overlap, head / float(overlap - 1), 0.0)
        head_idx = np.where(in_overlap, head, 0)

        target_mult = (np.asarray(condition['surface_gain'], dtype=np.float64)
                       if condition is not None and next_bin >= 0
                       else np.ones(len(self.sensors), dtype=np.float64))
        kerb_flags = (condition['kerb'] if condition is not None and next_bin >= 0
                      else [0] * len(self.sensors))
        speed_mps = float(condition['speed_mps']) if condition is not None else 0.0

        active_bins = np.flatnonzero(np.any(weights > 0, axis=0))
        output = np.zeros((frames, len(self.sensors)), dtype=np.float64)
        ramp = (idx_arr + 1) / float(frames)

        for ch, sensor in enumerate(self.sensors):
            clips = self._clips[sensor]
            if len(active_bins):
                sig = np.zeros(frames, dtype=np.float64)
                for b in active_bins:
                    wave_b = clips[b]
                    sample_val = wave_b[positions]
                    if np.any(in_overlap):
                        sample_val = np.where(in_overlap, sample_val * (1.0 - mix) + wave_b[head_idx] * mix, sample_val)
                    sig += weights[:, b] * sample_val
            else:
                sig = np.zeros(frames, dtype=np.float64)

            mult_curve = self._smooth_mult[ch] * (1.0 - ramp) + target_mult[ch] * ramp
            self._smooth_mult[ch] = float(target_mult[ch])
            sig = sig * mult_curve * self.gain

            # Optional speed-proportional kerb pulse when wheel is on a rumble strip.
            if kerb_flags[ch] and abs(speed_mps) > 1.0:
                kerb_hz = min(55.0, max(12.0, abs(speed_mps) / 0.35))
                phases = self._kerb_phase[ch] + 2.0 * np.pi * kerb_hz * (idx_arr + 1) / rate
                self._kerb_phase[ch] = float(phases[-1] % (2.0 * np.pi))
                sig += (0.12 * self.gain) * np.sin(phases)

            output[:, ch] = sig

        if self.soft_limit:
            output = self.peak_limit * np.tanh(output / self.peak_limit)
        return np.clip(output, -self.peak_limit, self.peak_limit).astype(np.float32)


def _extract_packets_from_pcap(path):
    raw = Path(path).read_bytes()
    if len(raw) < 24:
        raise ValueError(f'잘못된 PCAP 파일입니다: {path}')
    magic = raw[:4]
    if magic in (b'\xd4\xc3\xb2\xa1', b'\x4d\x3c\xb2\xa1'):
        endian = '<'
    elif magic in (b'\xa1\xb2\xc3\xd4', b'\xa1\xb2\x3c\x4d'):
        endian = '>'
    else:
        raise ValueError(f'지원하지 않는 PCAP 헤더입니다: {path}')
    offset = 24
    packets = []
    while offset + 16 <= len(raw):
        _, _, incl_len, _ = struct.unpack_from(endian + 'IIII', raw, offset)
        offset += 16
        frame = raw[offset:offset + incl_len]
        offset += incl_len
        payload = None
        for hdr in (42, 32, 44):
            if len(frame) - hdr == FH5_PACKET_SIZE:
                payload = frame[hdr:]
                break
        if payload is None and len(frame) >= FH5_PACKET_SIZE:
            payload = frame[-FH5_PACKET_SIZE:]
        if payload is not None and len(payload) == FH5_PACKET_SIZE:
            try:
                parse_fh5_frame(payload)
                packets.append(payload)
            except ValueError:
                continue
    return packets


def _extract_packets_from_bin(path):
    raw = Path(path).read_bytes()
    if len(raw) < FH5_PACKET_SIZE or len(raw) % FH5_PACKET_SIZE != 0:
        raise ValueError(f'324바이트 배수의 FH5 BIN 파일이 아닙니다: {path}')
    return [raw[i:i + FH5_PACKET_SIZE] for i in range(0, len(raw), FH5_PACKET_SIZE)]


def _extract_packets_from_csv(path):
    def get_float(row, *names, default=0.0):
        for name in names:
            if name in row and row[name] != '':
                return float(row[name])
        return default

    def get_int(row, *names, default=0):
        for name in names:
            if name in row and row[name] != '':
                text = str(row[name]).strip().lower()
                if text == 'true':
                    return 1
                if text == 'false':
                    return 0
                return int(round(float(text)))
        return default

    packets = []
    with Path(path).open(encoding='utf-8-sig', newline='') as stream:
        for row in csv.DictReader(stream):
            packet = bytearray(FH5_PACKET_SIZE)
            is_on = get_int(row, 'is_race_on', 'IsRaceOn', default=1)
            ts_ms = get_int(row, 'timestamp_ms', 'TimestampMS', default=0) & 0xFFFFFFFF
            max_rpm = get_float(row, 'engine_max_rpm', 'EngineMaxRpm', default=8000.0)
            idle_rpm = get_float(row, 'engine_idle_rpm', 'EngineIdleRpm', default=900.0)
            rpm = get_float(row, 'rpm', 'CurrentEngineRpm', default=1000.0)
            speed_mps = get_float(row, 'speed_mps', 'Speed', default=0.0)
            if speed_mps == 0.0 and 'speed_kmh' in row and row['speed_kmh'] != '':
                speed_mps = float(row['speed_kmh']) / 3.6
            FH5_SLED.pack_into(
                packet, 0,
                is_on, ts_ms, max_rpm, idle_rpm, rpm,
                get_float(row, 'accel_x', 'AccelerationX'),
                get_float(row, 'accel_y', 'AccelerationY'),
                get_float(row, 'accel_z', 'AccelerationZ'),
                get_float(row, 'vel_x', 'VelocityX'),
                get_float(row, 'vel_y', 'VelocityY'),
                get_float(row, 'vel_z', 'VelocityZ'),
                get_float(row, 'ang_vel_x', 'AngularVelocityX'),
                get_float(row, 'ang_vel_y', 'AngularVelocityY'),
                get_float(row, 'ang_vel_z', 'AngularVelocityZ'),
                get_float(row, 'yaw', 'Yaw'),
                get_float(row, 'pitch', 'Pitch'),
                get_float(row, 'roll', 'Roll'),
                get_float(row, 'norm_susp_fl', 'NormalizedSuspensionTravelFrontLeft'),
                get_float(row, 'norm_susp_fr', 'NormalizedSuspensionTravelFrontRight'),
                get_float(row, 'norm_susp_rl', 'NormalizedSuspensionTravelRearLeft'),
                get_float(row, 'norm_susp_rr', 'NormalizedSuspensionTravelRearRight'),
                get_float(row, 'tire_slip_ratio_fl', 'TireSlipRatioFrontLeft'),
                get_float(row, 'tire_slip_ratio_fr', 'TireSlipRatioFrontRight'),
                get_float(row, 'tire_slip_ratio_rl', 'TireSlipRatioRearLeft'),
                get_float(row, 'tire_slip_ratio_rr', 'TireSlipRatioRearRight'),
                get_float(row, 'wheel_rot_fl', 'WheelRotationSpeedFrontLeft'),
                get_float(row, 'wheel_rot_fr', 'WheelRotationSpeedFrontRight'),
                get_float(row, 'wheel_rot_rl', 'WheelRotationSpeedRearLeft'),
                get_float(row, 'wheel_rot_rr', 'WheelRotationSpeedRearRight'),
                get_int(row, 'rumble_strip_fl', 'WheelOnRumbleStripFrontLeft'),
                get_int(row, 'rumble_strip_fr', 'WheelOnRumbleStripFrontRight'),
                get_int(row, 'rumble_strip_rl', 'WheelOnRumbleStripRearLeft'),
                get_int(row, 'rumble_strip_rr', 'WheelOnRumbleStripRearRight'),
                get_float(row, 'puddle_fl', 'WheelInPuddleDepthFrontLeft'),
                get_float(row, 'puddle_fr', 'WheelInPuddleDepthFrontRight'),
                get_float(row, 'puddle_rl', 'WheelInPuddleDepthRearLeft'),
                get_float(row, 'puddle_rr', 'WheelInPuddleDepthRearRight'),
                get_float(row, 'surface_rumble_fl', 'SurfaceRumbleFrontLeft'),
                get_float(row, 'surface_rumble_fr', 'SurfaceRumbleFrontRight'),
                get_float(row, 'surface_rumble_rl', 'SurfaceRumbleRearLeft'),
                get_float(row, 'surface_rumble_rr', 'SurfaceRumbleRearRight'),
                get_float(row, 'tire_slip_angle_fl', 'TireSlipAngleFrontLeft'),
                get_float(row, 'tire_slip_angle_fr', 'TireSlipAngleFrontRight'),
                get_float(row, 'tire_slip_angle_rl', 'TireSlipAngleRearLeft'),
                get_float(row, 'tire_slip_angle_rr', 'TireSlipAngleRearRight'),
                get_float(row, 'tire_combined_slip_fl', 'TireCombinedSlipFrontLeft'),
                get_float(row, 'tire_combined_slip_fr', 'TireCombinedSlipFrontRight'),
                get_float(row, 'tire_combined_slip_rl', 'TireCombinedSlipRearLeft'),
                get_float(row, 'tire_combined_slip_rr', 'TireCombinedSlipRearRight'),
                get_float(row, 'susp_m_fl', 'SuspensionTravelMetersFrontLeft'),
                get_float(row, 'susp_m_fr', 'SuspensionTravelMetersFrontRight'),
                get_float(row, 'susp_m_rl', 'SuspensionTravelMetersRearLeft'),
                get_float(row, 'susp_m_rr', 'SuspensionTravelMetersRearRight'),
                get_int(row, 'car_ordinal', 'CarOrdinal'),
                get_int(row, 'car_class', 'CarClass'),
                get_int(row, 'car_pi', 'CarPerformanceIndex'),
                get_int(row, 'drivetrain_type', 'DrivetrainType'),
                get_int(row, 'num_cylinders', 'NumCylinders'),
            )
            throttle_raw = get_float(row, 'throttle', 'Accelerator', default=0.0)
            throttle_u8 = round(throttle_raw * 255) if throttle_raw <= 1.0 else round(throttle_raw)
            brake_raw = get_float(row, 'brake', 'Brake', default=0.0)
            brake_u8 = round(brake_raw * 255) if brake_raw <= 1.0 else round(brake_raw)
            steer_raw = get_float(row, 'steer', 'Steer', default=0.0)
            steer_s8 = round(steer_raw * 127) if abs(steer_raw) <= 1.0 else round(steer_raw)
            FH5_DASH.pack_into(
                packet, FH5_DASH_OFFSET,
                get_float(row, 'pos_x', 'PositionX'),
                get_float(row, 'pos_y', 'PositionY'),
                get_float(row, 'pos_z', 'PositionZ'),
                speed_mps,
                get_float(row, 'power', 'Power'),
                get_float(row, 'torque', 'Torque'),
                0.0, 0.0, 0.0, 0.0,
                get_float(row, 'boost', 'Boost'),
                1.0, 0.0, 0.0, 0.0, 0.0, 0.0,
                0, 0,
                max(0, min(255, throttle_u8)),
                max(0, min(255, brake_u8)),
                0, 0,
                max(0, min(255, get_int(row, 'gear', 'Gear', default=1))),
                max(-127, min(127, steer_s8)),
                0, 0,
            )
            packets.append(bytes(packet))
    return packets


def load_fh5_packets(path):
    source = Path(path)
    if not source.is_file():
        raise ValueError(f'FH5 입력 파일을 찾을 수 없습니다: {source}')
    suffix = source.suffix.lower()
    if suffix == '.pcap':
        packets = _extract_packets_from_pcap(source)
    elif suffix == '.bin':
        packets = _extract_packets_from_bin(source)
    elif suffix == '.csv':
        packets = _extract_packets_from_csv(source)
    else:
        raise ValueError(f'지원하지 않는 FH5 리플레이 형식입니다(.pcap/.bin/.csv 지원): {source}')
    if not packets:
        raise ValueError(f'유효한 FH5 324B 패킷이 없습니다: {source}')
    return packets


def replay_fh5_udp(path, host='127.0.0.1', port=5300, speed_factor=1.0, max_packets=None, status=print):
    finite_number(speed_factor, 'speed_factor', 0.01)
    packets = load_fh5_packets(path)
    if max_packets is not None:
        packets = packets[:max_packets]

    sent = 0
    prev_ts = None
    started = time.monotonic()
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        for packet in packets:
            frame = parse_fh5_frame(packet)
            if prev_ts is not None:
                dt_ms = (frame.timestamp_ms - prev_ts) & 0xFFFFFFFF
                if 0 < dt_ms <= 500:
                    time.sleep((dt_ms / 1000.0) / speed_factor)
            prev_ts = frame.timestamp_ms
            sock.sendto(packet, (host, port))
            sent += 1
    result = {
        'source': str(Path(path).resolve()),
        'target': [host, port],
        'sent': sent,
        'speed_factor': speed_factor,
        'elapsed_s': round(time.monotonic() - started, 3),
    }
    if status is not None:
        status(json.dumps(result, ensure_ascii=False))
    return result
