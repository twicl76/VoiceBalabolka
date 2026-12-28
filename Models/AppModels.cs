using System.Text.Json.Serialization;

namespace VoiceBalabolka.Models;

public sealed record TextSegment(
    int Index,
    string Text,
    bool IsParagraphEnd = false,
    string Chapter = ""
);

public sealed record VoiceInfo(
    string Id,
    string Name,
    string VoiceType = "custom"
)
{
    public string DisplayLabel => $"{Name} ({Id})";
}

public sealed class PronunciationRule
{
    [JsonPropertyName("find")]
    public string Find { get; set; } = "";

    [JsonPropertyName("replace")]
    public string Replace { get; set; } = "";

    [JsonPropertyName("is_regex")]
    public bool IsRegex { get; set; }

    [JsonPropertyName("case_sensitive")]
    public bool CaseSensitive { get; set; } = true;

    [JsonPropertyName("whole_word")]
    public bool WholeWord { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class BookmarkItem
{
    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("preview")]
    public string Preview { get; set; } = "";

    [JsonPropertyName("note")]
    public string Note { get; set; } = "";
}

public sealed class AppConfig
{
    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = "http://127.0.0.1:3900";

    [JsonPropertyName("api_key")]
    public string ApiKey { get; set; } = "";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "omnivoice";

    [JsonPropertyName("voice")]
    public string Voice { get; set; } = "default";

    [JsonPropertyName("speed")]
    public double Speed { get; set; } = 1.0;

    [JsonPropertyName("volume")]
    public int Volume { get; set; } = 100;

    [JsonPropertyName("sentence_pause_ms")]
    public int SentencePauseMs { get; set; } = 200;

    [JsonPropertyName("paragraph_pause_ms")]
    public int ParagraphPauseMs { get; set; } = 200;

    [JsonPropertyName("lead_silence_ms")]
    public int LeadSilenceMs { get; set; } = 40;

    [JsonPropertyName("min_merge_chars")]
    public int MinMergeChars { get; set; } = 16;

    [JsonPropertyName("max_segment_chars")]
    public int MaxSegmentChars { get; set; } = 90;

    [JsonPropertyName("prefetch_count")]
    public int PrefetchCount { get; set; } = 2;

    [JsonPropertyName("font_size")]
    public int FontSize { get; set; } = 13;

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "dark";

    [JsonPropertyName("language")]
    public string Language { get; set; } = "";

    [JsonPropertyName("encoding")]
    public string Encoding { get; set; } = "auto";

    [JsonPropertyName("last_file")]
    public string LastFile { get; set; } = "";

    [JsonPropertyName("last_index")]
    public int LastIndex { get; set; }

    [JsonPropertyName("right_panel_collapsed")]
    public bool RightPanelCollapsed { get; set; }

    [JsonPropertyName("opacity_percent")]
    public int OpacityPercent { get; set; } = 100;

    [JsonPropertyName("topmost")]
    public bool Topmost { get; set; }

    [JsonPropertyName("github_repo")]
    public string GitHubRepo { get; set; } = "twicl76/VoiceBalabolka";

    [JsonPropertyName("voicestudio_exe_path")]
    public string VoiceStudioExePath { get; set; } = "";

    [JsonPropertyName("auto_launch_voicestudio")]
    public bool AutoLaunchVoiceStudio { get; set; }

    [JsonPropertyName("last_voicestudio_voice")]
    public string LastVoiceStudioVoice { get; set; } = "";

    [JsonPropertyName("auto_next_file")]
    public bool AutoNextFile { get; set; }

    [JsonPropertyName("magnifier_enabled")]
    public bool MagnifierEnabled { get; set; }

    [JsonPropertyName("magnifier_scale")]
    public double MagnifierScale { get; set; } = 1.8;

    [JsonPropertyName("bookmarks")]
    public Dictionary<string, List<BookmarkItem>> Bookmarks { get; set; } = new();

    [JsonPropertyName("file_positions")]
    public Dictionary<string, int> FilePositions { get; set; } = new();

    [JsonPropertyName("rules")]
    public List<PronunciationRule> Rules { get; set; } = new();
}
