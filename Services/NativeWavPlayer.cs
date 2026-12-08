using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace VoiceBalabolka.Services;

public sealed class NativeWavPlayer : IDisposable
{
    private const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hwo);

    private readonly DispatcherTimer _pollTimer;
    private IntPtr _hWaveOut = IntPtr.Zero;
    private IntPtr _hdrPtr = IntPtr.Zero;
    private GCHandle _pcmHandle;
    private bool _isPlaying;

    public event Action? PlaybackFinished;

    public NativeWavPlayer()
    {
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _pollTimer.Tick += OnPollTick;
    }

    private static byte[] ScalePcmVolume(byte[] pcm, ushort bitsPerSample, int volumePercent)
    {
        volumePercent = Math.Clamp(volumePercent, 0, 100);
        if (volumePercent >= 100 || bitsPerSample != 16)
            return pcm;

        double gain = volumePercent / 100.0;
        var scaled = new byte[pcm.Length];
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i, 2));
            int val = (int)Math.Round(sample * gain);
            short clamped = (short)Math.Clamp(val, -32768, 32767);
            BinaryPrimitives.WriteInt16LittleEndian(scaled.AsSpan(i, 2), clamped);
        }
        return scaled;
    }

    public void PlayWavBytes(byte[] wavBytes, int volumePercent = 100)
    {
        Stop();

        var (fmt, rawPcm) = WavHelper.ParseWav(wavBytes);
        var pcm = ScalePcmVolume(rawPcm, fmt.BitsPerSample, volumePercent);
        if (pcm.Length == 0)
        {
            PlaybackFinished?.Invoke();
            return;
        }

        ushort blockAlign = (ushort)(fmt.Channels * (fmt.BitsPerSample / 8));
        var wfx = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = fmt.Channels,
            nSamplesPerSec = fmt.SampleRate,
            nAvgBytesPerSec = fmt.SampleRate * blockAlign,
            nBlockAlign = blockAlign,
            wBitsPerSample = fmt.BitsPerSample,
            cbSize = 0
        };

        int rc = waveOutOpen(out _hWaveOut, 0xFFFFFFFFu /* WAVE_MAPPER */, ref wfx, IntPtr.Zero, IntPtr.Zero, 0);
        if (rc != 0 || _hWaveOut == IntPtr.Zero)
            throw new InvalidOperationException($"오디오 장치 열기 실패 (waveOutOpen: {rc})");

        _pcmHandle = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        var hdr = new WAVEHDR
        {
            lpData = _pcmHandle.AddrOfPinnedObject(),
            dwBufferLength = (uint)pcm.Length,
            dwFlags = 0,
            dwLoops = 0
        };

        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        _hdrPtr = Marshal.AllocHGlobal(hdrSize);
        Marshal.StructureToPtr(hdr, _hdrPtr, false);

        rc = waveOutPrepareHeader(_hWaveOut, _hdrPtr, (uint)hdrSize);
        if (rc != 0)
        {
            CleanupNative();
            throw new InvalidOperationException($"오디오 버퍼 준비 실패 (waveOutPrepareHeader: {rc})");
        }

        rc = waveOutWrite(_hWaveOut, _hdrPtr, (uint)hdrSize);
        if (rc != 0)
        {
            CleanupNative();
            throw new InvalidOperationException($"오디오 재생 실패 (waveOutWrite: {rc})");
        }

        _isPlaying = true;
        _pollTimer.Start();
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        if (!_isPlaying || _hdrPtr == IntPtr.Zero)
        {
            _pollTimer.Stop();
            return;
        }

        var hdr = Marshal.PtrToStructure<WAVEHDR>(_hdrPtr);
        if ((hdr.dwFlags & WHDR_DONE) != 0)
        {
            Stop();
            PlaybackFinished?.Invoke();
        }
    }

    private void CleanupNative()
    {
        if (_hWaveOut != IntPtr.Zero)
        {
            try { waveOutReset(_hWaveOut); } catch { }
            if (_hdrPtr != IntPtr.Zero)
            {
                try { waveOutUnprepareHeader(_hWaveOut, _hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>()); } catch { }
            }
            try { waveOutClose(_hWaveOut); } catch { }
            _hWaveOut = IntPtr.Zero;
        }

        if (_hdrPtr != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_hdrPtr);
            _hdrPtr = IntPtr.Zero;
        }

        if (_pcmHandle.IsAllocated)
            _pcmHandle.Free();
    }

    public void Stop()
    {
        _pollTimer.Stop();
        _isPlaying = false;
        CleanupNative();
    }

    public void Dispose() => Stop();
}
