using System;
using System.Collections.Generic;
using System.IO;
using SensorRecorder;

public static class RecorderTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class FakeClock : ICaptureClock
    {
        public long Now;
        public long Microseconds { get { return Now; } }
        public bool Delay(int ms, Func<bool> canceled) { Now += ms * 1000L; return !canceled(); }
    }

    private sealed class FakeSerial : ISerialConnection
    {
        public readonly List<string> Commands = new List<string>();
        public bool Opened, Disposed, Discarded, FailOpen;
        public int Reads;
        public Func<int, string> Reader;
        public FakeClock Clock;
        public void Open() { if (FailOpen) throw new UnauthorizedAccessException("port busy"); Opened = true; }
        public void WriteLine(string command) { Commands.Add(command); }
        public void DiscardInput() { Discarded = true; }
        public string ReadLine() { Reads++; Clock.Now += 100000; return Reader(Reads); }
        public void Dispose() { Disposed = true; }
    }

    private static string Frame(int seq, int rate)
    {
        return seq + "," + seq + "," + (seq * 1000 + 6) + ",500,0,0," + rate +
            ",2000,2001,2002,2003,2004,2005,2006,2007,2008";
    }

    private static CaptureOptions Options(string directory, string name, int rate)
    {
        return new CaptureOptions { Port = "COM7", Rate = rate, Seconds = 1, OutputPath = Path.Combine(directory, name + ".csv") };
    }

    private static FakeSerial Serial(FakeClock clock, int rate)
    {
        return new FakeSerial { Clock = clock, Reader = delegate(int read) { return Frame(read - 1, rate); } };
    }

    private static void MustThrow<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void SuccessAndLoss(string directory)
    {
        FakeClock clock = new FakeClock();
        FakeSerial serial = Serial(clock, 1000);
        serial.Reader = delegate(int read)
        {
            if (read == 1) return "# firmware header";
            if (read == 2) return "broken,line";
            int seq = read - 3;
            if (seq >= 2) seq++;
            return Frame(seq, 1000);
        };
        CaptureOptions options = Options(directory, "success", 1000);
        int reports = 0;
        CaptureResult result = new CaptureEngine().Run(options, serial, clock, () => false, p => reports++);
        Check(result.Rows == 11 && result.InvalidRows == 1 && result.ReceiveGaps == 1, "row/loss diagnostics");
        Check(Math.Abs(result.ReceivedHz.Value - 10000000.0 / 11000) < 0.001, "device-time received Hz");
        Check(reports > 0 && serial.Discarded && serial.Disposed, "progress and cleanup");
        Check(String.Join(",", serial.Commands) == "s,g1000,s", "start/stop protocol");
        string[] lines = File.ReadAllLines(options.OutputPath);
        Check(lines[0] == CaptureEngine.Header && lines.Length == result.Rows + 1, "CSV header/count");
        for (int i = 1; i < lines.Length; i++) Check(lines[i].Split(',').Length == 18, "analysis-compatible CSV");
        Console.WriteLine("PASS CSV schema, malformed rows, frame loss, Hz and cleanup");
    }

    private static void Cancel(string directory)
    {
        FakeClock clock = new FakeClock();
        FakeSerial serial = Serial(clock, 1000);
        CaptureOptions options = Options(directory, "cancel", 1000);
        CaptureResult result = new CaptureEngine().Run(options, serial, clock, () => serial.Reads >= 3, p => { });
        Check(result.Canceled && result.Rows == 3, "cancel preserves rows");
        Check(File.ReadAllLines(options.OutputPath).Length == 4 && serial.Disposed, "cancel closes partial CSV");
        Check(serial.Commands[serial.Commands.Count - 1] == "s", "cancel stops board");
        Console.WriteLine("PASS cancellation saves partial measurements and stops board");
    }

    private static void Errors(string directory)
    {
        FakeClock clock = new FakeClock();
        FakeSerial serial = Serial(clock, 1000);
        CaptureOptions options = Options(directory, "timeout", 1000);
        serial.Reader = delegate(int read) { throw new TimeoutException(); };
        MustThrow<IOException>(() => new CaptureEngine().Run(options, serial, clock, () => false, p => { }));
        Check(serial.Disposed && serial.Commands[serial.Commands.Count - 1] == "s", "no-data cleanup");
        Check(File.ReadAllLines(options.OutputPath).Length == 1, "no-data output has only header");

        clock = new FakeClock(); serial = Serial(clock, 1000); options = Options(directory, "disconnect", 1000);
        serial.Reader = delegate(int read) { if (read == 3) throw new IOException("USB disconnected"); return Frame(read - 1, 1000); };
        MustThrow<IOException>(() => new CaptureEngine().Run(options, serial, clock, () => false, p => { }));
        Check(serial.Disposed && File.ReadAllLines(options.OutputPath).Length == 3, "disconnect saves partial CSV");

        clock = new FakeClock(); serial = Serial(clock, 1000); serial.FailOpen = true; options = Options(directory, "busy", 1000);
        MustThrow<UnauthorizedAccessException>(() => new CaptureEngine().Run(options, serial, clock, () => false, p => { }));
        Check(serial.Disposed && !File.Exists(options.OutputPath), "busy port creates no output");

        clock = new FakeClock(); serial = Serial(clock, 500); options = Options(directory, "wrong-rate", 1000);
        MustThrow<IOException>(() => new CaptureEngine().Run(options, serial, clock, () => false, p => { }));
        Check(serial.Disposed && File.ReadAllLines(options.OutputPath).Length == 1, "wrong-rate cleanup");
        Console.WriteLine("PASS missing data, USB disconnect, busy port and mismatched rate");
    }

    private static void PreserveExisting(string directory)
    {
        FakeClock clock = new FakeClock(); FakeSerial serial = Serial(clock, 1000);
        CaptureOptions options = Options(directory, "existing", 1000);
        File.WriteAllText(options.OutputPath, "original measurement");
        MustThrow<IOException>(() => new CaptureEngine().Run(options, serial, clock, () => false, p => { }));
        Check(File.ReadAllText(options.OutputPath) == "original measurement" && !serial.Opened, "existing data is protected");
        SensorFrame frame;
        Check(!SensorFrame.TryParse(Frame(0, 1000).Replace("2008", "4096"), out frame), "ADC range validation");
        Check(!SensorFrame.TryParse("-1" + Frame(0, 1000).Substring(1), out frame), "negative value validation");
        Console.WriteLine("PASS existing-file protection and ADC validation");
    }

    private static void MaxMode(string directory)
    {
        FakeClock clock = new FakeClock(); FakeSerial serial = Serial(clock, 0);
        CaptureOptions options = Options(directory, "max", 0);
        CaptureResult result = new CaptureEngine().Run(options, serial, clock, () => false, p => { });
        Check(serial.Commands.Contains("g0") && File.ReadAllLines(options.OutputPath)[1].StartsWith("max,"), "maximum-rate mode");
        Check(result.ReceiveGaps == 0, "normal sequential frames");
        Console.WriteLine("PASS unlimited mode and sequential frames");
    }

    public static int Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "gy61-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { Dft321Tests.Run(); Dft321CsvTests.Run(directory); SuccessAndLoss(directory); Cancel(directory); Errors(directory); PreserveExisting(directory); MaxMode(directory); LiveSessionTests.Run(directory); BoardGroupTests.Run(directory); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }
}
