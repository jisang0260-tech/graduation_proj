import argparse
from dataclasses import replace
import json
import os
from pathlib import Path
import sys

import numpy as np

from .audio import DeviceSink, HapticRenderer, NullSink, WavSink
from .dataset import build_dataset, load_dataset, save_dataset
from .event_data import EVENTS, read_event_windows
from .event_decoder import EventRenderer, decode_events
from .event_model import fit_event_model, load_event_model, save_event_model
from .fh5_recorder import default_output_path, record_fh5_udp
from .lookup_haptics import LOOKUP_SENSORS, LookupSurfaceRenderer, load_lookup_clips, replay_fh5_udp
from .manifest import read_manifest, write_manifest
from .model import evaluate_bank, fit_bank, load_bank, save_bank
from .runtime import run_udp
from .schema import CsvSource, DatasetConfig, Recording, SpeedLabel, finite_number


def emit(value):
    print(json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False))


def label(args):
    manifest = Path(args.manifest).resolve()
    sources = []
    for name, path, mapping in (
        ('board1', args.board1, {'s1_dft321': 'sensor1', 's2_dft321': 'sensor2'}),
        ('board2', args.board2, {'s1_dft321': 'sensor3'}),
    ):
        if path:
            path = Path(path).resolve()
            if not path.is_file():
                raise ValueError(f'{name}: CSV를 찾을 수 없습니다: {path}')
            try:
                stored_path = os.path.relpath(path, manifest.parent)
            except ValueError:
                stored_path = str(path)
            sources.append(CsvSource(stored_path, mapping))
    segment = SpeedLabel(args.start_s, args.end_s, args.speed_kmh, args.rpm, args.surface)
    record = Recording(args.recording_id, args.session_id, args.split, sources, [segment])
    records = read_manifest(manifest) if manifest.exists() else []
    existing = next((i for i, item in enumerate(records) if item.recording_id == record.recording_id), None)
    if existing is None:
        records.append(record)
    else:
        previous = records[existing]
        if (previous.session_id, previous.split, previous.sources) != (record.session_id, record.split, record.sources):
            raise ValueError('기존 기록의 세션/분할/CSV가 다릅니다.')
        records[existing] = replace(previous, labels=[*previous.labels, segment])
    write_manifest(manifest, records)
    emit({'manifest': str(manifest), 'recordings': len(records), 'speed_kmh': args.speed_kmh})


def load_renderer(args):
    with np.load(args.model, allow_pickle=False) as model_file:
        event_model = 'power' in model_file.files
    if event_model:
        bank = decode_events(load_event_model(args.model))
        sensors = sorted({item['sensor'] for item in bank.metadata['templates']})
        default_sensor = 'sensor3' if 'sensor3' in sensors else sensors[0]
        return EventRenderer(bank, tuple(args.sensor or [default_sensor]),
                             args.audio_rate, args.gain, args.peak_limit)
    return HapticRenderer(load_bank(args.model), tuple(args.sensor or ['sensor1']),
                          args.audio_rate, args.gain, args.peak_limit)


