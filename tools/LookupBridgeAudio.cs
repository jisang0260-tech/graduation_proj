using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class AudioDeviceInfo
{
    public int Id;
    public string Name;
    public ushort Channels;
}

internal sealed class LookupBridgeAudio : IDisposable
{
    public const int BlockSize = 960; // 20 ms at 48 kHz
    private const int HeaderDone = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Alignment, Bits, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public IntPtr Data;
        public uint Length, Recorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveOutCapsW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
        public uint dwSupport;
    }

    private sealed class Block
    {
        public IntPtr Data, Header;
        public bool Prepared, Queued;
    }

    private static readonly uint HeaderSize = (uint)Marshal.SizeOf(typeof(Header));
    private static readonly int FlagsOffset = Marshal.OffsetOf(typeof(Header), "Flags").ToInt32();
    private readonly AutoResetEvent completed = new AutoResetEvent(false);
    private readonly Block[] blocks;
    private readonly int channels;
    private readonly int blockBytes;
    private IntPtr device;
    private int next;

    public static List<AudioDeviceInfo> ListOutputDevices()
    {
        var list = new List<AudioDeviceInfo>();
        uint count = waveOutGetNumDevs();
        uint capsSize = (uint)Marshal.SizeOf(typeof(WaveOutCapsW));
        for (uint i = 0; i < count; i++)
        {
            WaveOutCapsW caps = new WaveOutCapsW();
            if (waveOutGetDevCapsW(i, ref caps, capsSize) == 0)
            {
                list.Add(new AudioDeviceInfo {
                    Id = (int)i,
                    Name = (caps.szPname ?? ("Device " + i)).TrimEnd('\0', ' '),
                    Channels = caps.wChannels
                });
            }
        }
        return list;
    }

    public LookupBridgeAudio(uint deviceId = uint.MaxValue, ushort channelCount = 1, int blockCount = 3)
    {
        if (channelCount < 1 || channelCount > 2)
            throw new ArgumentOutOfRangeException("channelCount");
        if (blockCount < 2) blockCount = 2;
        channels = channelCount;
        blockBytes = BlockSize * channels * 2;
        blocks = new Block[blockCount];
        for (int i = 0; i < blockCount; i++) blocks[i] = new Block();

        try
        {
            ushort align = (ushort)(channels * 2);
            var format = new Format {
                Tag = 1,
                Channels = channelCount,
                Rate = LookupBridgeSignal.Rate,
                BytesPerSecond = (uint)(LookupBridgeSignal.Rate * align),
                Alignment = align,
                Bits = 16
            };
            IntPtr opened;
            Check(waveOutOpen(out opened, deviceId, ref format,
                completed.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x00050000)); // CALLBACK_EVENT
            device = opened;
            foreach (Block block in blocks)
            {
                block.Data = Marshal.AllocHGlobal(blockBytes);
                block.Header = Marshal.AllocHGlobal((int)HeaderSize);
                var header = new Header { Data = block.Data, Length = (uint)blockBytes };
                Marshal.StructureToPtr(header, block.Header, false);
                Check(waveOutPrepareHeader(device, block.Header, HeaderSize));
                block.Prepared = true;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool WaitForBlock(ManualResetEvent stopped)
    {
        Block block = blocks[next];
        while (!stopped.WaitOne(0))
        {
            if (!block.Queued || (Marshal.ReadInt32(block.Header, FlagsOffset) & HeaderDone) != 0)
                return true;
            int result = WaitHandle.WaitAny(new WaitHandle[] { stopped, completed }, 1000);
            if (result == WaitHandle.WaitTimeout)
                throw new IOException("오디오 출력 장치의 응답이 없습니다.");
        }
        return false;
    }

    public void Write(short[] samples)
    {
        Block block = blocks[next];
        Marshal.Copy(samples, 0, block.Data, BlockSize * channels);
        Check(waveOutWrite(device, block.Header, HeaderSize));
        block.Queued = true;
        next = (next + 1) % blocks.Length;
    }

    public bool TryWrite(short[] samples)
    {
        Block block = blocks[next];
        if (block.Queued && (Marshal.ReadInt32(block.Header, FlagsOffset) & HeaderDone) == 0)
            return false;
        Write(samples);
        return true;
    }

    public static void PlayBlocking(uint deviceId, ushort channels, short[] pcmSamples)
    {
        int chunkShorts = BlockSize * channels;
        var chunk = new short[chunkShorts];
        using (var stopped = new ManualResetEvent(false))
        using (var audio = new LookupBridgeAudio(deviceId, channels, 4))
        {
            for (int offset = 0; offset < pcmSamples.Length; offset += chunkShorts)
            {
                if (!audio.WaitForBlock(stopped)) break;
                int copyLen = Math.Min(chunkShorts, pcmSamples.Length - offset);
                Array.Copy(pcmSamples, offset, chunk, 0, copyLen);
                if (copyLen < chunkShorts) Array.Clear(chunk, copyLen, chunkShorts - copyLen);
                audio.Write(chunk);
            }
            // Wait briefly for queued blocks to finish playing before Dispose resets device.
            Thread.Sleep(110);
        }
    }

    public void Dispose()
    {
        if (device != IntPtr.Zero) waveOutReset(device);
        foreach (Block block in blocks)
        {
            // The driver owns the buffers until unprepare succeeds.
            if (block.Prepared && waveOutUnprepareHeader(device, block.Header, HeaderSize) != 0) continue;
            block.Prepared = false;
            if (block.Header != IntPtr.Zero) Marshal.FreeHGlobal(block.Header);
            if (block.Data != IntPtr.Zero) Marshal.FreeHGlobal(block.Data);
            block.Header = block.Data = IntPtr.Zero;
        }
        if (device != IntPtr.Zero && waveOutClose(device) != 0) return;
        device = IntPtr.Zero;
        completed.Dispose();
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new IOException("Windows 오디오 출력 오류 (" + result + "). 출력 장치를 확인하세요.");
    }

    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveOutGetDevCapsW(uint uDeviceID, ref WaveOutCapsW pwoc, uint cbwoc);
    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr device, uint id, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr device);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr device);
}

internal sealed class LookupBridgeWav : IDisposable
{
    private readonly BinaryWriter writer;
    private int bytes;

    public LookupBridgeWav(string path)
    {
        writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew));
        writer.Write(0x46464952); // RIFF
        writer.Write(0);
        writer.Write(0x45564157); // WAVE
        writer.Write(0x20746D66); // fmt
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(LookupBridgeSignal.Rate);
        writer.Write(LookupBridgeSignal.Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(0x61746164); // data
        writer.Write(0);
    }

    public void Write(short[] samples)
    {
        bytes = checked(bytes + samples.Length * 2);
        foreach (short sample in samples) writer.Write(sample);
    }

    public void Dispose()
    {
        using (writer)
        {
            writer.Seek(4, SeekOrigin.Begin);
            writer.Write(bytes + 36);
            writer.Seek(40, SeekOrigin.Begin);
            writer.Write(bytes);
        }
    }
}
