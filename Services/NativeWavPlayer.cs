using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace VoiceBalabolka.Services;

public sealed class NativeWavPlayer : IDisposable
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendString(string command, StringBuilder? buffer, int bufferSize, IntPtr hwndCallback);

    private readonly string _alias = $"vb_wav_{Guid.NewGuid():N}"[..16];
    private readonly DispatcherTimer _pollTimer;
    private string? _tmpPath;
    private bool _isPlaying;

    public event Action? PlaybackFinished;

    public NativeWavPlayer()
    {
        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _pollTimer.Tick += OnPollTick;
    }

    private static int Mci(string command, out string response)
    {
        var sb = new StringBuilder(256);
        int rc = mciSendString(command, sb, sb.Capacity, IntPtr.Zero);
        response = sb.ToString();
        return rc;
    }

    private static byte[] ScaleWavVolume(byte[] wavBytes, int volumePercent)
    {
        volumePercent = Math.Clamp(volumePercent, 0, 100);
        if (volumePercent >= 100)
            return wavBytes;

        try
        {
            var (fmt, pcm) = WavHelper.ParseWav(wavBytes);
            if (fmt.BitsPerSample != 16)
                return wavBytes;

            double gain = volumePercent / 100.0;
            var scaled = new byte[pcm.Length];
            for (int i = 0; i + 1 < pcm.Length; i += 2)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i, 2));
                int val = (int)Math.Round(sample * gain);
                short clamped = (short)Math.Clamp(val, -32768, 32767);
                BinaryPrimitives.WriteInt16LittleEndian(scaled.AsSpan(i, 2), clamped);
            }
            return WavHelper.BuildWav(fmt, scaled);
        }
        catch
        {
            return wavBytes;
        }
    }

    public void PlayWavBytes(byte[] wavBytes, int volumePercent = 100)
    {
        Stop();
        var scaled = ScaleWavVolume(wavBytes, volumePercent);
        _tmpPath = Path.Combine(Path.GetTempPath(), $"vb_{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(_tmpPath, scaled);

        int rc = Mci($"open \"{_tmpPath}\" type waveaudio alias {_alias}", out _);
        if (rc != 0)
            throw new InvalidOperationException(Lang.Get("Err_WavOpenFailed", rc));

        rc = Mci($"play {_alias}", out _);
        if (rc != 0)
            throw new InvalidOperationException(Lang.Get("Err_WavPlayFailed", rc));

        _isPlaying = true;
        _pollTimer.Start();
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        if (!_isPlaying)
        {
            _pollTimer.Stop();
            return;
        }

        int rc = Mci($"status {_alias} mode", out var mode);
        if (rc != 0 || !string.Equals(mode.Trim(), "playing", StringComparison.OrdinalIgnoreCase))
        {
            Stop();
            PlaybackFinished?.Invoke();
        }
    }

    public void Stop()
    {
        _pollTimer.Stop();
        _isPlaying = false;
        Mci($"stop {_alias}", out _);
        Mci($"close {_alias}", out _);
        if (!string.IsNullOrEmpty(_tmpPath) && File.Exists(_tmpPath))
        {
            try { File.Delete(_tmpPath); } catch { }
            _tmpPath = null;
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