def make_parser():
    parser = argparse.ArgumentParser(description='실측 CSV로 햅틱 모델을 학습하고 F1 UDP로 재생')
    commands = parser.add_subparsers(dest='command', required=True)
    p = commands.add_parser('label', help='원본 CSV를 수정하지 않고 구간별 속도 라벨 등록')
    p.add_argument('--manifest', required=True)
    p.add_argument('--recording-id', required=True)
    p.add_argument('--session-id', required=True)
    p.add_argument('--split', choices=['train', 'validation', 'test'], required=True)
    p.add_argument('--board1')
    p.add_argument('--board2')
    p.add_argument('--speed-kmh', type=float, required=True)
    p.add_argument('--start-s', type=float, required=True)
    p.add_argument('--end-s', type=float, required=True)
    p.add_argument('--rpm', type=float)
    p.add_argument('--surface', default='unspecified')
    p = commands.add_parser('build', help='라벨 CSV를 전처리해 학습 윈도 생성')
    p.add_argument('--manifest', required=True)
    p.add_argument('--dataset', required=True)
    p.add_argument('--sample-rate', type=int, default=1000)
    p.add_argument('--window-s', type=float, default=1)
    p.add_argument('--stride-s', type=float, default=0.5)
    p.add_argument('--low-hz', type=float, default=10)
    p.add_argument('--high-hz', type=float, default=200)
    p.add_argument('--allow-demo', action='store_true')
    p = commands.add_parser('fit', help='학습 세션만 사용해 속도별 대표 실측 파형 모델 생성')
    p.add_argument('--dataset', required=True)
    p.add_argument('--model', required=True)
    p = commands.add_parser('evaluate', help='다른 주행 세션의 진동 특징 오차 평가')
    p.add_argument('--dataset', required=True)
    p.add_argument('--model', required=True)
    p.add_argument('--split', choices=['validation', 'test'], default='validation')
    p.add_argument('--report')
    p = commands.add_parser('fit-events', help='동작 라벨과 실측 XYZ로 진동 스펙트럼 학습')
    p.add_argument('--manifest', required=True)
    p.add_argument('--model', required=True)
    p.add_argument('--sample-rate', type=int, default=1000)
    p.add_argument('--window-s', type=float, default=1)
    p.add_argument('--stride-s', type=float, default=0.5)
    p.add_argument('--low-hz', type=float, default=5)
    p.add_argument('--high-hz', type=float, default=200)
    for command in ('render', 'listen'):
        p = commands.add_parser(command, help='WAV 출력' if command == 'render' else 'Forza Horizon 5 UDP 입력에서 햅틱 생성')
        p.add_argument('--model', required=True)
        p.add_argument('--sensor', action='append', help='오디오 채널 순서대로 센서 지정')
        p.add_argument('--audio-rate', type=int, default=48000)
        p.add_argument('--gain', type=float, default=0.1)
        p.add_argument('--peak-limit', type=float, default=0.25)
        p.add_argument('--seconds', type=float, default=5 if command == 'render' else None)
        p.add_argument('--wav', required=command == 'render')
        if command == 'render':
            selection = p.add_mutually_exclusive_group(required=True)
            selection.add_argument('--speed-kmh', type=float)
            selection.add_argument('--event', choices=EVENTS)
        else:
            p.add_argument('--sink', choices=['none', 'wav', 'audio'], default='none')
            p.add_argument('--host', default='127.0.0.1')
            p.add_argument('--port', type=int, default=5300)
            p.add_argument('--timeout-s', type=float, default=0.5)
            p.add_argument('--audio-device', type=int)
    p = commands.add_parser('record-fh5', help='Forza Horizon 5 UDP(324B) 지면/서스펜션 텔레메트리를 CSV로 저장')
    p.add_argument('--out', help='저장할 CSV 경로 (미지정 시 captures/fh5_YYYYMMDD_HHMMSS.csv)')
    p.add_argument('--host', default='0.0.0.0', help='수신 바인딩 IP (다른 PC 수신 시 기본 0.0.0.0)')
    p.add_argument('--port', type=int, default=5300, help='FH5 Data Out UDP 포트 (기본 5300)')
    p.add_argument('--seconds', type=float, help='지정 초 동안만 녹화 (미지정 시 Ctrl+C까지)')
    p.add_argument('--include-paused', action='store_true', help='메뉴/일시정지(IsRaceOn=0) 패킷도 CSV에 포함')
    p.add_argument('--raw-bin', help='선택: 원본 324B UDP 패킷 바이너리 덤프 경로')
    p = commands.add_parser('listen-lookup', help='실측 속도 룩업 테이블과 FH5 노면 UDP로 실시간 진동 생성')
    p.add_argument('--clips', default='dist/SpeedHaptics/clips', help='실측 clips.tsv 및 WAV 폴더')
    p.add_argument('--sensor', action='append', choices=LOOKUP_SENSORS, help='출력 센서 순서 (기본 seat)')
    p.add_argument('--sink', choices=['none', 'wav', 'audio'], default='none')
    p.add_argument('--wav', help='WAV 출력 경로 (--sink wav 시 필수)')
    p.add_argument('--audio-device', type=int)
    p.add_argument('--host', default='127.0.0.1')
    p.add_argument('--port', type=int, default=5300)
    p.add_argument('--seconds', type=float)
    p.add_argument('--timeout-s', type=float, default=0.5)
    p.add_argument('--gain', type=float, default=1.0)
    p.add_argument('--peak-limit', type=float, default=0.85)
    p.add_argument('--target-rms', type=float, default=0.20)
    p.add_argument('--highpass-hz', type=float, default=20.0, help='핸들 하이패스 컷오프 Hz (기본 20.0)')
    p.add_argument('--seat-highpass-hz', type=float, default=5.0, help='시트 하이패스 컷오프 Hz (기본 5.0)')
    p.add_argument('--surface-strength', type=float, default=0.85)
    p.add_argument('--clamp-high-speed', action='store_true', help='실측 최고 구간 초과 시 ISO 8608 연속 스케일링 확장')
    p = commands.add_parser('replay-fh5', help='오픈/녹화 FH5 데이터(.pcap/.bin/.csv)를 실시간 UDP 패킷으로 재전송')
    p.add_argument('--input', required=True, help='입력 .pcap, .bin 또는 .csv 경로')
    p.add_argument('--host', default='127.0.0.1')
    p.add_argument('--port', type=int, default=5300)
    p.add_argument('--speed-factor', type=float, default=1.0, help='재생 배속 (기본 1.0 실시간)')
    p.add_argument('--max-packets', type=int)
    commands.add_parser('devices', help='사용할 오디오 출력 장치 목록')
    p = commands.add_parser('demo', help='합성 20/30 km/h 데이터로 전체 파일 흐름 검사. 실제 장치 출력 없음')
    p.add_argument('--output-dir', required=True)
    return parser


