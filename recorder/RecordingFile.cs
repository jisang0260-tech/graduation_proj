using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SensorRecorder
{
    // Only the acquisition thread writes or finalizes this file.
    public sealed class RecordingFile : IDisposable
    {
        private StreamWriter writer;
        private readonly string path, partialPath, run;
        private readonly long startedUs;
        public readonly CaptureResult Result = new CaptureResult();

        public RecordingFile(string outputPath, int rate, bool demo, long nowUs)
        {
            CaptureOptions options = new CaptureOptions { Port = "stream", Rate = rate, Seconds = 1, OutputPath = outputPath };
            options.Validate();
            path = options.OutputPath;
            partialPath = path + ".partial";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Both paths are absolute and stay in the selected output directory.
            if (Path.GetDirectoryName(Path.GetFullPath(partialPath)) != Path.GetDirectoryName(path))
                throw new IOException("임시 파일과 CSV의 저장 폴더가 다릅니다.");
            FileStream file = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                writer = new StreamWriter(file, new UTF8Encoding(false));
                writer.WriteLine(CaptureEngine.Header);
                writer.Flush();
            }
            catch { file.Dispose(); throw; }
            run = (demo ? "demo_" : "") + (rate == 0 ? "max" : rate.ToString(CultureInfo.InvariantCulture) + "hz");
            startedUs = nowUs;
            Result.OutputPath = path;
        }

        public void Add(SensorFrame frame, long pcUs)
        {
            writer.WriteLine(run + "," + (pcUs - startedUs).ToString(CultureInfo.InvariantCulture) + "," + frame.Csv);
            Result.Add(frame);
        }

        public void Flush() { if (writer != null) writer.Flush(); }

        public CaptureResult Complete()
        {
            Dispose();
            // File.Move refuses to overwrite a file created during recording.
            File.Move(partialPath, path);
            return Result;
        }

        public string RecoveryPath { get { return partialPath; } }

        public void Dispose()
        {
            if (writer != null)
            {
                StreamWriter closing = writer;
                writer = null;
                closing.Dispose();
            }
        }
    }
}
