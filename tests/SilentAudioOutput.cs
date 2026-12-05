using System.Runtime.InteropServices;

// Keeps a real, silent PCM stream open for volume-isolation tests. MediaPlayer
// may release its audio session when paused or muted, so it is not sufficient.
internal sealed class SilentAudioOutput : IDisposable
{
    IntPtr _output, _data, _header;
    bool _prepared;
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();

    public SilentAudioOutput()
    {
        try
        {
            var format = new WaveFormat { Format = 1, Channels = 1, Rate = 8000, BytesPerSecond = 8000, BlockAlign = 1, Bits = 8 };
            Verify(waveOutOpen(out _output, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
            var silence = new byte[8000];
            Array.Fill(silence, (byte)128);
            _data = Marshal.AllocHGlobal(silence.Length);
            Marshal.Copy(silence, 0, _data, silence.Length);
            _header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(new WaveHeader { Data = _data, Length = 8000, Flags = 4 | 8, Loops = uint.MaxValue }, _header, false);
            Verify(waveOutPrepareHeader(_output, _header, HeaderSize));
            _prepared = true;
            Verify(waveOutWrite(_output, _header, HeaderSize));
        }
        catch { Dispose(); throw; }
    }

    static void Verify(uint result) { if (result != 0) throw new InvalidOperationException("Silent audio fixture failed: " + result); }

    public void Dispose()
    {
        if (_output != IntPtr.Zero)
        {
            waveOutReset(_output);
            if (_prepared) waveOutUnprepareHeader(_output, _header, HeaderSize);
            waveOutClose(_output);
            _output = IntPtr.Zero;
        }
        if (_header != IntPtr.Zero) { Marshal.FreeHGlobal(_header); _header = IntPtr.Zero; }
        if (_data != IntPtr.Zero) { Marshal.FreeHGlobal(_data); _data = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormat
    {
        public ushort Format, Channels;
        public uint Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct WaveHeader
    {
        public IntPtr Data;
        public uint Length, Recorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }
    [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr output, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr output);
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr output);
}
