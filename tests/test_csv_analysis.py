"""Exercise missing frames, missed deadlines and malformed input without hardware."""
import contextlib
import csv
import importlib.util
import io
import tempfile
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location('sensor_analysis', ROOT / 'tools' / 'CSV_분석.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
HEADER = 'run,pc_rx_us,seq,tick,device_us,acq_us,missed_ticks,short_writes,target_hz,s1_x,s1_y,s1_z,s2_x,s2_y,s2_z,s3_x,s3_y,s3_z'.split(',')


def test_diagnostics():
    with tempfile.TemporaryDirectory() as directory:
        directory = Path(directory)
        source = directory / 'synthetic.csv'
        with source.open('w', newline='', encoding='utf-8') as file:
            writer = csv.writer(file)
            writer.writerow(HEADER)
            for seq, tick, timestamp, missed in [(0, 0, 0, 0), (1, 1, 2000, 0), (3, 3, 6000, 0), (4, 4, 8000, 0)]:
                writer.writerow(['transport', timestamp, seq, tick, timestamp, 100, missed, 0, 500] + [2000] * 9)
            for seq, tick, timestamp, missed in [(0, 0, 0, 0), (1, 1, 2000, 0), (2, 3, 6000, 1)]:
                writer.writerow(['schedule', timestamp, seq, tick, timestamp, 100, missed, 0, 500] + [2000] * 9)
            writer.writerow(['broken', 'incomplete'])
        original = source.read_bytes()
        with contextlib.redirect_stdout(io.StringIO()):
            result = module.analyze(source, directory / 'analysis')
        runs = {item['run']: item for item in result['runs']}
        assert result['invalid_rows'] == 1
        assert runs['transport']['missing_received_frames_between_first_last'] == 1
        assert runs['transport']['acquisition_hz'] == 500
        assert runs['transport']['received_hz'] == 375
        assert runs['schedule']['missing_received_frames_between_first_last'] == 0
        assert runs['schedule']['missed_scheduled_ticks'] == 1
        assert runs['schedule']['acquisition_hz'] == 333.333
        assert runs['schedule']['intervals_over_1_5_target_period'] == 1
        assert source.read_bytes() == original
        assert (directory / 'analysis' / 'sampling_summary.csv').exists()
        assert (directory / 'analysis' / 'sampling_intervals.csv').exists()
        assert (directory / 'analysis' / 'sampling_results.json').exists()
        assert (directory / 'analysis' / 'invalid_rows.json').exists()


if __name__ == '__main__':
    test_diagnostics()
    print('CSV checks passed: receive loss, scheduled delay, measured Hz, malformed rows and source preservation.')
