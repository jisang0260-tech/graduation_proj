import json
import socket
import threading
import time

from .telemetry import TelemetryState


def run_udp(renderer, sink, host='127.0.0.1', port=20777, seconds=None, timeout_s=0.5, status=print):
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

        worker = threading.Thread(target=receive, name='F1 UDP receiver', daemon=True)
        worker.start()
        status(json.dumps({'listening': sock.getsockname(), 'format': 2025, 'channels': renderer.sensors}, ensure_ascii=False))
        started = time.monotonic()
        last_status = started - 1
        frames = max(1, round(renderer.sample_rate * 0.01))
        while seconds is None or time.monotonic() - started < seconds:
            cycle = time.monotonic()
            sample = state.current()
            sink.write(renderer.render(sample.speed_kmh if sample else None, frames))
            if cycle - last_status >= 1:
                status(json.dumps({'speed_kmh': sample.speed_kmh if sample else None,
                                   'accepted': state.accepted, 'rejected': state.rejected,
                                   'last_error': state.last_error}, ensure_ascii=False))
                last_status = cycle
            stopped.wait(max(0, frames / renderer.sample_rate - (time.monotonic() - cycle)))
    except KeyboardInterrupt:
        pass
    finally:
        stopped.set()
        sock.close()
        if worker:
            worker.join(1)
        sink.close()
    return state
