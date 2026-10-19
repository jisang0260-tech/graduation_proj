"""Optional numerical verification with NumPy; the Windows app does not need Python."""
import csv
import sys
from pathlib import Path

import numpy as np


def verify(path):
    with Path(path).open(encoding='utf-8-sig', newline='') as source:
        rows = list(csv.DictReader(source))
    if not rows:
        raise ValueError(f'No recorded rows: {path}')
    for sensor in range(1, 4):
        column = f's{sensor}_dft321'
        if column not in rows[0]:
            continue
        x, y, z = (np.array([float(row[f's{sensor}_{axis}']) for row in rows]) for axis in 'xyz')
        fx, fy, fz = np.fft.fft(x), np.fft.fft(y), np.fft.fft(z)
        magnitude = np.sqrt(fx * np.conj(fx) + fy * np.conj(fy) + fz * np.conj(fz))
        theta = np.angle(fx + fy + fz)
        expected = np.real(np.fft.ifft(magnitude * np.exp(1j * theta)))
        actual = np.array([float(row[column]) for row in rows])
        np.testing.assert_allclose(actual, expected, rtol=1e-9, atol=1e-6)
        print(f'PASS {Path(path).name}: {column}, N={len(actual)}, max_abs_error={np.max(np.abs(actual - expected)):.3g}')


if __name__ == '__main__':
    for filename in sys.argv[1:]:
        verify(filename)
