using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoiceBalabolka.Models;

namespace VoiceBalabolka.Services;

public sealed record WavFormat(ushort Channels, uint SampleRate, ushort BitsPerSample);

public static class WavHelper
{
    public static (WavFormat Format, byte[] PcmData) ParseWav(byte[] wavBytes)
    {
        if (wavBytes.Length < 44
            || Encoding.ASCII.GetString(wavBytes, 0, 4) != "RIFF"
            || Encoding.ASCII.GetString(wavBytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException(Lang.Get("Err_InvalidWav"));
        }

        ushort channels = 1;
        uint sampleRate = 24000;
        ushort bitsPerSample = 16;
        byte[]? pcm = null;

        int pos = 12;
        while (pos + 8 <= wavBytes.Length)
        {
            var chunkId = Encoding.ASCII.GetString(wavBytes, pos, 4);
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(pos + 4, 4));
            pos += 8;
            if (chunkSize < 0 || pos + chunkSize > wavBytes.Length)
                chunkSize = Math.Max(0, wavBytes.Length - pos);

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(pos + 2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.AsSpan(pos + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(pos + 14, 2));
            }
            else if (chunkId == "data")
            {
                pcm = new byte[chunkSize];
                Buffer.BlockCopy(wavBytes, pos, pcm, 0, chunkSize);
                break;
            }

            pos += chunkSize + (chunkSize & 1);
        }

        if (pcm is null)
            throw new InvalidDataException(Lang.Get("Err_WavDataChunkNotFound"));

        return (new WavFormat(channels, sampleRate, bitsPerSample), pcm);
    }

    public static byte[] BuildWav(WavFormat fmt, ReadOnlySpan<byte> pcmData)
    {
        int totalSize = 44 + pcmData.Length;
        var outBytes = new byte[totalSize];
        var span = outBytes.AsSpan();

        Encoding.ASCII.GetBytes("RIFF", span[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + pcmData.Length);
        Encoding.ASCII.GetBytes("WAVE", span[8..12]);
        Encoding.ASCII.GetBytes("fmt ", span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..22], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..24], fmt.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..28], fmt.SampleRate);
        uint byteRate = fmt.SampleRate * fmt.Channels * (uint)(fmt.BitsPerSample / 8);
        ushort blockAlign = (ushort)(fmt.Channels * (fmt.BitsPerSample / 8));
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..32], byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..34], blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..36], fmt.BitsPerSample);
        Encoding.ASCII.GetBytes("data", span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], pcmData.Length);
        pcmData.CopyTo(span[44..]);
        return outBytes;
    }

    public static byte[] AddWavSilence(byte[] wavBytes, int leadMs = 80, int trailMs = 350)
    {
        if (leadMs <= 0 && trailMs <= 0)
            return wavBytes;
        try
        {
            var (fmt, pcm) = ParseWav(wavBytes);
            int frameBytes = fmt.Channels * (fmt.BitsPerSample / 8);
            int leadBytes = (int)(fmt.SampleRate * (leadMs / 1000.0)) * frameBytes;
            int trailBytes = (int)(fmt.SampleRate * (trailMs / 1000.0)) * frameBytes;
            if (leadBytes <= 0 && trailBytes <= 0)
                return wavBytes;

            var combined = new byte[Math.Max(0, leadBytes) + pcm.Length + Math.Max(0, trailBytes)];
            Buffer.BlockCopy(pcm, 0, combined, Math.Max(0, leadBytes), pcm.Length);
            return BuildWav(fmt, combined);
        }
        catch
        {
            return wavBytes;
        }
    }

    public static double GetWavDurationSec(byte[] wavBytes)
    {
        try
        {
            var (fmt, pcm) = ParseWav(wavBytes);
            double byteRate = fmt.SampleRate * fmt.Channels * (fmt.BitsPerSample / 8.0);
            return byteRate > 0 ? pcm.Length / byteRate : 0.0;
        }
        catch
        {
            return 0.0;
        }
    }

    public static byte[] MergeWavBytes(IReadOnlyList<byte[]> chunks)
    {
        if (chunks.Count == 0)
            return Array.Empty<byte>();

        WavFormat? baseFmt = null;
        using var ms = new MemoryStream();
        foreach (var chunk in chunks)
        {
            var (fmt, pcm) = ParseWav(chunk);
            baseFmt ??= fmt;
            ms.Write(pcm, 0, pcm.Length);
        }
        return baseFmt is null ? Array.Empty<byte>() : BuildWav(baseFmt, ms.ToArray());
    }
}

