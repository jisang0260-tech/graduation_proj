using System;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Diagnostics;

namespace SensorRecorder
{
    public sealed class CaptureOptions
    {
        public string Port;
        public string OutputPath;
        public int Rate;
        public int Seconds;

        public void Validate()
        {
            if (String.IsNullOrWhiteSpace(Port)) throw new ArgumentException("포트를 선택해 주세요.");
            if (Rate < 0 || Rate > 10000) throw new ArgumentException("지원하지 않는 목표 속도입니다.");
            if (Seconds < 1 || Seconds > 3600) throw new ArgumentException("기록 시간은 1~3600초로 설정해 주세요.");
            if (String.IsNullOrWhiteSpace(OutputPath)) throw new ArgumentException("저장 파일을 선택해 주세요.");
            OutputPath = Path.GetFullPath(OutputPath);
            if (!String.Equals(Path.GetExtension(OutputPath), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("저장 파일의 확장자는 .csv여야 합니다.");
            if (File.Exists(OutputPath)) throw new IOException("이미 있는 파일입니다. 다른 파일 이름을 선택해 주세요.");
        }
    }

    public sealed class SensorFrame
    {
        public const string Columns = "seq,tick,device_us,acq_us,missed_ticks,short_writes,target_hz,s1_x,s1_y,s1_z,s2_x,s2_y,s2_z,s3_x,s3_y,s3_z";
        public ulong Sequence, DeviceUs, MissedTicks, ShortWrites, Rate;
        public string Csv;
        public int[] Axes;

        public static bool TryParse(string line, out SensorFrame frame)
        {
            frame = null;
            string[] fields = line.Split(',');
            if (fields.Length != 16) return false;
            ulong[] values = new ulong[16];
            for (int i = 0; i < values.Length; i++)
            {
                if (!UInt64.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
                if (i >= 7 && values[i] > 4095) return false;
            }
            int[] axes = new int[9];
            for (int i = 0; i < axes.Length; i++) axes[i] = (int)values[i + 7];
            frame = new SensorFrame { Sequence = values[0], DeviceUs = values[2],
                MissedTicks = values[4], ShortWrites = values[5], Rate = values[6], Csv = line, Axes = axes };
            return true;
        }
    }

    public sealed class CaptureResult
    {
        public string OutputPath;
        public long Rows, InvalidRows, ReceiveGaps, SequenceErrors, TimeErrors;
        public ulong FirstDeviceUs, LastDeviceUs, LastSequence, MissedTicks, ShortWrites;
        public bool Canceled;

        public double? ReceivedHz
        {
            get
            {
                if (Rows < 2 || LastDeviceUs <= FirstDeviceUs || SequenceErrors != 0 || TimeErrors != 0) return null;
                return (Rows - 1) * 1000000.0 / (LastDeviceUs - FirstDeviceUs);
            }
        }

        public void Add(SensorFrame frame)
        {
            if (Rows == 0) FirstDeviceUs = frame.DeviceUs;
            else
            {
                if (frame.Sequence <= LastSequence) SequenceErrors++;
                else ReceiveGaps += checked((long)(frame.Sequence - LastSequence - 1));
                if (frame.DeviceUs <= LastDeviceUs) TimeErrors++;
            }
            Rows++;
            LastDeviceUs = frame.DeviceUs;
            LastSequence = frame.Sequence;
            MissedTicks = frame.MissedTicks;
            ShortWrites = frame.ShortWrites;
        }
    }

    public sealed class CaptureProgress
    {
        public long Rows, ReceiveGaps, InvalidRows;
        public double ElapsedSeconds;
    }

    public interface ISerialConnection : IDisposable
    {
        void Open();
        void WriteLine(string command);
        void DiscardInput();
        string ReadLine();
    }

    public interface ICaptureClock
    {
        long Microseconds { get; }
        bool Delay(int milliseconds, Func<bool> canceled);
    }

    public sealed class CaptureClock : ICaptureClock
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        public long Microseconds { get { return (long)(clock.Elapsed.TotalMilliseconds * 1000); } }
        public bool Delay(int milliseconds, Func<bool> canceled)
        {
            long deadline = Microseconds + milliseconds * 1000L;
            while (Microseconds < deadline)
            {
                if (canceled()) return false;
                Thread.Sleep(20);
            }
            return !canceled();
        }
    }

    public sealed class SerialConnection : ISerialConnection
    {
        private readonly SerialPort port;
        public SerialConnection(string name)
        {
            port = new SerialPort(name, 115200, Parity.None, 8, StopBits.One);
            port.DtrEnable = true;
            // Native USB Serial/JTAG uses RTS transitions for reset/boot control.
            // Keep RTS inactive when opening, closing or reopening the data port.
            port.RtsEnable = false;
            port.ReadTimeout = 250;
            port.WriteTimeout = 1000;
            port.ReadBufferSize = 1048576;
            port.NewLine = "\n";
        }
        public void Open() { port.Open(); }
        public void WriteLine(string command) { port.WriteLine(command); }
        public void DiscardInput() { port.DiscardInBuffer(); }
        public string ReadLine() { return port.ReadLine().TrimEnd('\r'); }
        public void Dispose() { port.Dispose(); }
    }
}
