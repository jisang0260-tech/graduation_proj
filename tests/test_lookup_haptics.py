import csv
import json
from pathlib import Path
import tempfile
import threading
import unittest
import wave

import numpy as np

from hapticlab.audio import WavSink
from hapticlab.lookup_haptics import (
    LOOKUP_SENSORS,
    LookupSurfaceRenderer,
    load_fh5_packets,
    load_lookup_clips,
    replay_fh5_udp,
)
from hapticlab.runtime import run_udp
from hapticlab.telemetry import parse_packet
from tests.test_fh5_recorder import build_fh5_packet


def _make_synthetic_lookup_dir(root):
    root = Path(root)
    root.mkdir(parents=True, exist_ok=True)
    rate = 48000
    t = np.arange(rate, dtype=np.float64) / rate
    rows = [
        (0, 5, '00_05_kmh', 25.0, 0.04),
        (20, 25, '20_25_kmh', 40.0, 0.08),
        (45, 50, '45_50_kmh', 75.0, 0.12),
    ]
    manifest = []
    for lower, upper, name, hz, amp in rows:
        manifest.append('\t'.join([
            str(lower), str(upper), name, 'rec1', '1', '0.000', '1.000', '2', 'strict',
        ]))
        for idx, sensor in enumerate(LOOKUP_SENSORS):
            sig = amp * np.sin(2.0 * np.pi * (hz + idx * 5.0) * t)
            pcm = np.rint(sig * 32767).astype('<i2')
            with wave.open(str(root / f'{sensor}_{name}.wav'), 'wb') as out:
                out.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
                out.writeframes(pcm.tobytes())
    (root / 'clips.tsv').write_text('\n'.join(manifest) + '\n', encoding='utf-8')
    return root


