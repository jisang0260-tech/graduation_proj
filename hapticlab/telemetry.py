from dataclasses import asdict, dataclass
import math
import struct
import threading
import time


FH5_PACKET_SIZE = 324
FORZA_SLED_PACKET_SIZE = 232
FORZA_MOTORSPORT_PACKET_SIZES = (311, 331)

# Forza Horizon 5 "Data Out" (Dash) layout, little-endian, 324 bytes total:
#   Sled block (0..231, 232 bytes):
#     0: IsRaceOn (int32), 4: TimestampMS (uint32),
#     8..19: EngineMaxRpm, EngineIdleRpm, CurrentEngineRpm (3 x float32),
#     20..31: AccelerationX/Y/Z (3 x float32), 32..43: VelocityX/Y/Z (3 x float32),
#     44..55: AngularVelocityX/Y/Z (3 x float32), 56..67: Yaw/Pitch/Roll (3 x float32),
#     68..83: NormalizedSuspensionTravel FL/FR/RL/RR (4 x float32),
#     84..99: TireSlipRatio FL/FR/RL/RR (4 x float32),
#     100..115: WheelRotationSpeed FL/FR/RL/RR (4 x float32),
#     116..131: WheelOnRumbleStrip FL/FR/RL/RR (4 x int32),
#     132..147: WheelInPuddleDepth FL/FR/RL/RR (4 x float32),
#     148..163: SurfaceRumble FL/FR/RL/RR (4 x float32),
#     164..179: TireSlipAngle FL/FR/RL/RR (4 x float32),
#     180..195: TireCombinedSlip FL/FR/RL/RR (4 x float32),
#     196..211: SuspensionTravelMeters FL/FR/RL/RR (4 x float32),
#     212..231: CarOrdinal, CarClass, CarPI, DrivetrainType, NumCylinders (5 x int32)
#   Horizon extension block (232..243, 12 bytes)
#   Dash block (244..323, 80 bytes):
#     244..255: PositionX/Y/Z (3 x float32),
#     256..267: Speed (m/s), Power, Torque (3 x float32),
#     268..283: TireTemp FL/FR/RL/RR (4 x float32),
#     284..311: Boost, Fuel, DistanceTraveled, BestLap, LastLap, CurrentLap, CurrentRaceTime (7 x float32),
#     312..313: LapNumber (uint16), 314: RacePosition (uint8),
#     315..319: Accel, Brake, Clutch, HandBrake, Gear (5 x uint8),
#     320..322: Steer, NormalizedDrivingLine, NormalizedAIBrakeDifference (3 x int8), 323: padding
FH5_HEADER = struct.Struct('<iIfff')
FH5_SPEED = struct.Struct('<f')
FH5_CONTROLS = struct.Struct('<BBxxBb')
FH5_SLED = struct.Struct('<iI27f4i20f5i')
FH5_DASH = struct.Struct('<17fH6B3bx')
FH5_SPEED_OFFSET = 256
FH5_CONTROLS_OFFSET = 315
FH5_DASH_OFFSET = 244
FH5_PACKET_FORMAT = 'fh5_data_out_324'
MAX_SPEED_MPS = 250.0

assert FH5_SLED.size == FORZA_SLED_PACKET_SIZE
assert FH5_DASH_OFFSET + FH5_DASH.size == FH5_PACKET_SIZE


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
    accel_y: float = 0.0
    surface_rumble: tuple = (0.0, 0.0, 0.0, 0.0)
    susp_m: tuple = (0.0, 0.0, 0.0, 0.0)
    rumble_strip: tuple = (0, 0, 0, 0)


