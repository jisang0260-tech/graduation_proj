using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using SensorRecorder;

public static class LiveSessionTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Wait(Func<bool> ready)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!ready()) { if (timer.Elapsed.TotalSeconds > 3) throw new Exception("Live test timeout"); Thread.Sleep(5); }
    }
    private sealed class Clock : ICaptureClock
    {
        public long Now;
        public long Microseconds { get { return Interlocked.Read(ref Now); } }
        public bool Delay(int ms, Func<bool> canceled) { Interlocked.Add(ref Now, ms * 1000L); return !canceled(); }
    }
    private sealed class Port : ISerialConnection
    {
        public readonly BlockingCollection<string> Lines = new BlockingCollection<string>();
        public bool Disposed;
        public void Open() { }
        public void DiscardInput() { }
        public void WriteLine(string command) { }
        public string ReadLine()
        {
            string line;
            if (!Lines.TryTake(out line, 20)) throw new TimeoutException();
            if (line == "disconnect") throw new IOException("USB disconnected");
            return line;
        }
        public void Dispose() { Disposed = true; }
        public void Frame(int seq)
        {
            Lines.Add(seq + "," + seq + "," + (seq * 1000 + 6) + ",100,0,0,1000,1900,1901,1902,1903,1904,1905,1906,1907,1908");
        }
    }

    private static void PreviewAndRecords(string directory)
    {
        Port port = new Port(); Clock clock = new Clock();
        string first = Path.Combine(directory, "manual-first.csv"), second = Path.Combine(directory, "manual-second.csv");
        using (LiveSession session = new LiveSession(1000, false, port, clock))
        {
            session.Start(); port.Frame(0); Wait(() => session.Snapshot(false).Connected);
            Check(!File.Exists(first) && !File.Exists(first + ".partial"), "Preview must not record");
            session.StartRecording(first); Wait(() => session.Snapshot(false).Recording);
            for (int i = 1; i <= 10; i++) port.Frame(i);
            Wait(() => session.Snapshot(false).RecordedRows == 10);
            Check(!File.Exists(first) && File.Exists(first + ".partial"), "Final CSV appears only at Record stop");
            session.StopRecording(); Wait(() => session.Snapshot(false).LastSavedPath == first && !session.Snapshot(false).Recording);
            string[] firstLines = File.ReadAllLines(first);
            Check(firstLines.Length == 11 && firstLines[1].Split(',')[2] == "1", "Record starts at the preview sequence boundary");
            Check(session.Snapshot(false).LastRecording.ReceivedHz == 1000, "Manual-record Hz uses device time");
            port.Frame(11); port.Frame(12); Wait(() => session.Snapshot(false).ReceivedRows == 13);
            Check(session.Snapshot(false).Connected && File.ReadAllLines(first).Length == 11, "Preview continues after Record stop");
            session.StartRecording(second); Wait(() => session.Snapshot(false).Recording);
            port.Frame(13); port.Frame(14); Wait(() => session.Snapshot(false).RecordedRows == 2);
            session.Disconnect(); Wait(() => !session.Snapshot(false).Running);
            Check(File.Exists(second) && File.ReadAllLines(second).Length == 3 && port.Disposed, "Disconnect finalizes a second recording");
            Check(!File.Exists(second + ".partial"), "Completed CSV has no partial file");
        }
        Console.WriteLine("PASS preview without recording, Record boundaries, repeat recording, continued preview and disconnect save");
    }

    private static void CollisionAndDisconnect(string directory)
    {
        Port port = new Port(); Clock clock = new Clock();
        string path = Path.Combine(directory, "collision.csv");
        using (LiveSession session = new LiveSession(1000, false, port, clock))
        {
            session.Start(); port.Frame(0); Wait(() => session.Snapshot(false).Connected);
            session.StartRecording(path); Wait(() => session.Snapshot(false).Recording);
            port.Frame(1); Wait(() => session.Snapshot(false).RecordedRows == 1);
            File.WriteAllText(path, "other measurement");
            session.StopRecording(); Wait(() => !session.Snapshot(false).Recording && !session.Snapshot(false).Pending);
            Check(File.ReadAllText(path) == "other measurement", "Do not overwrite a destination created mid-recording");
            Check(File.Exists(path + ".partial") && session.Snapshot(false).RecoveryPath == path + ".partial", "Keep recoverable data when finalization fails");
            Check(session.Snapshot(false).Connected, "File failure must not kill the preview");
        }
        port = new Port(); clock = new Clock(); path = Path.Combine(directory, "usb-failure.csv");
        using (LiveSession session = new LiveSession(1000, false, port, clock))
        {
            session.Start(); port.Frame(0); Wait(() => session.Snapshot(false).Connected);
            session.StartRecording(path); Wait(() => session.Snapshot(false).Recording);
            port.Frame(1); Wait(() => session.Snapshot(false).RecordedRows == 1);
            port.Lines.Add("disconnect"); Wait(() => !session.Snapshot(false).Running);
            Check(File.Exists(path) && File.ReadAllLines(path).Length == 2, "Save received frames when USB disconnects");
            Check(session.Snapshot(false).Error.Contains("USB disconnected") && port.Disposed, "Report USB error and release port");
        }
        Console.WriteLine("PASS destination collision recovery, uninterrupted preview and USB failure save");
    }

    private static void TimeoutsAndHistory(string directory)
    {
        Port port = new Port(); Clock clock = new Clock();
        using (LiveSession session = new LiveSession(1000, false, port, clock))
        {
            session.Start(); port.Frame(0); Wait(() => session.Snapshot(false).Connected);
            Interlocked.Add(ref clock.Now, 9000000L); Wait(() => !session.Snapshot(false).Running);
            Check(session.Snapshot(false).Error.Contains("8초"), "Detect a stalled sensor stream");
        }
        WaveformBuffer buffer = new WaveformBuffer(3);
        for (ulong i = 0; i < 10; i++) buffer.Add(new SensorFrame { Sequence = i });
        SensorFrame[] snapshot = buffer.Snapshot();
        Check(snapshot.Length == 3 && snapshot[0].Sequence == 7 && snapshot[2].Sequence == 9, "Bound waveform history in chronological order");
        string path = Path.Combine(directory, "demo-marking.csv");
        SensorFrame sample;
        SensorFrame.TryParse("0,0,6,100,0,0,1000,1900,1901,1902,1903,1904,1905,1906,1907,1908", out sample);
        using (RecordingFile demoFile = new RecordingFile(path, 1000, true, 0))
        {
            demoFile.Add(sample, 1000); demoFile.Complete();
        }
        Check(File.ReadAllLines(path)[1].StartsWith("demo_1000hz,"), "Clearly identify simulated CSV data");
        Console.WriteLine("PASS stream watchdog, bounded waveform history and demo CSV labeling");
    }

    public static void Run(string directory)
    {
        PreviewAndRecords(directory); CollisionAndDisconnect(directory); TimeoutsAndHistory(directory);
    }
}
