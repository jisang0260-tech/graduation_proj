using System;
using System.Globalization;
using System.IO;
using SensorRecorder;

public static class Dft321CsvTests
{
    public static void Run(string directory)
    {
        for (int sensors = 1; sensors <= 3; sensors++)
        {
            string path = Path.Combine(directory, "dft" + sensors + ".csv");
            using (RecordingFile file = new RecordingFile(path, 2000, false, 0, sensors))
            {
                for (int i = 0; i < 7; i++)
                {
                    SensorFrame frame;
                    SensorFrame.TryParse(i + "," + i + "," + (i * 500) + ",100,0,0,2000,3,4,0,0,5,12,8,15,0", out frame);
                    file.Add(frame, i * 500);
                }
                file.Complete();
            }
            string[] lines = File.ReadAllLines(path);
            string[] columns = lines[0].Split(',');
            if (columns.Length != 18 + sensors || lines.Length != 8 || File.Exists(path + ".partial")) throw new Exception("DFT CSV shape or finalization failed");
            double[] expected = { 5, 13, 17 };
            for (int row = 1; row < lines.Length; row++)
            {
                string[] fields = lines[row].Split(',');
                for (int sensor = 0; sensor < sensors; sensor++)
                    if (columns[18 + sensor] != "s" + (sensor + 1) + "_dft321" ||
                        Math.Abs(Double.Parse(fields[18 + sensor], CultureInfo.InvariantCulture) - expected[sensor]) > 1e-9)
                        throw new Exception("Wrong per-sensor DFT321 value or column");
                if (fields[2] != (row - 1).ToString()) throw new Exception("DFT processing changed raw sequence");
            }
        }
        string emptyPath = Path.Combine(directory, "dft-empty.csv");
        using (RecordingFile file = new RecordingFile(emptyPath, 1000, false, 0, 1)) file.Complete();
        if (File.ReadAllLines(emptyPath).Length != 1) throw new Exception("Empty recording must finalize without synthetic values");
        Console.WriteLine("PASS per-sensor DFT columns, exact XYZ source selection, raw row preservation and empty recording");
    }
}
