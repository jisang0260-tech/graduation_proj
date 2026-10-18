using System;

namespace SensorRecorder
{
    public sealed class WaveformBuffer
    {
        private readonly SensorFrame[] samples;
        private int next, count;
        public WaveformBuffer(int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException("capacity");
            samples = new SensorFrame[capacity];
        }
        public void Add(SensorFrame frame)
        {
            samples[next] = frame;
            next = (next + 1) % samples.Length;
            count = Math.Min(count + 1, samples.Length);
        }
        public SensorFrame[] Snapshot()
        {
            SensorFrame[] copy = new SensorFrame[count];
            int first = (next - count + samples.Length) % samples.Length;
            for (int i = 0; i < count; i++) copy[i] = samples[(first + i) % samples.Length];
            return copy;
        }
    }
}
