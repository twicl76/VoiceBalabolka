using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;
using VoiceBalabolka.Models;
using VoiceInfo = VoiceBalabolka.Models.VoiceInfo;

namespace VoiceBalabolka.Services;

public static class FallbackTts
{
    private const string EdgeTrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
    private const string EdgeWssBase = "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";

    public static List<VoiceInfo> GetAvailableFallbackVoices()
    {
        var list = new List<VoiceInfo>();

        // 1. Windows SAPI5 Built-in Voices (100% offline, native WAV, no 403 latency)
        try
        {
            using var synth = new SpeechSynthesizer();
            foreach (var v in synth.GetInstalledVoices())
            {
                if (!v.Enabled) continue;
                var info = v.VoiceInfo;
                list.Add(new VoiceInfo($"win:{info.Name}", $"[Windows] {info.Name} ({info.Culture.Name})", "windows"));
            }
        }
        catch { }

        // 2. Edge Browser Neural Voices (requires internet + ffmpeg for mp3->wav)
        list.Add(new VoiceInfo("edge:ko-KR-SunHiNeural", "[Edge] 선희 (ko-KR)", "edge"));
        list.Add(new VoiceInfo("edge:ko-KR-InJoonNeural", "[Edge] 인준 (ko-KR)", "edge"));
        list.Add(new VoiceInfo("edge:en-US-AriaNeural", "[Edge] Aria (en-US)", "edge"));
        list.Add(new VoiceInfo("edge:ja-JP-NanamiNeural", "[Edge] Nanami (ja-JP)", "edge"));

        return list;
    }

    public static byte[] SynthesizeWindowsWav(string text, string? voiceName = null)
    {
        using var synth = new SpeechSynthesizer();
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            try { synth.SelectVoice(voiceName); }
            catch { }
        }
        using var ms = new MemoryStream();
        synth.SetOutputToWaveStream(ms);
        synth.Speak(text);
        return ms.ToArray();
    }

    private static string GenerateSecMsGec()
    {
        // Windows file time ticks (100ns since 1601-01-01) rounded down to 5 minutes
        long unixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long winSec = unixSec + 11644473600L;
        winSec -= winSec % 300;
        long ticks = winSec * 10000000L;
        string input = $"{ticks}{EdgeTrustedClientToken}";
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(input));
        return Convert.ToHexString(hash);
    }

    private static string? FindFfmpeg()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var c1 = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(c1)) return c1;
            var c2 = Path.Combine(dir.Trim(), "ffmpeg");
            if (File.Exists(c2)) return c2;
        }
        return null;
    }

    private static byte[] ConvertMp3ToWavWithFfmpeg(byte[] mp3Bytes)
    {
        var ffmpeg = FindFfmpeg() ?? throw new InvalidOperationException(Lang.Get("Err_FfmpegNotInstalled"));
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = "-hide_banner -loglevel error -f mp3 -i pipe:0 -ar 24000 -ac 1 -f s16le -acodec pcm_s16le pipe:1",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException(Lang.Get("Err_FfmpegStartFailed"));
        using var outMs = new MemoryStream();
        var readTask = proc.StandardOutput.BaseStream.CopyToAsync(outMs);
        proc.StandardInput.BaseStream.Write(mp3Bytes, 0, mp3Bytes.Length);
        proc.StandardInput.BaseStream.Close();
        if (!proc.WaitForExit(15000))
        {
            try { proc.Kill(true); } catch { }
            throw new TimeoutException(Lang.Get("Err_FfmpegTimeout"));
        }
        readTask.Wait();
        var pcm = outMs.ToArray();
        if (proc.ExitCode != 0 || pcm.Length == 0)
            throw new InvalidOperationException(Lang.Get("Err_Mp3ToWavFailed"));
        return WavHelper.BuildWav(new WavFormat(1, 24000, 16), pcm);
    }

    public static async Task<byte[]> SynthesizeEdgeWavAsync(string text, string edgeVoiceName, CancellationToken ct)
    {
        string connId = Guid.NewGuid().ToString("N");
        string secMsGec = GenerateSecMsGec();
        string url = $"{EdgeWssBase}?TrustedClientToken={EdgeTrustedClientToken}&Sec-MS-GEC={secMsGec}&Sec-MS-GEC-Version=1-130.0.2849.68&ConnectionId={connId}";

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
        ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0");
        await ws.ConnectAsync(new Uri(url), ct);

        string timestamp = DateTime.UtcNow.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'", CultureInfo.InvariantCulture);
        string cfgMsg =
            $"X-Timestamp:{timestamp}\r\n" +
            "Content-Type:application/json; charset=utf-8\r\n" +
            "Path:speech.config\r\n\r\n" +
            "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"false\"},\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}";

        await ws.SendAsync(Encoding.UTF8.GetBytes(cfgMsg), WebSocketMessageType.Text, true, ct);

        string reqId = Guid.NewGuid().ToString("N");
        string escaped = System.Security.SecurityElement.Escape(text) ?? text;
        string lang = edgeVoiceName.Length >= 5 ? edgeVoiceName[..5] : "ko-KR";
        string ssml =
            $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{lang}'>" +
            $"<voice name='{edgeVoiceName}'><prosody pitch='+0Hz' rate='+0%' volume='+0%'>{escaped}</prosody></voice></speak>";

        string ssmlMsg =
            $"X-RequestId:{reqId}\r\n" +
            "Content-Type:application/ssml+xml\r\n" +
            $"X-Timestamp:{timestamp}Z\r\n" +
            "Path:ssml\r\n\r\n" +
            ssml;

        await ws.SendAsync(Encoding.UTF8.GetBytes(ssmlMsg), WebSocketMessageType.Text, true, ct);

        using var mp3Ms = new MemoryStream();
        var buf = new byte[16384];
        while (ws.State == WebSocketState.Open)
        {
            var res = await ws.ReceiveAsync(buf, ct);
            if (res.MessageType == WebSocketMessageType.Close) break;

            if (res.MessageType == WebSocketMessageType.Binary)
            {
                if (res.Count >= 2)
                {
                    int headerLen = (buf[0] << 8) | buf[1];
                    int offset = 2 + headerLen;
                    if (offset < res.Count)
                        mp3Ms.Write(buf, offset, res.Count - offset);
                }
            }
            else if (res.MessageType == WebSocketMessageType.Text)
            {
                var msg = Encoding.UTF8.GetString(buf, 0, res.Count);
                if (msg.Contains("Path:turn.end", StringComparison.Ordinal))
                    break;
            }
        }

        var mp3 = mp3Ms.ToArray();
        if (mp3.Length == 0)
            throw new InvalidOperationException(Lang.Get("Err_EdgeEmptyAudio"));

        return ConvertMp3ToWavWithFfmpeg(mp3);
    }
}
