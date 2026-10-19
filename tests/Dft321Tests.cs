using System;
using System.Numerics;
using SensorRecorder;

public static class Dft321Tests
{
    private static Complex[] Direct(Complex[] input, bool inverse)
    {
        int n = input.Length; Complex[] result = new Complex[n];
        for (int k = 0; k < n; k++) for (int j = 0; j < n; j++)
            result[k] += input[j] * Complex.FromPolarCoordinates(1, (inverse ? 2 : -2) * Math.PI * j * k / n);
        if (inverse) for (int k = 0; k < n; k++) result[k] /= n;
        return result;
    }
    public static void Run()
    {
        foreach (int n in new int[] { 0, 1, 2, 7, 16, 31, 100, 257 })
        {
            Complex[] x = new Complex[n], y = new Complex[n], z = new Complex[n];
            for (int i = 0; i < n; i++) { x[i] = 1900 + 321 * Math.Sin(i * 0.7); y[i] = 2010 + 17 * Math.Cos(i * 0.4); z[i] = 1500 + i % 11; }
            Complex[] expectedFft = Direct(x, false), actualFft = (Complex[])x.Clone();
            Dft321.Transform(actualFft, false);
            for (int i = 0; i < n; i++) if (Complex.Abs(actualFft[i] - expectedFft[i]) > 1e-6) throw new Exception("FFT differs from direct DFT at length " + n);
            Complex[] fx = Direct(x, false), fy = Direct(y, false), fz = Direct(z, false);
            for (int i = 0; i < n; i++) fx[i] = Complex.FromPolarCoordinates(Math.Sqrt(fx[i].Magnitude * fx[i].Magnitude + fy[i].Magnitude * fy[i].Magnitude + fz[i].Magnitude * fz[i].Magnitude), (fx[i] + fy[i] + fz[i]).Phase);
            Complex[] expected = Direct(fx, true);
            double[] actual = Dft321.Calculate(x, y, z);
            for (int i = 0; i < n; i++) if (Math.Abs(actual[i] - expected[i].Real) > 1e-6) throw new Exception("DFT321 formula mismatch at length " + n);
        }
        Console.WriteLine("PASS FFT and supplied DFT321 formula for empty, singleton, power-of-two and arbitrary lengths");
    }
}
