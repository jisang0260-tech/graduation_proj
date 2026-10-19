using System;
using System.IO;

namespace SensorRecorder
{
    public sealed class GroupSnapshot
    {
        public LiveSnapshot[] Boards;
        public bool Running, Connected, Recording, Finalizing;
        public string Error;
    }

    // One reader per board. Keep independent device times and a common PC clock.
    public sealed class BoardGroup : IDisposable
    {
        private readonly LiveSession[] sessions;
        private readonly ICaptureClock clock;
        private string error;
        private bool disconnecting;

        public BoardGroup(int rate, bool demo, bool split, string port1, string port2,
            ISerialConnection source1, ISerialConnection source2, ICaptureClock clock)
        {
            if (split && !demo && String.Equals(port1, port2, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("보드 1과 보드 2는 서로 다른 COM 포트를 선택해 주세요.");
            this.clock = clock;
            sessions = split ? new LiveSession[] {
                new LiveSession(rate, demo, source1, clock, 2), new LiveSession(rate, demo, source2, clock, 1)
            } : new LiveSession[] { new LiveSession(rate, demo, source1, clock) };
        }

        public void Start() { foreach (LiveSession session in sessions) session.Start(); }

        public static string BoardPath(string selectedPath, int board)
        {
            string full = Path.GetFullPath(selectedPath);
            return Path.Combine(Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full) +
                (board == 0 ? "_board1.csv" : "_board2.csv"));
        }

        public void StartRecording(string selectedPath)
        {
            GroupSnapshot state = Snapshot(false);
            if (state.Error != null) throw new IOException("오류를 확인한 뒤 다시 연결해 주세요. " + state.Error);
            if (!state.Connected || state.Recording || disconnecting)
                throw new InvalidOperationException("모든 보드의 파형 수신 후 Record를 눌러 주세요.");
            if (!String.Equals(Path.GetExtension(selectedPath), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("저장 파일의 확장자는 .csv여야 합니다.");
            string[] paths = new string[sessions.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                paths[i] = paths.Length == 1 ? selectedPath : BoardPath(selectedPath, i);
                new CaptureOptions { Port = "group", Rate = 1000, Seconds = 1, OutputPath = paths[i] }.Validate();
                if (File.Exists(paths[i] + ".partial")) throw new IOException("이미 있는 임시 기록입니다: " + paths[i] + ".partial");
            }
            error = null;
            long origin = clock.Microseconds;
            try { for (int i = 0; i < sessions.Length; i++) sessions[i].StartRecording(paths[i], origin); }
            catch { StopRecording(); throw; }
        }

        public void StopRecording() { foreach (LiveSession session in sessions) session.StopRecording(); }

        public void Disconnect()
        {
            disconnecting = true;
            foreach (LiveSession session in sessions) session.Disconnect();
        }

        public GroupSnapshot Snapshot(bool includeFrames)
        {
            GroupSnapshot result = new GroupSnapshot { Boards = new LiveSnapshot[sessions.Length], Connected = true };
            for (int i = 0; i < sessions.Length; i++)
            {
                LiveSnapshot s = sessions[i].Snapshot(includeFrames); result.Boards[i] = s;
                result.Running |= s.Running; result.Connected &= s.Connected;
                result.Recording |= s.Recording || s.Pending;
                result.Finalizing |= s.Finalizing;
                if (!String.IsNullOrEmpty(s.Error)) error = "보드 " + (i + 1) + ": " + s.Error;
            }
            if (sessions.Length == 2 && !disconnecting)
            {
                // Never let a failed half look like a healthy three-sensor capture.
                if (!result.Boards[0].Running || !result.Boards[1].Running) Disconnect();
                if (error != null && result.Recording) StopRecording();
            }
            result.Error = error;
            return result;
        }

        public void Dispose() { Disconnect(); foreach (LiveSession session in sessions) session.Dispose(); }
    }
}
