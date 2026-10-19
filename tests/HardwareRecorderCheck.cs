using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using SensorRecorder;

// Optional integration check. Uses real boards and writes new measurement files.
public static class HardwareRecorderCheck
{
    private static void Wait(BoardGroup group, Func<GroupSnapshot, bool> ready)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (true)
        {
            GroupSnapshot state = group.Snapshot(false);
            if (state.Error != null) throw new IOException(state.Error);
            if (ready(state)) return;
            if (timeout.Elapsed.TotalSeconds > 12) throw new IOException("Timed out waiting for both real sensor boards.");
            Thread.Sleep(10);
        }
    }

    public static int Main(string[] args)
    {
        if (args.Length != 3) { Console.Error.WriteLine("Usage: HardwareRecorderCheck.exe board1-port board2-port output-directory"); return 2; }
        try
        {
            Directory.CreateDirectory(args[2]);
            for (int connection = 1; connection <= 3; connection++)
            {
                using (BoardGroup group = new BoardGroup(1000, false, true, args[0], args[1],
                    new SerialConnection(args[0]), new SerialConnection(args[1]), new CaptureClock()))
                {
                    group.Start(); Wait(group, s => s.Connected);
                    for (int recording = 1; recording <= 2; recording++)
                    {
                        string path = Path.Combine(args[2], DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".csv");
                        group.StartRecording(path);
                        Wait(group, s => s.Boards[0].Recording && s.Boards[1].Recording &&
                            s.Boards[0].RecordedRows >= 1000 && s.Boards[1].RecordedRows >= 1000);
                        group.StopRecording(); Wait(group, s => !s.Recording);
                        GroupSnapshot stopped = group.Snapshot(false);
                        for (int board = 0; board < 2; board++)
                        {
                            string file = BoardGroup.BoardPath(path, board);
                            string[] rows = File.ReadAllLines(file);
                            CaptureResult result = stopped.Boards[board].LastRecording;
                            if (rows.Length < 1001 || !rows[0].StartsWith(CaptureEngine.Header + ",s1_dft321") || File.Exists(file + ".partial"))
                                throw new IOException("Real CSV finalization failed: " + file);
                            foreach (string row in rows)
                                if (row.Split(',').Length != (board == 0 ? 20 : 19)) throw new IOException("Invalid CSV schema: " + file);
                            if (result.ReceiveGaps != 0 || result.SequenceErrors != 0 || result.TimeErrors != 0)
                                throw new IOException("Non-contiguous real measurement frames: " + file);
                            if (!result.ReceivedHz.HasValue || Math.Abs(result.ReceivedHz.Value - 1000) > 10)
                                throw new IOException("Unexpected real device sample rate: " + file);
                            Console.WriteLine("PASS connection {0}, recording {1}, board {2}: {3} rows, {4:F3} Hz, {5}",
                                connection, recording, board + 1, result.Rows, result.ReceivedHz.Value, file);
                        }
                        long first = stopped.Boards[0].ReceivedRows, second = stopped.Boards[1].ReceivedRows;
                        Wait(group, s => s.Boards[0].ReceivedRows > first + 50 && s.Boards[1].ReceivedRows > second + 50);
                    }
                }
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
