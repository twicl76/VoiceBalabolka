using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace VoiceBalabolka.Services;

public sealed class LanguageInfo
{
    public string Code { get; }
    public string DisplayName { get; }

    public LanguageInfo(string code, string displayName)
    {
        Code = code;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}

public sealed class LangNotifier : INotifyPropertyChanged
{
    public static LangNotifier Instance { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Lang.Get(key);

    internal void NotifyAll()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LangExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    public LangExtension() { }
    public LangExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (string.IsNullOrEmpty(Key)) return string.Empty;

        if (serviceProvider?.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget target)
        {
            var binding = new Binding($"[{Key}]")
            {
                Source = LangNotifier.Instance,
                Mode = BindingMode.OneWay
            };

            if (target.TargetObject is DependencyObject)
                return binding.ProvideValue(serviceProvider);

            if (target.TargetObject is not null &&
                string.Equals(target.TargetObject.GetType().Name, "SharedDp", StringComparison.Ordinal))
            {
                return binding;
            }
        }

        return Lang.Get(Key);
    }
}

public static class Lang
{
    private static readonly object SyncLock = new();
    private static readonly Dictionary<string, Dictionary<string, string>> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> _currentDict = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _enDict = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _koDict = new(StringComparer.Ordinal);
    private static List<LanguageInfo> _availableLanguages = new();
    private static bool _initialized = false;

    public static string CurrentLanguage { get; private set; } = "ko";
    public static event Action<string>? LanguageChanged;

    private static string LanguagesDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");

    public static IReadOnlyList<LanguageInfo> AvailableLanguages
    {
        get
        {
            EnsureInitialized();
            lock (SyncLock)
            {
                return _availableLanguages.ToList();
            }
        }
    }

    static Lang() => Initialize();

    public static void Initialize(string? preferredLanguage = null)
    {
        lock (SyncLock)
        {
            if (!_initialized)
            {
                _initialized = true;
                ReloadLanguagesInternal();
            }

            if (!string.IsNullOrWhiteSpace(preferredLanguage) && HasLanguageFile(preferredLanguage))
            {
                ApplyLanguageInternal(preferredLanguage);
                return;
            }

            string osLang = DetectOsLanguage();
            if (HasLanguageFile(osLang))
                ApplyLanguageInternal(osLang);
            else if (HasLanguageFile("en"))
                ApplyLanguageInternal("en");
            else
                ApplyLanguageInternal(_availableLanguages.FirstOrDefault()?.Code ?? "ko");
        }
    }

    private static void EnsureInitialized()
    {
        if (!_initialized) Initialize();
    }

    public static bool SetLanguage(string langCode)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(langCode)) return false;

        string normalized = CanonicalizeLanguageCode(langCode);
        bool changed;
        lock (SyncLock)
        {
            if (!HasLanguageFile(normalized))
            {
                ReloadLanguagesInternal();
                if (!HasLanguageFile(normalized)) return false;
            }
            changed = !string.Equals(CurrentLanguage, normalized, StringComparison.OrdinalIgnoreCase);
            ApplyLanguageInternal(normalized);
        }

        if (changed)
        {
            LangNotifier.Instance.NotifyAll();
            LanguageChanged?.Invoke(normalized);
        }
        return true;
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        EnsureInitialized();

