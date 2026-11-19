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
    private const int Port = 5300;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if ((args.Length != 4 && args.Length != 6) || args[0] != "--clips" || args[2] != "--sensor" ||
                (args.Length == 6 && args[4] != "--wav"))
                throw new ArgumentException("재생 폴더와 센서를 확인하세요.");

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            using (var stopped = new ManualResetEvent(false))
            {
                socket.ExclusiveAddressUse = true;
                try { socket.Bind(new IPEndPoint(IPAddress.Loopback, Port)); }
                catch (SocketException error) { throw new IOException("Forza Horizon 5 UDP 포트 5300을 열지 못했습니다. " + error.Message); }
                socket.Blocking = false;
                var signal = new LookupBridgeSignal(args[1], args[3]);
                var input = new Thread(delegate()
                {
                    try { Console.ReadLine(); stopped.Set(); }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                input.Start();

                if (args.Length == 6)
                {
                    using (var wav = new LookupBridgeWav(args[5])) Run(socket, stopped, signal, null, wav);
                }
                else
                {
                    using (var audio = new LookupBridgeAudio()) Run(socket, stopped, signal, audio, null);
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

    private static void Run(Socket socket, ManualResetEvent stopped, LookupBridgeSignal signal,
        LookupBridgeAudio audio, LookupBridgeWav wav)
    {
        var packet = new byte[65536];
        var samples = new short[LookupBridgeAudio.BlockSize];
        var telemetry = new Fh5Speed();
        var clock = Stopwatch.StartNew();
        int lastReported = int.MinValue;
        long nextReport = 0;
        long blocks = 0;
        Console.WriteLine("READY");
        while (!stopped.WaitOne(0))
        {
            if (audio != null && !audio.WaitForBlock(stopped)) break;
            for (int queued = 0; queued < 256 && socket.Poll(0, SelectMode.SelectRead); queued++)
            {
                int length = socket.Receive(packet);
                telemetry.Ingest(packet, length, clock.ElapsedTicks);
            }
            long now = clock.ElapsedTicks;
            int speed = telemetry.Current(now);
            signal.Render(speed, samples);
            if (audio != null) audio.Write(samples);
            else wav.Write(samples);

            if (speed != lastReported && now >= nextReport)
            {
                if (speed < 0) Console.WriteLine("WAIT");
                else Console.WriteLine((signal.Supports(speed) ? "SPEED " : "RANGE ") + speed.ToString(CultureInfo.InvariantCulture));
                lastReported = speed;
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
}
