from dataclasses import dataclass
import math
import struct
import threading
import time


FH5_PACKET_SIZE = 324
FORZA_SLED_PACKET_SIZE = 232
FORZA_MOTORSPORT_PACKET_SIZES = (311, 331)

# Forza Horizon 5 "Data Out" (Dash) layout, little-endian, 324 bytes total:
#   0: IsRaceOn (int32), 4: TimestampMS (uint32),
#   8: EngineMaxRpm (float32), 12: EngineIdleRpm (float32), 16: CurrentEngineRpm (float32),
#   256: Speed in m/s (float32),
#   315: Accel (uint8 0..255), 316: Brake (uint8 0..255),
#   317: Clutch (uint8), 318: HandBrake (uint8), 319: Gear (uint8), 320: Steer (int8 -127..127)
FH5_HEADER = struct.Struct('<iIfff')
FH5_SPEED = struct.Struct('<f')
FH5_CONTROLS = struct.Struct('<BBxxBb')
FH5_SPEED_OFFSET = 256
FH5_CONTROLS_OFFSET = 315
FH5_PACKET_FORMAT = 'fh5_data_out_324'
MAX_SPEED_MPS = 250.0


class UnsupportedFormat(ValueError):
    pass


@dataclass(frozen=True)
class CarTelemetry:
    speed_kmh: float
    speed_mps: float
    rpm: float
    engine_max_rpm: float
    engine_idle_rpm: float
    throttle: float
    brake: float
    gear: int
    timestamp_ms: int
    is_race_on: bool
    packet_format: str = FH5_PACKET_FORMAT
    steer: float = 0.0


def parse_packet(packet):
    size = len(packet)
    if size != FH5_PACKET_SIZE:
        if size == FORZA_SLED_PACKET_SIZE:
            raise UnsupportedFormat('Forza Sled(232B) 형식은 지원하지 않습니다. Forza Horizon 5 Data Out(324B) 형식을 사용하세요.')
        if size in FORZA_MOTORSPORT_PACKET_SIZES:
            raise UnsupportedFormat(f'Forza Motorsport({size}B) 형식은 지원하지 않습니다. Forza Horizon 5 Data Out(324B) 형식을 사용하세요.')
        raise UnsupportedFormat(f'지원하지 않는 UDP 패킷 길이({size}B)입니다. Forza Horizon 5 Data Out(324B) 형식이 필요합니다.')

    is_race_on, timestamp_ms, max_rpm, idle_rpm, current_rpm = FH5_HEADER.unpack_from(packet, 0)
    if is_race_on not in (0, 1):
        raise ValueError(f'잘못된 Forza Horizon 5 IsRaceOn 값({is_race_on})입니다.')

    (speed_mps,) = FH5_SPEED.unpack_from(packet, FH5_SPEED_OFFSET)
    accel, brake_raw, gear, steer_raw = FH5_CONTROLS.unpack_from(packet, FH5_CONTROLS_OFFSET)

    if (not all(math.isfinite(value) for value in (max_rpm, idle_rpm, current_rpm, speed_mps)) or
            max_rpm < 0 or idle_rpm < 0 or current_rpm < 0 or abs(speed_mps) > MAX_SPEED_MPS):
        raise ValueError('잘못된 Forza Horizon 5 차량 telemetry 값입니다.')

    steer = max(-1.0, min(1.0, steer_raw / 127.0))
    return CarTelemetry(
        speed_kmh=round(abs(speed_mps) * 3.6, 4),
        speed_mps=speed_mps,
        rpm=current_rpm,
        engine_max_rpm=max_rpm,
        engine_idle_rpm=idle_rpm,
        throttle=accel / 255.0,
        brake=brake_raw / 255.0,
        gear=gear,
        timestamp_ms=timestamp_ms,
        is_race_on=bool(is_race_on),
        packet_format=FH5_PACKET_FORMAT,
        steer=steer,
    )


class TelemetryState:
    def __init__(self, timeout_s=0.5, clock=time.monotonic):
        if not math.isfinite(timeout_s) or timeout_s <= 0:
            raise ValueError('telemetry timeout은 양수여야 합니다.')
        self.timeout_s, self.clock = timeout_s, clock
        self._lock = threading.Lock()
        self._sample, self._received_at = None, None
        self.accepted, self.rejected, self.paused, self.last_error = 0, 0, 0, None

    def ingest(self, packet):
        try:
            sample = parse_packet(packet)
        except ValueError as error:
            with self._lock:
                self.rejected += 1
                self.last_error = str(error)
            return False

        now = self.clock()
        with self._lock:
            if not sample.is_race_on:
                self._sample, self._received_at = None, None
                self.paused += 1
                self.last_error = None
                return False

            if (self._sample is not None and self._received_at is not None and
                    now - self._received_at <= self.timeout_s and
                    sample.timestamp_ms <= self._sample.timestamp_ms):
                self.rejected += 1
                self.last_error = '중복 또는 역순 telemetry 프레임입니다.'
                return False

            self._sample, self._received_at = sample, now
            self.accepted += 1
            self.last_error = None
        return True

    def current(self):
        with self._lock:
            if self._sample is None or self._received_at is None or self.clock() - self._received_at > self.timeout_s:
                return None
            return self._sample
