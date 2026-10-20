import argparse
from dataclasses import replace
import json
import os
from pathlib import Path
import sys

from .audio import DeviceSink, HapticRenderer, NullSink, WavSink
from .dataset import build_dataset, load_dataset, save_dataset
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


def renderer(args, bank):
    return HapticRenderer(bank, tuple(args.sensor or ['sensor1']), args.audio_rate, args.gain, args.peak_limit)


def make_parser():
    parser = argparse.ArgumentParser(description='측정 CSV에서 속도 라벨별 햅틱 파형을 학습·재생하는 독립 모듈')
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
    for command in ('render', 'listen'):
        p = commands.add_parser(command, help='WAV 출력' if command == 'render' else 'F1 UDP 입력에서 햅틱 생성')
        p.add_argument('--model', required=True)
        p.add_argument('--sensor', action='append', help='오디오 채널 순서대로 센서 지정. 기본 sensor1')
        p.add_argument('--audio-rate', type=int, default=48000)
        p.add_argument('--gain', type=float, default=0.1)
        p.add_argument('--peak-limit', type=float, default=0.25)
        p.add_argument('--seconds', type=float, default=5 if command == 'render' else None)
        p.add_argument('--wav', required=command == 'render')
        if command == 'render':
            p.add_argument('--speed-kmh', type=float, required=True)
        else:
            p.add_argument('--sink', choices=['none', 'wav', 'audio'], default='none')
            p.add_argument('--host', default='127.0.0.1')
            p.add_argument('--port', type=int, default=20777)
            p.add_argument('--timeout-s', type=float, default=0.5)
            p.add_argument('--audio-device', type=int)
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
        elif args.command == 'evaluate':
            report = evaluate_bank(load_bank(args.model), load_dataset(args.dataset), args.split)
            if args.report:
                path = Path(args.report)
                path.parent.mkdir(parents=True, exist_ok=True)
                with path.open('x', encoding='utf-8') as output:
                    json.dump(report, output, ensure_ascii=False, indent=2, allow_nan=False)
            emit(report)
        elif args.command in ('render', 'listen'):
            bank = load_bank(args.model)
            audio = renderer(args, bank)
            if args.seconds is not None:
                finite_number(args.seconds, 'seconds', 0.01)
            if args.command == 'render':
                finite_number(args.speed_kmh, 'speed_kmh', 0)
                if any(bank.select(sensor, args.speed_kmh) is None for sensor in audio.sensors):
                    raise ValueError('학습 범위 밖 속도입니다. 고속 진동을 외삽하지 않습니다.')
                sink = WavSink(args.wav, audio.sample_rate, len(audio.sensors))
                try:
                    remaining = round(args.seconds * audio.sample_rate)
                    while remaining:
                        frames = min(4800, remaining)
                        sink.write(audio.render(args.speed_kmh, frames))
                        remaining -= frames
                finally:
                    sink.close()
                emit({'wav': args.wav, 'speed_kmh': args.speed_kmh, 'channels': audio.sensors, 'seconds': args.seconds})
            else:
                if args.sink == 'wav' and not args.wav:
                    raise ValueError('WAV 출력 경로 --wav가 필요합니다.')
                sink = (WavSink(args.wav, audio.sample_rate, len(audio.sensors)) if args.sink == 'wav' else
                        DeviceSink(args.audio_device, audio.sample_rate, len(audio.sensors)) if args.sink == 'audio' else NullSink())
                run_udp(audio, sink, args.host, args.port, args.seconds, args.timeout_s)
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
