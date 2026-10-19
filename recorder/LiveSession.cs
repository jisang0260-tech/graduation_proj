using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SensorRecorder
{
    public sealed class LiveSnapshot
    {
        public bool Running, Connected, Recording, Pending, Demo, Finalizing;
        public long ReceivedRows, InvalidRows, MissingFrames, RecordedRows;
        public double? ReceivedHz;
        public string Message, Error, LastSavedPath, RecoveryPath;
        public CaptureResult LastRecording;
        public SensorFrame[] Frames;
    }

    public sealed class LiveSession : IDisposable
    {
        private sealed class Command { public string Path; public bool Stop; public long StartedUs; }
        private readonly object gate = new object();
        private readonly Queue<Command> commands = new Queue<Command>();
        private readonly WaveformBuffer history = new WaveformBuffer(65536);
        private readonly CaptureResult received = new CaptureResult();
        private readonly ISerialConnection serial;
        private readonly ICaptureClock clock;
        private readonly int rate;
        private readonly bool demo;
        private readonly int sensorCount;
        private Thread thread;
        private Thread finalizer;
        private volatile bool stopping;
        private bool running, connected, recording, pending, finalizing;
        private long recordedRows, invalidRows;
        private string message = "연결 준비 중", error, lastSavedPath, recoveryPath;
        private CaptureResult lastRecording;
        private RecordingFile file;

        public LiveSession(int rate, bool demo, ISerialConnection serial, ICaptureClock clock)
            : this(rate, demo, serial, clock, 3) { }

        public LiveSession(int rate, bool demo, ISerialConnection serial, ICaptureClock clock, int sensorCount)
        {
            if (rate < 0 || rate > 10000) throw new ArgumentOutOfRangeException("rate");
            if (sensorCount < 1 || sensorCount > 3) throw new ArgumentOutOfRangeException("sensorCount");
            this.rate = rate; this.demo = demo; this.serial = serial; this.clock = clock;
            this.sensorCount = sensorCount;
        }

        public void Start()
        {
            lock (gate)
            {
                if (thread != null) throw new InvalidOperationException("이미 시작한 연결입니다.");
                running = true;
                thread = new Thread(ReadLoop) { IsBackground = true, Name = "GY61 sensor stream" };
                thread.Start();
            }
        }

        public void StartRecording(string path)
        { StartRecording(path, clock.Microseconds); }

        public void StartRecording(string path, long startedUs)
        {
            lock (gate)
            {
                if (!connected || recording || pending || stopping) throw new InvalidOperationException("파형 수신 후 Record를 눌러 주세요.");
                pending = true;
                commands.Enqueue(new Command { Path = path, StartedUs = startedUs });
                message = "기록을 시작합니다.";
            }
        }

        public void StopRecording()
        {
            lock (gate)
            {
                if ((!recording && !pending) || stopping || finalizing) return;
                commands.Enqueue(new Command { Stop = true });
                message = "기록을 마무리하고 CSV를 저장합니다.";
            }
        }

        public void Disconnect() { stopping = true; }

        public LiveSnapshot Snapshot(bool includeFrames)
        {
            lock (gate)
                return new LiveSnapshot { Running = running, Connected = connected, Recording = recording,
                    Pending = pending, Demo = demo, Finalizing = finalizing, ReceivedRows = received.Rows, MissingFrames = received.ReceiveGaps,
                    InvalidRows = invalidRows, RecordedRows = recordedRows, ReceivedHz = received.ReceivedHz,
                    Message = message, Error = error, LastSavedPath = lastSavedPath, LastRecording = lastRecording,
                    RecoveryPath = recoveryPath, Frames = includeFrames ? history.Snapshot() : null };
        }

        private void ProcessCommands()
        {
            while (!stopping)
            {
                Command command;
                lock (gate) { if (commands.Count == 0) return; command = commands.Dequeue(); }
                try
                {
                    if (command.Stop) FinishRecording();
                    else
                    {
                        file = new RecordingFile(command.Path, rate, demo, command.StartedUs, sensorCount);
                        lock (gate)
                        {
                            recording = true; pending = false; recordedRows = 0; error = null; recoveryPath = null;
                            message = "기록 중 · 기록 종료를 누르면 CSV 저장을 완료합니다.";
                        }
                    }
                }
                catch (Exception failure)
                {
                    lock (gate) { error = failure.Message; pending = false; message = "CSV 기록을 시작하지 못했습니다."; }
                }
            }
        }

        private void FinishRecording()
        {
            if (file == null) return;
            RecordingFile closing = file;
            file = null;
            lock (gate)
            {
                recording = false; pending = true; finalizing = true;
                message = "DFT321 계산 중 · 전체 기록으로 CSV 열을 추가합니다.";
            }
            finalizer = new Thread(() => FinalizeRecording(closing)) { IsBackground = true, Name = "GY61 DFT321 CSV finalizer" };
            finalizer.Start();
        }

        private void FinalizeRecording(RecordingFile closing)
        {
            try
            {
                CaptureResult result = closing.Complete();
                lock (gate)
                {
                    lastRecording = result; lastSavedPath = result.OutputPath; recoveryPath = null;
                    message = "저장 완료 · 파형 미리보기를 계속합니다.";
                }
            }
            catch (Exception failure)
            {
                lock (gate)
                {
                    recoveryPath = closing.RecoveryPath;
                    error = "CSV 저장 마무리에 실패했습니다. 임시 기록을 보존했습니다: " + recoveryPath + "\n" + failure.Message;
                    message = "저장 오류 · 임시 기록 경로를 확인해 주세요.";
                }
            }
            finally
            {
                try { closing.Dispose(); } catch { }
                lock (gate) { recording = false; pending = false; finalizing = false; }
            }
        }

        private void ReadLoop()
        {
            bool opened = false;
            try
            {
                serial.Open(); opened = true;
                if (!clock.Delay(1200, () => stopping)) return;
                serial.WriteLine("s");
                if (!clock.Delay(150, () => stopping)) return;
                serial.DiscardInput();
                // Count 3 retains compatibility with the original single-board firmware.
                serial.WriteLine("c" + sensorCount);
                serial.WriteLine("g" + rate);
                bool configurationConfirmed = sensorCount == 3;
                long lastValidUs = clock.Microseconds, lastFlushUs = lastValidUs;
                while (!stopping)
                {
                    ProcessCommands();
                    if (clock.Microseconds - lastValidUs >= 8000000L)
                        throw new IOException("8초 동안 센서 신호가 없습니다. USB와 보드 펌웨어를 확인해 주세요.");
                    string line;
                    try { line = serial.ReadLine(); }
                    catch (TimeoutException) { continue; }
                    if (line == "# sensors=" + sensorCount) { configurationConfirmed = true; continue; }
                    if (String.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    SensorFrame frame;
                    if (!SensorFrame.TryParse(line, out frame))
                    {
                        lock (gate) invalidRows++;
                        if (file != null) file.Result.InvalidRows++;
                        continue;
                    }
                    if (frame.Rate != (ulong)rate) throw new IOException("센서의 목표 속도가 설정과 다릅니다. 다시 연결해 주세요.");
                    if (!configurationConfirmed) throw new IOException("2+1 구성을 지원하는 최신 GY61CsvTest 펌웨어를 두 보드에 업로드해 주세요.");
                    lastValidUs = clock.Microseconds;
                    lock (gate)
                    {
                        received.Add(frame); history.Add(frame);
                        if (!connected) { connected = true; message = "파형 미리보기 중 · Record를 누르면 저장을 시작합니다."; }
                    }
                    if (file != null)
                    {
                        file.Add(frame, lastValidUs);
                        lock (gate) recordedRows = file.Result.Rows;
                    }
                    if (lastValidUs - lastFlushUs >= 250000L)
                    {
                        if (file != null) file.Flush();
                        lastFlushUs = lastValidUs;
                    }
                }
            }
            catch (Exception failure) { lock (gate) { error = failure.Message; message = "연결이 종료되었습니다."; } }
            finally
            {
                FinishRecording();
                if (opened) { try { serial.WriteLine("s"); } catch { } }
                try { serial.Dispose(); } catch { }
                lock (gate) connected = false;
                if (finalizer != null) finalizer.Join();
                lock (gate)
                {
                    running = false; connected = false; pending = false; commands.Clear();
                    message = error != null ? "연결 종료 · 오류 내용을 확인해 주세요." : "연결 종료 · 저장된 CSV를 확인할 수 있습니다.";
                }
            }
        }

        public void Dispose()
        {
            Disconnect();
            Thread current;
            lock (gate) current = thread;
            // Finalizing a long FFT may exceed 2.5 s; do not abandon a CSV on close.
            if (current != null && current != Thread.CurrentThread) current.Join();
        }
    }
}