        if (_currentDict.TryGetValue(key, out string? val) && !string.IsNullOrEmpty(val))
            return val;
        if (_enDict.TryGetValue(key, out string? enVal) && !string.IsNullOrEmpty(enVal))
            return enVal;
        if (_koDict.TryGetValue(key, out string? koVal) && !string.IsNullOrEmpty(koVal))
            return koVal;
        return key;
    }

    public static string Get(string key, params object[] args)
    {
        string format = Get(key);
        if (args is null || args.Length == 0) return format;
        try { return string.Format(CultureInfo.CurrentCulture, format, args); }
        catch { return format; }
    }

    private static string CanonicalizeLanguageCode(string code)
    {
        string trimmed = (code ?? string.Empty).Trim();
        if (string.Equals(trimmed, "pt-br", StringComparison.OrdinalIgnoreCase)) return "pt-BR";
        if (string.Equals(trimmed, "zh-cn", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
        if (string.Equals(trimmed, "zh-tw", StringComparison.OrdinalIgnoreCase)) return "zh-TW";
        return trimmed.ToLowerInvariant();
    }

    private static void ReloadLanguagesInternal()
    {
        Cache.Clear();
        _availableLanguages.Clear();
        var loadedCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (string resName in asm.GetManifestResourceNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                if (!resName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                int langIdx = resName.IndexOf(".Languages.", StringComparison.OrdinalIgnoreCase);
                if (langIdx < 0) continue;

                string filePart = resName[(langIdx + ".Languages.".Length)..];
                string stem = filePart[..^5];
                if (stem.Contains('.')) continue;

                string code = CanonicalizeLanguageCode(stem);
                if (string.IsNullOrEmpty(code)) continue;

                using Stream? rs = asm.GetManifestResourceStream(resName);
                if (rs is null) continue;
                using var reader = new StreamReader(rs, Encoding.UTF8, true);
                var dict = ParseJsonDictionary(reader.ReadToEnd());
                if (dict.Count > 0)
                {
                    Cache[code] = dict;
                    loadedCodes[code] = code;
                }
            }
        }
        catch { }

        string dir = LanguagesDirectory;
        if (Directory.Exists(dir))
        {
            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string code = CanonicalizeLanguageCode(Path.GetFileNameWithoutExtension(file));
                var dict = ParseJsonDictionary(File.ReadAllText(file, Encoding.UTF8));
                if (dict.Count > 0)
                {
                    if (Cache.TryGetValue(code, out var existing))
                        foreach (var kv in dict) existing[kv.Key] = kv.Value;
                    else
                        Cache[code] = dict;
                    loadedCodes[code] = code;
                }
            }
        }

        foreach (string code in loadedCodes.Values.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            var dict = Cache.TryGetValue(code, out var d) ? d : new Dictionary<string, string>(StringComparer.Ordinal);
            _availableLanguages.Add(new LanguageInfo(code, GetLanguageDisplayName(code, dict)));
        }

        _enDict = Cache.TryGetValue("en", out var en) ? en : new Dictionary<string, string>(StringComparer.Ordinal);
        _koDict = Cache.TryGetValue("ko", out var ko) ? ko : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static bool HasLanguageFile(string code)
    {
        string canonical = CanonicalizeLanguageCode(code);
        return Cache.ContainsKey(canonical)
            || File.Exists(Path.Combine(LanguagesDirectory, $"{canonical}.json"));
    }

    private static void ApplyLanguageInternal(string code)
    {
        CurrentLanguage = CanonicalizeLanguageCode(code);
        _currentDict = Cache.TryGetValue(CurrentLanguage, out var dict) ? dict : _enDict;
    }

    private static string DetectOsLanguage()
    {
        try
        {
            var ui = CultureInfo.CurrentUICulture;
            string fullName = ui.Name;
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                if (fullName.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
                    fullName.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
                    fullName.Contains("Hant", StringComparison.OrdinalIgnoreCase))
                    return "zh-TW";
                if (fullName.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                    return "zh-CN";
                if (fullName.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
                    return "pt-BR";
            }
            string two = ui.TwoLetterISOLanguageName.ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(two)) return two;
        }
        catch { }
        return "en";
    }

    private static Dictionary<string, string> ParseJsonDictionary(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return parsed is not null
                ? new Dictionary<string, string>(parsed, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static string GetLanguageDisplayName(string code, Dictionary<string, string> dict)
    {
        if (dict.TryGetValue("_lang_name", out string? custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;

        return CanonicalizeLanguageCode(code) switch
        {
            "ko" => "한국어 (ko)",
            "en" => "English (en)",
            "ja" => "日本語 (ja)",
            "zh-CN" => "简体中文 (zh-CN)",
            "zh-TW" => "繁體中文 (zh-TW)",
            "de" => "Deutsch (de)",
            "es" => "Español (es)",
            "fr" => "Français (fr)",
            "id" => "Bahasa Indonesia (id)",
            "pt-BR" => "Português (pt-BR)",
            "ru" => "Русский (ru)",
            "vi" => "Tiếng Việt (vi)",
            _ => code.ToUpperInvariant()
        };
    }
}
