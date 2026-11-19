import contextlib
from dataclasses import replace
import hashlib
import io
import json
from pathlib import Path
import socket
import struct
import tempfile
import threading
import time
import unittest
import wave

import numpy as np

from hapticlab.audio import HapticRenderer, WavSink
from hapticlab.cli import main
from hapticlab.dataset import build_dataset, load_dataset, save_dataset
from hapticlab.demo import run_demo
from hapticlab.features import vibration_features
from hapticlab.manifest import read_manifest, write_manifest
from hapticlab.model import evaluate_bank, fit_bank, load_bank
from hapticlab.recordings import read_source
from hapticlab.runtime import run_udp
from hapticlab.schema import DatasetConfig, SpeedLabel
from hapticlab.telemetry import (
    FH5_CONTROLS,
    FH5_CONTROLS_OFFSET,
    FH5_HEADER,
    FH5_PACKET_FORMAT,
    FH5_PACKET_SIZE,
    FH5_SPEED,
    FH5_SPEED_OFFSET,
    TelemetryState,
    UnsupportedFormat,
    parse_packet,
)


def telemetry_packet(speed_kmh=20.0, timestamp_ms=100, is_race_on=1, rpm=5000.0,
                     throttle=0.5, brake=0.25, gear=3, steer=-0.1, size=FH5_PACKET_SIZE):
    packet = bytearray(size)
    if size >= FH5_HEADER.size:
        FH5_HEADER.pack_into(packet, 0, is_race_on, timestamp_ms, 8000.0, 900.0, rpm)
    if size >= FH5_SPEED_OFFSET + FH5_SPEED.size:
        FH5_SPEED.pack_into(packet, FH5_SPEED_OFFSET, speed_kmh / 3.6)
    if size >= FH5_CONTROLS_OFFSET + FH5_CONTROLS.size:
        FH5_CONTROLS.pack_into(
            packet,
            FH5_CONTROLS_OFFSET,
            round(throttle * 255),
            round(brake * 255),
            gear,
            round(steer * 127),
        )
    return bytes(packet)


class FoundationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.workspace = tempfile.TemporaryDirectory()
        cls.root = Path(cls.workspace.name)
        cls.report = run_demo(cls.root / 'demo')
        cls.dataset = load_dataset(cls.root / 'demo/dataset.npz')
        cls.bank = load_bank(cls.root / 'demo/model.npz')

    @classmethod
    def tearDownClass(cls):
        cls.workspace.cleanup()

    def test_demo_is_explicit_and_held_out(self):
        self.assertEqual(self.report['kind'], 'synthetic_demo_only')
        self.assertEqual(self.report['templates'], 6)
        self.assertGreater(self.report['report']['evaluated_windows'], 0)
        self.assertTrue(all(source['demo'] for source in self.dataset.provenance))
        self.assertEqual(self.bank.metadata['training_sessions'], ['synthetic_train_20', 'synthetic_train_30'])
        with self.assertRaises(ValueError):
            build_dataset(self.root / 'demo/labels.json')
        with self.assertRaises(ValueError):
            evaluate_bank(self.bank, self.dataset, 'test')

    def test_manifest_rejects_overlaps_nonfinite_and_session_leakage(self):
        for values in ((0, 1, float('nan')), (1, 0, 20), (0, 1, -1)):
            with self.assertRaises(ValueError):
                SpeedLabel(*values)
        records = read_manifest(self.root / 'demo/labels.json')
        with self.assertRaises(ValueError):
            replace(records[0], labels=[SpeedLabel(0, 2, 20), SpeedLabel(1, 3, 30)])
        with self.assertRaises(ValueError):
            write_manifest(self.root / 'leak.json', [records[0], replace(records[1], session_id=records[0].session_id, split='test')])

    def test_same_source_cannot_be_renamed_into_held_out_data(self):
        records = read_manifest(self.root / 'demo/labels.json')
        duplicate = replace(records[0], recording_id='renamed', session_id='another_session', split='test')
        path = self.root / 'demo/duplicate.json'
        write_manifest(path, [records[0], duplicate])
        with self.assertRaises(ValueError):
            build_dataset(path, allow_demo=True)

    def test_dataset_uses_recorded_sensor_mapping_and_preserves_csv(self):
        records = read_manifest(self.root / 'demo/labels.json')
        source = records[0].sources[1]
        path = self.root / 'demo' / source.path
        original = hashlib.sha256(path.read_bytes()).hexdigest()
        signals = read_source(source, self.root / 'demo', allow_demo=True)
        self.assertEqual(set(signals.signals), {'sensor3'})
        self.assertAlmostEqual(signals.sample_rate_hz, 1000)
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), original)
        self.assertEqual(self.dataset.samples.shape[1], 1000)
        self.assertLess(np.max(np.abs(self.dataset.samples.mean(axis=1))), 1e-9)

    def test_source_rejects_gaps_and_nan(self):
        import csv
        from hapticlab.schema import CsvSource
        path = self.root / 'bad.csv'
        for values in ([['x', 0, 0, 1], ['x', 1000, 2, 1]], [['x', 0, 0, 'nan'], ['x', 1000, 1, 1]]):
            with path.open('w', newline='') as output:
                writer = csv.writer(output)
                writer.writerow(['run', 'device_us', 'seq', 's1_dft321'])
                writer.writerows(values)
            with self.assertRaises(ValueError):
                read_source(CsvSource(str(path), {'s1_dft321': 'sensor1'}), self.root)

    def test_filtering_before_downsampling_removes_alias_source(self):
        from hapticlab.dataset import prepare_signal
        t = np.arange(8000) / 2000
        signal = 3000 + np.sin(2 * np.pi * 40 * t) + 2 * np.sin(2 * np.pi * 700 * t)
        result = prepare_signal(signal, t, 2000, DatasetConfig())
        feature = vibration_features(result[:3000], 1000)
        self.assertAlmostEqual(feature[4], 40, places=1)
        self.assertLess(abs(result.mean()), 0.01)
        self.assertLess(np.max(np.abs(result)), 1.01)

    def test_model_refuses_extrapolation_and_training_eval(self):
        self.assertIsNotNone(self.bank.select('sensor1', 20))
        self.assertIsNotNone(self.bank.select('sensor1', 30))
        self.assertIsNone(self.bank.select('sensor1', 300))
        self.assertIsNone(self.bank.select('sensor1', 0))
        with self.assertRaises(ValueError):
            evaluate_bank(self.bank, self.dataset, 'train')
        altered = replace(self.dataset, items=[{**item, 'split': 'test'} for item in self.dataset.items])
        with self.assertRaises(ValueError):
            fit_bank(altered)

    def test_audio_channels_gain_limit_and_timeout_fade(self):
        audio = HapticRenderer(self.bank, ('sensor1', 'sensor3'), gain=1, peak_limit=0.12)
        self.assertLess(np.max(np.abs(audio.clips.mean(axis=1))), 1e-12)
        output = audio.render(30, 4800)
        self.assertEqual(output.shape, (4800, 2))
        self.assertTrue(np.all(np.isfinite(output)))
        self.assertLessEqual(float(np.max(np.abs(output))), 0.120001)
        audio.render(None, 4800)
        self.assertTrue(np.all(audio.render(None, 4800) == 0))
        audio.render(20, 4800)
        audio.render(300, 4800)
        self.assertTrue(np.all(audio.render(300, 4800) == 0))
        with self.assertRaises(ValueError):
            HapticRenderer(self.bank, gain=float('nan'))

    def test_export_is_real_pcm_with_expected_rate_and_duration(self):
        path = self.root / 'bounded.wav'
        audio = HapticRenderer(self.bank)
        sink = WavSink(path, 48000, 1)
        try:
            sink.write(audio.render(20, 48000))
        finally:
            sink.close()
        with wave.open(str(path), 'rb') as source:
            self.assertEqual((source.getframerate(), source.getnchannels(), source.getsampwidth(), source.getnframes()), (48000, 1, 2, 48000))
            values = np.frombuffer(source.readframes(48000), dtype='<i2') / 32767
        self.assertLessEqual(np.max(np.abs(values)), 0.1001)
        frequencies = np.fft.rfftfreq(len(values), 1 / 48000)
        self.assertAlmostEqual(frequencies[np.argmax(abs(np.fft.rfft(values)))], 35, delta=1)
        with self.assertRaises(FileExistsError):
            WavSink(path, 48000, 1)

    def test_udp_matches_documented_fh5_offsets_and_units(self):
        sample = parse_packet(telemetry_packet(speed_kmh=36.0, timestamp_ms=1234, rpm=5000.0,
                                               throttle=0.5, brake=0.25, gear=3, steer=-0.1))
        self.assertAlmostEqual(sample.speed_kmh, 36.0, places=4)
        self.assertAlmostEqual(sample.speed_mps, 10.0, places=4)
        self.assertEqual((sample.rpm, sample.gear, sample.timestamp_ms, sample.is_race_on, sample.packet_format),
                         (5000.0, 3, 1234, True, FH5_PACKET_FORMAT))
        self.assertAlmostEqual(sample.throttle, 128 / 255.0, places=4)
        self.assertAlmostEqual(sample.brake, 64 / 255.0, places=4)
        self.assertAlmostEqual(sample.steer, -13 / 127.0, places=4)
        for bad_size in (232, 311, 331, 1352, FH5_PACKET_SIZE - 1):
            with self.assertRaises(UnsupportedFormat):
                parse_packet(telemetry_packet(size=bad_size))
        with self.assertRaises(ValueError):
            parse_packet(telemetry_packet(is_race_on=2))
        with self.assertRaises(ValueError):
            parse_packet(telemetry_packet(speed_kmh=float('nan')))
        with self.assertRaises(ValueError):
            parse_packet(b'bad')

    def test_telemetry_stale_duplicate_order_pause_and_restart(self):
        now = [1.0]
        state = TelemetryState(0.5, lambda: now[0])
        self.assertTrue(state.ingest(telemetry_packet(timestamp_ms=1000)))
        now[0] += 0.3
        self.assertFalse(state.ingest(telemetry_packet(timestamp_ms=1000)))
        self.assertFalse(state.ingest(telemetry_packet(timestamp_ms=950)))
        self.assertEqual(state.rejected, 2)
        # Pausing in FH5 (IsRaceOn=0) immediately silences without counting as an error.
        self.assertFalse(state.ingest(telemetry_packet(timestamp_ms=1050, is_race_on=0)))
        self.assertIsNone(state.current())
        self.assertEqual((state.paused, state.rejected), (1, 2))
        # Resuming or restarting after pause/timeout accepts a fresh timestamp.
        self.assertTrue(state.ingest(telemetry_packet(timestamp_ms=1100, is_race_on=1)))
        self.assertIsNotNone(state.current())
        now[0] += 0.6
        self.assertIsNone(state.current())
        self.assertTrue(state.ingest(telemetry_packet(timestamp_ms=50, is_race_on=1)))
        self.assertIsNotNone(state.current())

    def test_actual_loopback_udp_drives_audio_and_then_silences(self):
        ready = threading.Event()
        address, chunks, errors = [], [], []

        class MemorySink:
            closed = False
            def write(self, block):
                chunks.append(block.copy())
            def close(self):
                self.closed = True

        sink = MemorySink()
        audio = HapticRenderer(self.bank)

        def status(message):
            item = json.loads(message)
            if 'listening' in item:
                address.append(tuple(item['listening']))
                ready.set()

        def receiver():
            try:
                run_udp(audio, sink, port=0, seconds=0.45, timeout_s=0.08, status=status)
            except Exception as error:
                errors.append(error)

        worker = threading.Thread(target=receiver)
        worker.start()
        self.assertTrue(ready.wait(2))
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
            for frame in range(1, 8):
                sender.sendto(telemetry_packet(20.0, timestamp_ms=frame * 16), address[0])
                time.sleep(0.01)
        worker.join(3)
        self.assertFalse(worker.is_alive())
        self.assertEqual(errors, [])
        self.assertTrue(sink.closed)
        self.assertGreater(max(np.max(np.abs(chunk)) for chunk in chunks), 0.001)
        self.assertTrue(np.all(chunks[-1] == 0))

    def test_cli_requires_real_labels_and_refuses_missing_held_out_split(self):
        with contextlib.redirect_stderr(io.StringIO()), contextlib.redirect_stdout(io.StringIO()):
            code = main(['evaluate', '--model', str(self.root / 'demo/model.npz'),
                         '--dataset', str(self.root / 'demo/dataset.npz'), '--split', 'test'])
        self.assertEqual(code, 1)
        # Generated datasets are numeric arrays, never pickled executable objects.
        with np.load(self.root / 'demo/model.npz', allow_pickle=False) as model:
            self.assertNotEqual(model['waveforms'].dtype, object)

    def test_cli_labels_segments_builds_fits_evaluates_and_exports(self):
        root = self.root / 'cli'
        manifest = root / 'labels.json'
        dataset, model, wav = root / 'windows.npz', root / 'bank.npz', root / 'preview.wav'
        records = read_manifest(self.root / 'demo/labels.json')
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            for record in records:
                for start, end in ((0, 2), (2, 3.9)):
                    args = ['label', '--manifest', str(manifest), '--recording-id', record.recording_id,
                            '--session-id', record.session_id, '--split', record.split,
                            '--speed-kmh', str(record.labels[0].speed_kmh), '--start-s', str(start), '--end-s', str(end)]
                    for board, source in enumerate(record.sources, 1):
                        args += [f'--board{board}', str(self.root / 'demo' / source.path)]
                    self.assertEqual(main(args), 0)
            self.assertEqual(main(['build', '--manifest', str(manifest), '--dataset', str(dataset), '--allow-demo']), 0)
            self.assertEqual(main(['fit', '--dataset', str(dataset), '--model', str(model)]), 0)
            self.assertEqual(main(['evaluate', '--dataset', str(dataset), '--model', str(model)]), 0)
            self.assertEqual(main(['render', '--model', str(model), '--speed-kmh', '20', '--seconds', '0.1',
                                   '--sensor', 'sensor1', '--sensor', 'sensor3', '--wav', str(wav)]), 0)
        self.assertTrue(all(len(record.labels) == 2 for record in read_manifest(manifest)))
        self.assertEqual(load_bank(model).metadata['conditioner_fields'], ['speed_kmh'])
        with wave.open(str(wav), 'rb') as source:
            self.assertEqual((source.getnframes(), source.getnchannels()), (4800, 2))


if __name__ == '__main__':
    unittest.main()
