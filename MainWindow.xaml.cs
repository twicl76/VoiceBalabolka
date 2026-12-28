using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VoiceBalabolka.Models;
using VoiceBalabolka.Services;
using VoiceBalabolka.Views;

namespace VoiceBalabolka;

public sealed class SegmentDisplayItem
{
    public int GlobalIndex { get; init; }
    public string DisplayText { get; init; } = "";
}

public sealed record SynthRequestParams(
    string BaseUrl,
    string ApiKey,
    string Model,
    string Voice,
    double Speed,
    int LeadSilenceMs
);

public partial class MainWindow : Window
{
    private readonly List<(int Start, int End)> _pages = new();
    private static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".voicebalabolka",
        "config.json"
    );

    private AppConfig _config = new();
    private RulesEngine _rulesEngine = new();
    private readonly ThemeManager _themeManager = new();
    private readonly VoiceStudioClient _client = new();
    private readonly NativeWavPlayer _player = new();

    private string _rawText = "";
    private List<TextSegment> _segments = new();
    private string _currentFilePath = "";
    private int _currentIndex = -1;
    private int _currentPage = 0;

    private bool _isPlaying = false;
    private int _cacheGeneration = 0;
    private readonly Dictionary<int, (byte[] WavBytes, string StatusNote)> _audioCache = new();
    private readonly Dictionary<int, Task<(byte[] WavBytes, string StatusNote)>> _inflightTasks = new();
    private CancellationTokenSource? _activeSynthCts;
    private CancellationTokenSource? _pauseCts;

    private readonly DispatcherTimer _clipboardTimer;
    private string _lastClipboardText = "";
    private bool _isInternalSelection = false;
    private bool _isInitializing = true;
    private bool _isRightPanelCollapsed = false;
    private GridLength _savedRightWidth = new GridLength(1.1, GridUnitType.Star);

    private readonly ObservableCollection<PronunciationRule> _ruleCollection = new();

    public MainWindow()
    {
        LoadConfig();
        Lang.Initialize(string.IsNullOrWhiteSpace(_config.Language) ? null : _config.Language);

        InitializeComponent();
        _player.PlaybackFinished += OnPlaybackFinished;
        Lang.LanguageChanged += OnLanguageChanged;
        FallbackTts.StatusReporter = msg => Dispatcher.BeginInvoke(() => LblStatus.Text = msg);

        _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _clipboardTimer.Tick += ClipboardTimer_Tick;

        ApplyConfigToUi();
        _isInitializing = false;

        _ = InitializeVoiceStudioAsync();
        LblAppTitle.Text = $"{AppVersion.DisplayName} — VoiceStudio TTS";
        RestoreLastDocument();
        Loaded += (_, _) => _ = UpdateManager.CheckForUpdateOnStartupAsync(this, _config.GitHubRepo);
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
            }
        }
        catch
        {
            _config = new AppConfig();
        }
        _rulesEngine = RulesEngine.FromList(_config.Rules);
    }

    private void SaveConfig()
    {
        try
        {
            _config.BaseUrl = TxtServerUrl.Text.Trim();
            _config.ApiKey = TxtApiKey.Text.Trim();
            _config.Model = TxtModel.Text.Trim();
            if (CmbVoice.SelectedValue is string vid && !string.IsNullOrEmpty(vid))
            {
                _config.Voice = vid;
                if (!IsFallbackVoiceId(vid))
                    _config.LastVoiceStudioVoice = vid;
            }
            _config.VoiceStudioExePath = TxtVoiceStudioPath.Text.Trim();
            _config.AutoLaunchVoiceStudio = ChkAutoLaunchVoiceStudio.IsChecked == true;
            _config.AutoNextFile = ChkAutoNextFile.IsChecked == true;
            _config.MagnifierEnabled = ChkMagnifier.IsChecked == true;
            _config.MagnifierScale = GetSelectedMagnifierScale();
            _config.Speed = ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0);
            _config.Volume = (int)Math.Round(SliderVolume.Value);
            _config.SentencePauseMs = ParseInt(TxtSentencePause.Text, 200, 0, 5000);
            _config.ParagraphPauseMs = ParseInt(TxtParagraphPause.Text, 200, 0, 10000);
            _config.LeadSilenceMs = ParseInt(TxtLeadSilence.Text, 40, 0, 1000);
            _config.MinMergeChars = ParseInt(TxtMinMerge.Text, 16, 0, 100);
            _config.MaxSegmentChars = ParseInt(TxtMaxSeg.Text, 90, 30, 500);
            _config.PrefetchCount = ParseInt(TxtPrefetch.Text, 2, 0, 10);
            _config.FontSize = ParseInt(TxtFontSize.Text, 13, 9, 36);
            _config.Theme = (CmbTheme.SelectedItem as string) ?? _themeManager.CurrentTheme;
            _config.Language = Lang.CurrentLanguage;
            _config.Encoding = GetSelectedTag(CmbEncoding, "auto");
            _config.Rules = _rulesEngine.Rules.ToList();
            _config.RightPanelCollapsed = _isRightPanelCollapsed;
            _config.OpacityPercent = (int)Math.Round(SliderOpacity.Value);
            _config.Topmost = Topmost;
            _config.GitHubRepo = TxtGitHubRepo.Text.Trim();

            if (!string.IsNullOrEmpty(_currentFilePath))
            {
                _config.LastFile = _currentFilePath;
                _config.LastIndex = Math.Max(0, _currentIndex);
                _config.FilePositions[_currentFilePath] = Math.Max(0, _currentIndex);
            }

            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(_config, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(ConfigPath, json, new UTF8Encoding(false));
        }
        catch { }
    }

    private void ApplyConfigToUi()
    {
        TxtServerUrl.Text = _config.BaseUrl;
        TxtApiKey.Text = _config.ApiKey;
        TxtModel.Text = _config.Model;
        TxtSpeed.Text = Math.Clamp(_config.Speed, 0.5, 5.0).ToString("F2");
        SliderVolume.Value = Math.Clamp(_config.Volume, 0, 100);
        LblVolumePct.Text = $"{(int)SliderVolume.Value}%";
        TxtSentencePause.Text = _config.SentencePauseMs.ToString();
        TxtParagraphPause.Text = _config.ParagraphPauseMs.ToString();
        TxtLeadSilence.Text = _config.LeadSilenceMs.ToString();
        TxtMinMerge.Text = _config.MinMergeChars.ToString();
        TxtMaxSeg.Text = _config.MaxSegmentChars.ToString();
        TxtPrefetch.Text = _config.PrefetchCount.ToString();
        TxtFontSize.Text = _config.FontSize.ToString();

        SelectComboByTag(CmbEncoding, _config.Encoding);

        CmbLanguage.ItemsSource = Lang.AvailableLanguages;
        CmbLanguage.SelectedValue = Lang.CurrentLanguage;

        RefreshThemeCombo(_config.Theme);
        _themeManager.ChangeTheme(_config.Theme, preserveOpacity: true);

        int opPct = Math.Clamp(_config.OpacityPercent <= 0 ? 100 : _config.OpacityPercent, 20, 100);
        SliderOpacity.Value = opPct;
        LblOpacityPct.Text = $"{opPct}%";
        Opacity = opPct / 100.0;

        Topmost = _config.Topmost;
        ChkTopmost.IsChecked = _config.Topmost;
        TxtGitHubRepo.Text = _config.GitHubRepo;
        TxtVoiceStudioPath.Text = _config.VoiceStudioExePath;
        ChkAutoLaunchVoiceStudio.IsChecked = _config.AutoLaunchVoiceStudio;
        ChkAutoNextFile.IsChecked = _config.AutoNextFile;
        ChkMagnifier.IsChecked = _config.MagnifierEnabled;
        double savedScale = _config.MagnifierScale > 0 ? _config.MagnifierScale : 1.8;
        SelectComboByTag(CmbMagnifierScale, savedScale.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        CmbMagnifierScale.IsEnabled = _config.MagnifierEnabled;

        _ruleCollection.Clear();
        foreach (var r in _rulesEngine.Rules)
            _ruleCollection.Add(r);
        GridRules.ItemsSource = _ruleCollection;

        ApplyReaderFontSize();
        SetRightPanelCollapsed(_config.RightPanelCollapsed);
    }

    private void RefreshThemeCombo(string selectTheme)
    {
        var themes = _themeManager.GetAvailableThemes();
        CmbTheme.ItemsSource = themes;
        var match = themes.FirstOrDefault(t => string.Equals(t, selectTheme, StringComparison.OrdinalIgnoreCase)) ?? "dark";
        CmbTheme.SelectedItem = match;
    }

    private void OnLanguageChanged(string _)
    {
        BtnPlayStop.Content = _isPlaying ? Lang.Get("Btn_Pause") : Lang.Get("Btn_Play");
        BtnTogglePanel.Content = _isRightPanelCollapsed ? Lang.Get("Btn_ExpandPanel") : Lang.Get("Btn_CollapsePanel");
        LblPageInfo.Text = Lang.Get("Fmt_PageInfo", _currentPage + 1, TotalPages);
        UpdateCounter();
        if (string.IsNullOrEmpty(_currentFilePath))
            LblFileTitle.Text = Lang.Get("Lbl_NoFile");
    }

    private void ApplyReaderFontSize()
    {
        int size = ParseInt(TxtFontSize.Text, 13, 9, 36);
        ListSegments.FontSize = size;
    }

    private void ClearCache()
    {
        _cacheGeneration++;
        _audioCache.Clear();
        _inflightTasks.Clear();
    }

    private void RestoreLastDocument()
    {
        if (!string.IsNullOrEmpty(_config.LastFile) && File.Exists(_config.LastFile))
            LoadDocument(_config.LastFile, _config.LastIndex);
    }

    private void LoadDocument(string path, int? restoreIndex = null)
    {
        try
        {
            StopPlayback();
            var enc = GetSelectedTag(CmbEncoding, "auto");
            var (text, detected) = DocLoader.LoadDocumentFile(path, enc);
            _rawText = text;
            _currentFilePath = path;
            LblFileTitle.Text = $"{Path.GetFileName(path)} ({detected})";

            int targetIdx = restoreIndex
                ?? (_config.FilePositions.TryGetValue(path, out var saved) ? saved : 0);

            ResplitDocument(targetIdx);
            RefreshBookmarkList();
            LblStatus.Text = Lang.Get("Status_LoadedDoc", Path.GetFileName(path), _segments.Count);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Lang.Get("Msg_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RebuildPages()
    {
        _pages.Clear();
        if (_segments.Count == 0)
        {
            _pages.Add((0, 0));
            return;
        }

        double viewH = ListSegments.ActualHeight > 60 ? ListSegments.ActualHeight - 6 : Math.Max(360, Height - 180);
        double availTextW = ListSegments.ActualWidth > 120 ? ListSegments.ActualWidth - 28 : Math.Max(420, Width * 0.58);
        double fontSize = ParseInt(TxtFontSize.Text, 13, 9, 36);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(ListSegments.FontFamily, ListSegments.FontStyle, ListSegments.FontWeight, ListSegments.FontStretch);

        int i = 0;
        while (i < _segments.Count)
        {
            int start = i;
            double usedH = 0;
            while (i < _segments.Count)
            {
                var seg = _segments[i];
                string display = $"{i + 1}. {seg.Text}{(seg.IsParagraphEnd ? " ¶" : "")}";
                var ft = new FormattedText(
                    display,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    Brushes.Black,
                    dpi)
                {
                    MaxTextWidth = availTextW,
                    Trimming = TextTrimming.None
                };
                double itemH = Math.Ceiling(ft.Height) + 10.5;

                if (i > start && usedH + itemH > viewH)
                    break;

                usedH += itemH;
                i++;
            }
            _pages.Add((start, i));
        }
    }

    private int FindPageForIndex(int index)
    {
        for (int p = 0; p < _pages.Count; p++)
        {
            if (index >= _pages[p].Start && index < _pages[p].End)
                return p;
        }
        return 0;
    }

    private void ResplitDocument(int targetIndex = 0)
    {
        ClearCache();
        int minMerge = ParseInt(TxtMinMerge.Text, 16, 0, 100);
        int maxSeg = ParseInt(TxtMaxSeg.Text, 90, 30, 500);
        _segments = DocLoader.SplitIntoSegments(_rawText, minMerge, maxSeg);
        RebuildPages();

        if (_segments.Count == 0)
        {
            _currentIndex = -1;
            _currentPage = 0;
        }
        else
        {
            _currentIndex = Math.Clamp(targetIndex, 0, _segments.Count - 1);
            _currentPage = FindPageForIndex(_currentIndex);
        }

        RenderCurrentPage();
    }

    private int TotalPages => Math.Max(1, _pages.Count);

    private void RenderCurrentPage()
    {
        if (_pages.Count == 0)
            RebuildPages();

        _currentPage = Math.Clamp(_currentPage, 0, TotalPages - 1);
        var (start, end) = _pages[_currentPage];

        var items = new List<SegmentDisplayItem>(Math.Max(0, end - start));
        for (int i = start; i < end; i++)
        {
            var seg = _segments[i];
            var mark = seg.IsParagraphEnd ? " ¶" : "";
            items.Add(new SegmentDisplayItem
            {
                GlobalIndex = i,
                DisplayText = $"{i + 1}. {seg.Text}{mark}"
            });
        }

        _isInternalSelection = true;
        ListSegments.ItemsSource = items;
        if (items.Count > 0)
            ListSegments.ScrollIntoView(items[0]);

        ListSegments.SelectedIndex = (_currentIndex >= start && _currentIndex < end)
            ? _currentIndex - start
            : -1;
        _isInternalSelection = false;

        LblPageInfo.Text = Lang.Get("Fmt_PageInfo", _currentPage + 1, TotalPages);
        BtnPagePrev.IsEnabled = _currentPage > 0;
        BtnPageNext.IsEnabled = _currentPage < TotalPages - 1;
        UpdateCounter();
        ScheduleMagnifierUpdate();
    }

    private void SelectSegment(int index)
    {
        if (_segments.Count == 0) return;
        _currentIndex = Math.Clamp(index, 0, _segments.Count - 1);
        int targetPage = FindPageForIndex(_currentIndex);
        if (targetPage != _currentPage)
        {
            _currentPage = targetPage;
            RenderCurrentPage();
            return;
        }

        _isInternalSelection = true;
        var (start, _) = _pages[_currentPage];
        int localIdx = _currentIndex - start;
        if (localIdx >= 0 && localIdx < ListSegments.Items.Count)
            ListSegments.SelectedIndex = localIdx;
        _isInternalSelection = false;
        UpdateCounter();
        ScheduleMagnifierUpdate();
    }

    private void UpdateCounter()
    {
        int cur = _currentIndex >= 0 ? _currentIndex + 1 : 0;
        LblCounter.Text = Lang.Get("Fmt_Counter", cur, _segments.Count);
    }

    private static bool IsFallbackVoiceId(string? id)
        => !string.IsNullOrEmpty(id)
           && (id.StartsWith("win:", StringComparison.Ordinal) || id.StartsWith("edge:", StringComparison.Ordinal));

    private async Task InitializeVoiceStudioAsync()
    {
        if (await LoadVoicesAsync(silent: true))
            return;

        if (_config.AutoLaunchVoiceStudio && !string.IsNullOrWhiteSpace(_config.VoiceStudioExePath))
        {
            await LaunchVoiceStudioAndLoadAsync(showErrorDialog: false);
        }
    }

    private async Task LaunchVoiceStudioAndLoadAsync(bool showErrorDialog)
    {
        var exePath = TxtVoiceStudioPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            if (showErrorDialog)
                MessageBox.Show("VoiceStudio 실행 파일 경로를 먼저 지정해 주세요.", Lang.Get("Msg_Info"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            LblStatus.Text = "VoiceStudio 실행 중... 연결 대기 중";
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);

            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(1000);
                if (await LoadVoicesAsync(silent: true))
                    return;
            }
        }
        catch (Exception ex)
        {
            if (showErrorDialog)
                MessageBox.Show($"VoiceStudio 실행 실패: {ex.Message}", Lang.Get("Msg_Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<bool> LoadVoicesAsync(bool silent = false)
    {
        try
        {
            _client.BaseUrl = TxtServerUrl.Text.Trim().TrimEnd('/');
            _client.ApiKey = TxtApiKey.Text.Trim();
            var voices = await _client.FetchVoicesAsync();
            voices.AddRange(FallbackTts.GetAvailableFallbackVoices());

            var currentId = CmbVoice.SelectedValue as string;
            var preferredId = !IsFallbackVoiceId(currentId) ? currentId
                : (!string.IsNullOrWhiteSpace(_config.LastVoiceStudioVoice) ? _config.LastVoiceStudioVoice : _config.Voice);

            CmbVoice.ItemsSource = voices;

            if (voices.Count > 0)
            {
                var match = voices.FirstOrDefault(v => v.Id == preferredId)
                    ?? voices.FirstOrDefault(v => v.Name == preferredId)
                    ?? voices[0];
                CmbVoice.SelectedValue = match.Id;
                if (!IsFallbackVoiceId(match.Id))
                    _config.LastVoiceStudioVoice = match.Id;
                LblStatus.Text = Lang.Get("Status_LoadedVoices", voices.Count);
            }
            return true;
        }
        catch
        {
            var fallback = FallbackTts.GetAvailableFallbackVoices();
            var prevId = (CmbVoice.SelectedValue as string) ?? _config.Voice;
            CmbVoice.ItemsSource = fallback;
            if (fallback.Count > 0)
            {
                var match = fallback.FirstOrDefault(v => v.Id == prevId)
                    ?? fallback.FirstOrDefault(v => v.Id.StartsWith("win:", StringComparison.Ordinal))
                    ?? fallback[0];
                CmbVoice.SelectedValue = match.Id;
            }
            LblStatus.Text = "VoiceStudio 미연결 → Windows / Edge TTS 사용 가능";
            if (!silent)
                MessageBox.Show("VoiceStudio에 연결할 수 없어 Windows / Edge TTS 폴백 목록을 불러왔습니다.", Lang.Get("Msg_Info"), MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    private void StartPlaybackFromCurrent()
    {
        if (_segments.Count == 0) return;
        if (_currentIndex < 0) _currentIndex = 0;

        _isPlaying = true;
        BtnPlayStop.Content = Lang.Get("Btn_Pause");
        _ = PlayCurrentSegmentAsync();
    }

    private void StopPlayback()
    {
        _isPlaying = false;
        _activeSynthCts?.Cancel();
        _pauseCts?.Cancel();
        _player.Stop();
        BtnPlayStop.Content = Lang.Get("Btn_Play");
    }

    private SynthRequestParams CaptureSynthParams()
    {
        return new SynthRequestParams(
            BaseUrl: TxtServerUrl.Text.Trim().TrimEnd('/'),
            ApiKey: TxtApiKey.Text.Trim(),
            Model: TxtModel.Text.Trim(),
            Voice: (CmbVoice.SelectedValue as string) ?? "default",
            Speed: ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0),
            LeadSilenceMs: ParseInt(TxtLeadSilence.Text, 40, 0, 1000)
        );
    }

    private Task<(byte[] WavBytes, string StatusNote)> GetOrStartSynthTask(
        int idx,
        SynthRequestParams req,
        CancellationToken ct)
    {
        if (_inflightTasks.TryGetValue(idx, out var existing))
            return existing;

        string processedText = _rulesEngine.Apply(_segments[idx].Text);
        var client = new VoiceStudioClient(req.BaseUrl, req.ApiKey);
        int gen = _cacheGeneration;

        var task = Task.Run(async () =>
            await client.SynthesizeWithStatusAsync(
                text: processedText,
                voice: req.Voice,
                model: req.Model,
                speed: req.Speed,
                leadSilenceMs: req.LeadSilenceMs,
                trailSilenceMs: 200,
                ct: ct
            ), ct);

        _inflightTasks[idx] = task;
        _ = task.ContinueWith(t =>
        {
            Dispatcher.Invoke(() =>
            {
                _inflightTasks.Remove(idx);
                if (t.IsCompletedSuccessfully && gen == _cacheGeneration)
                    _audioCache[idx] = t.Result;
            });
        }, TaskScheduler.Default);

        return task;
    }

    private async Task PlayCurrentSegmentAsync()
    {
        if (!_isPlaying || _currentIndex < 0 || _currentIndex >= _segments.Count)
        {
            StopPlayback();
            return;
        }

        int idx = _currentIndex;
        SelectSegment(idx);

        if (_audioCache.TryGetValue(idx, out var cached))
        {
            PlayWavAndPrefetch(idx, cached.WavBytes, cached.StatusNote);
            return;
        }

        _activeSynthCts?.Cancel();
        _activeSynthCts = new CancellationTokenSource();
        var ct = _activeSynthCts.Token;
        int gen = _cacheGeneration;

        try
        {
            LblStatus.Text = Lang.Get("Status_Synthesizing", idx + 1, _segments.Count);
            var req = CaptureSynthParams();
            var task = GetOrStartSynthTask(idx, req, ct);
            SchedulePrefetch(idx, req);

            var (wav, note) = await task.WaitAsync(ct);
            if (ct.IsCancellationRequested || !_isPlaying || gen != _cacheGeneration || idx != _currentIndex)
                return;

            _audioCache[idx] = (wav, note);
            PlayWavAndPrefetch(idx, wav, note);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (gen == _cacheGeneration && _isPlaying)
            {
                LblStatus.Text = ex.Message;
                StopPlayback();
            }
        }
    }

    private void PlayWavAndPrefetch(int idx, byte[] wavBytes, string note)
    {
        try
        {
            int vol = (int)Math.Round(SliderVolume.Value);
            _player.PlayWavBytes(wavBytes, vol);
            var baseStatus = Lang.Get("Status_Playing", idx + 1, _segments.Count);
            LblStatus.Text = string.IsNullOrEmpty(note) ? baseStatus : $"{baseStatus} · {note}";
            SchedulePrefetch(idx, CaptureSynthParams());
        }
        catch (Exception ex)
        {
            LblStatus.Text = ex.Message;
            StopPlayback();
        }
    }

    private void SchedulePrefetch(int currentIdx, SynthRequestParams req)
    {
        int count = ParseInt(TxtPrefetch.Text, 2, 0, 10);
        for (int offset = 1; offset <= count; offset++)
        {
            int nextIdx = currentIdx + offset;
            if (nextIdx >= _segments.Count) break;
            if (_audioCache.ContainsKey(nextIdx) || _inflightTasks.ContainsKey(nextIdx)) continue;
            _ = GetOrStartSynthTask(nextIdx, req, CancellationToken.None);
        }
    }

    private async void OnPlaybackFinished()
    {
        if (!_isPlaying) return;

        int pauseMs = _segments[_currentIndex].IsParagraphEnd
            ? ParseInt(TxtParagraphPause.Text, 200, 0, 10000)
            : ParseInt(TxtSentencePause.Text, 200, 0, 5000);

        if (pauseMs > 0)
        {
            _pauseCts?.Cancel();
            _pauseCts = new CancellationTokenSource();
            try { await Task.Delay(pauseMs, _pauseCts.Token); }
            catch (OperationCanceledException) { return; }
        }

        if (!_isPlaying) return;

        if (_currentIndex + 1 < _segments.Count)
        {
            _currentIndex++;
            await PlayCurrentSegmentAsync();
        }
        else if (ChkAutoNextFile.IsChecked == true && !string.IsNullOrEmpty(_currentFilePath))
        {
            if (TryLoadNextSequentialFile())
            {
                LblStatus.Text = Lang.Get("Status_AutoNextFile", Path.GetFileName(_currentFilePath), _segments.Count);
                StartPlaybackFromCurrent();
            }
            else
            {
                StopPlayback();
                LblStatus.Text = Lang.Get("Status_Done");
            }
        }
        else
        {
            StopPlayback();
            LblStatus.Text = Lang.Get("Status_Done");
        }
    }

    private static readonly HashSet<string> SupportedDropExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".epub", ".docx", ".pdf", ".md", ".srt", ".lrc", ".csv", ".log"
    };

    private static string? GetDroppedDocumentPath(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop))
            return null;

        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
            return null;

        foreach (var file in files)
        {
            if (File.Exists(file) && SupportedDropExtensions.Contains(Path.GetExtension(file)))
                return file;
        }
        return null;
    }

    private void ReaderArea_PreviewDragEnter(object sender, DragEventArgs e)
    {
        HandleReaderDrag(e);
    }

    private void ReaderArea_PreviewDragOver(object sender, DragEventArgs e)
    {
        HandleReaderDrag(e);
    }

    private void HandleReaderDrag(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (GetDroppedDocumentPath(e.Data) is not null)
        {
            e.Effects = DragDropEffects.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            DropOverlay.Visibility = Visibility.Collapsed;
        }
        e.Handled = true;
    }

    private void ReaderArea_DragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(ReaderDropArea);
        if (pos.X <= 0 || pos.Y <= 0 || pos.X >= ReaderDropArea.ActualWidth || pos.Y >= ReaderDropArea.ActualHeight)
            DropOverlay.Visibility = Visibility.Collapsed;
    }

    private void ReaderArea_PreviewDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        var path = GetDroppedDocumentPath(e.Data);
        if (!string.IsNullOrEmpty(path))
        {
            LoadDocument(path);
        }
        else
        {
            LblStatus.Text = "지원하지 않는 파일 형식입니다. (.txt, .md, .epub, .docx, .pdf 등)";
        }
        e.Handled = true;
    }

    private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Supported (*.txt;*.md;*.epub;*.docx;*.pdf)|*.txt;*.md;*.epub;*.docx;*.pdf|Markdown (*.md)|*.md|Text (*.txt)|*.txt|All (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
            LoadDocument(dlg.FileName);
    }

    private void CmbEncoding_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || string.IsNullOrEmpty(_currentFilePath) || !File.Exists(_currentFilePath))
            return;
        LoadDocument(_currentFilePath, _currentIndex);
    }

    private void BtnPlayStop_Click(object sender, RoutedEventArgs e)
    {
        if (_isPlaying) StopPlayback();
        else StartPlaybackFromCurrent();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void BtnPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_segments.Count == 0) return;
        SelectSegment(Math.Max(0, _currentIndex - 1));
        if (_isPlaying) { _player.Stop(); _ = PlayCurrentSegmentAsync(); }
    }

    private void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (_segments.Count == 0) return;
        SelectSegment(Math.Min(_segments.Count - 1, _currentIndex + 1));
        if (_isPlaying) { _player.Stop(); _ = PlayCurrentSegmentAsync(); }
    }

    private void BtnSpeedDown_Click(object sender, RoutedEventArgs e)
    {
        TxtSpeed.Text = Math.Clamp(ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0) - 0.1, 0.5, 5.0).ToString("F2");
        ClearCache();
    }

    private void BtnSpeedUp_Click(object sender, RoutedEventArgs e)
    {
        TxtSpeed.Text = Math.Clamp(ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0) + 0.1, 0.5, 5.0).ToString("F2");
        ClearCache();
    }

    private void TxtSpeed_Changed(object sender, RoutedEventArgs e)
    {
        TxtSpeed.Text = ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0).ToString("F2");
        ClearCache();
    }

    private void TxtPause_Changed(object sender, RoutedEventArgs e) { }
    private void TxtCacheParam_Changed(object sender, RoutedEventArgs e) => ClearCache();

    private void TxtResplit_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing && !string.IsNullOrEmpty(_rawText))
            ResplitDocument(Math.Max(0, _currentIndex));
    }

    private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblVolumePct is not null)
            LblVolumePct.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void ChkAutoNextFile_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
            SaveConfig();
    }

    private bool _magnifierUpdatePending = false;

    private double GetSelectedMagnifierScale()
    {
        var tag = GetSelectedTag(CmbMagnifierScale, "1.8");
        return double.TryParse(tag, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var s)
            ? Math.Clamp(s, 1.2, 3.0)
            : 1.8;
    }

    private void ChkMagnifier_Changed(object sender, RoutedEventArgs e)
    {
        if (CmbMagnifierScale is not null)
            CmbMagnifierScale.IsEnabled = ChkMagnifier.IsChecked == true;
        if (!_isInitializing)
        {
            SaveConfig();
            ScheduleMagnifierUpdate();
        }
    }

    private void CmbMagnifierScale_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            SaveConfig();
            ScheduleMagnifierUpdate();
        }
    }

    private void ListSegments_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ChkMagnifier.IsChecked == true)
            ScheduleMagnifierUpdate();
    }

    private void MagnifierOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ChkMagnifier.IsChecked == true && MagnifierOverlay.Visibility == Visibility.Visible)
            PositionMagnifierOverlay();
    }

    private void ScheduleMagnifierUpdate()
    {
        if (MagnifierOverlay is null || TxtMagnifier is null)
            return;

        if (ChkMagnifier.IsChecked != true || _segments.Count == 0 || _currentIndex < 0 || _currentIndex >= _segments.Count)
        {
            MagnifierOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        if (_magnifierUpdatePending)
            return;

        _magnifierUpdatePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _magnifierUpdatePending = false;
            UpdateMagnifier();
        });
    }

    private void UpdateMagnifier()
    {
        if (ChkMagnifier.IsChecked != true || _segments.Count == 0 || _currentIndex < 0 || _currentIndex >= _segments.Count)
        {
            MagnifierOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var (start, end) = _pages.Count > 0
            ? _pages[Math.Clamp(_currentPage, 0, TotalPages - 1)]
            : (0, 0);

        if (_currentIndex < start || _currentIndex >= end)
        {
            MagnifierOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        double areaW = ReaderDropArea.ActualWidth;
        double areaH = ReaderDropArea.ActualHeight;
        if (areaW < 80 || areaH < 40)
            return;

        var seg = _segments[_currentIndex];
        var mark = seg.IsParagraphEnd ? " ¶" : "";
        string displayText = $"{_currentIndex + 1}. {seg.Text}{mark}";

        double baseFontSize = ParseInt(TxtFontSize.Text, 13, 9, 36);
        double scale = GetSelectedMagnifierScale();
        double magFontSize = Math.Round(baseFontSize * scale, 1);

        double horizMargin = 8;
        double overlayWidth = Math.Max(120, areaW - horizMargin * 2);
        double maxOverlayHeight = Math.Max(60, areaH - 8);

        MagnifierOverlay.Width = overlayWidth;
        MagnifierOverlay.MaxHeight = maxOverlayHeight;
        TxtMagnifier.Text = displayText;
        TxtMagnifier.FontFamily = ListSegments.FontFamily;
        TxtMagnifier.FontSize = magFontSize;
        TxtMagnifier.LineHeight = Math.Ceiling(magFontSize * 1.38);

        // If a very long sentence overflows the reader pane height at full scale,
        // step the font size down gently so the entire sentence stays visible without clipping.
        MagnifierOverlay.Measure(new Size(overlayWidth, double.PositiveInfinity));
        while (MagnifierOverlay.DesiredSize.Height > maxOverlayHeight && magFontSize > baseFontSize + 1)
        {
            magFontSize = Math.Max(baseFontSize, magFontSize - 1.5);
            TxtMagnifier.FontSize = magFontSize;
            TxtMagnifier.LineHeight = Math.Ceiling(magFontSize * 1.35);
            MagnifierOverlay.Measure(new Size(overlayWidth, double.PositiveInfinity));
        }

        MagnifierOverlay.Visibility = Visibility.Visible;
        PositionMagnifierOverlay();
    }

    private void PositionMagnifierOverlay()
    {
        if (MagnifierOverlay.Visibility != Visibility.Visible)
            return;

        double areaW = ReaderDropArea.ActualWidth;
        double areaH = ReaderDropArea.ActualHeight;
        if (areaW < 80 || areaH < 40)
            return;

        double horizMargin = 8;
        double overlayWidth = Math.Max(120, areaW - horizMargin * 2);
        MagnifierOverlay.Measure(new Size(overlayWidth, double.PositiveInfinity));
        double magH = MagnifierOverlay.DesiredSize.Height;

        double targetTop = 4;
        var (start, end) = _pages.Count > 0
            ? _pages[Math.Clamp(_currentPage, 0, TotalPages - 1)]
            : (0, 0);

        if (_currentIndex >= start && _currentIndex < end)
        {
            int localIdx = _currentIndex - start;
            if (ListSegments.ItemContainerGenerator.ContainerFromIndex(localIdx) is ListBoxItem container
                && container.ActualHeight > 0)
            {
                try
                {
                    var topLeft = container.TranslatePoint(new Point(0, 0), ReaderDropArea);
                    double itemCenterY = topLeft.Y + container.ActualHeight / 2.0;
                    targetTop = itemCenterY - magH / 2.0;
                }
                catch
                {
                    targetTop = (areaH - magH) / 2.0;
                }
            }
        }

        double maxTop = Math.Max(4, areaH - magH - 4);
        targetTop = Math.Clamp(targetTop, 4, maxTop);

        Canvas.SetLeft(MagnifierOverlay, horizMargin);
        Canvas.SetTop(MagnifierOverlay, targetTop);
    }

    private bool TryLoadNextSequentialFile()
    {
        var candidate = _currentFilePath;
        while (true)
        {
            var nextPath = FindNextSequentialFile(candidate);
            if (string.IsNullOrEmpty(nextPath))
                return false;

            try
            {
                var enc = GetSelectedTag(CmbEncoding, "auto");
                var (text, detected) = DocLoader.LoadDocumentFile(nextPath, enc);
                int minMerge = ParseInt(TxtMinMerge.Text, 16, 0, 100);
                int maxSeg = ParseInt(TxtMaxSeg.Text, 90, 30, 500);
                var nextSegments = DocLoader.SplitIntoSegments(text, minMerge, maxSeg);
                if (nextSegments.Count == 0)
                {
                    candidate = nextPath;
                    continue;
                }

                _rawText = text;
                _currentFilePath = nextPath;
                LblFileTitle.Text = $"{Path.GetFileName(nextPath)} ({detected})";
                ResplitDocument(0);
                RefreshBookmarkList();
                SaveConfig();
                return true;
            }
            catch
            {
                candidate = nextPath;
            }
        }
    }

    private static readonly Regex NumberChunkRegex = new(@"\d+", RegexOptions.Compiled);

    private static string BuildSeriesSignature(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath);
        return NumberChunkRegex.Replace(stem, "<NUM>").ToLowerInvariant();
    }

    private static string? FindNextSequentialFile(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return null;

        var dir = Path.GetDirectoryName(currentFilePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;

        var ext = Path.GetExtension(currentFilePath);
        var sameExtFiles = Directory.EnumerateFiles(dir)
            .Where(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetFileName(f), NaturalFileNameComparer.Instance)
            .ToList();

        var currentSignature = BuildSeriesSignature(currentFilePath);
        var seriesFiles = sameExtFiles
            .Where(f => string.Equals(BuildSeriesSignature(f), currentSignature, StringComparison.Ordinal))
            .ToList();

        var targetList = seriesFiles.Count >= 2 ? seriesFiles : sameExtFiles;
        var fullCurrent = Path.GetFullPath(currentFilePath);
        int idx = targetList.FindIndex(f => string.Equals(Path.GetFullPath(f), fullCurrent, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && idx + 1 < targetList.Count)
            return targetList[idx + 1];

        return null;
    }

    private sealed class NaturalFileNameComparer : IComparer<string>
    {
        public static readonly NaturalFileNameComparer Instance = new();
        private static readonly Regex ChunkRegex = new(@"(\d+)", RegexOptions.Compiled);

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var xParts = ChunkRegex.Split(x);
            var yParts = ChunkRegex.Split(y);
            int len = Math.Min(xParts.Length, yParts.Length);

            for (int i = 0; i < len; i++)
            {
                var xp = xParts[i];
                var yp = yParts[i];
                if (xp == yp) continue;

                bool xIsNum = xp.Length > 0 && char.IsDigit(xp[0]);
                bool yIsNum = yp.Length > 0 && char.IsDigit(yp[0]);

                if (xIsNum && yIsNum)
                {
                    var xTrim = xp.TrimStart('0');
                    var yTrim = yp.TrimStart('0');
                    if (xTrim.Length != yTrim.Length)
                        return xTrim.Length.CompareTo(yTrim.Length);

                    int numCmp = string.CompareOrdinal(xTrim, yTrim);
                    if (numCmp != 0)
                        return numCmp;

                    int padCmp = xp.Length.CompareTo(yp.Length);
                    if (padCmp != 0)
                        return padCmp;
                }
                else
                {
                    int strCmp = string.Compare(xp, yp, StringComparison.OrdinalIgnoreCase);
                    if (strCmp != 0)
                        return strCmp;
                }
            }

            return xParts.Length.CompareTo(yParts.Length);
        }
    }

    private void ChkClipboard_Changed(object sender, RoutedEventArgs e)
    {
        if (ChkClipboard.IsChecked == true)
        {
            try { _lastClipboardText = Clipboard.GetText(); } catch { _lastClipboardText = ""; }
            _clipboardTimer.Start();
        }
        else
        {
            _clipboardTimer.Stop();
        }
    }

    private void ClipboardTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            var txt = Clipboard.GetText().Trim();
            if (!string.IsNullOrEmpty(txt) && txt != _lastClipboardText)
            {
                _lastClipboardText = txt;
                StopPlayback();
                _rawText = txt;
                _currentFilePath = "";
                LblFileTitle.Text = "Clipboard";
                ResplitDocument(0);
                StartPlaybackFromCurrent();
            }
        }
        catch { }
    }

    private void ListSegments_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInternalSelection) return;
        if (ListSegments.SelectedItem is SegmentDisplayItem item)
        {
            _currentIndex = item.GlobalIndex;
            UpdateCounter();
            ScheduleMagnifierUpdate();
        }
    }

    private void ListSegments_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListSegments.SelectedItem is SegmentDisplayItem item)
        {
            _currentIndex = item.GlobalIndex;
            StartPlaybackFromCurrent();
        }
    }

    private void BtnPagePrev_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPage > 0) { _currentPage--; RenderCurrentPage(); }
    }

    private void BtnPageNext_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPage < TotalPages - 1) { _currentPage++; RenderCurrentPage(); }
    }

    private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SearchSegments(forward: true);
    }

    private void BtnSearchPrev_Click(object sender, RoutedEventArgs e) => SearchSegments(forward: false);
    private void BtnSearchNext_Click(object sender, RoutedEventArgs e) => SearchSegments(forward: true);

    private void SearchSegments(bool forward)
    {
        var query = TxtSearch.Text.Trim();
        if (string.IsNullOrEmpty(query) || _segments.Count == 0) return;

        int n = _segments.Count;
        int start = Math.Max(0, _currentIndex);
        for (int step = 1; step <= n; step++)
        {
            int idx = forward ? (start + step) % n : (start - step + n) % n;
            if (_segments[idx].Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                SelectSegment(idx);
                LblStatus.Text = Lang.Get("Status_SearchFound", idx + 1);
                return;
            }
        }
        LblStatus.Text = Lang.Get("Status_SearchNotFound", query);
    }

    private void BtnEditText_Click(object sender, RoutedEventArgs e)
    {
        var win = new Window
        {
            Title = Lang.Get("Title_EditText"),
            Width = 760,
            Height = 520,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var grid = new Grid { Margin = new Thickness(10) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var editor = new TextBox
        {
            Text = _rawText,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 13
        };
        Grid.SetRow(editor, 0);
        grid.Children.Add(editor);

        var okBtn = new Button
        {
            Content = Lang.Get("Btn_Apply"),
            Width = 90,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        Grid.SetRow(okBtn, 1);
        grid.Children.Add(okBtn);

        win.Content = grid;
        if (win.ShowDialog() == true)
        {
            StopPlayback();
            _rawText = editor.Text;
            ResplitDocument(0);
        }
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await UpdateManager.CheckForUpdateManualAsync(this, TxtGitHubRepo.Text.Trim());
    }

    private async void BtnLoadVoices_Click(object sender, RoutedEventArgs e) => await LoadVoicesAsync(silent: false);

    private void BtnBrowseVoiceStudio_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "VoiceStudio 실행 파일 선택",
            Filter = "실행 파일 (*.exe;*.bat;*.cmd;*.lnk)|*.exe;*.bat;*.cmd;*.lnk|모든 파일 (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            TxtVoiceStudioPath.Text = dlg.FileName;
            SaveConfig();
        }
    }

    private void ChkAutoLaunchVoiceStudio_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing) SaveConfig();
    }

    private async void BtnSaveEnvAndLaunch_Click(object sender, RoutedEventArgs e)
    {
        SaveConfig();
        if (await LoadVoicesAsync(silent: true))
        {
            LblStatus.Text = "환경 저장 완료 (VoiceStudio 연결됨)";
            return;
        }
        await LaunchVoiceStudioAndLoadAsync(showErrorDialog: true);
    }

    private void CmbVoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            ClearCache();
            if (CmbVoice.SelectedValue is string vid && !IsFallbackVoiceId(vid))
                _config.LastVoiceStudioVoice = vid;
            SaveConfig();
        }
    }

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbLanguage.SelectedValue is string code && !string.IsNullOrEmpty(code))
            Lang.SetLanguage(code);
    }

    private void CmbTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbTheme.SelectedItem is string themeName)
        {
            double op = _themeManager.ChangeTheme(themeName);
            _isInitializing = true;
            int opPct = Math.Clamp((int)Math.Round(op * 100), 20, 100);
            SliderOpacity.Value = opPct;
            LblOpacityPct.Text = $"{opPct}%";
            _isInitializing = false;
            LblStatus.Text = Lang.Get("Status_ThemeChanged", themeName);
        }
    }

    private void BtnThemeEditor_Click(object sender, RoutedEventArgs e)
    {
        var editor = new ThemeEditorWindow(this, _themeManager, savedName =>
        {
            _isInitializing = true;
            RefreshThemeCombo(savedName);
            double op = _themeManager.ChangeTheme(savedName);
            int opPct = Math.Clamp((int)Math.Round(op * 100), 20, 100);
            SliderOpacity.Value = opPct;
            LblOpacityPct.Text = $"{opPct}%";
            _isInitializing = false;
            LblStatus.Text = Lang.Get("Status_ThemeChanged", savedName);
        })
        {
            Owner = this
        };
        editor.Show();
    }

    private void TxtFontSize_Changed(object sender, RoutedEventArgs e)
    {
        ApplyReaderFontSize();
        if (!_isInitializing && _segments.Count > 0)
        {
            RebuildPages();
            if (_currentIndex >= 0) _currentPage = FindPageForIndex(_currentIndex);
            RenderCurrentPage();
        }
        ScheduleMagnifierUpdate();
    }

    private void ListSegments_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isInitializing || _segments.Count == 0) return;
        if (Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 8 || Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 12)
        {
            RebuildPages();
            if (_currentIndex >= 0) _currentPage = FindPageForIndex(_currentIndex);
            RenderCurrentPage();
        }
        ScheduleMagnifierUpdate();
    }

    private void RefreshBookmarkList()
    {
        ListBookmarks.Items.Clear();
        if (string.IsNullOrEmpty(_currentFilePath)) return;
        if (_config.Bookmarks.TryGetValue(_currentFilePath, out var list))
        {
            foreach (var bm in list)
                ListBookmarks.Items.Add($"#{bm.Index + 1}: {bm.Preview}");
        }
    }

    private void BtnAddBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentFilePath) || _currentIndex < 0 || _currentIndex >= _segments.Count)
            return;

        if (!_config.Bookmarks.TryGetValue(_currentFilePath, out var list))
        {
            list = new List<BookmarkItem>();
            _config.Bookmarks[_currentFilePath] = list;
        }

        var preview = _segments[_currentIndex].Text;
        if (preview.Length > 36) preview = preview[..36] + "...";
        list.Add(new BookmarkItem { Index = _currentIndex, Preview = preview });
        RefreshBookmarkList();
        LblStatus.Text = Lang.Get("Status_BookmarkAdded", _currentIndex + 1);
    }

    private void BtnJumpBookmark_Click(object sender, RoutedEventArgs e) => JumpSelectedBookmark();
    private void ListBookmarks_MouseDoubleClick(object sender, MouseButtonEventArgs e) => JumpSelectedBookmark();

    private void JumpSelectedBookmark()
    {
        int sel = ListBookmarks.SelectedIndex;
        if (sel < 0 || string.IsNullOrEmpty(_currentFilePath)) return;
        if (_config.Bookmarks.TryGetValue(_currentFilePath, out var list) && sel < list.Count)
            SelectSegment(list[sel].Index);
    }

    private void BtnDeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        int sel = ListBookmarks.SelectedIndex;
        if (sel < 0 || string.IsNullOrEmpty(_currentFilePath)) return;
        if (_config.Bookmarks.TryGetValue(_currentFilePath, out var list) && sel < list.Count)
        {
            list.RemoveAt(sel);
            RefreshBookmarkList();
        }
    }

    private void GridRules_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _rulesEngine = new RulesEngine(_ruleCollection.ToList());
            ClearCache();
        });
    }

    private void BtnAddRule_Click(object sender, RoutedEventArgs e)
    {
        _ruleCollection.Add(new PronunciationRule { Find = "TTS", Replace = "티티에스", Enabled = true });
        _rulesEngine = new RulesEngine(_ruleCollection.ToList());
        ClearCache();
    }

    private void BtnDeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (GridRules.SelectedItem is PronunciationRule rule)
        {
            _ruleCollection.Remove(rule);
            _rulesEngine = new RulesEngine(_ruleCollection.ToList());
            ClearCache();
        }
    }

    private void BtnImportRules_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dlg.ShowDialog() == true)
        {
            _rulesEngine.ImportJson(dlg.FileName);
            _ruleCollection.Clear();
            foreach (var r in _rulesEngine.Rules) _ruleCollection.Add(r);
            ClearCache();
        }
    }

    private void BtnExportRules_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "pronunciation_rules.json" };
        if (dlg.ShowDialog() == true)
            _rulesEngine.ExportJson(dlg.FileName);
    }

    private async void BtnExportAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_segments.Count == 0)
        {
            MessageBox.Show(Lang.Get("Msg_OpenDocFirst"), Lang.Get("Msg_Info"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "WAV (*.wav)|*.wav",
            FileName = string.IsNullOrEmpty(_currentFilePath)
                ? "audiobook.wav"
                : Path.GetFileNameWithoutExtension(_currentFilePath) + ".wav"
        };
        if (dlg.ShowDialog() != true) return;

        BtnExportAudio.IsEnabled = false;
        ProgressExport.Value = 0;
        var chunks = new List<byte[]>(_segments.Count);
        var srt = new StringBuilder();
        var lrc = new StringBuilder();
        double elapsed = 0.0;

        try
        {
            int sentPause = ParseInt(TxtSentencePause.Text, 200, 0, 5000);
            int paraPause = ParseInt(TxtParagraphPause.Text, 200, 0, 10000);
            int leadMs = ParseInt(TxtLeadSilence.Text, 40, 0, 1000);
            double speed = ParseDouble(TxtSpeed.Text, 1.0, 0.5, 5.0);
            string voice = (CmbVoice.SelectedValue as string) ?? "default";
            string model = TxtModel.Text.Trim();
            _client.BaseUrl = TxtServerUrl.Text.Trim().TrimEnd('/');
            _client.ApiKey = TxtApiKey.Text.Trim();

            for (int i = 0; i < _segments.Count; i++)
            {
                LblExportStatus.Text = Lang.Get("Status_Exporting", i + 1, _segments.Count);
                int trail = _segments[i].IsParagraphEnd ? paraPause : sentPause;
                var text = _rulesEngine.Apply(_segments[i].Text);
                var wav = await _client.SynthesizeAsync(text, voice, model, speed, leadMs, trail);
                chunks.Add(wav);

                double dur = WavHelper.GetWavDurationSec(wav);
                srt.AppendLine($"{i + 1}");
                srt.AppendLine($"{FormatSrtTime(elapsed)} --> {FormatSrtTime(elapsed + dur)}");
                srt.AppendLine(_segments[i].Text);
                srt.AppendLine();

                lrc.AppendLine($"[{FormatLrcTime(elapsed)}]{_segments[i].Text}");
                elapsed += dur;

                ProgressExport.Value = (i + 1) * 100.0 / _segments.Count;
            }

            var merged = WavHelper.MergeWavBytes(chunks);
            await File.WriteAllBytesAsync(dlg.FileName, merged);

            if (ChkExportSubs.IsChecked == true)
            {
                var basePath = Path.ChangeExtension(dlg.FileName, null);
                await File.WriteAllTextAsync(basePath + ".srt", srt.ToString(), new UTF8Encoding(false));
                await File.WriteAllTextAsync(basePath + ".lrc", lrc.ToString(), new UTF8Encoding(false));
            }

            LblExportStatus.Text = Lang.Get("Status_ExportDone", Path.GetFileName(dlg.FileName));
            MessageBox.Show(Lang.Get("Msg_ExportDone"), Lang.Get("Msg_Done"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            LblExportStatus.Text = Lang.Get("Status_ExportFail", ex.Message);
            MessageBox.Show(ex.Message, Lang.Get("Msg_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnExportAudio.IsEnabled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            BtnOpenFile_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TxtSearch.Focus();
            TxtSearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            BtnAddBookmark_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
        {
            BtnPlayStop_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        StopPlayback();
        SaveConfig();
        _player.Dispose();
    }

    private void BtnTogglePanel_Click(object sender, RoutedEventArgs e)
    {
        SetRightPanelCollapsed(!_isRightPanelCollapsed);
    }

    private void SetRightPanelCollapsed(bool collapsed)
    {
        _isRightPanelCollapsed = collapsed;
        if (collapsed)
        {
            if (ColRightPanel.Width.Value > 0)
                _savedRightWidth = ColRightPanel.Width;
            ColRightPanel.MinWidth = 0;
            ColRightPanel.Width = new GridLength(0);
            ColSplitter.Width = new GridLength(0);
            MainSplitter.Visibility = Visibility.Collapsed;
            RightTabs.Visibility = Visibility.Collapsed;
            BtnTogglePanel.Content = Lang.Get("Btn_ExpandPanel");
        }
        else
        {
            ColRightPanel.MinWidth = 340;
            ColRightPanel.Width = _savedRightWidth.Value > 0 ? _savedRightWidth : new GridLength(1.1, GridUnitType.Star);
            ColSplitter.Width = new GridLength(8);
            MainSplitter.Visibility = Visibility.Visible;
            RightTabs.Visibility = Visibility.Visible;
            BtnTogglePanel.Content = Lang.Get("Btn_CollapsePanel");
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BtnMaxRestore_Click(sender, new RoutedEventArgs());
        }
        else if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnMaxRestore_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            BtnMaxRestore.Content = "□";
        }
        else
        {
            WindowState = WindowState.Maximized;
            BtnMaxRestore.Content = "❐";
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void ChkTopmost_Changed(object sender, RoutedEventArgs e)
    {
        Topmost = ChkTopmost.IsChecked == true;
    }

    private void SliderOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pct = (int)Math.Round(e.NewValue);
        if (LblOpacityPct is not null)
            LblOpacityPct.Text = $"{pct}%";
        if (!_isInitializing)
            Opacity = Math.Clamp(pct / 100.0, 0.2, 1.0);
    }

    private static string FormatSrtTime(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2},{ts.Milliseconds:D3}";
    }

    private static string FormatLrcTime(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 10:D2}";
    }

    private static double ParseDouble(string text, double fallback, double min, double max)
        => double.TryParse(text, out var v) ? Math.Clamp(v, min, max) : fallback;

    private static int ParseInt(string text, int fallback, int min, int max)
        => int.TryParse(text, out var v) ? Math.Clamp(v, min, max) : fallback;

    private static string GetSelectedTag(ComboBox cb, string fallback)
        => (cb.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

    private static void SelectComboByTag(ComboBox cb, string tag)
    {
        foreach (ComboBoxItem item in cb.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedItem = item;
                return;
            }
        }
    }
}
