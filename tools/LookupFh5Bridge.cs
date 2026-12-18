using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

internal static class LookupFh5Bridge
{
    private const int DefaultPort = 5300;
    private const int PreviewPoints = 32;
    private const int SpecDecim = 20;      // 48000 / 20 = 2400 Hz
    private const int SpecFftSize = 512;   // 2400 / 512 = 4.6875 Hz/bin -> 65 bins = 0..300 Hz
    private const int SpecBins = 65;

    private sealed class SpecTracker
    {
        private readonly double[] ring = new double[SpecFftSize];
        private readonly double[] re = new double[SpecFftSize];
        private readonly double[] im = new double[SpecFftSize];
        private static readonly double[] Hann = BuildHann();
        private int pos = 0;

        private static double[] BuildHann()
        {
            var w = new double[SpecFftSize];
            for (int i = 0; i < SpecFftSize; i++)
                w[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (SpecFftSize - 1)));
            return w;
        }

        public void PushBlock(short[] samples)
        {
            for (int i = 0; i + SpecDecim <= samples.Length; i += SpecDecim)
            {
                double sum = 0;
                for (int k = 0; k < SpecDecim; k++) sum += samples[i + k];
                ring[pos] = (sum / SpecDecim) / 32767.0;
                if (++pos == SpecFftSize) pos = 0;
            }
        }

