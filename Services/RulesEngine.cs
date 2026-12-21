#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoiceBalabolka.Models;

namespace VoiceBalabolka.Services;

public sealed record SegmentRuleInput(
    string? RawKind,
    string TextOrLyrics,
    string? InstrumentalPath,
    IReadOnlyDictionary<string, string>? StyleHints,
    string RequestedVisibility = "private",
    bool RightsCleared = false);

public sealed record SegmentRuleDecision(
    string Kind,
    string PublishVisibility,
    IReadOnlyList<string> QcFlags,
    bool IsSongCover);

public static class SongCoverRulesEngine
{
    private static readonly Regex CoverTagRegex = new(
        @"(?i)\b(song_cover|cover_song|cover)\b|\[cover\]|커버곡|리메이크",
        RegexOptions.Compiled);

    private static readonly Regex SongStructureRegex = new(
        @"(?i)\[(verse|chorus|bridge|hook|intro|outro|instrumental|vocal)\]",
        RegexOptions.Compiled);

    public static SegmentRuleDecision Evaluate(SegmentRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var flags = new List<string>();
        var hints = input.StyleHints;

        var normalizedRaw = input.RawKind?.Trim().ToLowerInvariant();
        var hasCoverHint = hints is not null &&
            (hints.ContainsKey("cover_of") ||
             hints.ContainsKey("reference_artist") ||
             (hints.TryGetValue("mode", out var mode) && mode.Contains("cover", StringComparison.OrdinalIgnoreCase)));

        var hasInstrumental = !string.IsNullOrWhiteSpace(input.InstrumentalPath);
        var hasCoverText = CoverTagRegex.IsMatch(input.TextOrLyrics);

        string kind;
        if (normalizedRaw is "song_cover" or "cover")
        {
            kind = "song_cover";
        }
        else if (normalizedRaw == "song_original")
        {
            kind = "song_original";
        }
        else if (normalizedRaw is "narration" or "dialogue" && !hasCoverHint && !hasCoverText)
        {
            kind = normalizedRaw;
        }
        else if (hasCoverHint || hasCoverText || (hasInstrumental && SongStructureRegex.IsMatch(input.TextOrLyrics)))
        {
            kind = "song_cover";
        }
        else if (SongStructureRegex.IsMatch(input.TextOrLyrics))
        {
            kind = "song_original";
        }
        else
        {
            kind = string.IsNullOrWhiteSpace(normalizedRaw) ? "narration" : normalizedRaw;
        }

        var isSongCover = string.Equals(kind, "song_cover", StringComparison.Ordinal);
        var visibility = NormalizeVisibility(input.RequestedVisibility);

        if (isSongCover && !input.RightsCleared)
        {
            flags.Add("rights_check_required");
            if (string.Equals(visibility, "scheduled", StringComparison.Ordinal))
            {
                visibility = "private";
            }
        }

        return new SegmentRuleDecision(
            Kind: kind,
            PublishVisibility: visibility,
            QcFlags: flags,
            IsSongCover: isSongCover);
    }

    private static string NormalizeVisibility(string? visibility) => visibility?.Trim().ToLowerInvariant() switch
    {
        "unlisted" => "unlisted",
        "scheduled" => "scheduled",
        _ => "private"
    };
}

/// <summary>
/// VoiceBalabolka.Models.PronunciationRule 기반 RulesEngine 호환 레이어.
/// 기존 MainWindow.xaml.cs의 Rules, FromList, ImportJson, ExportJson(path), Apply 호출을 지원합니다.
/// </summary>
public sealed class RulesEngine
{
    public RulesEngine()
    {
    }

    public RulesEngine(object? source)
    {
        if (source is IEnumerable<PronunciationRule> rules)
        {
            Rules.AddRange(rules);
        }
    }

    public List<PronunciationRule> Rules { get; } = [];

    public static RulesEngine FromList(IEnumerable<PronunciationRule>? rules)
    {
        var engine = new RulesEngine();
        if (rules is not null)
        {
            engine.Rules.AddRange(rules);
        }
        return engine;
    }

    public void ImportJson(string jsonOrPath)
    {
        if (string.IsNullOrWhiteSpace(jsonOrPath)) return;
        var json = File.Exists(jsonOrPath) ? File.ReadAllText(jsonOrPath) : jsonOrPath;
        var loaded = JsonSerializer.Deserialize<List<PronunciationRule>>(json);
        Rules.Clear();
        if (loaded is not null)
        {
            Rules.AddRange(loaded);
        }
    }

    public string ExportJson() =>
        JsonSerializer.Serialize(Rules, new JsonSerializerOptions { WriteIndented = true });

    public void ExportJson(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(filePath, ExportJson());
    }

    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = text;

        foreach (var rule in Rules)
        {
            if (rule is null) continue;

            var enabledProp = rule.GetType().GetProperty("Enabled") ?? rule.GetType().GetProperty("IsEnabled");
            if (enabledProp?.GetValue(rule) is bool enabled && !enabled) continue;

            var pattern = (rule.GetType().GetProperty("Pattern")?.GetValue(rule)
                ?? rule.GetType().GetProperty("Source")?.GetValue(rule)
                ?? rule.GetType().GetProperty("Find")?.GetValue(rule)) as string;

            if (string.IsNullOrEmpty(pattern)) continue;

            var replacement = ((rule.GetType().GetProperty("Replacement")?.GetValue(rule)
                ?? rule.GetType().GetProperty("Target")?.GetValue(rule)
                ?? rule.GetType().GetProperty("Replace")?.GetValue(rule)) as string) ?? string.Empty;

            var isRegex = (rule.GetType().GetProperty("IsRegex")?.GetValue(rule) as bool?) ?? false;
            var ignoreCase = (rule.GetType().GetProperty("IgnoreCase")?.GetValue(rule) as bool?) ?? true;

            if (isRegex)
            {
                var opts = ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
                result = Regex.Replace(result, pattern, replacement, opts);
            }
            else
            {
                var comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                result = result.Replace(pattern, replacement, comp);
            }
        }

        return result;
    }

    public SegmentRuleDecision EvaluateSegment(SegmentRuleInput input) =>
        SongCoverRulesEngine.Evaluate(input);

    public static SegmentRuleDecision Evaluate(SegmentRuleInput input) =>
        SongCoverRulesEngine.Evaluate(input);
}