public static class AudioTimeStretcher
{
    public static string PadTtsInput(string text)
    {
        var s = text.Trim();
        if (string.IsNullOrEmpty(s))
            return s;
        s = Regex.Replace(s, @"[─━═\-]{2,}", " ");
        s = Regex.Replace(s, @"\.{2,}|…+", ", ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (string.IsNullOrEmpty(s))
            return s;
        if (!".!?。！？\"”'’)".Contains(s[^1]))
            s += ".";
        return s;
    }

    private static string BuildAtempoFilter(double speed)
    {
        var filters = new List<string>();
        double rem = speed;
        while (rem > 2.0)
        {
            filters.Add("atempo=2.0");
            rem /= 2.0;
        }
        while (rem < 0.5)
        {
            filters.Add("atempo=0.5");
            rem /= 0.5;
        }
        filters.Add($"atempo={rem.ToString("F4", CultureInfo.InvariantCulture)}");
        return string.Join(",", filters);
    }

    private static string? FindFfmpeg()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(candidate))
                return candidate;
            var candidateNoExt = Path.Combine(dir.Trim(), "ffmpeg");
            if (File.Exists(candidateNoExt))
                return candidateNoExt;
        }
        return null;
    }

    private static short[] WsolaStretchPcm16(short[] samples, int sampleRate, double speed)
    {
        int n = samples.Length;
        if (n < 1024 || Math.Abs(speed - 1.0) < 0.01)
            return samples;

        int winLen = Math.Max(256, (int)(sampleRate * 0.03));
        if (winLen % 2 == 1) winLen++;
        int half = winLen / 2;
        int synHop = half;
        int anaHop = Math.Max(16, (int)Math.Round(synHop * speed));
        int searchRad = Math.Max(16, (int)(sampleRate * 0.008));

        int outLen = (int)(n / speed) + winLen;
        var outAcc = new double[outLen];
        var winAcc = new double[outLen];

        var hann = new double[winLen];
        for (int i = 0; i < winLen; i++)
            hann[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (winLen - 1)));

        int inPos = 0;
        int outPos = 0;
        while (inPos + winLen < n && outPos + winLen < outLen)
        {
            int bestPos = inPos;
            if (outPos > 0)
            {
                int lo = Math.Max(0, inPos - searchRad);
                int hi = Math.Min(n - winLen - 1, inPos + searchRad);
                double bestScore = -1e18;
                for (int cand = lo; cand <= hi; cand += 4)
                {
                    double score = 0.0;
                    for (int k = 0; k < half; k += 4)
                        score += outAcc[outPos + k] * samples[cand + k];
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPos = cand;
                    }
                }
            }

            for (int k = 0; k < winLen; k++)
            {
                double w = hann[k];
                outAcc[outPos + k] += samples[bestPos + k] * w;
                winAcc[outPos + k] += w;
            }

            inPos = bestPos + anaHop;
            outPos += synHop;
        }

        int limit = Math.Min(outPos + half, outLen);
        var res = new short[limit];
        for (int i = 0; i < limit; i++)
        {
            double val = winAcc[i] > 1e-6 ? outAcc[i] / winAcc[i] : 0.0;
            val = Math.Clamp(val, -32768.0, 32767.0);
            res[i] = (short)val;
        }
        return res;
    }

    public static (byte[] WavBytes, string StatusNote) TimeStretchWavWithStatus(byte[] wavBytes, double speed)
    {
        if (Math.Abs(speed - 1.0) < 0.01)
            return (wavBytes, "");

        string ffmpegErr;
        var ffmpegBin = FindFfmpeg();
        if (ffmpegBin is not null)
        {
            try
            {
                var (fmt, _) = WavHelper.ParseWav(wavBytes);
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegBin,
                    Arguments = $"-hide_banner -loglevel error -f wav -i pipe:0 -filter:a \"{BuildAtempoFilter(speed)}\" -f s16le -acodec pcm_s16le pipe:1",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi) ?? throw new InvalidOperationException(Lang.Get("Err_FfmpegStartFailed"));
                using var outMs = new MemoryStream();
                using var errMs = new MemoryStream();

                var readOutTask = proc.StandardOutput.BaseStream.CopyToAsync(outMs);
                var readErrTask = proc.StandardError.BaseStream.CopyToAsync(errMs);

                proc.StandardInput.BaseStream.Write(wavBytes, 0, wavBytes.Length);
                proc.StandardInput.BaseStream.Close();

                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(true); } catch { }
                    throw new TimeoutException(Lang.Get("Err_FfmpegTimeout"));
                }
                Task.WaitAll(readOutTask, readErrTask);

                var outPcm = outMs.ToArray();
                if (proc.ExitCode == 0 && outPcm.Length > 0)
                {
                    var outFmt = fmt with { BitsPerSample = 16 };
                    return (WavHelper.BuildWav(outFmt, outPcm), "");
                }

                var errTxt = Encoding.UTF8.GetString(errMs.ToArray()).Trim();
                ffmpegErr = string.IsNullOrEmpty(errTxt) ? $"exit {proc.ExitCode}" : errTxt;
            }
            catch (Exception ex)
            {
                ffmpegErr = ex.Message;
            }
        }
        else
        {
            ffmpegErr = Lang.Get("Err_FfmpegNotInstalled");
        }

        try
        {
            var (fmt, pcmBytes) = WavHelper.ParseWav(wavBytes);
            if (fmt.BitsPerSample == 16 && fmt.Channels == 1)
            {
                var samples = new short[pcmBytes.Length / 2];
                Buffer.BlockCopy(pcmBytes, 0, samples, 0, pcmBytes.Length);
                var stretched = WsolaStretchPcm16(samples, (int)fmt.SampleRate, speed);
                var outBytes = new byte[stretched.Length * 2];
                Buffer.BlockCopy(stretched, 0, outBytes, 0, outBytes.Length);
                return (WavHelper.BuildWav(fmt, outBytes), Lang.Get("Note_WsolaFallback", ffmpegErr));
            }
            throw new NotSupportedException(Lang.Get("Err_UnsupportedWavFormat", fmt.Channels, fmt.BitsPerSample));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Lang.Get("Err_SpeedProcessFailed", ffmpegErr, ex.Message), ex);
        }
    }

    public static (byte[] WavBytes, string StatusNote) ProcessWavSpeedAndSilenceWithStatus(
        byte[] rawWavBytes,
        double speed = 1.0,
        int leadMs = 80,
        int trailMs = 350)
    {
        // 배속(atempo/WSOLA) 필터가 첫 자음을 깎아먹지 않도록 변환 전 앞쪽에 120ms 무음을 먼저 확보
        var prePadded = WavHelper.AddWavSilence(rawWavBytes, leadMs: 120, trailMs: 40);
        var (stretched, note) = TimeStretchWavWithStatus(prePadded, speed);
        return (WavHelper.AddWavSilence(stretched, leadMs, trailMs), note);
    }
}

