using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Numerics;

namespace SensorRecorder
{
    // Only the acquisition thread writes or finalizes this file.
    public sealed class RecordingFile : IDisposable
    {
        private StreamWriter writer;
        private readonly string path, partialPath, run;
        private readonly long startedUs;
        private readonly int sensorCount;
        public readonly CaptureResult Result = new CaptureResult();

        public RecordingFile(string outputPath, int rate, bool demo, long nowUs)
            : this(outputPath, rate, demo, nowUs, 3) { }

        public RecordingFile(string outputPath, int rate, bool demo, long nowUs, int sensorCount)
        {
            if (sensorCount < 1 || sensorCount > 3) throw new ArgumentOutOfRangeException("sensorCount");
            this.sensorCount = sensorCount;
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
            string computedPath = path + ".dft321.partial";
            int count = checked((int)Result.Rows);
            double[][] calculated = new double[sensorCount][];
            for (int sensor = 0; sensor < sensorCount; sensor++)
            {
                Complex[] x = new Complex[count], y = new Complex[count], z = new Complex[count];
                using (StreamReader input = new StreamReader(partialPath))
                {
                    input.ReadLine();
                    for (int row = 0; row < count; row++)
                    {
                        string line = input.ReadLine();
                        if (line == null) throw new IOException("원본 CSV 행 수가 맞지 않습니다.");
                        string[] fields = line.Split(','); int offset = 9 + sensor * 3;
                        x[row] = Double.Parse(fields[offset], CultureInfo.InvariantCulture);
                        y[row] = Double.Parse(fields[offset + 1], CultureInfo.InvariantCulture);
                        z[row] = Double.Parse(fields[offset + 2], CultureInfo.InvariantCulture);
                    }
                }
                calculated[sensor] = Dft321.Calculate(x, y, z);
            }
            using (FileStream computed = new FileStream(computedPath, FileMode.CreateNew, FileAccess.Write))
            using (StreamWriter output = new StreamWriter(computed, new UTF8Encoding(false)))
            using (StreamReader input = new StreamReader(partialPath))
            {
                string header = input.ReadLine();
                for (int sensor = 0; sensor < sensorCount; sensor++) header += ",s" + (sensor + 1) + "_dft321";
                output.WriteLine(header);
                for (int row = 0; row < count; row++)
                {
                    string line = input.ReadLine();
                    for (int sensor = 0; sensor < sensorCount; sensor++) line += "," + calculated[sensor][row].ToString("R", CultureInfo.InvariantCulture);
                    output.WriteLine(line);
                }
            }
            // Keep raw measurements intact until the enriched CSV is safely finalized.
            File.Move(computedPath, path);
            try { File.Delete(partialPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
