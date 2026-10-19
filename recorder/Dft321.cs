using System;
using System.Numerics;

namespace SensorRecorder
{
    public static class Dft321
    {
        // Forward FFT is unscaled; inverse FFT is divided by N (NumPy/SciPy convention).
        public static void Transform(Complex[] data, bool inverse)
        {
            int n = data.Length;
            if (n == 0) return;
            if (inverse) for (int i = 0; i < n; i++) data[i] = Complex.Conjugate(data[i]);
            if ((n & (n - 1)) == 0) Radix2(data);
            else Bluestein(data);
            if (inverse) for (int i = 0; i < n; i++) data[i] = Complex.Conjugate(data[i]) / n;
        }

        private static void Radix2(Complex[] a)
        {
            int n = a.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { Complex swap = a[i]; a[i] = a[j]; a[j] = swap; }
            }
            for (int length = 2; length <= n; length *= 2)
            {
                double angle = -2 * Math.PI / length;
                Complex step = new Complex(Math.Cos(angle), Math.Sin(angle));
                for (int start = 0; start < n; start += length)
                {
                    Complex w = Complex.One;
                    for (int k = 0; k < length / 2; k++)
                    {
                        Complex u = a[start + k], v = a[start + k + length / 2] * w;
                        a[start + k] = u + v; a[start + k + length / 2] = u - v; w *= step;
                    }
                }
                if (length == n) break;
            }
        }

        private static void Bluestein(Complex[] data)
        {
            int n = data.Length, m = 1;
            while (m < 2L * n - 1)
            {
                if (m >= 1 << 29) throw new InvalidOperationException("FFT 기록이 너무 큽니다. 원본 임시 CSV를 보존합니다.");
                m <<= 1;
            }
            Complex[] a = new Complex[m], b = new Complex[m];
            for (int i = 0; i < n; i++)
            {
                double angle = Math.PI * ((long)i * i % (2L * n)) / n;
                Complex chirp = new Complex(Math.Cos(angle), Math.Sin(angle));
                a[i] = data[i] * Complex.Conjugate(chirp);
                b[i] = chirp; if (i != 0) b[m - i] = chirp;
            }
            Radix2(a); Radix2(b);
            for (int i = 0; i < m; i++) a[i] *= b[i];
            Transform(a, true);
            for (int i = 0; i < n; i++)
            {
                double angle = Math.PI * ((long)i * i % (2L * n)) / n;
                data[i] = a[i] * new Complex(Math.Cos(angle), -Math.Sin(angle));
            }
        }

        public static double[] Calculate(Complex[] x, Complex[] y, Complex[] z)
        {
            if (x.Length != y.Length || x.Length != z.Length) throw new ArgumentException("XYZ 길이가 다릅니다.");
            Transform(x, false); Transform(y, false); Transform(z, false);
            for (int i = 0; i < x.Length; i++)
            {
                double power = x[i].Real * x[i].Real + x[i].Imaginary * x[i].Imaginary +
                    y[i].Real * y[i].Real + y[i].Imaginary * y[i].Imaginary +
                    z[i].Real * z[i].Real + z[i].Imaginary * z[i].Imaginary;
                Complex sum = x[i] + y[i] + z[i];
                double phase = Math.Atan2(sum.Imaginary, sum.Real);
                x[i] = Complex.FromPolarCoordinates(Math.Sqrt(power), phase);
            }
            Transform(x, true);
            double[] result = new double[x.Length];
            for (int i = 0; i < result.Length; i++) result[i] = x[i].Real;
            return result;
        }
    }
}
