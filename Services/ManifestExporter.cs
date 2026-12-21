#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceBalabolka.Services;

public sealed record BalabolkaExportSegment(
    string SegmentId,
    int Index,
    string Language,
    string Kind,
    string SpeakerId,
    string? ReferenceVoiceId,
    string TextOrLyrics,
    string? PronunciationNotes,
    string OutputWavPath,
    int SampleRateHz = 48000,
    string WorkerId = "applio_8004",
    int EstimatedMb = 2048,
    bool UnloadAfter = true,
    string PublishVisibility = "private",
    IReadOnlyList<string>? ExtraQcFlags = null);

public sealed class ManifestExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public async Task<string> ExportAsync(
        string projectId,
        IReadOnlyList<BalabolkaExportSegment> segments,
        string runtimeRoot = @"F:\MyClone_Root\modules\audiobook_factory",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(segments);

        if (runtimeRoot.StartsWith(@"G:\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("G: 개발 경로는 매니페스트 runtime_root로 사용할 수 없습니다.");

        var manifestSegments = new List<object>(segments.Count);
        foreach (var s in segments)
        {
            if (s.OutputWavPath.StartsWith(@"G:\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"G: 출력 경로 금지: {s.SegmentId}");

            var isSong = s.Kind is "song_original" or "song_cover";
            var flags = new List<string>();
            if (s.Kind == "song_cover") flags.Add("rights_check_required");
            if (s.ExtraQcFlags is { Count: > 0 })
            {
                foreach (var flag in s.ExtraQcFlags)
                {
                    if (!flags.Contains(flag, StringComparer.OrdinalIgnoreCase))
                    {
                        flags.Add(flag);
                    }
                }
            }

            var visibility = s.Kind == "song_cover" && flags.Contains("rights_check_required", StringComparer.OrdinalIgnoreCase)
                ? "private"
                : s.PublishVisibility;

            manifestSegments.Add(new
            {
                segment_id = s.SegmentId,
                index = s.Index,
                language = s.Language,
                kind = s.Kind,
                speaker_id = s.SpeakerId,
                reference_voice_id = s.ReferenceVoiceId,
                content = new
                {
                    text_or_lyrics = s.TextOrLyrics,
                    pronunciation_notes = s.PronunciationNotes,
                    style_hints = new Dictionary<string, string> { ["source"] = "VoiceBalabolka" }
                },
                audio = new
                {
                    output_wav_path = s.OutputWavPath,
                    instrumental_path = (string?)null,
                    bgm_bed_path = (string?)null,
                    sample_rate_hz = s.SampleRateHz,
                    target_lufs = isSong ? -14.0 : -16.0
                },
                vram_policy = new
                {
                    worker_id = s.WorkerId,
                    workload_kind = isSong ? "MusicOrSeparation" : "TtsSynthesis",
                    estimated_mb = s.EstimatedMb,
                    unload_after = s.UnloadAfter
                },
                qc = new
                {
                    status = "pending",
                    qc_flags = flags,
                    publish_visibility = visibility
                }
            });
        }

        var payload = new
        {
            schema_version = "1.0.0",
            project_id = projectId,
            channel_handle = "@SonoRaStage",
            engine_credit = "SonoRaStudio",
            runtime_root = runtimeRoot,
            segments = manifestSegments
        };

        var outDir = Path.Combine(runtimeRoot, "manifests");
        Directory.CreateDirectory(outDir);

        var finalPath = Path.Combine(outDir, $"{projectId}.json");
        var tempPath = finalPath + ".tmp";
        var json = JsonSerializer.Serialize(payload, JsonOptions);

        await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, finalPath, overwrite: true);
        return finalPath;
    }
}