@dataclass(frozen=True)
class Fh5Frame:
    is_race_on: int
    timestamp_ms: int
    engine_max_rpm: float
    engine_idle_rpm: float
    rpm: float
    speed_mps: float
    speed_kmh: float
    accel_x: float
    accel_y: float
    accel_z: float
    vel_x: float
    vel_y: float
    vel_z: float
    ang_vel_x: float
    ang_vel_y: float
    ang_vel_z: float
    yaw: float
    pitch: float
    roll: float
    norm_susp_fl: float
    norm_susp_fr: float
    norm_susp_rl: float
    norm_susp_rr: float
    tire_slip_ratio_fl: float
    tire_slip_ratio_fr: float
    tire_slip_ratio_rl: float
    tire_slip_ratio_rr: float
    wheel_rot_fl: float
    wheel_rot_fr: float
    wheel_rot_rl: float
    wheel_rot_rr: float
    rumble_strip_fl: int
    rumble_strip_fr: int
    rumble_strip_rl: int
    rumble_strip_rr: int
    puddle_fl: float
    puddle_fr: float
    puddle_rl: float
    puddle_rr: float
    surface_rumble_fl: float
    surface_rumble_fr: float
    surface_rumble_rl: float
    surface_rumble_rr: float
    tire_slip_angle_fl: float
    tire_slip_angle_fr: float
    tire_slip_angle_rl: float
    tire_slip_angle_rr: float
    tire_combined_slip_fl: float
    tire_combined_slip_fr: float
    tire_combined_slip_rl: float
    tire_combined_slip_rr: float
    susp_m_fl: float
    susp_m_fr: float
    susp_m_rl: float
    susp_m_rr: float
    car_ordinal: int
    car_class: int
    car_pi: int
    drivetrain_type: int
    num_cylinders: int
    pos_x: float
    pos_y: float
    pos_z: float
    power: float
    torque: float
    boost: float
    throttle: float
    brake: float
    clutch: float
    handbrake: float
    gear: int
    steer: float

    def to_csv_dict(self):
        return asdict(self)


FH5_CSV_FIELDS = tuple(Fh5Frame.__dataclass_fields__.keys())


def _validate_fh5_size(packet):
    size = len(packet)
    if size != FH5_PACKET_SIZE:
        if size == FORZA_SLED_PACKET_SIZE:
            raise UnsupportedFormat('Forza Sled(232B) 형식은 지원하지 않습니다. Forza Horizon 5 Data Out(324B) 형식을 사용하세요.')
        if size in FORZA_MOTORSPORT_PACKET_SIZES:
            raise UnsupportedFormat(f'Forza Motorsport({size}B) 형식은 지원하지 않습니다. Forza Horizon 5 Data Out(324B) 형식을 사용하세요.')
        raise UnsupportedFormat(f'지원하지 않는 UDP 패킷 길이({size}B)입니다. Forza Horizon 5 Data Out(324B) 형식이 필요합니다.')


