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
    private const double SurfaceStrength = 0.8;

    private bool seen;
    private bool hasPrev;
    private uint timestampMs;
    private long received;
    private int speed;
    private float speedMps;
    private float accelY;
    private readonly float[] prevSusp = new float[4];
    private readonly float[] susp = new float[4];
    private readonly float[] suspVel = new float[4];
    private readonly float[] rumble = new float[4];
    private readonly int[] kerb = new int[4];

    public long Accepted { get; private set; }
    public long Paused { get; private set; }
    public float LastSuspFl { get { return susp[0]; } }
    public float LastAccelY { get { return accelY; } }
    public float LastSpeedMps { get { return speedMps; } }
    public float LastRumbleMax
    {
        get
        {
            return Math.Max(Math.Max(Math.Abs(rumble[0]), Math.Abs(rumble[1])),
                            Math.Max(Math.Abs(rumble[2]), Math.Abs(rumble[3])));
        }
    }

    public int Current(long now)
    {
        return seen && now - received <= Stopwatch.Frequency / 2 ? speed : -1;
    }

    public double SurfaceGain(string sensor)
    {
        double[] excite = new double[4];
        for (int i = 0; i < 4; i++)
            excite[i] = Math.Min(1.0, 0.7 * Math.Abs(rumble[i]) + 1.8 * suspVel[i]);

        double value;
        if (sensor == "handle_left") value = excite[0];
        else if (sensor == "handle_right") value = excite[1];
        else value = Math.Min(1.0, 0.5 * (excite[2] + excite[3]) + Math.Min(0.5, Math.Abs(accelY) / 12.0));
        return 1.0 + SurfaceStrength * value;
    }

    public bool KerbActive(string sensor)
    {
        if (sensor == "handle_left") return kerb[0] != 0;
        if (sensor == "handle_right") return kerb[1] != 0;
        return kerb[2] != 0 || kerb[3] != 0;
    }

    private static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

    public void Ingest(byte[] packet, int length, long now)
    {
        // Forza Horizon 5 "Data Out" (Dash) packet: 324 bytes, little-endian.
        if (length != PacketSize) return;
        int isRaceOn = BitConverter.ToInt32(packet, 0);
        if (isRaceOn == 0)
        {
            seen = false;
            hasPrev = false;
            Paused++;
            return;
        }
        if (isRaceOn != 1) return;

        uint nextTimestamp = BitConverter.ToUInt32(packet, 4);
        if (Current(now) >= 0 && unchecked((int)(nextTimestamp - timestampMs)) <= 0) return;

        float nextSpeedMps = BitConverter.ToSingle(packet, SpeedOffset);
        float nextAccelY = BitConverter.ToSingle(packet, 24);
        if (!IsFinite(nextSpeedMps) || !IsFinite(nextAccelY) || Math.Abs(nextSpeedMps) > MaxSpeedMps) return;

        uint dtMs = hasPrev ? unchecked(nextTimestamp - timestampMs) : 0;
        double dtSec = (dtMs >= 1 && dtMs <= 250) ? dtMs / 1000.0 : 0.0;

        for (int i = 0; i < 4; i++)
        {
            float sm = BitConverter.ToSingle(packet, 196 + i * 4);
            float rm = BitConverter.ToSingle(packet, 148 + i * 4);
            if (!IsFinite(sm) || !IsFinite(rm)) return;
            suspVel[i] = dtSec > 0 ? (float)(Math.Abs(sm - prevSusp[i]) / dtSec) : 0f;
            prevSusp[i] = sm;
            susp[i] = sm;
            rumble[i] = rm;
            kerb[i] = BitConverter.ToInt32(packet, 116 + i * 4);
        }

        timestampMs = nextTimestamp;
        speedMps = nextSpeedMps;
        accelY = nextAccelY;
        speed = (int)Math.Round(Math.Abs(nextSpeedMps) * 3.6, MidpointRounding.AwayFromZero);
        received = now;
        seen = true;
        hasPrev = true;
        Accepted++;
    }
}

internal sealed class LookupBridgeSignal
{
    public const int Rate = 48000;
    private const int LoopOverlap = Rate / 50;
    private const int Transition = Rate / 20;
    private const double PeakLimit = 0.25 * 32767.0;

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
    private double smoothSurface = 1.0;
    private double kerbPhase = 0.0;

    public LookupBridgeSignal(string directory, string sensor)
    {
        if (sensor != "handle_left" && sensor != "handle_right" && sensor != "seat")
            throw new ArgumentException("센서를 확인하세요.");

        int previousUpper = 0;
        foreach (string line in File.ReadLines(Path.Combine(directory, "clips.tsv")))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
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

    private int Find(int speed, bool clampHighSpeed)
    {
        if (speed < 0) return -1;
        int idx = clips.FindIndex(clip => speed >= clip.Lower && speed < clip.Upper);
        if (idx >= 0) return idx;
        if (clampHighSpeed && clips.Count > 0 && speed >= clips[clips.Count - 1].Upper)
            return clips.Count - 1;
        return -1;
    }

    public bool Supports(int speed, bool clampHighSpeed) { return Find(speed, clampHighSpeed) >= 0; }

    public string BinLabel(int speed, bool clampHighSpeed)
    {
        int idx = Find(speed, clampHighSpeed);
        if (idx < 0) return "RANGE";
        Clip c = clips[idx];
        bool clamped = speed >= c.Upper;
        return string.Format(CultureInfo.InvariantCulture, "{0}-{1}{2}", c.Lower, c.Upper, clamped ? "+" : "");
    }

    public void Render(int speed, short[] samples, double targetSurfaceGain, bool kerb, float speedMps, bool clampHighSpeed)
    {
        int next = Find(speed, clampHighSpeed);
        if (target != next)
        {
            Array.Copy(gains, from, gains.Length);
            target = next;
            transitionPosition = 0;
        }

        double surfaceEnd = next >= 0 ? Math.Max(1.0, Math.Min(2.0, targetSurfaceGain)) : 1.0;
        double surfaceStart = smoothSurface;
        double kerbHz = Math.Min(55.0, Math.Max(12.0, Math.Abs(speedMps) / 0.35));
        double kerbStep = 2.0 * Math.PI * kerbHz / Rate;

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

            double alpha = (i + 1) / (double)samples.Length;
            double mult = surfaceStart * (1.0 - alpha) + surfaceEnd * alpha;
            value *= mult;

            if (next >= 0 && kerb && Math.Abs(speedMps) > 1.0f)
            {
                kerbPhase += kerbStep;
                if (kerbPhase >= 2.0 * Math.PI) kerbPhase -= 2.0 * Math.PI;
                value += 0.06 * 32767.0 * Math.Sin(kerbPhase);
            }

            if (value > PeakLimit) value = PeakLimit;
            else if (value < -PeakLimit) value = -PeakLimit;
            samples[i] = (short)Math.Round(value);
            if (++position == Rate) position = LoopOverlap;
        }
        smoothSurface = surfaceEnd;
    }
}
