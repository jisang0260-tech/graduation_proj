using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

internal sealed class Fh5Speed
{
    private const int PacketSize = 324;
    private const int SpeedOffset = 256;
    private const float MaxSpeedMps = 250f;
    private bool seen;
    private uint timestampMs;
    private long received;
    private int speed;

    public int Current(long now)
    {
        return seen && now - received <= Stopwatch.Frequency / 2 ? speed : -1;
    }

    public void Ingest(byte[] packet, int length, long now)
    {
        // Forza Horizon 5 "Data Out" (Dash) packet: 324 bytes, little-endian.
        // 0: IsRaceOn (int32), 4: TimestampMS (uint32), 256: Speed in m/s (float32).
        if (length != PacketSize) return;
        int isRaceOn = BitConverter.ToInt32(packet, 0);
        if (isRaceOn == 0)
        {
            seen = false;
            return;
        }
        if (isRaceOn != 1) return;

        uint nextTimestamp = BitConverter.ToUInt32(packet, 4);
        if (Current(now) >= 0 && unchecked((int)(nextTimestamp - timestampMs)) <= 0) return;

        float speedMps = BitConverter.ToSingle(packet, SpeedOffset);
        if (float.IsNaN(speedMps) || float.IsInfinity(speedMps) || Math.Abs(speedMps) > MaxSpeedMps) return;

        timestampMs = nextTimestamp;
        speed = (int)Math.Round(Math.Abs(speedMps) * 3.6, MidpointRounding.AwayFromZero);
        received = now;
        seen = true;
    }
}

internal sealed class LookupBridgeSignal
{
    public const int Rate = 48000;
    private const int LoopOverlap = Rate / 50;
    private const int Transition = Rate / 20;

    private sealed class Clip
    {
        public int Lower, Upper;
        public short[] Samples;
    }

    private readonly List<Clip> clips = new List<Clip>();
    private readonly double[] gains;
    private readonly double[] from;
    private int target = -1;
    private int transitionPosition = Transition;
    private int position = LoopOverlap;

    public LookupBridgeSignal(string directory, string sensor)
    {
        if (sensor != "handle_left" && sensor != "handle_right" && sensor != "seat")
            throw new ArgumentException("센서를 확인하세요.");

        int previousUpper = 0;
        foreach (string line in File.ReadLines(Path.Combine(directory, "clips.tsv")))
        {
            string[] fields = line.Split('\t');
            if (fields.Length != 9 || fields[2] != Path.GetFileName(fields[2]))
                throw new InvalidDataException("오디오 목록을 확인하세요.");
            var clip = new Clip {
                Lower = int.Parse(fields[0], CultureInfo.InvariantCulture),
                Upper = int.Parse(fields[1], CultureInfo.InvariantCulture),
                Samples = ReadPcm(Path.Combine(directory, sensor + "_" + fields[2] + ".wav"))
            };
            if (clip.Lower < previousUpper || clip.Upper <= clip.Lower)
                throw new InvalidDataException("속도 구간을 확인하세요.");
            clips.Add(clip);
            previousUpper = clip.Upper;
        }
        if (clips.Count == 0) throw new InvalidDataException("재생할 WAV가 없습니다.");
        gains = new double[clips.Count];
        from = new double[clips.Count];
    }

    private static short[] ReadPcm(string path)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException(path);
            reader.ReadUInt32();
            if (reader.ReadUInt32() != 0x45564157) throw new InvalidDataException(path);
            bool format = false;
            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                uint chunk = reader.ReadUInt32();
                uint length = reader.ReadUInt32();
                long next = reader.BaseStream.Position + length + (length & 1);
                if (next > reader.BaseStream.Length) break;
                if (chunk == 0x20746D66 && length >= 16)
                {
                    format = reader.ReadUInt16() == 1 && reader.ReadUInt16() == 1 &&
                        reader.ReadUInt32() == Rate && reader.ReadUInt32() == Rate * 2 &&
                        reader.ReadUInt16() == 2 && reader.ReadUInt16() == 16;
                }
                if (chunk == 0x61746164 && format && length == Rate * 2)
                {
                    var samples = new short[Rate];
                    Buffer.BlockCopy(reader.ReadBytes(Rate * 2), 0, samples, 0, Rate * 2);
                    return samples;
                }
                reader.BaseStream.Position = next;
            }
        }
        throw new InvalidDataException("48 kHz 모노 WAV가 필요합니다. " + Path.GetFileName(path));
    }

    private int Find(int speed)
    {
        return clips.FindIndex(clip => speed >= clip.Lower && speed < clip.Upper);
    }

    public bool Supports(int speed) { return Find(speed) >= 0; }

    public void Render(int speed, short[] samples)
    {
        int next = Find(speed);
        if (target != next)
        {
            Array.Copy(gains, from, gains.Length);
            target = next;
            transitionPosition = 0;
        }

        for (int i = 0; i < samples.Length; i++)
        {
            if (transitionPosition < Transition)
            {
                double progress = ++transitionPosition / (double)Transition;
                for (int j = 0; j < gains.Length; j++)
                    gains[j] = (1 - progress) * from[j] + (j == target ? progress : 0);
            }

            double value = 0;
            int head = position - (Rate - LoopOverlap);
            for (int j = 0; j < gains.Length; j++)
            {
                if (gains[j] == 0) continue;
                short[] wave = clips[j].Samples;
                double sample = wave[position];
                if (head >= 0)
                {
                    double mix = head / (double)(LoopOverlap - 1);
                    sample = sample * (1 - mix) + wave[head] * mix;
                }
                value += gains[j] * sample;
            }
            samples[i] = (short)Math.Round(value);
            if (++position == Rate) position = LoopOverlap;
        }
    }
}
