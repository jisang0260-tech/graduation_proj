using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace SensorRecorder
{
    public sealed class DemoConnection : ISerialConnection
    {
        private readonly Stopwatch timer = new Stopwatch();
        private int rate = 1000;
        private ulong sequence;
        private bool running;
        private int sensorCount = 3;
        private bool headerPending;
        public void Open() { }
        public void DiscardInput() { }
        public void Dispose() { running = false; }
        public void WriteLine(string command)
        {
            if (command == "s") { running = false; return; }
            if (command.StartsWith("c", StringComparison.Ordinal)) sensorCount = Int32.Parse(command.Substring(1), CultureInfo.InvariantCulture);
            if (command.StartsWith("g", StringComparison.Ordinal))
            {
                rate = Int32.Parse(command.Substring(1), CultureInfo.InvariantCulture);
                sequence = 0;
                timer.Restart();
                running = true;
                headerPending = true;
            }
        }
        public string ReadLine()
        {
            if (!running) throw new TimeoutException();
            if (headerPending) { headerPending = false; return "# sensors=" + sensorCount; }
            int period = rate == 0 ? 500 : 1000000 / rate;
            double dueUs = sequence * (double)period;
            while (timer.Elapsed.TotalMilliseconds * 1000 < dueUs) Thread.Sleep(1);
            ulong deviceUs = sequence * (ulong)period + 6;
            string line = sequence + "," + sequence + "," + deviceUs + ",100,0,0," + rate;
            double t = deviceUs / 1000000.0;
            for (int sensor = 0; sensor < 3; sensor++)
                for (int axis = 0; axis < 3; axis++)
                {
                    double value = 1900 + axis * 120 + 350 * Math.Sin(t * (2.0 + axis * 0.6) + axis + sensor * 0.15);
                    line += "," + (sensor < sensorCount ? (int)value : 0).ToString(CultureInfo.InvariantCulture);
                }
            sequence++;
            return line;
        }
    }
}
