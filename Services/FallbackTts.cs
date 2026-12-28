using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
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

    private const string PortablePythonZipUrl = "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip";
    private const string GetPipUrl = "https://bootstrap.pypa.io/get-pip.py";
    private const string PortableFfmpegZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private static readonly string AppToolsDir = Path.Combine(AppContext.BaseDirectory, "tools");
    private static readonly string UserToolsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoiceBalabolka",
        "tools"
    );
    private static readonly string PortablePythonDir = Path.Combine(UserToolsDir, "python");
    private static readonly string PortablePythonExe = Path.Combine(PortablePythonDir, "python.exe");
    private static readonly string PortableFfmpegExe = Path.Combine(UserToolsDir, "ffmpeg.exe");

    private static readonly HttpClient BootstrapHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    // Optional callback to show auto-install/bootstrap progress in MainWindow status bar
    public static Action<string>? StatusReporter { get; set; }

    // 3-tier discovery: (1) System install -> (2) Bundled/User portable tools\ -> (3) Auto-bootstrap into %LOCALAPPDATA%\VoiceBalabolka\tools\
    private enum EdgeCliKind { Unchecked, None, Exe, PythonModule }
    private static EdgeCliKind _edgeCliKind = EdgeCliKind.Unchecked;
    private static string _edgeCliExePath = "";
    private static string _pythonExePath = "";
    private static bool _edgeAutoInstallAttempted = false;
    private static bool _ffmpegAutoInstallAttempted = false;
    private static readonly SemaphoreSlim _edgeInstallLock = new(1, 1);
    private static readonly SemaphoreSlim _ffmpegInstallLock = new(1, 1);
    private static DateTime _directWs403UntilUtc = DateTime.MinValue;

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

        // 2. Edge Browser Neural Voices (hybrid: system install -> bundled tools\ -> isolated portable bootstrap)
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
        // Windows file time ticks (100ns since 1601-01-01) rounded down to 5 minutes (v1 format)
        long unixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long winSec = unixSec + 11644473600L;
        winSec -= winSec % 300;
        long ticks = winSec * 10000000L;
        string input = $"{ticks}{EdgeTrustedClientToken}";
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(input));
        return Convert.ToHexString(hash);
    }

    private static string? FindExecutableOnPath(params string[] names)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim();
            foreach (var name in names)
            {
                var candidate = Path.Combine(trimmed, name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static string? FindInCommonPythonDirs(string fileName, bool inScripts)
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Python")
        };

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.GetDirectories(root, "Python*").OrderByDescending(d => d))
                {
                    var candidate = inScripts
                        ? Path.Combine(dir, "Scripts", fileName)
                        : Path.Combine(dir, fileName);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            catch { }
        }
        return null;
    }

    private static string? FindInToolsDirs(params string[] relativePaths)
    {
        foreach (var root in new[] { AppToolsDir, UserToolsDir })
        {
            foreach (var rel in relativePaths)
            {
                var candidate = Path.Combine(root, rel);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static string? FindFfmpeg()
    {
        // Tier 1: System PATH, Tier 2: Bundled/Portable tools\
        return FindExecutableOnPath("ffmpeg.exe", "ffmpeg")
            ?? FindInToolsDirs("ffmpeg.exe", Path.Combine("ffmpeg", "ffmpeg.exe"), Path.Combine("ffmpeg", "bin", "ffmpeg.exe"));
    }

    private static async Task<string?> EnsureFfmpegAsync(CancellationToken ct)
    {
        var existing = FindFfmpeg();
        if (!string.IsNullOrEmpty(existing))
            return existing;

        await _ffmpegInstallLock.WaitAsync(ct);
        try
        {
            existing = FindFfmpeg();
            if (!string.IsNullOrEmpty(existing))
                return existing;

            if (_ffmpegAutoInstallAttempted)
                return null;

            _ffmpegAutoInstallAttempted = true;
            Directory.CreateDirectory(UserToolsDir);
            string zipPath = Path.Combine(UserToolsDir, "ffmpeg-release-essentials.zip");

            try
            {
                StatusReporter?.Invoke("ffmpeg 자동 다운로드 중... (최초 1회)");
                using (var resp = await BootstrapHttp.GetAsync(PortableFfmpegZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                    await using var fileStream = File.Create(zipPath);
                    await netStream.CopyToAsync(fileStream, ct);
                }

                StatusReporter?.Invoke("ffmpeg 압축 해제 중... (ffmpeg.exe만 추출)");
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    var entry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(e.Name, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                    if (entry is null)
                    {
                        StatusReporter?.Invoke("ffmpeg.exe 추출 실패 → Windows TTS 사용");
                        return null;
                    }
                    entry.ExtractToFile(PortableFfmpegExe, overwrite: true);
                }

                if (File.Exists(PortableFfmpegExe))
                {
                    StatusReporter?.Invoke("ffmpeg 준비 완료");
                    return PortableFfmpegExe;
                }

                return null;
            }
            catch
            {
                StatusReporter?.Invoke("ffmpeg 자동 설치 실패 → Windows TTS 사용");
                return null;
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            }
        }
        finally
        {
            _ffmpegInstallLock.Release();
        }
    }

    private static string? FindPythonExecutable(bool forceRescan = false)
    {
        if (!forceRescan && !string.IsNullOrEmpty(_pythonExePath) && File.Exists(_pythonExePath))
            return _pythonExePath;

        // Tier 1: System Python -> Tier 2: Bundled/User portable tools\python
        var py = FindExecutableOnPath("python.exe", "python", "py.exe", "py")
              ?? FindInCommonPythonDirs("python.exe", inScripts: false)
              ?? FindInToolsDirs(Path.Combine("python", "python.exe"));

        if (!string.IsNullOrEmpty(py))
            _pythonExePath = py;
        return py;
    }

    private static void EnsureEdgeCliDetected(bool forceRescan = false)
    {
        if (!forceRescan && _edgeCliKind != EdgeCliKind.Unchecked)
            return;

        // Tier 1: System edge-tts -> Tier 2: Bundled/User portable tools\python\Scripts\edge-tts.exe
        var exe = FindExecutableOnPath("edge-tts.exe", "edge-tts")
               ?? FindInCommonPythonDirs("edge-tts.exe", inScripts: true)
               ?? FindInToolsDirs(Path.Combine("python", "Scripts", "edge-tts.exe"), "edge-tts.exe");
        if (!string.IsNullOrEmpty(exe))
        {
            _edgeCliKind = EdgeCliKind.Exe;
            _edgeCliExePath = exe;
            return;
        }

        var py = FindPythonExecutable(forceRescan);
        if (!string.IsNullOrEmpty(py))
        {
            _edgeCliKind = EdgeCliKind.PythonModule;
            _edgeCliExePath = py;
            return;
        }

        _edgeCliKind = EdgeCliKind.None;
    }

    private static async Task<string?> BootstrapPortablePythonAsync(CancellationToken ct)
    {
        if (File.Exists(PortablePythonExe))
            return PortablePythonExe;

        Directory.CreateDirectory(PortablePythonDir);
        string zipPath = Path.Combine(UserToolsDir, "python-embed.zip");
        string getPipPath = Path.Combine(PortablePythonDir, "get-pip.py");

        try
        {
            StatusReporter?.Invoke("Edge TTS 독립 실행 환경 준비 중... (최초 1회, 약 11MB)");
            var zipBytes = await BootstrapHttp.GetByteArrayAsync(PortablePythonZipUrl, ct);
            await File.WriteAllBytesAsync(zipPath, zipBytes, ct);
            ZipFile.ExtractToDirectory(zipPath, PortablePythonDir, overwriteFiles: true);

            // Enable site-packages in embeddable Python (*._pth file)
            foreach (var pth in Directory.GetFiles(PortablePythonDir, "*._pth"))
            {
                var content = await File.ReadAllTextAsync(pth, ct);
                content = content.Replace("#import site", "import site", StringComparison.Ordinal);
                if (!content.Contains("import site", StringComparison.Ordinal))
                    content += Environment.NewLine + "import site" + Environment.NewLine;
                await File.WriteAllTextAsync(pth, content, new UTF8Encoding(false), ct);
            }

            // Bootstrap pip inside the isolated portable folder
            StatusReporter?.Invoke("Edge TTS 패키지 관리자(pip) 설정 중... (최초 1회)");
            var getPipBytes = await BootstrapHttp.GetByteArrayAsync(GetPipUrl, ct);
            await File.WriteAllBytesAsync(getPipPath, getPipBytes, ct);

            var psi = new ProcessStartInfo
            {
                FileName = PortablePythonExe,
                WorkingDirectory = PortablePythonDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(getPipPath);
            psi.ArgumentList.Add("--no-warn-script-location");

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));
            await proc.WaitForExitAsync(timeoutCts.Token);

            return proc.ExitCode == 0 && File.Exists(PortablePythonExe)
                ? PortablePythonExe
                : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            try { if (File.Exists(getPipPath)) File.Delete(getPipPath); } catch { }
        }
    }

    private static async Task<bool> TryAutoInstallEdgeTtsAsync(CancellationToken ct)
    {
        await _edgeInstallLock.WaitAsync(ct);
        try
        {
            if (_edgeAutoInstallAttempted)
                return _edgeCliKind != EdgeCliKind.None;

            _edgeAutoInstallAttempted = true;

            // Tier 1/2: reuse existing Python if present; Tier 3: bootstrap isolated portable Python
            var py = FindPythonExecutable();
            if (string.IsNullOrEmpty(py))
            {
                py = await BootstrapPortablePythonAsync(ct);
                if (string.IsNullOrEmpty(py))
                {
                    StatusReporter?.Invoke("Edge TTS 독립 환경 구성 실패 → Windows TTS 사용");
                    return false;
                }
                _pythonExePath = py;
            }

            StatusReporter?.Invoke("Edge TTS 구성 요소 자동 설치 중... (최초 1회)");

            var psi = new ProcessStartInfo
            {
                FileName = py,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-m");
            psi.ArgumentList.Add("pip");
            psi.ArgumentList.Add("install");
            psi.ArgumentList.Add("-U");
            psi.ArgumentList.Add("--disable-pip-version-check");
            psi.ArgumentList.Add("edge-tts");

            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));

            await proc.WaitForExitAsync(timeoutCts.Token);
            if (proc.ExitCode == 0)
            {
                EnsureEdgeCliDetected(forceRescan: true);
                StatusReporter?.Invoke("Edge TTS 준비 완료");
                return true;
            }

            StatusReporter?.Invoke("Edge TTS 자동 설치 실패 → Windows TTS 사용");
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            _edgeInstallLock.Release();
        }
    }

    private static async Task<(byte[]? WavBytes, bool MissingModule)> RunEdgeCliOnceAsync(string text, string edgeVoiceName, CancellationToken ct)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "VoiceBalabolka_Edge");
        Directory.CreateDirectory(tmpDir);
        string id = Guid.NewGuid().ToString("N");
        string txtPath = Path.Combine(tmpDir, $"{id}.txt");
        string mp3Path = Path.Combine(tmpDir, $"{id}.mp3");

        try
        {
            await File.WriteAllTextAsync(txtPath, text, new UTF8Encoding(false), ct);

            var psi = new ProcessStartInfo
            {
                FileName = _edgeCliExePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            if (_edgeCliKind == EdgeCliKind.PythonModule)
            {
                psi.ArgumentList.Add("-m");
                psi.ArgumentList.Add("edge_tts");
            }

            psi.ArgumentList.Add("--voice");
            psi.ArgumentList.Add(edgeVoiceName);
            psi.ArgumentList.Add("--file");
            psi.ArgumentList.Add(txtPath);
            psi.ArgumentList.Add("--write-media");
            psi.ArgumentList.Add(mp3Path);

            using var proc = Process.Start(psi);
            if (proc is null)
                return (null, false);

            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            var err = await errTask;

            if (proc.ExitCode == 0 && File.Exists(mp3Path))
            {
                var mp3 = await File.ReadAllBytesAsync(mp3Path, ct);
                if (mp3.Length > 0)
                    return (await ConvertMp3ToWavWithFfmpegAsync(mp3, ct), false);
            }

            bool missingModule = err.Contains("No module named edge_tts", StringComparison.OrdinalIgnoreCase);
            return (null, missingModule);
        }
        catch
        {
            return (null, false);
        }
        finally
        {
            try { if (File.Exists(txtPath)) File.Delete(txtPath); } catch { }
            try { if (File.Exists(mp3Path)) File.Delete(mp3Path); } catch { }
        }
    }

    private static async Task<byte[]?> TrySynthesizeWithEdgeCliAsync(string text, string edgeVoiceName, CancellationToken ct)
    {
        EnsureEdgeCliDetected();
        if (_edgeCliKind == EdgeCliKind.None)
            return null;

        var (wav, missingModule) = await RunEdgeCliOnceAsync(text, edgeVoiceName, ct);
        if (wav is not null)
            return wav;

        if (missingModule && !_edgeAutoInstallAttempted)
        {
            if (await TryAutoInstallEdgeTtsAsync(ct) && _edgeCliKind != EdgeCliKind.None)
            {
                var (retryWav, _) = await RunEdgeCliOnceAsync(text, edgeVoiceName, ct);
                return retryWav;
            }
        }

        return null;
    }

    private static async Task<byte[]> ConvertMp3ToWavWithFfmpegAsync(byte[] mp3Bytes, CancellationToken ct)
    {
        var ffmpeg = await EnsureFfmpegAsync(ct)
            ?? throw new InvalidOperationException("ffmpeg 준비 실패");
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
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg 시작 실패");
        using var outMs = new MemoryStream();
        var readTask = proc.StandardOutput.BaseStream.CopyToAsync(outMs, ct);
        await proc.StandardInput.BaseStream.WriteAsync(mp3Bytes, ct);
        proc.StandardInput.BaseStream.Close();
        if (!proc.WaitForExit(15000))
        {
            try { proc.Kill(true); } catch { }
            throw new TimeoutException("ffmpeg 변환 시간 초과");
        }
        await readTask;
        var pcm = outMs.ToArray();
        if (proc.ExitCode != 0 || pcm.Length == 0)
            throw new InvalidOperationException("MP3→WAV 변환 실패");
        return WavHelper.BuildWav(new WavFormat(1, 24000, 16), pcm);
    }

    public static async Task<byte[]> SynthesizeEdgeWavAsync(string text, string edgeVoiceName, CancellationToken ct)
    {
        // 1. Prefer system or portable edge-tts CLI
        var cliWav = await TrySynthesizeWithEdgeCliAsync(text, edgeVoiceName, ct);
        if (cliWav is not null)
            return cliWav;

        // 2. Skip repeated direct WebSocket attempts for 10 min after a 403 block
        if (DateTime.UtcNow < _directWs403UntilUtc)
            throw new InvalidOperationException("Edge 403 차단 → Windows TTS");

        try
        {
            return await SynthesizeEdgeWebSocketAsync(text, edgeVoiceName, ct);
        }
        catch (WebSocketException ex) when (ex.Message.Contains("403", StringComparison.Ordinal))
        {
            _directWs403UntilUtc = DateTime.UtcNow.AddMinutes(10);

            // 3. Auto-bootstrap isolated portable Python + edge-tts once when missing
            if (!_edgeAutoInstallAttempted && await TryAutoInstallEdgeTtsAsync(ct))
            {
                var retryWav = await TrySynthesizeWithEdgeCliAsync(text, edgeVoiceName, ct);
                if (retryWav is not null)
                    return retryWav;
            }

            throw new InvalidOperationException("Edge 403 차단 → Windows TTS", ex);
        }
    }

    private static async Task<byte[]> SynthesizeEdgeWebSocketAsync(string text, string edgeVoiceName, CancellationToken ct)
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
            throw new InvalidOperationException("Edge TTS 응답 오디오가 비어 있습니다.");

        return await ConvertMp3ToWavWithFfmpegAsync(mp3, ct);
    }
}
