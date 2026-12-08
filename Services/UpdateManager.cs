using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace VoiceBalabolka.Services;

public static class UpdateManager
{
    // GitHub 저장소(owner/repo)를 지정하거나 config.json의 github_repo에 입력하면 자동/수동 업데이트 확인이 동작합니다.
    public const string DefaultGitHubRepo = "twicl76/VoiceBalabolka";

    private static string UpdateStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".voicebalabolka",
        "update_state.json"
    );

    public sealed record UpdateInfo(string TagName, string ZipDownloadUrl, string ReleasePageUrl);

    private sealed class UpdateState
    {
        public string CheckedAppTag { get; set; } = "";
        public string DismissedTag { get; set; } = "";
    }

    private static string ResolveRepo(string? configuredRepo)
    {
        var repo = string.IsNullOrWhiteSpace(configuredRepo) ? DefaultGitHubRepo : configuredRepo.Trim();
        if (repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            repo = repo["https://github.com/".Length..];
        return repo.Trim('/');
    }

    private static bool TryParseReleaseVersion(string? raw, out Version numeric, out string suffix)
    {
        numeric = new Version(0, 0, 0);
        suffix = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        var dotMatch = Regex.Match(s, @"^[Vv]?(\d+)\.(\d+)\.(\d+)([A-Za-z0-9._-]*)$");
        if (dotMatch.Success)
        {
            numeric = new Version(
                int.Parse(dotMatch.Groups[1].Value),
                int.Parse(dotMatch.Groups[2].Value),
                int.Parse(dotMatch.Groups[3].Value));
            suffix = dotMatch.Groups[4].Value.ToUpperInvariant();
            return true;
        }

        var compactMatch = Regex.Match(s, @"^[Vv]?(\d)(\d)(\d)([A-Za-z0-9._-]*)$");
        if (compactMatch.Success)
        {
            numeric = new Version(
                int.Parse(compactMatch.Groups[1].Value),
                int.Parse(compactMatch.Groups[2].Value),
                int.Parse(compactMatch.Groups[3].Value));
            suffix = compactMatch.Groups[4].Value.ToUpperInvariant();
            return true;
        }

        return false;
    }

    private static bool IsNewerVersion(string latestTag, string currentTag)
    {
        if (!TryParseReleaseVersion(latestTag, out var latestNum, out var latestSuffix))
            return false;
        if (!TryParseReleaseVersion(currentTag, out var curNum, out var curSuffix))
            return false;

        int numCmp = latestNum.CompareTo(curNum);
        if (numCmp != 0) return numCmp > 0;
        return string.Compare(latestSuffix, curSuffix, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static UpdateState LoadState()
    {
        try
        {
            if (File.Exists(UpdateStatePath))
                return JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(UpdateStatePath, Encoding.UTF8)) ?? new UpdateState();
        }
        catch { }
        return new UpdateState();
    }

    private static void SaveState(UpdateState state)
    {
        try
        {
            string? dir = Path.GetDirectoryName(UpdateStatePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(UpdateStatePath, json, new UTF8Encoding(false));
        }
        catch { }
    }

    public static async Task<UpdateInfo?> CheckForUpdateAsync(string? configuredRepo = null)
    {
        string repo = ResolveRepo(configuredRepo);
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
            throw new InvalidOperationException(Lang.Get("Update_RepoNotSet"));

        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceBalabolka-Updater/1.0");
        client.Timeout = TimeSpan.FromSeconds(10);

        string latestApi = $"https://api.github.com/repos/{repo}/releases/latest";
        string releasesUrl = $"https://github.com/{repo}/releases";

        using var resp = await client.GetAsync(latestApi);
        if (resp.IsSuccessStatusCode)
        {
            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string latestTag = root.GetProperty("tag_name").GetString() ?? "";
            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) && !string.IsNullOrWhiteSpace(urlProp.GetString())
                ? urlProp.GetString()!
                : releasesUrl;

            if (!IsNewerVersion(latestTag, AppVersion.Tag))
                return null;

            string zipUrl = "";
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = asset.GetProperty("browser_download_url").GetString() ?? "";
                        break;
                    }
                }
            }

            return new UpdateInfo(latestTag, zipUrl, htmlUrl);
        }

        // Fallback to GitHub tags API if no Release object is published yet
        string tagsApi = $"https://api.github.com/repos/{repo}/tags";
        string tagsJson = await client.GetStringAsync(tagsApi);
        using var tagsDoc = JsonDocument.Parse(tagsJson);
        if (tagsDoc.RootElement.ValueKind == JsonValueKind.Array && tagsDoc.RootElement.GetArrayLength() > 0)
        {
            string latestTag = tagsDoc.RootElement[0].GetProperty("name").GetString() ?? "";
            if (IsNewerVersion(latestTag, AppVersion.Tag))
                return new UpdateInfo(latestTag, "", $"https://github.com/{repo}/releases/tag/{latestTag}");
        }

        return null;
    }

    public static async Task CheckForUpdateOnStartupAsync(Window owner, string? configuredRepo = null)
    {
        try
        {
            string repo = ResolveRepo(configuredRepo);
            if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
                return;

            var state = LoadState();
            // 현재 설치된 버전에서 이미 한 번 확인했다면 다음 실행부터는 자동 확인을 건너뜀
            if (string.Equals(state.CheckedAppTag, AppVersion.Tag, StringComparison.OrdinalIgnoreCase))
                return;

            var info = await CheckForUpdateAsync(repo);

            state.CheckedAppTag = AppVersion.Tag;
            if (info is not null)
                state.DismissedTag = info.TagName;
            SaveState(state);

            if (info is null) return;

            await owner.Dispatcher.InvokeAsync(async () =>
            {
                var result = MessageBox.Show(
                    owner,
                    Lang.Get("Update_AvailablePrompt", info.TagName, AppVersion.Tag),
                    Lang.Get("Update_Title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (result == MessageBoxResult.Yes)
                {
                    await DownloadAndApplyUpdateAsync(info, owner);
                }
            });
        }
        catch
        {
            // 오프라인 등 자동 확인 실패 시 조용히 무시
        }
    }

    public static async Task CheckForUpdateManualAsync(Window owner, string? configuredRepo = null)
    {
        UpdateInfo? info;
        try
        {
            info = await CheckForUpdateAsync(configuredRepo);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                owner,
                Lang.Get("Update_CheckFailed", ex.Message),
                Lang.Get("Update_Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var state = LoadState();
        state.CheckedAppTag = AppVersion.Tag;
        if (info is not null) state.DismissedTag = info.TagName;
        SaveState(state);

        if (info is null)
        {
            MessageBox.Show(
                owner,
                Lang.Get("Update_UpToDate", AppVersion.Tag),
                Lang.Get("Update_Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var result = MessageBox.Show(
            owner,
            Lang.Get("Update_AvailablePrompt", info.TagName, AppVersion.Tag),
            Lang.Get("Update_Title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (result == MessageBoxResult.Yes)
        {
            await DownloadAndApplyUpdateAsync(info, owner);
        }
    }

    private static bool HasWritePermission(string folderPath)
    {
        try
        {
            string testFile = Path.Combine(folderPath, $".update_perm_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(testFile, "");
            File.Delete(testFile);
            return true;
        }
        catch { return false; }
    }

    private static void OpenUrlInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch { }
    }

    public static async Task DownloadAndApplyUpdateAsync(UpdateInfo info, Window owner)
    {
        string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(info.ZipDownloadUrl) || !HasWritePermission(appDir))
        {
            OpenUrlInBrowser(info.ReleasePageUrl);
            return;
        }

        string tempDir = Path.GetTempPath();
        string zipPath = Path.Combine(tempDir, "VoiceBalabolka_update.zip");
        string batPath = Path.Combine(tempDir, "VoiceBalabolka_update.bat");
        int currentPid = Environment.ProcessId;

        try
        {
            using (var client = new HttpClient())
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceBalabolka-Updater/1.0");
                client.Timeout = TimeSpan.FromMinutes(3);
                using var stream = await client.GetStreamAsync(info.ZipDownloadUrl);
                using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await stream.CopyToAsync(fs);
            }

            string batContent =
                "@echo off\r\n" +
                $"set \"PID={currentPid}\"\r\n" +
                $"set \"ZIP_PATH={zipPath}\"\r\n" +
                $"set \"APP_DIR={appDir}\"\r\n\r\n" +
                ":WAIT_LOOP\r\n" +
                "tasklist /FI \"PID eq %PID%\" 2>NUL | find /I \"%PID%\" >NUL\r\n" +
                "if \"%ERRORLEVEL%\"==\"0\" (\r\n" +
                "    timeout /t 1 /nobreak > nul\r\n" +
                "    goto WAIT_LOOP\r\n" +
                ")\r\n\r\n" +
                "timeout /t 1 /nobreak > nul\r\n" +
                "tar -xf \"%ZIP_PATH%\" -C \"%APP_DIR%\"\r\n" +
                "if errorlevel 1 (\r\n" +
                "    powershell -NoProfile -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath '%ZIP_PATH%' -DestinationPath '%APP_DIR%' -Force\"\r\n" +
                ")\r\n\r\n" +
                "del /f /q \"%ZIP_PATH%\" > nul 2>&1\r\n" +
                "start \"\" \"%APP_DIR%\\VoiceBalabolka.exe\"\r\n" +
                "(goto) 2>nul & del \"%~f0\"\r\n";

            File.WriteAllText(batPath, batContent, Encoding.ASCII);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{batPath}\"\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            MessageBox.Show(
                owner,
                Lang.Get("Update_DownloadFailed", ex.Message),
                Lang.Get("Update_Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
