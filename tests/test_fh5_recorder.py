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

from hapticlab.cli import main
from hapticlab.fh5_recorder import CSV_COLUMNS, record_fh5_udp
from hapticlab.telemetry import (
    FH5_DASH,
    FH5_DASH_OFFSET,
    FH5_PACKET_SIZE,
    FH5_SLED,
    UnsupportedFormat,
    parse_fh5_frame,
)


def build_fh5_packet(
    *,
    is_race_on=1,
    timestamp_ms=1000,
    rpm=4200.0,
    speed_kmh=54.0,
    accel_y=1.25,
    norm_susp=(0.2, 0.25, 0.3, 0.35),
    rumble_strip=(1, 0, 1, 0),
    puddle=(0.0, 0.1, 0.0, 0.2),
    surface_rumble=(0.45, 0.4, 0.5, 0.55),
    susp_m=(0.04, 0.05, 0.06, 0.07),
    throttle=0.8,
    brake=0.2,
    gear=4,
    steer=-0.25,
):
    packet = bytearray(FH5_PACKET_SIZE)
    FH5_SLED.pack_into(
        packet,
        0,
        is_race_on,
        timestamp_ms,
        8500.0,
        900.0,
        rpm,
        0.1,
        accel_y,
        0.3,
        0.0,
        0.0,
        speed_kmh / 3.6,
        0.01,
        0.02,
        0.03,
        0.5,
        0.02,
        -0.01,
        *norm_susp,
        0.01,
        0.02,
        0.03,
        0.04,
        12.0,
        12.1,
        12.2,
        12.3,
        *rumble_strip,
        *puddle,
        *surface_rumble,
        0.0,
        0.0,
        0.0,
        0.0,
        0.05,
        0.06,
        0.07,
        0.08,
        *susp_m,
        101,
        3,
        750,
        2,
        6,
    )
    FH5_DASH.pack_into(
        packet,
        FH5_DASH_OFFSET,
        10.0,
        20.0,
        30.0,
        speed_kmh / 3.6,
        250000.0,
        400.0,
        80.0,
        81.0,
        82.0,
        83.0,
        0.5,
        0.9,
        123.4,
        0.0,
        0.0,
        12.5,
        12.5,
        1,
        1,
        round(throttle * 255),
        round(brake * 255),
        0,
        0,
        gear,
        round(steer * 127),
        0,
        0,
    )
    return bytes(packet)


class Fh5RecorderTests(unittest.TestCase):
    def test_parse_fh5_frame_reads_verified_road_and_suspension_offsets(self):
        packet = build_fh5_packet()
        self.assertEqual(len(packet), 324)
        # Double check raw struct offsets against the FH5 324B spec directly.
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 24)[0], 1.25, places=5)
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 68)[0], 0.2, places=5)
        self.assertEqual(struct.unpack_from('<i', packet, 116)[0], 1)
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 136)[0], 0.1, places=5)
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 148)[0], 0.45, places=5)
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 196)[0], 0.04, places=5)
        self.assertAlmostEqual(struct.unpack_from('<f', packet, 256)[0], 15.0, places=5)

        frame = parse_fh5_frame(packet)
        self.assertEqual(frame.is_race_on, 1)
        self.assertEqual(frame.timestamp_ms, 1000)
        self.assertAlmostEqual(frame.speed_kmh, 54.0, places=4)
        self.assertAlmostEqual(frame.accel_y, 1.25, places=5)
        self.assertAlmostEqual(frame.norm_susp_fl, 0.2, places=5)
        self.assertEqual((frame.rumble_strip_fl, frame.rumble_strip_fr), (1, 0))
        self.assertAlmostEqual(frame.puddle_fr, 0.1, places=5)
        self.assertAlmostEqual(frame.surface_rumble_fl, 0.45, places=5)
        self.assertAlmostEqual(frame.surface_rumble_rr, 0.55, places=5)
        self.assertAlmostEqual(frame.susp_m_fl, 0.04, places=5)
        self.assertEqual(frame.gear, 4)
        self.assertAlmostEqual(frame.steer, -32 / 127.0, places=4)

        with self.assertRaises(UnsupportedFormat):
            parse_fh5_frame(packet[:232])

    def test_record_fh5_udp_writes_csv_and_raw_bin_and_filters_paused_and_duplicates(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            csv_path = root / 'fh5_drive.csv'
            bin_path = root / 'fh5_drive.bin'
            ready = threading.Event()
            address, summary, errors = [], [], []

            def on_status(message):
                item = json.loads(message)
                if 'listening' in item:
                    address.append(tuple(item['listening']))
                    ready.set()

            def receiver():
                try:
                    summary.append(record_fh5_udp(
                        csv_path,
                        host='127.0.0.1',
                        port=0,
                        seconds=0.35,
                        raw_bin=bin_path,
                        status=on_status,
                    ))
                except Exception as error:
                    errors.append(error)
                    ready.set()

            worker = threading.Thread(target=receiver)
            worker.start()
            self.assertTrue(ready.wait(2))
            self.assertEqual(errors, [])

            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
                sender.sendto(build_fh5_packet(timestamp_ms=100, speed_kmh=36.0, surface_rumble=(0.2, 0.2, 0.2, 0.2)), address[0])
                sender.sendto(build_fh5_packet(timestamp_ms=100, speed_kmh=36.0), address[0])  # duplicate -> rejected
                sender.sendto(b'short', address[0])  # malformed -> rejected
                sender.sendto(build_fh5_packet(is_race_on=0, timestamp_ms=120), address[0])  # paused -> skipped
                sender.sendto(build_fh5_packet(timestamp_ms=140, speed_kmh=72.0, surface_rumble=(0.8, 0.7, 0.6, 0.5)), address[0])
                time.sleep(0.05)

            worker.join(3)
            self.assertFalse(worker.is_alive())
            self.assertEqual(errors, [])
            self.assertEqual(summary[0]['saved'], 2)
            self.assertEqual(summary[0]['paused'], 1)
            self.assertEqual(summary[0]['rejected'], 2)

            with csv_path.open(encoding='utf-8', newline='') as stream:
                rows = list(csv.DictReader(stream))
            self.assertEqual(tuple(rows[0].keys()), CSV_COLUMNS)
            self.assertEqual(len(rows), 2)
            self.assertAlmostEqual(float(rows[0]['speed_kmh']), 36.0, places=4)
            self.assertAlmostEqual(float(rows[0]['surface_rumble_fl']), 0.2, places=4)
            self.assertAlmostEqual(float(rows[1]['speed_kmh']), 72.0, places=4)
            self.assertAlmostEqual(float(rows[1]['surface_rumble_fl']), 0.8, places=4)
            self.assertEqual(rows[0]['sender_ip'], '127.0.0.1')
            self.assertEqual(bin_path.stat().st_size, FH5_PACKET_SIZE * 2)

            # Never overwrite an existing CSV file.
            with self.assertRaises(FileExistsError):
                record_fh5_udp(csv_path, host='127.0.0.1', port=0, seconds=0.05, status=lambda _: None)

    def test_cli_record_fh5_creates_csv(self):
        with tempfile.TemporaryDirectory() as folder:
            out_csv = Path(folder) / 'cli_fh5.csv'
            stdout = io.StringIO()
            with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(io.StringIO()):
                code = main(['record-fh5', '--host', '127.0.0.1', '--port', '0', '--seconds', '0.08', '--out', str(out_csv)])
            self.assertEqual(code, 0)
            self.assertTrue(out_csv.is_file())


if __name__ == '__main__':
    unittest.main()