def parse_fh5_frame(packet):
    _validate_fh5_size(packet)
    sled = FH5_SLED.unpack_from(packet, 0)
    dash = FH5_DASH.unpack_from(packet, FH5_DASH_OFFSET)

    is_race_on, timestamp_ms, max_rpm, idle_rpm, current_rpm = sled[0:5]
    if is_race_on not in (0, 1):
        raise ValueError(f'잘못된 Forza Horizon 5 IsRaceOn 값({is_race_on})입니다.')

    speed_mps = dash[3]
    if (not all(math.isfinite(value) for value in (max_rpm, idle_rpm, current_rpm, speed_mps)) or
            max_rpm < 0 or idle_rpm < 0 or current_rpm < 0 or abs(speed_mps) > MAX_SPEED_MPS):
        raise ValueError('잘못된 Forza Horizon 5 차량 telemetry 값입니다.')

    # Unpack remaining sled vectors (all verified finite-checked for road/suspension fields).
    accel_x, accel_y, accel_z = sled[5:8]
    vel_x, vel_y, vel_z = sled[8:11]
    ang_vel_x, ang_vel_y, ang_vel_z = sled[11:14]
    yaw, pitch, roll = sled[14:17]
    norm_susp = sled[17:21]
    slip_ratio = sled[21:25]
    wheel_rot = sled[25:29]
    rumble_strip = sled[29:33]
    puddle = sled[33:37]
    surface_rumble = sled[37:41]
    slip_angle = sled[41:45]
    combined_slip = sled[45:49]
    susp_m = sled[49:53]
    car_ordinal, car_class, car_pi, drivetrain_type, num_cylinders = sled[53:58]

    pos_x, pos_y, pos_z = dash[0:3]
    power, torque = dash[4:6]
    boost = dash[10]
    accel, brake_raw, clutch_raw, handbrake_raw, gear = dash[19:24]
    steer_raw = dash[24]

    road_floats = (accel_x, accel_y, accel_z, *norm_susp, *puddle, *surface_rumble, *susp_m)
    if not all(math.isfinite(value) for value in road_floats):
        raise ValueError('잘못된 Forza Horizon 5 노면/서스펜션 telemetry 값입니다.')

    return Fh5Frame(
        is_race_on=is_race_on,
        timestamp_ms=timestamp_ms,
        engine_max_rpm=max_rpm,
        engine_idle_rpm=idle_rpm,
        rpm=current_rpm,
        speed_mps=speed_mps,
        speed_kmh=round(abs(speed_mps) * 3.6, 4),
        accel_x=accel_x,
        accel_y=accel_y,
        accel_z=accel_z,
        vel_x=vel_x,
        vel_y=vel_y,
        vel_z=vel_z,
        ang_vel_x=ang_vel_x,
        ang_vel_y=ang_vel_y,
        ang_vel_z=ang_vel_z,
        yaw=yaw,
        pitch=pitch,
        roll=roll,
        norm_susp_fl=norm_susp[0],
        norm_susp_fr=norm_susp[1],
        norm_susp_rl=norm_susp[2],
        norm_susp_rr=norm_susp[3],
        tire_slip_ratio_fl=slip_ratio[0],
        tire_slip_ratio_fr=slip_ratio[1],
        tire_slip_ratio_rl=slip_ratio[2],
        tire_slip_ratio_rr=slip_ratio[3],
        wheel_rot_fl=wheel_rot[0],
        wheel_rot_fr=wheel_rot[1],
        wheel_rot_rl=wheel_rot[2],
        wheel_rot_rr=wheel_rot[3],
        rumble_strip_fl=rumble_strip[0],
        rumble_strip_fr=rumble_strip[1],
        rumble_strip_rl=rumble_strip[2],
        rumble_strip_rr=rumble_strip[3],
        puddle_fl=puddle[0],
        puddle_fr=puddle[1],
        puddle_rl=puddle[2],
        puddle_rr=puddle[3],
        surface_rumble_fl=surface_rumble[0],
        surface_rumble_fr=surface_rumble[1],
        surface_rumble_rl=surface_rumble[2],
        surface_rumble_rr=surface_rumble[3],
        tire_slip_angle_fl=slip_angle[0],
        tire_slip_angle_fr=slip_angle[1],
        tire_slip_angle_rl=slip_angle[2],
        tire_slip_angle_rr=slip_angle[3],
        tire_combined_slip_fl=combined_slip[0],
        tire_combined_slip_fr=combined_slip[1],
        tire_combined_slip_rl=combined_slip[2],
        tire_combined_slip_rr=combined_slip[3],
        susp_m_fl=susp_m[0],
        susp_m_fr=susp_m[1],
        susp_m_rl=susp_m[2],
        susp_m_rr=susp_m[3],
        car_ordinal=car_ordinal,
        car_class=car_class,
        car_pi=car_pi,
        drivetrain_type=drivetrain_type,
        num_cylinders=num_cylinders,
        pos_x=pos_x,
        pos_y=pos_y,
        pos_z=pos_z,
        power=power,
        torque=torque,
        boost=boost,
        throttle=accel / 255.0,
        brake=brake_raw / 255.0,
        clutch=clutch_raw / 255.0,
        handbrake=handbrake_raw / 255.0,
        gear=gear,
        steer=max(-1.0, min(1.0, steer_raw / 127.0)),
    )


def parse_packet(packet):
    frame = parse_fh5_frame(packet)
    return CarTelemetry(
        speed_kmh=frame.speed_kmh,
        speed_mps=frame.speed_mps,
        rpm=frame.rpm,
        engine_max_rpm=frame.engine_max_rpm,
        engine_idle_rpm=frame.engine_idle_rpm,
        throttle=frame.throttle,
        brake=frame.brake,
        gear=frame.gear,
        timestamp_ms=frame.timestamp_ms,
        is_race_on=bool(frame.is_race_on),
        packet_format=FH5_PACKET_FORMAT,
        steer=frame.steer,
        accel_y=frame.accel_y,
        surface_rumble=(
            frame.surface_rumble_fl,
            frame.surface_rumble_fr,
            frame.surface_rumble_rl,
            frame.surface_rumble_rr,
        ),
        susp_m=(
            frame.susp_m_fl,
            frame.susp_m_fr,
            frame.susp_m_rl,
            frame.susp_m_rr,
        ),
        rumble_strip=(
            frame.rumble_strip_fl,
            frame.rumble_strip_fr,
            frame.rumble_strip_rl,
            frame.rumble_strip_rr,
        ),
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