def main(argv=None):
    parser = make_parser()
    args = parser.parse_args(argv)
    try:
        if args.command == 'label':
            label(args)
        elif args.command == 'build':
            config = DatasetConfig(args.sample_rate, args.window_s, args.stride_s, args.low_hz, args.high_hz)
            data = build_dataset(args.manifest, config, args.allow_demo)
            save_dataset(args.dataset, data)
            emit({'dataset': args.dataset, 'windows': len(data.items), 'sensors': sorted({item['sensor'] for item in data.items})})
        elif args.command == 'fit':
            bank = fit_bank(load_dataset(args.dataset))
            save_bank(args.model, bank)
            emit({'model': args.model, 'kind': bank.metadata['kind'], 'templates': len(bank.waveforms), 'sessions': bank.metadata['training_sessions']})
        elif args.command == 'fit-events':
            config = DatasetConfig(args.sample_rate, args.window_s, args.stride_s, args.low_hz, args.high_hz)
            windows, provenance = read_event_windows(args.manifest, config)
            model = fit_event_model(windows, config, provenance)
            save_event_model(args.model, model)
            emit({'model': args.model, 'kind': model.metadata['kind'],
                  'train_windows': model.metadata['train_windows'],
                  'events': sorted({item['event'] for item in model.metadata['templates']}),
                  'validation': model.metadata['validation']})
        elif args.command == 'evaluate':
            report = evaluate_bank(load_bank(args.model), load_dataset(args.dataset), args.split)
            if args.report:
                path = Path(args.report)
                path.parent.mkdir(parents=True, exist_ok=True)
                with path.open('x', encoding='utf-8') as output:
                    json.dump(report, output, ensure_ascii=False, indent=2, allow_nan=False)
            emit(report)
        elif args.command in ('render', 'listen'):
            audio = load_renderer(args)
            if args.seconds is not None:
                finite_number(args.seconds, 'seconds', 0.01)
            if args.command == 'render':
                if isinstance(audio, EventRenderer):
                    if args.event is None:
                        raise ValueError('동작 모델을 WAV로 만들려면 --event를 지정하세요.')
                    condition = args.event
                else:
                    condition = finite_number(args.speed_kmh, 'speed_kmh', 0)
                if any(audio.bank.select(sensor, condition) is None for sensor in audio.sensors):
                    raise ValueError('선택한 센서에서 지원하는 학습 조건이 아닙니다.')
                sink = WavSink(args.wav, audio.sample_rate, len(audio.sensors))
                try:
                    remaining = round(args.seconds * audio.sample_rate)
                    while remaining:
                        frames = min(4800, remaining)
                        sink.write(audio.render(condition, frames))
                        remaining -= frames
                finally:
                    sink.close()
                label_key = 'event' if args.event is not None else 'speed_kmh'
                emit({'wav': args.wav, label_key: condition, 'channels': audio.sensors, 'seconds': args.seconds})
            else:
                if args.sink == 'wav' and not args.wav:
                    raise ValueError('WAV 출력 경로 --wav가 필요합니다.')
                sink = (WavSink(args.wav, audio.sample_rate, len(audio.sensors)) if args.sink == 'wav' else
                        DeviceSink(args.audio_device, audio.sample_rate, len(audio.sensors)) if args.sink == 'audio' else NullSink())
                run_udp(audio, sink, args.host, args.port, args.seconds, args.timeout_s)
        elif args.command == 'record-fh5':
            if args.seconds is not None:
                finite_number(args.seconds, 'seconds', 0.01)
            output_csv = args.out or str(default_output_path())
            emit(record_fh5_udp(output_csv, args.host, args.port, args.seconds, args.include_paused, args.raw_bin))
        elif args.command == 'listen-lookup':
            if args.seconds is not None:
                finite_number(args.seconds, 'seconds', 0.01)
            if args.sink == 'wav' and not args.wav:
                raise ValueError('WAV 출력 경로 --wav가 필요합니다.')
            bank = load_lookup_clips(args.clips)
            sensors = tuple(args.sensor or ['seat'])
            audio = LookupSurfaceRenderer(
                bank,
                sensors=sensors,
                gain=args.gain,
                peak_limit=args.peak_limit,
                surface_strength=args.surface_strength,
                clamp_high_speed=args.clamp_high_speed,
                target_rms=args.target_rms,
                highpass_hz={
                    'handle_left': args.highpass_hz,
                    'handle_right': args.highpass_hz,
                    'seat': args.seat_highpass_hz,
                },
            )
            sink = (WavSink(args.wav, audio.sample_rate, len(audio.sensors)) if args.sink == 'wav' else
                    DeviceSink(args.audio_device, audio.sample_rate, len(audio.sensors)) if args.sink == 'audio' else NullSink())
            run_udp(audio, sink, args.host, args.port, args.seconds, args.timeout_s)
        elif args.command == 'replay-fh5':
            replay_fh5_udp(args.input, args.host, args.port, args.speed_factor, args.max_packets)
        elif args.command == 'devices':
            try:
                import sounddevice as sd
            except ImportError as error:
                raise RuntimeError('장치 조회에는 pip install ".[audio]"가 필요합니다.') from error
            print(sd.query_devices())
        elif args.command == 'demo':
            from .demo import run_demo
            emit(run_demo(args.output_dir))
        return 0
    except (ValueError, OSError, RuntimeError, KeyError) as error:
        print(f'오류: {error}', file=sys.stderr)
        return 1
