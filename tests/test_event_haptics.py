import contextlib
import csv
import io
import json
from pathlib import Path
import socket
import struct
import tempfile
import threading
import time
import unittest

import numpy as np

from hapticlab.cli import main
from hapticlab.event_decoder import EventRenderer, decode_events
from hapticlab.event_model import load_event_model
from hapticlab.runtime import run_udp
from hapticlab.telemetry import (
    FH5_CONTROLS,
    FH5_CONTROLS_OFFSET,
    FH5_HEADER,
    FH5_PACKET_SIZE,
    FH5_SPEED,
    FH5_SPEED_OFFSET,
)


class EventHapticsTests(unittest.TestCase):
    def test_measured_format_csv_to_learned_udp_audio(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            recordings = []
            for split, gain in [('train', 1), ('validation', 1.1)]:
                path = root / f'{split}.csv'
                with path.open('w', newline='') as output:
                    writer = csv.writer(output)
                    writer.writerow(['run', 'seq', 'device_us', 's1_x', 's1_y', 's1_z'])
                    for i in range(4000):
                        hz = 35 if i < 2000 else 70
                        value = 2000 + round(40 * gain * np.sin(2 * np.pi * hz * i / 1000))
                        writer.writerow(['test_fixture', i, 1000 * i, value, 2000, 2000])
                recordings.append({
                    'recording_id': split, 'split': split, 'boards': {'board2': path.name},
                    'segments': [{'event': 'straight', 'start_s': 0, 'end_s': 2},
                                 {'event': 'acceleration', 'start_s': 2, 'end_s': 4}],
                })
            manifest = root / 'labels.json'
            manifest.write_text(json.dumps({'schema_version': 1, 'recordings': recordings}), encoding='utf-8')
            path = root / 'model.npz'
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(main(['fit-events', '--manifest', str(manifest), '--model', str(path)]), 0)
            model = load_event_model(path)
            self.assertEqual(model.metadata['training_recordings'], ['train'])
            self.assertEqual(model.metadata['validation']['evaluated_windows'], 6)
            bank = decode_events(model)
            self.assertEqual(len(bank.waveforms), 2)
            for event, hz in [('straight', 35), ('acceleration', 70)]:
                index = bank.select('sensor3', event)
                clip = bank.waveforms[index]
                self.assertAlmostEqual(np.sqrt(np.mean(clip ** 2)), np.sqrt(model.power[index].sum()), places=8)
                frequencies = np.fft.rfftfreq(len(clip), 1 / bank.sample_rate_hz)
                self.assertAlmostEqual(frequencies[np.argmax(abs(np.fft.rfft(clip)))], hz, delta=1)
            self._verify_udp(bank)

    def _verify_udp(self, bank):
        renderer = EventRenderer(bank, ('sensor3',), sample_rate=8000)
        ready, address, received, errors = threading.Event(), [], [], []
        active = {event: threading.Event() for event in ('straight', 'acceleration')}

        class Capture:
            def write(self, block):
                index = renderer.current[0]
                event = bank.metadata['templates'][index]['event'] if index is not None else None
                received.append((event, block.copy()))
                if event in active and np.max(np.abs(block)) > 0.001:
                    active[event].set()

            def close(self):
                pass

        def status(message):
            info = json.loads(message)
            if 'listening' in info:
                address.append(tuple(info['listening']))
                ready.set()

        states = []

        def receive():
            try:
                states.append(run_udp(renderer, Capture(), port=0, seconds=0.9, timeout_s=0.12, status=status))
            except Exception as error:
                errors.append(error)
                ready.set()

        worker = threading.Thread(target=receive)
        worker.start()
        try:
            self.assertTrue(ready.wait(2))
            self.assertFalse(errors)
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
                for frame, (throttle, event) in enumerate([
                    (0.3, 'straight'),
                    (0.9, 'acceleration'),
                ], 1):
                    packet = bytearray(FH5_PACKET_SIZE)
                    FH5_HEADER.pack_into(packet, 0, 1, frame * 16, 9000.0, 900.0, 8000.0)
                    FH5_SPEED.pack_into(packet, FH5_SPEED_OFFSET, 180.0 / 3.6)
                    FH5_CONTROLS.pack_into(packet, FH5_CONTROLS_OFFSET, round(throttle * 255), 0, 4, 0)
                    sender.sendto(packet, address[0])
                    self.assertTrue(active[event].wait(0.3), event)
                    time.sleep(0.04)
        finally:
            worker.join(3)
        self.assertFalse(worker.is_alive())
        self.assertFalse(errors)
        self.assertEqual((states[0].accepted, states[0].rejected), (2, 0))
        self.assertEqual(sum(len(block) for _, block in received), 7200)
        self.assertTrue(np.all(received[-1][1] == 0))