        public string ComputeDbCsv(out double peakHz)
        {
            for (int i = 0; i < SpecFftSize; i++)
            {
                int idx = (pos + i) % SpecFftSize;
                re[i] = ring[idx] * Hann[i];
                im[i] = 0.0;
            }
            // In-place radix-2 Cooley-Tukey FFT
            for (int i = 1, j = 0; i < SpecFftSize; i++)
            {
                int bit = SpecFftSize >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }
            for (int len = 2; len <= SpecFftSize; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wRe = Math.Cos(ang), wIm = Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < SpecFftSize; i += len)
                {
                    double curRe = 1.0, curIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        int u = i + k, v = u + half;
                        double tRe = re[v] * curRe - im[v] * curIm;
                        double tIm = re[v] * curIm + im[v] * curRe;
                        re[v] = re[u] - tRe; im[v] = im[u] - tIm;
                        re[u] += tRe; im[u] += tIm;
                        double nRe = curRe * wRe - curIm * wIm;
                        curIm = curRe * wIm + curIm * wRe;
                        curRe = nRe;
                    }
                }
            }

            // Convert bins 0..64 (0..300 Hz) to 0..99 representing -65 dB .. -5 dB
            var sb = new StringBuilder(SpecBins * 3);
            double bestMag = 0.0;
            int bestBin = 0;
            double norm = SpecFftSize * 0.25;
            for (int b = 0; b < SpecBins; b++)
            {
                double mag = Math.Sqrt(re[b] * re[b] + im[b] * im[b]) / norm;
                if (b >= 1 && mag > bestMag) { bestMag = mag; bestBin = b; }
                double db = 20.0 * Math.Log10(mag + 1e-6);
                int q = (int)Math.Round((db + 65.0) * (99.0 / 60.0));
                if (q < 0) q = 0;
                else if (q > 99) q = 99;
                if (b > 0) sb.Append(',');
                sb.Append(q.ToString(CultureInfo.InvariantCulture));
            }
            peakHz = (bestMag > 0.002) ? (bestBin * (2400.0 / SpecFftSize)) : 0.0;
            return sb.ToString();
        }
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            string clipsDir = null;
            string sensor = null;
            string mode = "single";
            string wavPath = null;
            string recordDir = null;
            string testKind = null;
            int port = DefaultPort;
            int handleDevice = -1;
            int seatDevice = -1;
            int testDevice = -1;
            double handleGain = 0.80;
            double seatGain = 1.00;
            double testGain = 1.00;
            bool noAudio = false;
            bool clampHighSpeed = false;
            bool listDevices = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--list-devices") listDevices = true;
                else if (args[i] == "--clips" && i + 1 < args.Length) clipsDir = args[++i];
                else if (args[i] == "--sensor" && i + 1 < args.Length) sensor = args[++i];
                else if (args[i] == "--mode" && i + 1 < args.Length) mode = args[++i];
                else if (args[i] == "--wav" && i + 1 < args.Length) wavPath = args[++i];
                else if (args[i] == "--record-dir" && i + 1 < args.Length) recordDir = args[++i];
                else if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--handle-device" && i + 1 < args.Length) handleDevice = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--seat-device" && i + 1 < args.Length) seatDevice = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--handle-gain" && i + 1 < args.Length) handleGain = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--seat-gain" && i + 1 < args.Length) seatGain = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--test-device" && i + 1 < args.Length) testDevice = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--test-kind" && i + 1 < args.Length) testKind = args[++i];
                else if (args[i] == "--gain" && i + 1 < args.Length) testGain = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--no-audio") noAudio = true;
                else if (args[i] == "--clamp") clampHighSpeed = true;
                else throw new ArgumentException("알 수 없는 옵션입니다: " + args[i]);
            }

            if (listDevices)
            {
                List<AudioDeviceInfo> devices = LookupBridgeAudio.ListOutputDevices();
                foreach (AudioDeviceInfo dev in devices)
                {
                    Console.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "DEV {0}\t{1}\t{2}",
                        dev.Id, dev.Channels, dev.Name));
                }
                return 0;
            }

            if (testDevice >= 0 || !string.IsNullOrEmpty(testKind))
            {
                if (string.IsNullOrEmpty(clipsDir) || testDevice < 0 || (testKind != "handle" && testKind != "seat"))
                    throw new ArgumentException("장치 테스트 옵션(--clips, --test-device, --test-kind handle|seat)을 확인하세요.");
                RunDeviceTest(clipsDir, (uint)testDevice, testKind, testGain);
                return 0;
            }

            if (string.IsNullOrEmpty(clipsDir))
                throw new ArgumentException("재생 폴더(--clips)를 확인하세요.");
            if (mode != "single" && mode != "dual")
                throw new ArgumentException("모드(--mode single|dual)를 확인하세요.");
            if (mode == "single" && string.IsNullOrEmpty(sensor))
                throw new ArgumentException("단일 모드에서는 센서(--sensor)를 지정하세요.");

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            using (var stopped = new ManualResetEvent(false))
            {
                socket.ExclusiveAddressUse = true;
                try { socket.Bind(new IPEndPoint(IPAddress.Any, port)); }
                catch (SocketException error) { throw new IOException("Forza Horizon 5 UDP 포트 " + port + "을 열지 못했습니다. " + error.Message); }
                socket.Blocking = false;

                var input = new Thread(delegate()
                {
                    try { Console.ReadLine(); stopped.Set(); }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                input.Start();

                if (mode == "dual")
                {
                    RunDual(socket, stopped, clipsDir, handleDevice, seatDevice, handleGain, seatGain, noAudio, clampHighSpeed, recordDir);
                }
                else
                {
                    var signal = new LookupBridgeSignal(clipsDir, sensor);
                    if (!string.IsNullOrEmpty(wavPath))
                    {
                        using (var wav = new LookupBridgeWav(wavPath))
                            RunSingle(socket, stopped, signal, sensor, null, wav, clampHighSpeed, recordDir);
                    }
                    else if (noAudio)
                    {
                        RunSingle(socket, stopped, signal, sensor, null, null, clampHighSpeed, recordDir);
                    }
                    else
                    {
                        uint devId = sensor == "seat"
                            ? (seatDevice >= 0 ? (uint)seatDevice : uint.MaxValue)
                            : (handleDevice >= 0 ? (uint)handleDevice : uint.MaxValue);
                        using (var audio = new LookupBridgeAudio(devId, 1, 3))
                            RunSingle(socket, stopped, signal, sensor, audio, null, clampHighSpeed, recordDir);
                    }
                }
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine("ERROR " + error.Message.Replace('\r', ' ').Replace('\n', ' '));
            return 1;
        }
    }

    private static void RunDeviceTest(string clipsDir, uint deviceId, string kind, double gain)
    {
        const int rate = LookupBridgeSignal.Rate;
        var stereo = new short[rate * 2];
        double peakLimit = 0.85 * 32767.0;
        if (kind == "handle")
        {
            var hl = new LookupBridgeSignal(clipsDir, "handle_left").GetClipForSpeed(32.0);
            var hr = new LookupBridgeSignal(clipsDir, "handle_right").GetClipForSpeed(32.0);
            int half = rate / 2;
            for (int i = 0; i < half; i++)
            {
                double v = peakLimit * Math.Tanh((hl[i] * gain) / peakLimit);
                stereo[2 * i] = (short)Math.Round(v);
                stereo[2 * i + 1] = 0;
            }
            for (int i = half; i < rate; i++)
            {
                double v = peakLimit * Math.Tanh((hr[i] * gain) / peakLimit);
                stereo[2 * i] = 0;
                stereo[2 * i + 1] = (short)Math.Round(v);
            }
        }
        else
        {
            var seat = new LookupBridgeSignal(clipsDir, "seat").GetClipForSpeed(32.0);
            for (int i = 0; i < rate; i++)
            {
                double v = peakLimit * Math.Tanh((seat[i] * gain) / peakLimit);
                short s = (short)Math.Round(v);
                stereo[2 * i] = s;
                stereo[2 * i + 1] = s;
            }
        }
        LookupBridgeAudio.PlayBlocking(deviceId, 2, stereo);
        Console.WriteLine("TEST_OK " + kind);
    }

    private static void ComputeMetrics(short[] samples, out double rms, out double peak, out double estHz, out string waveCsv)
    {
        double sumSq = 0;
        peak = 0;
        int crossings = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double v = samples[i] / 32767.0;
            sumSq += v * v;
            double av = Math.Abs(v);
            if (av > peak) peak = av;
            if (i > 0 && ((samples[i - 1] < 0 && samples[i] >= 0) || (samples[i - 1] >= 0 && samples[i] < 0)))
                crossings++;
        }
        rms = Math.Sqrt(sumSq / samples.Length);
        estHz = (rms > 0.005) ? (crossings * 0.5 * LookupBridgeSignal.Rate / samples.Length) : 0.0;

        var waveSb = new StringBuilder(PreviewPoints * 6);
        int stride = Math.Max(1, samples.Length / PreviewPoints);
        for (int k = 0; k < PreviewPoints; k++)
        {
            int idx = Math.Min(samples.Length - 1, k * stride);
            if (k > 0) waveSb.Append(',');
            waveSb.Append(samples[idx].ToString(CultureInfo.InvariantCulture));
        }
        waveCsv = waveSb.ToString();
    }

    private static void OpenRecorder(string recordDir, out StreamWriter csvWriter, out FileStream binStream)
    {
        csvWriter = null;
        binStream = null;
        if (string.IsNullOrEmpty(recordDir)) return;
        Directory.CreateDirectory(recordDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string csvPath = Path.Combine(recordDir, "fh5_live_" + stamp + ".csv");
        string binPath = Path.Combine(recordDir, "fh5_live_" + stamp + ".bin");
        csvWriter = new StreamWriter(new FileStream(csvPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        csvWriter.WriteLine(Fh5Speed.CsvHeader);
        csvWriter.Flush();
        binStream = new FileStream(binPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        Console.WriteLine("RECORDING " + Path.GetFullPath(csvPath));
    }

    private static void DrainUdp(Socket socket, Fh5Speed telemetry, byte[] packet, ref EndPoint remoteEp,
        Stopwatch clock, StreamWriter csvWriter, FileStream binStream)
    {
        for (int queued = 0; queued < 256 && socket.Poll(0, SelectMode.SelectRead); queued++)
        {
            int length = socket.ReceiveFrom(packet, ref remoteEp);
            long rxTicks = clock.ElapsedTicks;
            if (telemetry.Ingest(packet, length, rxTicks) && csvWriter != null)
            {
                long rxUs = (long)Math.Round(rxTicks * 1000000.0 / Stopwatch.Frequency);
                string senderIp = ((IPEndPoint)remoteEp).Address.ToString();
                csvWriter.WriteLine(Fh5Speed.FormatCsvRow(packet, rxUs, senderIp));
                binStream.Write(packet, 0, 324);
                if (telemetry.Accepted % 60 == 0)
                {
                    csvWriter.Flush();
                    binStream.Flush();
                }
            }
        }
    }

    private static void RunDual(Socket socket, ManualResetEvent stopped, string clipsDir,
        int handleDevice, int seatDevice, double handleGain, double seatGain,
        bool noAudio, bool clampHighSpeed, string recordDir)
    {
        var sigHl = new LookupBridgeSignal(clipsDir, "handle_left");
        var sigHr = new LookupBridgeSignal(clipsDir, "handle_right");
        var sigSeat = new LookupBridgeSignal(clipsDir, "seat");

        LookupBridgeAudio handleAudio = null;
        LookupBridgeAudio seatAudio = null;
        StreamWriter csvWriter = null;
        FileStream binStream = null;

        try
        {
            if (!noAudio)
            {
                if (handleDevice != -1)
                {
                    uint dev = handleDevice == -2 ? uint.MaxValue : (uint)handleDevice;
                    handleAudio = new LookupBridgeAudio(dev, 2, 4);
                }
                if (seatDevice != -1)
                {
                    uint dev = seatDevice == -2 ? uint.MaxValue : (uint)seatDevice;
                    seatAudio = new LookupBridgeAudio(dev, 2, 6);
                }
            }

            LookupBridgeAudio master = handleAudio ?? seatAudio;
            LookupBridgeAudio secondary = (handleAudio != null && seatAudio != null) ? seatAudio : null;

            var packet = new byte[65536];
            var hlBuf = new short[LookupBridgeAudio.BlockSize];
            var hrBuf = new short[LookupBridgeAudio.BlockSize];
            var seatBuf = new short[LookupBridgeAudio.BlockSize];
            var handleStereo = new short[LookupBridgeAudio.BlockSize * 2];
            var seatStereo = new short[LookupBridgeAudio.BlockSize * 2];

            var telemetry = new Fh5Speed();
            var specHl = new SpecTracker();
            var specSeat = new SpecTracker();
            var clock = Stopwatch.StartNew();
            long nextReport = 0;
            long blocks = 0;
            bool wasActive = false;
            EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);

            OpenRecorder(recordDir, out csvWriter, out binStream);
            int boundPort = ((IPEndPoint)socket.LocalEndPoint).Port;
            Console.WriteLine("READY " + boundPort.ToString(CultureInfo.InvariantCulture));

            while (!stopped.WaitOne(0))
            {
                if (master != null && !master.WaitForBlock(stopped)) break;
                DrainUdp(socket, telemetry, packet, ref remoteEp, clock, csvWriter, binStream);

                long now = clock.ElapsedTicks;
                double speedKmh = telemetry.CurrentSpeedKmh(now);
                double hlSurf = speedKmh >= 0 ? telemetry.SurfaceGain("handle_left") : 1.0;
                double hrSurf = speedKmh >= 0 ? telemetry.SurfaceGain("handle_right") : 1.0;
                double seatSurf = speedKmh >= 0 ? telemetry.SurfaceGain("seat") : 1.0;

                sigHl.Render(speedKmh, hlBuf, hlSurf, speedKmh >= 0 && telemetry.KerbActive("handle_left"), telemetry.LastSpeedMps, clampHighSpeed, handleGain);
                sigHr.Render(speedKmh, hrBuf, hrSurf, speedKmh >= 0 && telemetry.KerbActive("handle_right"), telemetry.LastSpeedMps, clampHighSpeed, handleGain);
                sigSeat.Render(speedKmh, seatBuf, seatSurf, speedKmh >= 0 && telemetry.KerbActive("seat"), telemetry.LastSpeedMps, clampHighSpeed, seatGain);
                specHl.PushBlock(hlBuf);
                specSeat.PushBlock(seatBuf);

                for (int i = 0; i < LookupBridgeAudio.BlockSize; i++)
                {
                    handleStereo[2 * i] = hlBuf[i];
                    handleStereo[2 * i + 1] = hrBuf[i];
                    seatStereo[2 * i] = seatBuf[i];
                    seatStereo[2 * i + 1] = seatBuf[i];
                }

                if (master != null)
                {
                    master.Write(master == handleAudio ? handleStereo : seatStereo);
                    if (secondary != null) secondary.TryWrite(seatStereo);
                }

                if (now >= nextReport)
                {
                    if (speedKmh < 0)
                    {
                        if (wasActive || nextReport == 0)
                        {
                            Console.WriteLine("WAIT");
                            wasActive = false;
                        }
                    }
                    else
                    {
                        wasActive = true;
                        double hlRms, hlPeak, hlHz, hrRms, hrPeak, hrHz, seatRms, seatPeak, seatHz;
                        string hlWave, hrWave, seatWave;
                        ComputeMetrics(hlBuf, out hlRms, out hlPeak, out hlHz, out hlWave);
                        ComputeMetrics(hrBuf, out hrRms, out hrPeak, out hrHz, out hrWave);
                        ComputeMetrics(seatBuf, out seatRms, out seatPeak, out seatHz, out seatWave);
                        double isoScale = sigSeat.ComputeSpeedScale(speedKmh, clampHighSpeed);
                        int speedInt = (int)Math.Round(speedKmh, MidpointRounding.AwayFromZero);
                        string binLabel = sigSeat.BinLabel(speedKmh, clampHighSpeed);
                        double hlPeakHz, seatPeakHz;
                        string hlSpec = specHl.ComputeDbCsv(out hlPeakHz);
                        string seatSpec = specSeat.ComputeDbCsv(out seatPeakHz);
                        Console.WriteLine(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE21 {0} {1} {2:0.0000} {3:0.0000} {4:0.0000} {5:0.00} {6:0.00} {7:0.00} {8:0.000} {9:0.000} {10} {11} {12} {13:0.000} {14:0.000} {15:0.0} {16:0.0}",
                            speedInt, binLabel, hlRms, hrRms, seatRms,
                            hlSurf * isoScale, hrSurf * isoScale, seatSurf * isoScale,
                            telemetry.LastSuspFl, telemetry.LastRumbleMax, telemetry.Accepted, hlWave, seatWave,
                            hlPeak, seatPeak, hlPeakHz, seatPeakHz
                        ));
                        Console.WriteLine("SPEC21 " + hlSpec + " " + seatSpec);
                    }
                    nextReport = now + Stopwatch.Frequency / 10;
                }

                if (master == null)
                {
                    ++blocks;
                    int waitMs = (int)Math.Max(0, blocks * 20 - clock.ElapsedMilliseconds);
                    if (stopped.WaitOne(waitMs)) break;
                }
            }
        }
        finally
        {
            if (handleAudio != null) handleAudio.Dispose();
            if (seatAudio != null) seatAudio.Dispose();
            if (csvWriter != null) { csvWriter.Flush(); csvWriter.Dispose(); }
            if (binStream != null) { binStream.Flush(); binStream.Dispose(); }
        }
    }

    private static void RunSingle(Socket socket, ManualResetEvent stopped, LookupBridgeSignal signal, string sensor,
        LookupBridgeAudio audio, LookupBridgeWav wav, bool clampHighSpeed, string recordDir)
    {
        var packet = new byte[65536];
        var samples = new short[LookupBridgeAudio.BlockSize];
        var telemetry = new Fh5Speed();
        var spec = new SpecTracker();
        var clock = Stopwatch.StartNew();
        long nextReport = 0;
        long blocks = 0;
        bool wasActive = false;
        StreamWriter csvWriter = null;
        FileStream binStream = null;
        EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);

        try
        {
            OpenRecorder(recordDir, out csvWriter, out binStream);
            int boundPort = ((IPEndPoint)socket.LocalEndPoint).Port;
            Console.WriteLine("READY " + boundPort.ToString(CultureInfo.InvariantCulture));

            while (!stopped.WaitOne(0))
            {
                if (audio != null && !audio.WaitForBlock(stopped)) break;
                DrainUdp(socket, telemetry, packet, ref remoteEp, clock, csvWriter, binStream);

                long now = clock.ElapsedTicks;
                double speedKmh = telemetry.CurrentSpeedKmh(now);
                double surfaceGain = speedKmh >= 0 ? telemetry.SurfaceGain(sensor) : 1.0;
                bool kerb = speedKmh >= 0 && telemetry.KerbActive(sensor);
                signal.Render(speedKmh, samples, surfaceGain, kerb, telemetry.LastSpeedMps, clampHighSpeed, 1.0);
                spec.PushBlock(samples);

                if (audio != null) audio.Write(samples);
                else if (wav != null) wav.Write(samples);

                if (now >= nextReport)
                {
                    if (speedKmh < 0)
                    {
                        if (wasActive || nextReport == 0)
                        {
                            Console.WriteLine("WAIT");
                            wasActive = false;
                        }
                    }
                    else
                    {
                        wasActive = true;
                        double rms, peak, estHz;
                        string waveCsv;
                        ComputeMetrics(samples, out rms, out peak, out estHz, out waveCsv);
                        double isoScale = signal.ComputeSpeedScale(speedKmh, clampHighSpeed);
                        int speedInt = (int)Math.Round(speedKmh, MidpointRounding.AwayFromZero);
                        string binLabel = signal.BinLabel(speedKmh, clampHighSpeed);
                        double peakHz;
                        string specCsv = spec.ComputeDbCsv(out peakHz);
                        Console.WriteLine(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE {0} {1} {2:0.0000} {3:0.0000} {4:0.00} {5:0.000} {6:0.000} {7} {8} {9:0.0}",
                            speedInt, binLabel, rms, peak, surfaceGain * isoScale,
                            telemetry.LastSuspFl, telemetry.LastRumbleMax, telemetry.Accepted, waveCsv, peakHz
                        ));
                        Console.WriteLine("SPEC1 " + specCsv);
                    }
                    nextReport = now + Stopwatch.Frequency / 10;
                }

                if (audio == null)
                {
                    ++blocks;
                    int waitMs = (int)Math.Max(0, blocks * 20 - clock.ElapsedMilliseconds);
                    if (stopped.WaitOne(waitMs)) break;
                }
            }
        }
        finally
        {
            if (csvWriter != null) { csvWriter.Flush(); csvWriter.Dispose(); }
            if (binStream != null) { binStream.Flush(); binStream.Dispose(); }
        }
    }
}
