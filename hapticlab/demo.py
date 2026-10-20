"""Explicitly synthetic fixture generation; never infer labels for real recordings."""
import csv
import json
from pathlib import Path

import numpy as np

from .audio import HapticRenderer, WavSink
from .dataset import build_dataset, save_dataset
from .manifest import write_manifest
from .model import evaluate_bank, fit_bank, save_bank
from .schema import CsvSource, Recording, SpeedLabel


def synthetic_csv(path, speed, phase, board):
    sample_rate, count = 1000, 4000
    time = np.arange(count) / sample_rate
    frequency, amplitude = (35, 30) if speed == 20 else (70, 65)
    axes, derived = [], []
    for sensor in range(2 if board == 1 else 1):
        xyz = np.stack([1900 + amplitude * np.sin(2 * np.pi * frequency * time + phase + axis + sensor * 0.3)
                        for axis in range(3)], axis=1).round().astype(int)
        f = np.fft.fft(xyz, axis=0)
        dft = np.real(np.fft.ifft(np.sqrt(np.sum(np.abs(f) ** 2, axis=1)) * np.exp(1j * np.angle(f.sum(axis=1)))))
        axes.append(xyz)
        derived.append(dft)
    columns = ['run', 'pc_rx_us', 'seq', 'tick', 'device_us', 'acq_us', 'missed_ticks', 'short_writes', 'target_hz']
    columns += [f's{s}_{axis}' for s in range(1, 4) for axis in 'xyz']
    columns += [f's{s + 1}_dft321' for s in range(len(axes))]
    with Path(path).open('x', encoding='utf-8', newline='') as output:
        writer = csv.writer(output)
        writer.writerow(columns)
        for i in range(count):
            row = ['demo_1000hz', i * 1000, i, i, i * 1000, 100, 0, 0, 1000]
            row += [int(value) for xyz in axes for value in xyz[i]] + [0] * (9 - len(axes) * 3)
            writer.writerow([*row, *(signal[i] for signal in derived)])


def run_demo(output_dir):
    root = Path(output_dir).resolve()
    root.mkdir(parents=True, exist_ok=True)
    if any(root.iterdir()):
        raise ValueError('데모는 비어 있는 새 폴더를 사용하세요.')
    records = []
    for split, phase in (('train', 0.1), ('validation', 0.9)):
        for speed in (20, 30):
            name = f'synthetic_{split}_{speed}'
            sources = []
            for board in (1, 2):
                filename = f'{name}_board{board}.csv'
                synthetic_csv(root / filename, speed, phase + board * 0.5, board)
                mapping = {'s1_dft321': 'sensor1', 's2_dft321': 'sensor2'} if board == 1 else {'s1_dft321': 'sensor3'}
                sources.append(CsvSource(filename, mapping))
            records.append(Recording(name, name, split, sources, [SpeedLabel(0, 3.9, speed, source='synthetic_demo')]))
    manifest = root / 'labels.json'
    write_manifest(manifest, records)
    dataset = build_dataset(manifest, allow_demo=True)
    save_dataset(root / 'dataset.npz', dataset)
    bank = fit_bank(dataset)
    save_bank(root / 'model.npz', bank)
    report = evaluate_bank(bank, dataset)
    (root / 'evaluation.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    for speed in (20, 30):
        renderer = HapticRenderer(bank)
        sink = WavSink(root / f'synthetic_{speed}kmh.wav', renderer.sample_rate, 1)
        try:
            for _ in range(20):
                sink.write(renderer.render(speed, 4800))
        finally:
            sink.close()
    return {'kind': 'synthetic_demo_only', 'directory': str(root), 'windows': len(dataset.items),
            'templates': len(bank.waveforms), 'report': report,
            'note': 'No real speed labels, no game connection and no physical audio output were used.'}
