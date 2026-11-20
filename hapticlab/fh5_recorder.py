import csv
from datetime import datetime
import json
from pathlib import Path
import socket
import time

from .telemetry import FH5_CSV_FIELDS, FH5_PACKET_FORMAT, parse_fh5_frame


CSV_COLUMNS = ('pc_rx_us', 'sender_ip', *FH5_CSV_FIELDS)


def local_ipv4_addresses():
    addresses = []
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.connect(('10.255.255.255', 1))
            primary = probe.getsockname()[0]
            if primary and not primary.startswith('127.'):
                addresses.append(primary)
    except OSError:
        pass
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ip = info[4][0]
            if ip and not ip.startswith('127.') and ip not in addresses:
                addresses.append(ip)
    except OSError:
        pass
    return addresses


def default_output_path(directory='captures'):
    stamp = datetime.now().strftime('%Y%m%d_%H%M%S')
    return Path(directory) / f'fh5_{stamp}.csv'


def record_fh5_udp(output_csv, host='0.0.0.0', port=5300, seconds=None,
                   include_paused=False, raw_bin=None, status=print):
    if not 0 <= port <= 65535 or (seconds is not None and seconds <= 0):
        raise ValueError('UDP 포트와 녹화 시간을 확인하세요.')

    csv_path = Path(output_csv)
    csv_path.parent.mkdir(parents=True, exist_ok=True)
    bin_path = Path(raw_bin) if raw_bin else None
    if bin_path is not None:
        bin_path.parent.mkdir(parents=True, exist_ok=True)

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    csv_file = None
    bin_file = None
    saved = 0
    paused = 0
    rejected = 0
    last_error = None
    last_frame = None
    last_sender = None
    last_active_ts = None
    last_active_at = None
    started = time.monotonic()
    last_status = started - 1.0

    try:
        sock.bind((host, port))
        sock.settimeout(0.1)
        csv_file = csv_path.open('x', encoding='utf-8', newline='')
        if bin_path is not None:
            bin_file = bin_path.open('xb')
        writer = csv.DictWriter(csv_file, fieldnames=CSV_COLUMNS)
        writer.writeheader()
        csv_file.flush()

        listening = sock.getsockname()
        status(json.dumps({
            'listening': listening,
            'local_ips': local_ipv4_addresses(),
            'format': FH5_PACKET_FORMAT,
            'csv': str(csv_path.resolve()),
            'raw_bin': str(bin_path.resolve()) if bin_path is not None else None,
            'include_paused': include_paused,
        }, ensure_ascii=False))

        while seconds is None or time.monotonic() - started < seconds:
            try:
                packet, sender = sock.recvfrom(65535)
                now = time.monotonic()
                try:
                    frame = parse_fh5_frame(packet)
                except ValueError as error:
                    rejected += 1
                    last_error = str(error)
                else:
                    if not frame.is_race_on:
                        paused += 1
                        last_active_ts = None
                        last_active_at = None
                        last_error = None
                        if include_paused:
                            row = frame.to_csv_dict()
                            row['pc_rx_us'] = round((now - started) * 1_000_000)
                            row['sender_ip'] = sender[0]
                            writer.writerow(row)
                            if bin_file is not None:
                                bin_file.write(packet)
                            saved += 1
                            last_frame = frame
                            last_sender = sender[0]
                            if saved % 60 == 0:
                                csv_file.flush()
                                if bin_file is not None:
                                    bin_file.flush()
                    elif (last_active_ts is not None and last_active_at is not None and
                          now - last_active_at <= 0.5 and frame.timestamp_ms <= last_active_ts):
                        rejected += 1
                        last_error = '중복 또는 역순 telemetry 프레임입니다.'
                    else:
                        row = frame.to_csv_dict()
                        row['pc_rx_us'] = round((now - started) * 1_000_000)
                        row['sender_ip'] = sender[0]
                        writer.writerow(row)
                        if bin_file is not None:
                            bin_file.write(packet)
                        saved += 1
                        last_frame = frame
                        last_sender = sender[0]
                        last_active_ts = frame.timestamp_ms
                        last_active_at = now
                        last_error = None
                        if saved % 60 == 0:
                            csv_file.flush()
                            if bin_file is not None:
                                bin_file.flush()
            except socket.timeout:
                now = time.monotonic()
            except OSError:
                break

            if now - last_status >= 1.0:
                rumble_max = (max(
                    abs(last_frame.surface_rumble_fl),
                    abs(last_frame.surface_rumble_fr),
                    abs(last_frame.surface_rumble_rl),
                    abs(last_frame.surface_rumble_rr),
                ) if last_frame is not None else None)
                status(json.dumps({
                    'saved': saved,
                    'paused': paused,
                    'rejected': rejected,
                    'speed_kmh': last_frame.speed_kmh if last_frame is not None else None,
                    'accel_y': round(last_frame.accel_y, 4) if last_frame is not None else None,
                    'surface_rumble_max': round(rumble_max, 4) if rumble_max is not None else None,
                    'susp_m_fl': round(last_frame.susp_m_fl, 4) if last_frame is not None else None,
                    'sender_ip': last_sender,
                    'last_error': last_error,
                }, ensure_ascii=False))
                last_status = now
    except KeyboardInterrupt:
        pass
    finally:
        sock.close()
        if csv_file is not None:
            csv_file.flush()
            csv_file.close()
        if bin_file is not None:
            bin_file.flush()
            bin_file.close()

    return {
        'csv': str(csv_path.resolve()),
        'raw_bin': str(bin_path.resolve()) if bin_path is not None else None,
        'saved': saved,
        'paused': paused,
        'rejected': rejected,
        'duration_s': round(time.monotonic() - started, 3),
        'last_error': last_error,
    }
