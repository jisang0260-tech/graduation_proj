using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using SensorRecorder;

public static class BoardGroupTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Wait(Func<bool> condition)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition()) { if (watch.Elapsed.TotalSeconds > 4) throw new Exception("Board group timeout"); Thread.Sleep(5); }
    }
    private sealed class Clock : ICaptureClock
    {
        public long Now = 100000;
        public long Microseconds { get { return Interlocked.Read(ref Now); } }
        public bool Delay(int ms, Func<bool> canceled) { return !canceled(); }
    }
    private sealed class Port : ISerialConnection
    {
        public readonly BlockingCollection<string> Lines = new BlockingCollection<string>();
        public readonly ConcurrentQueue<string> Commands = new ConcurrentQueue<string>();
        public volatile bool Started, Disposed;
        public bool Legacy;
        private int count = 3;
        public void Open() { }
        public void DiscardInput() { }
        public void WriteLine(string command)
        {
            Commands.Enqueue(command);
            if (command.StartsWith("c")) count = Int32.Parse(command.Substring(1));
            if (command.StartsWith("g")) { if (!Legacy) Lines.Add("# sensors=" + count); Started = true; }
        }
        public string ReadLine()
        {
            string line;
            if (!Lines.TryTake(out line, 20)) throw new TimeoutException();
            if (line == "disconnect") throw new IOException("USB lost on board two");
            return line;
        }
        public void Frame(int seq, int offset)
        {
            string line = seq + "," + seq + "," + (offset + seq * 1000) + ",100,0,0,1000";
            for (int a = 0; a < 9; a++) line += "," + (a < count * 3 ? 1800 + a + offset / 100 : 0);
            Lines.Add(line);
        }
        public void Dispose() { Disposed = true; }
    }
    private static BoardGroup Connect(Port a, Port b, Clock clock)
    {
        BoardGroup group = new BoardGroup(1000, false, true, "COM7", "COM8", a, b, clock);
        group.Start(); Wait(() => a.Started && b.Started);
        a.Frame(0, 6); b.Frame(0, 25006); Wait(() => group.Snapshot(false).Connected);
        return group;
    }
    private static void PairedCapture(string directory)
    {
        Port a = new Port(), b = new Port(); Clock clock = new Clock();
        using (BoardGroup group = Connect(a, b, clock))
        {
            string path = Path.Combine(directory, "paired.csv"), first = BoardGroup.BoardPath(path, 0), second = BoardGroup.BoardPath(path, 1);
            Check(!File.Exists(first) && !File.Exists(second), "Preview creates no board CSV");
            Check(Array.IndexOf(a.Commands.ToArray(), "c2") >= 0 && Array.IndexOf(b.Commands.ToArray(), "c1") >= 0, "Configure 2+1 before streaming");
            group.StartRecording(path); Wait(() => group.Snapshot(false).Boards[0].Recording && group.Snapshot(false).Boards[1].Recording);
            Interlocked.Exchange(ref clock.Now, 101000);
            a.Frame(1, 6); b.Frame(1, 25006); a.Frame(2, 6); b.Frame(2, 25006);
            Wait(() => group.Snapshot(false).Boards[0].RecordedRows == 2 && group.Snapshot(false).Boards[1].RecordedRows == 2);
            group.StopRecording(); Wait(() => !group.Snapshot(false).Recording);
            string[] x = File.ReadAllLines(first), y = File.ReadAllLines(second);
            Check(x.Length == 3 && y.Length == 3, "One Record saves both streams");
            Check(x[1].Split(',')[1] == "1000" && y[1].Split(',')[1] == "1000", "Both files share the same PC recording origin");
            Check(x[1].Split(',')[4] == "1006" && y[1].Split(',')[4] == "26006", "Keep independent device timestamps");
            Check(x[1].Split(',')[15] == "0" && y[1].Split(',')[12] == "0", "Inactive ADC slots are zero placeholders");
            Check(group.Snapshot(false).Boards[0].LastRecording.ReceivedHz == 1000 && group.Snapshot(false).Boards[1].LastRecording.ReceivedHz == 1000, "Compute Hz per board");
            a.Frame(3, 6); b.Frame(3, 25006); Wait(() => group.Snapshot(false).Boards[1].ReceivedRows == 4);
            Check(File.ReadAllLines(second).Length == 3, "Both previews continue without appending stopped files");
            string repeat = Path.Combine(directory, "paired-repeat.csv"); group.StartRecording(repeat);
            Wait(() => group.Snapshot(false).Boards[0].Recording && group.Snapshot(false).Boards[1].Recording);
            a.Frame(4, 6); b.Frame(4, 25006); Wait(() => group.Snapshot(false).Boards[1].RecordedRows == 1);
            group.Disconnect(); Wait(() => !group.Snapshot(false).Running);
            Check(File.Exists(BoardGroup.BoardPath(repeat, 0)) && File.Exists(BoardGroup.BoardPath(repeat, 1)), "Disconnect finalizes both files");
        }
        Console.WriteLine("PASS paired Record, common PC origin, independent device clocks, per-board Hz and repeat recording");
    }
    private static void FailureAndGuards(string directory)
    {
        bool duplicate = false;
        try { new BoardGroup(1000, false, true, "COM7", "com7", new Port(), new Port(), new Clock()); }
        catch (ArgumentException) { duplicate = true; }
        Check(duplicate, "Reject two readers on the same port");
        Port a = new Port(), b = new Port(); Clock clock = new Clock();
        using (BoardGroup group = new BoardGroup(1000, false, true, "COM7", "COM8", a, b, clock))
        {
            group.Start(); Wait(() => a.Started && b.Started); a.Frame(0, 6);
            Wait(() => group.Snapshot(false).Boards[0].Connected);
            bool blocked = false;
            try { group.StartRecording(Path.Combine(directory, "too-early.csv")); } catch (InvalidOperationException) { blocked = true; }
            Check(blocked, "Require both streams before Record");
        }
        a = new Port(); b = new Port();
        using (BoardGroup group = Connect(a, b, clock))
        {
            string path = Path.Combine(directory, "group-protected.csv");
            File.WriteAllText(BoardGroup.BoardPath(path, 1), "keep original");
            bool rejected = false;
            try { group.StartRecording(path); } catch (IOException) { rejected = true; }
            Check(rejected && !File.Exists(BoardGroup.BoardPath(path, 0) + ".partial"), "Validate both destinations before either recording starts");
            path = Path.Combine(directory, "group-lost.csv"); group.StartRecording(path);
            Wait(() => group.Snapshot(false).Boards[0].Recording && group.Snapshot(false).Boards[1].Recording);
            a.Frame(1, 6); b.Frame(1, 25006); Wait(() => group.Snapshot(false).Boards[1].RecordedRows == 1);
            b.Lines.Add("disconnect"); Wait(() => !group.Snapshot(false).Running);
            Check(a.Disposed && b.Disposed && group.Snapshot(false).Error.Contains("보드 2"), "Stop peer and identify failed board");
            Check(File.Exists(BoardGroup.BoardPath(path, 0)) && File.Exists(BoardGroup.BoardPath(path, 1)), "Preserve both recordings after USB loss");
        }
        a = new Port(); b = new Port { Legacy = true };
        using (BoardGroup group = new BoardGroup(1000, false, true, "COM7", "COM8", a, b, new Clock()))
        {
            group.Start(); Wait(() => a.Started && b.Started); a.Frame(0, 6); b.Frame(0, 6);
            Wait(() => !group.Snapshot(false).Running);
            Check(group.Snapshot(false).Error.Contains("펌웨어"), "Reject old firmware instead of plotting floating inputs");
        }
        Console.WriteLine("PASS duplicate port, paired overwrite protection, USB peer shutdown and old-firmware rejection");
    }
    private static void FileFailure(string directory)
    {
        Port a = new Port(), b = new Port();
        using (BoardGroup group = Connect(a, b, new Clock()))
        {
            string path = Path.Combine(directory, "write-failure.csv");
            string obstruction = BoardGroup.BoardPath(path, 1) + ".partial";
            Directory.CreateDirectory(obstruction);
            try
            {
                group.StartRecording(path);
                Wait(() => group.Snapshot(false).Error != null && !group.Snapshot(false).Recording);
                Check(File.Exists(BoardGroup.BoardPath(path, 0)), "Finalize peer when one recording file cannot open");
                Check(group.Snapshot(false).Connected, "File errors leave preview available");
            }
            finally { Directory.Delete(obstruction); }
        }
        Console.WriteLine("PASS both-board readiness and coordinated stop on a file creation failure");
    }
    public static void Run(string directory) { PairedCapture(directory); FailureAndGuards(directory); FileFailure(directory); }
}
