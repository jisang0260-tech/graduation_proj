using System;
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

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            string clipsDir = null;
            string sensor = null;
            string wavPath = null;
            string recordDir = null;
            int port = DefaultPort;
            bool noAudio = false;
            bool clampHighSpeed = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--clips" && i + 1 < args.Length) clipsDir = args[++i];
                else if (args[i] == "--sensor" && i + 1 < args.Length) sensor = args[++i];
                else if (args[i] == "--wav" && i + 1 < args.Length) wavPath = args[++i];
                else if (args[i] == "--record-dir" && i + 1 < args.Length) recordDir = args[++i];
                else if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--no-audio") noAudio = true;
                else if (args[i] == "--clamp") clampHighSpeed = true;
                else throw new ArgumentException("알 수 없는 옵션입니다: " + args[i]);
            }

            if (string.IsNullOrEmpty(clipsDir) || string.IsNullOrEmpty(sensor))
                throw new ArgumentException("재생 폴더(--clips)와 센서(--sensor)를 확인하세요.");

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            using (var stopped = new ManualResetEvent(false))
            {
                socket.ExclusiveAddressUse = true;
                try { socket.Bind(new IPEndPoint(IPAddress.Any, port)); }
                catch (SocketException error) { throw new IOException("Forza Horizon 5 UDP 포트 " + port + "을 열지 못했습니다. " + error.Message); }
                socket.Blocking = false;
                var signal = new LookupBridgeSignal(clipsDir, sensor);
                var input = new Thread(delegate()
                {
                    try { Console.ReadLine(); stopped.Set(); }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                input.Start();

                if (!string.IsNullOrEmpty(wavPath))
                {
                    using (var wav = new LookupBridgeWav(wavPath))
                        Run(socket, stopped, signal, sensor, null, wav, clampHighSpeed, recordDir);
                }
                else if (noAudio)
                {
                    Run(socket, stopped, signal, sensor, null, null, clampHighSpeed, recordDir);
                }
                else
                {
                    using (var audio = new LookupBridgeAudio())
                        Run(socket, stopped, signal, sensor, audio, null, clampHighSpeed, recordDir);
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

    private static void Run(Socket socket, ManualResetEvent stopped, LookupBridgeSignal signal, string sensor,
        LookupBridgeAudio audio, LookupBridgeWav wav, bool clampHighSpeed, string recordDir)
    {
        var packet = new byte[65536];
        var samples = new short[LookupBridgeAudio.BlockSize];
        var telemetry = new Fh5Speed();
        var clock = Stopwatch.StartNew();
        long nextReport = 0;
        long blocks = 0;
        bool wasActive = false;
        StreamWriter csvWriter = null;
        FileStream binStream = null;
        string csvPath = null;
        EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);

        try
        {
            if (!string.IsNullOrEmpty(recordDir))
            {
                Directory.CreateDirectory(recordDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                csvPath = Path.Combine(recordDir, "fh5_live_" + stamp + ".csv");
                string binPath = Path.Combine(recordDir, "fh5_live_" + stamp + ".bin");
                csvWriter = new StreamWriter(new FileStream(csvPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                csvWriter.WriteLine(Fh5Speed.CsvHeader);
                csvWriter.Flush();
                binStream = new FileStream(binPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                Console.WriteLine("RECORDING " + Path.GetFullPath(csvPath));
            }

            int boundPort = ((IPEndPoint)socket.LocalEndPoint).Port;
            Console.WriteLine("READY " + boundPort.ToString(CultureInfo.InvariantCulture));

            while (!stopped.WaitOne(0))
            {
                if (audio != null && !audio.WaitForBlock(stopped)) break;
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
                long now = clock.ElapsedTicks;
                int speed = telemetry.Current(now);
                double surfaceGain = speed >= 0 ? telemetry.SurfaceGain(sensor) : 1.0;
                bool kerb = speed >= 0 && telemetry.KerbActive(sensor);
                signal.Render(speed, samples, surfaceGain, kerb, telemetry.LastSpeedMps, clampHighSpeed);

                if (audio != null) audio.Write(samples);
                else if (wav != null) wav.Write(samples);

                if (now >= nextReport)
                {
                    if (speed < 0)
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
                        double sumSq = 0;
                        double peak = 0;
                        for (int i = 0; i < samples.Length; i++)
                        {
                            double v = samples[i] / 32767.0;
                            sumSq += v * v;
                            double av = Math.Abs(v);
                            if (av > peak) peak = av;
                        }
                        double rms = Math.Sqrt(sumSq / samples.Length);

                        var waveSb = new StringBuilder(PreviewPoints * 5);
                        int stride = Math.Max(1, samples.Length / PreviewPoints);
                        for (int k = 0; k < PreviewPoints; k++)
                        {
                            int idx = Math.Min(samples.Length - 1, k * stride);
                            if (k > 0) waveSb.Append(',');
                            waveSb.Append(samples[idx].ToString(CultureInfo.InvariantCulture));
                        }

                        string binLabel = signal.BinLabel(speed, clampHighSpeed);
                        Console.WriteLine(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE {0} {1} {2:0.0000} {3:0.0000} {4:0.00} {5:0.000} {6:0.000} {7} {8}",
                            speed, binLabel, rms, peak, surfaceGain,
                            telemetry.LastSuspFl, telemetry.LastRumbleMax, telemetry.Accepted, waveSb.ToString()
                        ));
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