class LookupHapticsTests(unittest.TestCase):
    def test_lookup_selection_and_spatial_surface_modulation(self):
        with tempfile.TemporaryDirectory() as folder:
            bank = load_lookup_clips(_make_synthetic_lookup_dir(Path(folder) / 'clips'))
            self.assertEqual(bank.select_index(22.0), 1)
            self.assertIsNone(bank.select_index(80.0, clamp_high_speed=False))
            self.assertEqual(bank.select_index(80.0, clamp_high_speed=True), 2)

            renderer = LookupSurfaceRenderer(
                bank,
                sensors=('handle_left', 'handle_right', 'seat'),
                gain=1.0,
                peak_limit=0.25,
                surface_strength=0.8,
            )
            smooth = parse_packet(build_fh5_packet(
                timestamp_ms=100,
                speed_kmh=22.0,
                accel_y=0.0,
                surface_rumble=(0.0, 0.0, 0.0, 0.0),
                susp_m=(0.0, 0.0, 0.0, 0.0),
                rumble_strip=(0, 0, 0, 0),
            ))
            # Let bin crossfade settle on smooth surface.
            for _ in range(8):
                base_block = renderer.render(renderer.condition_for_telemetry(smooth), 480)

            # Spike front-left surface rumble + suspension deflection only.
            rough_fl = parse_packet(build_fh5_packet(
                timestamp_ms=120,
                speed_kmh=22.0,
                accel_y=0.0,
                surface_rumble=(0.6, 0.0, 0.0, 0.0),
                susp_m=(0.02, 0.0, 0.0, 0.0),
                rumble_strip=(1, 0, 0, 0),
            ))
            cond = renderer.condition_for_telemetry(rough_fl)
            self.assertGreater(cond['surface_gain'][0], cond['surface_gain'][1])
            self.assertEqual(cond['kerb'], [1, 0, 0])
            rough_block = renderer.render(cond, 480)
            self.assertLessEqual(float(np.max(np.abs(rough_block))), 0.250001)
            self.assertGreater(float(np.sqrt(np.mean(rough_block[:, 0] ** 2))),
                               float(np.sqrt(np.mean(base_block[:, 0] ** 2))))

            # Stopped vehicle must gate out static off-road SurfaceRumble=0.12.
            stopped_dirt = parse_packet(build_fh5_packet(
                timestamp_ms=140,
                speed_kmh=0.5,
                accel_y=0.0,
                surface_rumble=(0.12, 0.12, 0.12, 0.12),
                susp_m=(0.02, 0.0, 0.0, 0.0),
                rumble_strip=(0, 0, 0, 0),
            ))
            stopped_cond = renderer.condition_for_telemetry(stopped_dirt)
            self.assertEqual(stopped_cond['surface_gain'], [1.0, 1.0, 1.0])

            # Silence cleanly after telemetry stops.
            for _ in range(8):
                silent = renderer.render(renderer.condition_for_telemetry(None), 480)
            self.assertTrue(np.all(silent == 0))

    def test_realtime_udp_replay_bin_and_csv_drives_lookup_wav(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            bank = load_lookup_clips(_make_synthetic_lookup_dir(root / 'clips'))
            bin_path = root / 'sample.bin'
            packets = [
                build_fh5_packet(
                    timestamp_ms=1000 + i * 20,
                    speed_kmh=22.0,
                    accel_y=1.5 if i % 3 == 0 else 0.1,
                    surface_rumble=(0.4, 0.2, 0.5, 0.5),
                    susp_m=(0.01 * (i % 2), 0.0, 0.015 * (i % 2), 0.0),
                    rumble_strip=(0, 0, 0, 0),
                )
                for i in range(12)
            ]
            bin_path.write_bytes(b''.join(packets))
            self.assertEqual(len(load_fh5_packets(bin_path)), 12)

            # Also verify open-Forza style CSV replay packing.
            csv_path = root / 'open.csv'
            with csv_path.open('w', encoding='utf-8', newline='') as stream:
                writer = csv.DictWriter(stream, fieldnames=[
                    'IsRaceOn', 'TimestampMS', 'Speed', 'AccelerationY',
                    'SurfaceRumbleFrontLeft', 'SuspensionTravelMetersFrontLeft', 'Gear',
                ])
                writer.writeheader()
                writer.writerow({
                    'IsRaceOn': 'True', 'TimestampMS': 500, 'Speed': 10.0,
                    'AccelerationY': 2.0, 'SurfaceRumbleFrontLeft': 0.6,
                    'SuspensionTravelMetersFrontLeft': 0.02, 'Gear': 2,
                })
            csv_packets = load_fh5_packets(csv_path)
            self.assertEqual(len(csv_packets), 1)
            self.assertAlmostEqual(parse_packet(csv_packets[0]).speed_kmh, 36.0, places=3)

            # Stream real UDP packets over loopback into run_udp + LookupSurfaceRenderer -> WAV.
            wav_path = root / 'live_out.wav'
            renderer = LookupSurfaceRenderer(bank, sensors=('handle_left', 'seat'), peak_limit=0.25)
            sink = WavSink(wav_path, renderer.sample_rate, len(renderer.sensors))
            ready = threading.Event()
            address, errors = [], []

            def on_status(msg):
                item = json.loads(msg)
                if 'listening' in item:
                    address.append(tuple(item['listening']))
                    ready.set()

            def listener():
                try:
                    run_udp(renderer, sink, host='127.0.0.1', port=0, seconds=0.55, timeout_s=0.1, status=on_status)
                except Exception as error:
                    errors.append(error)
                    ready.set()

            worker = threading.Thread(target=listener)
            worker.start()
            self.assertTrue(ready.wait(2))
            self.assertEqual(errors, [])

            replay_info = replay_fh5_udp(bin_path, host=address[0][0], port=address[0][1], speed_factor=2.0, status=None)
            self.assertEqual(replay_info['sent'], 12)
            worker.join(3)
            self.assertFalse(worker.is_alive())
            self.assertEqual(errors, [])

            with wave.open(str(wav_path), 'rb') as source:
                self.assertEqual((source.getframerate(), source.getnchannels(), source.getsampwidth()), (48000, 2, 2))
                pcm = np.frombuffer(source.readframes(source.getnframes()), dtype='<i2').reshape(-1, 2) / 32767.0
            self.assertGreater(float(np.max(np.abs(pcm))), 0.01)
            self.assertLessEqual(float(np.max(np.abs(pcm))), 0.2501)
            # Tail should have faded cleanly to silence after UDP stream ended.
            self.assertTrue(np.all(pcm[-480:] == 0))

    def test_per_sensor_highpass_and_continuous_iso8608_scaling(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder) / 'clips'
            root.mkdir(parents=True, exist_ok=True)
            rate = 48000
            t = np.arange(rate, dtype=np.float64) / rate
            sig_mix = 0.15 * np.sin(2.0 * np.pi * 10.0 * t) + 0.05 * np.sin(2.0 * np.pi * 60.0 * t)
            pcm = np.rint(sig_mix * 32767).astype('<i2')
            rows = [
                (0, 5, '00_05_kmh'),
                (20, 25, '20_25_kmh'),
                (60, 65, '60_65_kmh'),
            ]
            manifest = []
            for lower, upper, name in rows:
                manifest.append('\t'.join([
                    str(lower), str(upper), name, 'rec1', '1', '0.000', '1.000', '2', 'strict',
                ]))
                for sensor in LOOKUP_SENSORS:
                    with wave.open(str(root / f'{sensor}_{name}.wav'), 'wb') as out:
                        out.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
                        out.writeframes(pcm.tobytes())
            (root / 'clips.tsv').write_text('\n'.join(manifest) + '\n', encoding='utf-8')

            bank = load_lookup_clips(root)
            renderer = LookupSurfaceRenderer(
                bank,
                sensors=('handle_left', 'seat'),
                clamp_high_speed=True,
                monotonic_speed=False,
                target_rms=0.20,
            )
            hl_10hz = float(np.abs(np.fft.rfft(renderer._clips['handle_left'][1])[10]))
            seat_10hz = float(np.abs(np.fft.rfft(renderer._clips['seat'][1])[10]))
            self.assertLess(hl_10hz, 1.0)
            self.assertGreater(seat_10hz, 1000.0)

            def smooth_pkt(ts, spd):
                return parse_packet(build_fh5_packet(
                    timestamp_ms=ts,
                    speed_kmh=spd,
                    accel_y=0.0,
                    surface_rumble=(0.0, 0.0, 0.0, 0.0),
                    susp_m=(0.0, 0.0, 0.0, 0.0),
                    rumble_strip=(0, 0, 0, 0),
                ))

            # Intra-bin continuous scaling within 20-25 km/h.
            g_lo = renderer.condition_for_telemetry(smooth_pkt(100, 20.5))['surface_gain'][1]
            g_hi = renderer.condition_for_telemetry(smooth_pkt(120, 24.5))['surface_gain'][1]
            self.assertGreater(g_hi, g_lo)

            # High-speed ISO 8608 scaling above 65 km/h (exceeds old 1.45 cap up to 1.96).
            g_80 = renderer.condition_for_telemetry(smooth_pkt(140, 80.0))['surface_gain'][1]
            g_150 = renderer.condition_for_telemetry(smooth_pkt(160, 150.0))['surface_gain'][1]
            g_250 = renderer.condition_for_telemetry(smooth_pkt(180, 250.0))['surface_gain'][1]
            self.assertGreater(g_150, g_80)
            self.assertGreater(g_250, g_150)
            self.assertGreater(g_250, 1.45)
            self.assertLessEqual(g_250, 1.9601)


if __name__ == '__main__':
    unittest.main()
