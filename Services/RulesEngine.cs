using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoiceBalabolka.Models;

namespace VoiceBalabolka.Services;

public sealed class RulesEngine
{
    public static List<PronunciationRule> DefaultRules => new()
    {
        new PronunciationRule
        {
            Find = "TTS",
            Replace = "티티에스",
            IsRegex = false,
            CaseSensitive = false,
            WholeWord = false,
            Enabled = true
        },
        new PronunciationRule
        {
            Find = "AI",
            Replace = "에이아이",
            IsRegex = false,
            CaseSensitive = true,
            WholeWord = true,
            Enabled = true
        }
    };

    public List<PronunciationRule> Rules { get; private set; }

    public RulesEngine(List<PronunciationRule>? rules = null)
    {
        Rules = rules is { Count: > 0 } ? rules : DefaultRules;
    }

    public static RulesEngine FromList(List<PronunciationRule>? items)
    {
        if (items is null || items.Count == 0)
            return new RulesEngine(DefaultRules);
        return new RulesEngine(items);
    }

    public string Apply(string text)
    {
        var output = text;
        foreach (var rule in Rules)
        {
            if (!rule.Enabled || string.IsNullOrEmpty(rule.Find))
                continue;

            var options = rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
            try
            {
                if (rule.IsRegex)
                {
                    output = Regex.Replace(output, rule.Find, rule.Replace, options);
                }
                else if (rule.WholeWord)
                {
                    var pattern = $@"\b{Regex.Escape(rule.Find)}\b";
                    output = Regex.Replace(output, pattern, rule.Replace, options);
                }
                else if (rule.CaseSensitive)
                {
                    output = output.Replace(rule.Find, rule.Replace, StringComparison.Ordinal);
                }
                else
                {
                    output = Regex.Replace(output, Regex.Escape(rule.Find), rule.Replace, RegexOptions.IgnoreCase);
                }
            }
            catch (ArgumentException)
            {
                // Ignore invalid regex patterns entered by user
            }
        }
        return output;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public void ExportJson(string path)
    {
        var json = JsonSerializer.Serialize(Rules, JsonOpts);
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    public void ImportJson(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var loaded = JsonSerializer.Deserialize<List<PronunciationRule>>(json);
        if (loaded is not null)
        {
            Rules = FromList(loaded).Rules;
        }
    }
}
