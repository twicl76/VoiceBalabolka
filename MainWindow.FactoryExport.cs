#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using VoiceBalabolka.Services;

namespace VoiceBalabolka;

public sealed record EditorSegmentSnapshot(
    string Language,
    string? Kind,
    string? SpeakerId,
    string? ReferenceVoiceId,
    string Text,
    string? PronunciationNotes = null,
    string? InstrumentalPath = null,
    IReadOnlyDictionary<string, string>? StyleHints = null,
    string? RequestedVisibility = "private",
    bool RightsCleared = false);

public partial class MainWindow
{
    private static readonly HttpClient FactoryHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private bool _isExportingManifest;

    private Control? ResolveExportManifestButton(object? sender)
    {
        if (FindName("ExportManifestButton") is Control named)
        {
            return named;
        }
        return sender as Control;
    }

    private async void ExportManifestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isExportingManifest)
        {
            return;
        }

        var button = ResolveExportManifestButton(sender);
        _isExportingManifest = true;
        if (button is not null)
        {
            button.IsEnabled = false;
        }

        try
        {
            var projectId = BuildProjectIdFromCurrentDocument();
            var manifestPath = await ExportManifestToFactoryAsync(
                projectId: projectId,
                triggerRunAfterExport: false);

            MessageBox.Show(
                this,
                $"매니페스트 내보내기 완료:\n{manifestPath}",
                "SonoRaStudio / VoiceBalabolka",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"매니페스트 내보내기 실패:\n{ex.Message}",
                "오류",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (button is not null)
            {
                button.IsEnabled = true;
            }
            _isExportingManifest = false;
        }
    }

    private string BuildProjectIdFromCurrentDocument()
    {
        var title = Title;
        var baseName = string.IsNullOrWhiteSpace(title) ? "sonora_project" : title;
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            baseName = baseName.Replace(ch, '_');
        }
        return $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}";
    }

    private async Task<string> ExportManifestToFactoryAsync(
        string projectId,
        bool triggerRunAfterExport = false,
        string serverBaseUrl = "http://127.0.0.1:5000",
        CancellationToken cancellationToken = default)
    {
        const string runtimeRoot = @"F:\MyClone_Root\modules\audiobook_factory";

        var exportSegments = BuildExportSegmentsFromEditor(runtimeRoot, projectId);
        if (exportSegments.Count == 0)
        {
            throw new InvalidOperationException("내보낼 세그먼트가 없습니다.");
        }

        var exporter = new ManifestExporter();
        var manifestPath = await exporter
            .ExportAsync(projectId, exportSegments, runtimeRoot, cancellationToken)
            .ConfigureAwait(false);

        if (triggerRunAfterExport)
        {
            var status = await FactoryHttpClient
                .GetFromJsonAsync<FactoryStatusDto>($"{serverBaseUrl}/api/audio/factory/status", cancellationToken)
                .ConfigureAwait(false);

            if (status?.Enabled == true)
            {
                using var resp = await FactoryHttpClient
                    .PostAsJsonAsync($"{serverBaseUrl}/api/audio/manifest/run", new { manifest_path = manifestPath }, cancellationToken)
                    .ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
            }
        }

        return manifestPath;
    }

    // 기존 에디터 세그먼트 목록과 연결하려면 MainWindow.xaml.cs에서 이 메서드를 실제 컬렉션 매핑으로 교체하세요.
    private IEnumerable<EditorSegmentSnapshot> GetEditorSegments() =>
        Array.Empty<EditorSegmentSnapshot>();

    private List<BalabolkaExportSegment> BuildExportSegmentsFromEditor(string runtimeRoot, string projectId)
    {
        if (runtimeRoot.StartsWith(@"G:\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("G: 개발 경로는 runtime_root로 사용할 수 없습니다.");
        }

        var list = new List<BalabolkaExportSegment>();
        var index = 1;

        foreach (var raw in GetEditorSegments())
        {
            var language = NormalizeLanguageCode(raw.Language);

            var decision = SongCoverRulesEngine.Evaluate(new SegmentRuleInput(
                RawKind: raw.Kind,
                TextOrLyrics: raw.Text,
                InstrumentalPath: raw.InstrumentalPath,
                StyleHints: raw.StyleHints,
                RequestedVisibility: raw.RequestedVisibility ?? "private",
                RightsCleared: raw.RightsCleared));

            var kindPrefix = decision.Kind.Length >= 3 ? decision.Kind[..3] : decision.Kind;
            var segmentId = $"seg_{index:04d}_{language}_{kindPrefix}";
            var outputWavPath = Path.Combine(runtimeRoot, "work", projectId, $"{segmentId}.wav");

            if (outputWavPath.StartsWith(@"G:\", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"G: 출력 경로 금지: {segmentId}");
            }

            var isSong = decision.Kind is "song_original" or "song_cover";

            list.Add(new BalabolkaExportSegment(
                SegmentId: segmentId,
                Index: index,
                Language: language,
                Kind: decision.Kind,
                SpeakerId: string.IsNullOrWhiteSpace(raw.SpeakerId) ? $"speaker_{index:02d}" : raw.SpeakerId,
                ReferenceVoiceId: raw.ReferenceVoiceId,
                TextOrLyrics: raw.Text,
                PronunciationNotes: raw.PronunciationNotes,
                OutputWavPath: outputWavPath,
                SampleRateHz: 48000,
                WorkerId: "applio_8004",
                EstimatedMb: isSong ? 3072 : 2048,
                UnloadAfter: true,
                PublishVisibility: decision.PublishVisibility,
                ExtraQcFlags: decision.QcFlags));

            index++;
        }

        return list;
    }

    private static string NormalizeLanguageCode(string? lang) =>
        string.Equals(lang, "ko", StringComparison.OrdinalIgnoreCase) ? "ko" : "en";

    private sealed record FactoryStatusDto(bool Enabled);
}
