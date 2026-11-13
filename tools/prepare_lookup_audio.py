"""Package measured seat clips from a speed lookup and its labeled windows."""

import argparse
import csv
import math
import struct
import wave
from pathlib import Path


def read_rows(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        return list(csv.DictReader(stream))


def write_wav(destination, rate, samples):
    with wave.open(str(destination), 'wb') as wav:
        wav.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
        wav.writeframes(struct.pack(f'<{len(samples)}h', *samples))


def save_clip(source, destination, start, end):
    with wave.open(str(source), 'rb') as wav:
        if (wav.getnchannels(), wav.getsampwidth(), wav.getframerate()) != (1, 2, 48000):
            raise ValueError(f'Expected 48 kHz mono PCM16: {source}')
        rate = wav.getframerate()
        left, right = round(start * rate), round(end * rate)
        if not 0 <= left < right <= wav.getnframes():
            raise ValueError(f'Window outside source: {source}')
        wav.setpos(left)
        samples = list(struct.unpack(f'<{right-left}h', wav.readframes(right-left)))

    fade_frames = min(round(rate * 0.015), len(samples) // 2)
    for index in range(fade_frames):
        gain = 0.5 - 0.5 * math.cos(math.pi * index / (fade_frames - 1)) if fade_frames > 1 else 0
        samples[index] = round(samples[index] * gain)
        samples[-1-index] = round(samples[-1-index] * gain)
    write_wav(destination, rate, samples)
    return samples, rate


def speaker_preview(samples, rate):
    """Put the measured vibration's changing RMS on a 440 Hz carrier."""
    decay = math.exp(-1 / (0.015 * rate))
    power = 0.0
    envelope = []
    for sample in samples:
        power = decay * power + (1 - decay) * sample**2
        envelope.append(math.sqrt(power))
    peak = max(envelope)
    if peak == 0:
        return samples
    carrier_step = math.tau * 440 / rate
    fade_frames = round(rate * 0.03)
    return [round(9000 * level / peak * math.sin(i * carrier_step)
                  * min(1, i / fade_frames, (len(samples) - 1 - i) / fade_frames))
            for i, level in enumerate(envelope)]


def prepare(lookup_dir, wav_dir, output_dir):
    windows = {row['window_id']: row for row in read_rows(lookup_dir / 'labeled_windows.csv')}
    bins = read_rows(lookup_dir / 'speed_vibration_lookup.csv')
    output_dir.mkdir(parents=True, exist_ok=True)
    manifest = []
    previous_upper = 0
    for row in bins:
        lower, upper = (int(row[key]) for key in ('speed_min_kmh_inclusive', 'speed_max_kmh_exclusive'))
        count = int(row['windows'])
        window_id = row['seat_representative_window_id']
        if lower != previous_upper or upper <= lower or count < 0 or bool(count) != bool(window_id):
            raise ValueError(f'Invalid speed bin: {lower}–{upper}')
        previous_upper = upper
        if not count:
            continue
        window = windows[window_id]
        if window['status'] != 'included' or int(window['speed_bin_candidate_kmh']) != lower:
            raise ValueError(f'Invalid representative window: {window_id}')
        recording = window['recording']
        start, end = (float(window[key]) for key in ('csv_window_start_s', 'csv_window_end_s'))
        source = wav_dir / f'{recording}_sensor3_seat.wav'
        name = f'seat_{lower:02d}_{upper:02d}_kmh.wav'
        samples, rate = save_clip(source, output_dir / name, start, end)
        write_wav(output_dir / f'preview_{name}', rate, speaker_preview(samples, rate))
        manifest.append((str(lower), str(upper), name, recording, window_id,
                         f'{start:.3f}', f'{end:.3f}', str(count)))
    if not manifest:
        raise ValueError('No playable speed bins')
    (output_dir / 'clips.tsv').write_text(''.join('\t'.join(row) + '\n' for row in manifest), encoding='utf-8')
    return [row[2] for row in manifest]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('lookup_dir', type=Path)
    parser.add_argument('wav_dir', type=Path)
    parser.add_argument('output_dir', type=Path)
    args = parser.parse_args()
    print(f'Prepared {len(prepare(args.lookup_dir, args.wav_dir, args.output_dir))} seat clips.')


if __name__ == '__main__':
    main()
