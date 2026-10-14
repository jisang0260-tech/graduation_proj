using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SensorRecorder
{
    public sealed class CaptureEngine
    {
        public const string Header = "run,pc_rx_us," + SensorFrame.Columns;

        public CaptureResult Run(CaptureOptions options, ISerialConnection serial, ICaptureClock clock,
            Func<bool> canceled, Action<CaptureProgress> progress)
        {
            bool opened = false;
            CaptureResult result = new CaptureResult();
            try
            {
                options.Validate();
                result.OutputPath = options.OutputPath;
                if (canceled()) { result.Canceled = true; return result; }
                serial.Open();
                opened = true;
                if (!clock.Delay(1200, canceled)) { result.Canceled = true; return result; }
                serial.WriteLine("s");
                if (!clock.Delay(150, canceled)) { result.Canceled = true; return result; }
                serial.DiscardInput();
                Directory.CreateDirectory(Path.GetDirectoryName(options.OutputPath));

                // CreateNew protects existing measurements even if a file appears after validation.
                using (FileStream file = new FileStream(options.OutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (StreamWriter writer = new StreamWriter(file, new UTF8Encoding(false)))
                {
                    writer.WriteLine(Header);
                    string run = options.Rate == 0 ? "max" : options.Rate.ToString(CultureInfo.InvariantCulture) + "hz";
                    long runStarted = clock.Microseconds;
                    long? firstReceived = null;
                    long lastReport = runStarted;
                    serial.WriteLine("g" + options.Rate.ToString(CultureInfo.InvariantCulture));

                    while (true)
                    {
                        if (canceled()) { result.Canceled = true; break; }
                        long now = clock.Microseconds;
                        if (firstReceived.HasValue && now - firstReceived.Value >= options.Seconds * 1000000L) break;
                        if (!firstReceived.HasValue && now - runStarted >= 8000000L)
                            throw new IOException("8초 동안 센서 데이터를 받지 못했습니다. 펌웨어·USB CDC·COM 포트를 확인해 주세요.");
                        string line;
                        try { line = serial.ReadLine(); }
                        catch (TimeoutException) { continue; }
                        if (String.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        SensorFrame frame;
                        if (!SensorFrame.TryParse(line, out frame)) { result.InvalidRows++; continue; }
                        if (frame.Rate != (ulong)options.Rate)
                            throw new IOException("보드의 목표 속도가 설정과 다릅니다. 다른 시리얼 프로그램을 닫고 다시 시작해 주세요.");
                        if (!firstReceived.HasValue) firstReceived = clock.Microseconds;
                        long pcUs = clock.Microseconds - runStarted;
                        writer.WriteLine(run + "," + pcUs.ToString(CultureInfo.InvariantCulture) + "," + frame.Csv);
                        result.Add(frame);
                        now = clock.Microseconds;
                        if (now - lastReport >= 250000L)
                        {
                            writer.Flush();
                            progress(new CaptureProgress { Rows = result.Rows, ReceiveGaps = result.ReceiveGaps,
                                InvalidRows = result.InvalidRows, ElapsedSeconds = (now - firstReceived.Value) / 1000000.0 });
                            lastReport = now;
                        }
                    }
                }
                return result;
            }
            finally
            {
                if (opened) { try { serial.WriteLine("s"); } catch { } }
                serial.Dispose();
            }
        }
    }
}