public sealed class VoiceStudioClient
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(120) };

    public string BaseUrl { get; set; }
    public string ApiKey { get; set; }

    public VoiceStudioClient(string baseUrl = "http://127.0.0.1:3900", string apiKey = "")
    {
        BaseUrl = baseUrl.Trim().TrimEnd('/');
        ApiKey = apiKey.Trim();
    }

    private void ApplyAuth(HttpRequestMessage req)
    {
        if (!string.IsNullOrEmpty(ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
    }

    public async Task<List<VoiceInfo>> FetchVoicesAsync(bool includeAliases = false, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/v1/audio/voices");
        ApplyAuth(req);
        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);

        using var doc = JsonDocument.Parse(json);
        JsonElement rawList = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.TryGetProperty("voices", out var vProp) ? vProp : default;

        var voices = new List<VoiceInfo>();
        if (rawList.ValueKind != JsonValueKind.Array)
            return voices;

        foreach (var item in rawList.EnumerateArray())
        {
            string vtype = item.TryGetProperty("type", out var t) ? t.GetString() ?? "custom" : "custom";
            if (!includeAliases && vtype == "openai_alias")
                continue;
            string vid = GetStringProp(item, "id")
                ?? GetStringProp(item, "voice_id")
                ?? GetStringProp(item, "name")
                ?? "default";
            string vname = GetStringProp(item, "name") ?? vid;
            voices.Add(new VoiceInfo(vid, vname, vtype));
        }

        if (voices.Count == 0)
        {
            foreach (var item in rawList.EnumerateArray())
            {
                string vtype = item.TryGetProperty("type", out var t) ? t.GetString() ?? "alias" : "alias";
                string vid = GetStringProp(item, "id")
                    ?? GetStringProp(item, "voice_id")
                    ?? GetStringProp(item, "name")
                    ?? "default";
                string vname = GetStringProp(item, "name") ?? vid;
                voices.Add(new VoiceInfo(vid, vname, vtype));
            }
        }

        return voices;
    }

    private static string? GetStringProp(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
        {
            var s = val.GetString();
            return string.IsNullOrEmpty(s) ? null : s;
        }
        return null;
    }

    public async Task<byte[]> SynthesizeRawAsync(
        string text,
        string voice = "default",
        string model = "omnivoice",
        CancellationToken ct = default)
    {
        var cleaned = AudioTimeStretcher.PadTtsInput(text);
        var payload = new
        {
            model = string.IsNullOrWhiteSpace(model) ? "omnivoice" : model,
            voice = string.IsNullOrWhiteSpace(voice) ? "default" : voice,
            input = cleaned,
            speed = 1.0,
            response_format = "wav"
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v1/audio/speech")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        ApplyAuth(req);

        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<(byte[] WavBytes, string StatusNote)> SynthesizeWithStatusAsync(
        string text,
        string voice = "default",
        string model = "omnivoice",
        double speed = 1.0,
        int leadSilenceMs = 40,
        int trailSilenceMs = 200,
        CancellationToken ct = default)
    {
        string cleaned = AudioTimeStretcher.PadTtsInput(text);
        byte[] raw;
        string prefixNote = "";

        if (!string.IsNullOrEmpty(voice) && voice.StartsWith("win:", StringComparison.Ordinal))
        {
            string wname = voice[4..];
            raw = await Task.Run(() => FallbackTts.SynthesizeWindowsWav(cleaned, wname), ct);
            prefixNote = "Windows TTS";
        }
        else if (!string.IsNullOrEmpty(voice) && voice.StartsWith("edge:", StringComparison.Ordinal))
        {
            string ename = voice[5..];
            try
            {
                raw = await FallbackTts.SynthesizeEdgeWavAsync(cleaned, ename, ct);
                prefixNote = "Edge TTS";
            }
            catch (Exception edgeEx)
            {
                raw = await Task.Run(() => FallbackTts.SynthesizeWindowsWav(cleaned), ct);
                prefixNote = Lang.Get("Note_EdgeFallback", edgeEx.Message);
            }
        }
        else
        {
            try
            {
                raw = await SynthesizeRawAsync(text, voice, model, ct);
            }
            catch (HttpRequestException)
            {
                raw = await Task.Run(() => FallbackTts.SynthesizeWindowsWav(cleaned), ct);
                prefixNote = Lang.Get("Note_VoiceStudioFallback");
            }
        }

        var (processed, stretchNote) = await Task.Run(
            () => AudioTimeStretcher.ProcessWavSpeedAndSilenceWithStatus(raw, speed, leadSilenceMs, trailSilenceMs),
            ct
        );
        string combinedNote = string.IsNullOrEmpty(prefixNote)
            ? stretchNote
            : (string.IsNullOrEmpty(stretchNote) ? prefixNote : $"{prefixNote} · {stretchNote}");
        return (processed, combinedNote);
    }

    public async Task<byte[]> SynthesizeAsync(
        string text,
        string voice = "default",
        string model = "omnivoice",
        double speed = 1.0,
        int leadSilenceMs = 40,
        int trailSilenceMs = 200,
        CancellationToken ct = default)
    {
        var (wav, _) = await SynthesizeWithStatusAsync(text, voice, model, speed, leadSilenceMs, trailSilenceMs, ct);
        return wav;
    }
}
