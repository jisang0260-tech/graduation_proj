import json
import socket
import threading
import time

from .telemetry import FH5_PACKET_FORMAT, TelemetryState


def run_udp(renderer, sink, host='127.0.0.1', port=5300, seconds=None, timeout_s=0.5, status=print):
    if not 0 <= port <= 65535 or (seconds is not None and seconds <= 0):
        raise ValueError('UDP 포트와 실행 시간을 확인하세요.')
    state = TelemetryState(timeout_s)
    stopped = threading.Event()
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    worker = None
    try:
        sock.bind((host, port))
        sock.settimeout(0.1)

        def receive():
            while not stopped.is_set():
                try:
                    packet, _ = sock.recvfrom(65535)
                    state.ingest(packet)
                except socket.timeout:
                    continue
                except OSError:
                    break

        worker = threading.Thread(target=receive, name='FH5 UDP receiver', daemon=True)
        worker.start()
        status(json.dumps({'listening': sock.getsockname(), 'format': FH5_PACKET_FORMAT,
                           'channels': renderer.sensors}, ensure_ascii=False))
        started = time.monotonic()
        last_status = started - 1
        frames = max(1, round(renderer.sample_rate * 0.01))
        frame_limit = round(seconds * renderer.sample_rate) if seconds is not None else None
        written = 0
        while frame_limit is None or written < frame_limit:
            cycle = time.monotonic()
            sample = state.current()
            condition = renderer.condition_for_telemetry(sample)
            block_size = frames if frame_limit is None else min(frames, frame_limit - written)
            sink.write(renderer.render(condition, block_size))
            written += block_size
            if cycle - last_status >= 1:
                status(json.dumps({'speed_kmh': sample.speed_kmh if sample else None,
                                   'format': sample.packet_format if sample else None,
                                   'rpm': sample.rpm if sample else None, 'condition': condition,
                                   'accepted': state.accepted, 'paused': state.paused,
                                   'rejected': state.rejected, 'last_error': state.last_error}, ensure_ascii=False))
                last_status = cycle
            # Relative sleeps accumulate Windows timer rounding and shorten WAVs.
            deadline = started + written / renderer.sample_rate
            stopped.wait(max(0, deadline - time.monotonic()))
    except KeyboardInterrupt:
        pass
    finally:
        stopped.set()
        sock.close()
        if worker:
            worker.join(1)
        sink.close()
    return state
