"""Package one measured mono clip per sensor for each speed lookup window."""

import argparse
from collections import defaultdict
import csv
from statistics import median
import wave
from pathlib import Path

import numpy as np

CHANNELS = ('handle_left', 'handle_right', 'seat')
SENSOR_RATE = 1000
AUDIO_RATE = 48000


def read_rows(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        return list(csv.DictReader(stream))


def read_board(path, sensors):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        header = next(csv.reader(stream))
        columns = ['device_us', *(f's{i}_dft321_bp_5_200_ms2_est' for i in sensors)]
        data = np.loadtxt(stream, delimiter=',', usecols=[header.index(column) for column in columns], ndmin=2)
    if len(data) < 2 or not np.isfinite(data).all() or np.any(np.diff(data[:, 0]) <= 0):
        raise ValueError(f'Invalid time or sensor data: {path}')
    return (data[:, 0] - data[0, 0]) / 1e6, data[:, 1:]


def clip_samples(boards, start, end):
    frames = round((end - start) * SENSOR_RATE)
    if frames != SENSOR_RATE or start < 0:
        raise ValueError(f'Expected one second at {start}–{end}')
    grid = start + np.arange(frames) / SENSOR_RATE
    if any(grid[-1] > time[-1] + 0.00001 for time, _ in boards):
        raise ValueError(f'Window outside source: {start}–{end}')
    samples = np.column_stack([np.interp(grid, time, channel) for time, board in boards for channel in board.T])
    fade = np.sin(np.linspace(0, np.pi / 2, 15)) ** 2
    samples[:len(fade)] *= fade[:, None]
    samples[-len(fade):] *= fade[::-1, None]
    spectrum = np.fft.rfft(samples, axis=0)
    spectrum[-1] *= 0.5  # A Nyquist bin becomes a conjugate pair after upsampling.
    return np.fft.irfft(spectrum, n=AUDIO_RATE, axis=0) * (AUDIO_RATE / SENSOR_RATE)


def save_clip(destination, samples):
    pcm = np.rint(samples * 32767).astype('<i2')
    with wave.open(str(destination), 'wb') as wav:
        wav.setparams((1, 2, AUDIO_RATE, 0, 'NONE', 'not compressed'))
        wav.writeframes(pcm.tobytes())


def prepare(lookup_dir, converted_dir, output_dir):
    windows = {row['window_id']: row for row in read_rows(lookup_dir / 'labeled_windows.csv')}
    boundary_candidates = defaultdict(list)
    for window in windows.values():
        if window['status'] == 'speed_boundary_uncertain' and window['sync_status'] == 'matched':
            boundary_candidates[int(window['speed_bin_candidate_kmh'])].append(window)
    bins = read_rows(lookup_dir / 'speed_vibration_lookup.csv')
    output_dir.mkdir(parents=True, exist_ok=True)
    manifest = []
    waveforms = []
    captures = {}
    previous_upper = 0
    for row in bins:
        lower, upper = (int(row[key]) for key in ('speed_min_kmh_inclusive', 'speed_max_kmh_exclusive'))
        count = int(row['windows'])
        window_id = row['seat_representative_window_id']
        if lower != previous_upper or upper <= lower or count < 0 or bool(count) != bool(window_id):
            raise ValueError(f'Invalid speed bin: {lower}–{upper}')
        previous_upper = upper
        if count:
            window = windows[window_id]
            if window['status'] != 'included' or int(window['speed_bin_candidate_kmh']) != lower:
                raise ValueError(f'Invalid representative window: {window_id}')
            confidence = 'strict'
        else:
            candidates = boundary_candidates[lower]
            if not candidates:
                continue
            rms = 'seat_back_rms_ms2_est'
            center = median(float(candidate[rms]) for candidate in candidates)
            window = min(candidates, key=lambda candidate: (abs(float(candidate[rms]) - center), int(candidate['window_id'])))
            window_id, count = window['window_id'], len(candidates)
            confidence = 'estimated_speed'
        recording = window['recording']
        start, end = (float(window[key]) for key in ('csv_window_start_s', 'csv_window_end_s'))
        if recording not in captures:
            captures[recording] = [read_board(converted_dir / f're-{recording}_board{board}.csv', sensors)
                                   for board, sensors in ((1, (1, 2)), (2, (1,)))]
        name = f'{lower:02d}_{upper:02d}_kmh'
        waveforms.append((name, clip_samples(captures[recording], start, end)))
        manifest.append((str(lower), str(upper), name, recording, window_id,
                         f'{start:.3f}', f'{end:.3f}', str(count), confidence))
    if not manifest:
        raise ValueError('No playable speed bins')
    peak = max(float(np.max(np.abs(samples))) for _, samples in waveforms)
    if not peak > 0:
        raise ValueError('No nonzero measured waveforms')
    gain = .25 / peak
    for name, samples in waveforms:
        for channel, values in zip(CHANNELS, samples.T, strict=True):
            save_clip(output_dir / f'{channel}_{name}.wav', values * gain)
    (output_dir / 'clips.tsv').write_text(''.join('\t'.join(row) + '\n' for row in manifest), encoding='utf-8')
    return [row[2] for row in manifest]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('lookup_dir', type=Path)
    parser.add_argument('converted_dir', type=Path)
    parser.add_argument('output_dir', type=Path)
    args = parser.parse_args()
    print(f'Prepared {len(prepare(args.lookup_dir, args.converted_dir, args.output_dir))} speed bins with three mono clips each.')


if __name__ == '__main__':
    main()
