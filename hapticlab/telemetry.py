from dataclasses import dataclass
import math
import struct
import threading
import time


HEADER = struct.Struct('<H5BQfIIBB')
F1_2025_TELEMETRY_SIZE = 1352
F1_2026_TELEMETRY_SIZE = 1448
# EA packet 6: car count, per-car stride, and total packet size.
CAR_TELEMETRY_LAYOUTS = {
    2025: (22, 60, F1_2025_TELEMETRY_SIZE),
    2026: (24, 59, F1_2026_TELEMETRY_SIZE),
}


class UnsupportedFormat(ValueError):
    pass


@dataclass(frozen=True)
class CarTelemetry:
    speed_kmh: float
    rpm: int
    throttle: float
    brake: float
    gear: int
    session_uid: int
    frame_id: int
    session_time_s: float
    player_index: int
    packet_format: int = 2025
    steer: float = 0.0


def parse_packet(packet):
    if len(packet) < HEADER.size:
        raise ValueError('잘린 UDP 헤더입니다.')
    fmt, year, major, minor, version, packet_id, uid, session_time, frame, overall, player, secondary = HEADER.unpack_from(packet)
    if packet_id != 6:
        return None
    if fmt not in CAR_TELEMETRY_LAYOUTS:
        raise UnsupportedFormat(f'UDP 형식 {fmt}는 지원하지 않습니다. 2025 또는 2026을 선택하세요.')
    car_count, stride, packet_size = CAR_TELEMETRY_LAYOUTS[fmt]
    if version != 1 or len(packet) != packet_size or not 0 <= player < car_count:
        raise ValueError('지원하지 않는 telemetry 버전/길이/플레이어 인덱스입니다.')
    offset = HEADER.size + player * stride
    speed, throttle, steer, brake, clutch, gear, rpm = struct.unpack_from('<HfffBbH', packet, offset)
    if (not all(math.isfinite(value) for value in (throttle, steer, brake, session_time)) or
            not 0 <= throttle <= 1 or not 0 <= brake <= 1 or not -1 <= steer <= 1 or not -1 <= gear <= 8):
        raise ValueError('잘못된 차량 telemetry 값입니다.')
    return CarTelemetry(float(speed), rpm, throttle, brake, gear, uid, overall, session_time, player, fmt, steer)


class TelemetryState:
    def __init__(self, timeout_s=0.5, clock=time.monotonic):
        if not math.isfinite(timeout_s) or timeout_s <= 0:
            raise ValueError('telemetry timeout은 양수여야 합니다.')
        self.timeout_s, self.clock = timeout_s, clock
        self._lock = threading.Lock()
        self._sample, self._received_at = None, None
        self.accepted, self.rejected, self.last_error = 0, 0, None

    def ingest(self, packet):
        try:
            sample = parse_packet(packet)
            if sample is None:
                return False
        except ValueError as error:
            with self._lock:
                self.rejected += 1
                self.last_error = str(error)
            return False
        with self._lock:
            if self._sample is not None and sample.session_uid == self._sample.session_uid and sample.frame_id <= self._sample.frame_id:
                self.rejected += 1
                self.last_error = '중복 또는 역순 telemetry 프레임입니다.'
                return False
            self._sample, self._received_at = sample, self.clock()
            self.accepted += 1
            self.last_error = None
        return True

    def current(self):
        with self._lock:
            if self._sample is None or self.clock() - self._received_at > self.timeout_s:
                return None
            return self._sample
