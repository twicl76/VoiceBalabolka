using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;

namespace VoiceBalabolka.Services;

public sealed class ThemeManager
{
    private readonly string _themeDirectory;
    private string _currentTheme = "dark";

    public string CurrentTheme => _currentTheme;
    public string ThemeDirectory => _themeDirectory;

    private static readonly string[] BuiltInThemeOrder =
    {
        "white", "dark", "red", "orange", "yellow", "green", "blue", "indigo", "violet", "50blue", "60green", "70orange"
    };

    public ThemeManager()
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        _themeDirectory = Path.Combine(exeDir, "Config", "Themes");
        SyncThemeAssets(exeDir);
    }

    private void SyncThemeAssets(string exeDir)
    {
        try
        {
            Directory.CreateDirectory(_themeDirectory);

            string sourceThemeDir = Path.Combine(exeDir, "..", "..", "..", "theme");
            if (!Directory.Exists(sourceThemeDir))
                sourceThemeDir = Path.Combine(exeDir, "theme");

            if (Directory.Exists(sourceThemeDir))
            {
                foreach (string srcFile in Directory.GetFiles(sourceThemeDir, "*.xaml"))
                {
                    string destFile = Path.Combine(_themeDirectory, Path.GetFileName(srcFile));
                    if (!File.Exists(destFile))
                        File.Copy(srcFile, destFile, false);
                }
            }

            var asm = Assembly.GetExecutingAssembly();
            foreach (string resName in asm.GetManifestResourceNames())
            {
                if (resName.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
                    resName.Contains("theme", StringComparison.OrdinalIgnoreCase))
                {
                    string withoutExt = resName[..^5];
                    int lastDot = withoutExt.LastIndexOf('.');
                    string themeKey = lastDot >= 0 ? withoutExt[(lastDot + 1)..] : withoutExt;
                    if (string.IsNullOrWhiteSpace(themeKey)) continue;

                    string destFile = Path.Combine(_themeDirectory, $"{themeKey}.xaml");
                    if (!File.Exists(destFile))
                    {
                        using Stream? rs = asm.GetManifestResourceStream(resName);
                        if (rs is not null)
                        {
                            using var fs = new FileStream(destFile, FileMode.CreateNew, FileAccess.Write);
                            rs.CopyTo(fs);
                        }
                    }
                }
            }
        }
        catch { }
    }

    public bool IsBuiltInTheme(string themeName)
    {
        if (string.IsNullOrWhiteSpace(themeName)) return false;
        return BuiltInThemeOrder.Contains(themeName.Trim().ToLowerInvariant());
    }

    public IReadOnlyList<string> GetAvailableThemes()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string builtIn in BuiltInThemeOrder)
        {
            if (seen.Add(builtIn))
                result.Add(builtIn);
        }

        try
        {
            if (Directory.Exists(_themeDirectory))
            {
                foreach (string name in Directory.GetFiles(_themeDirectory, "*.xaml")
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)!)
                {
                    if (seen.Add(name!))
                        result.Add(name!);
                }
            }
        }
        catch { }

        return result;
    }

    private ResourceDictionary? LoadThemeDictionaryRaw(string themeName)
    {
        string key = !string.IsNullOrWhiteSpace(themeName) ? themeName.Trim().ToLowerInvariant() : "dark";
        string themeFilePath = Path.Combine(_themeDirectory, $"{key}.xaml");
        if (File.Exists(themeFilePath))
        {
            using var fs = new FileStream(themeFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return (ResourceDictionary)XamlReader.Load(fs);
        }

        var asm = Assembly.GetExecutingAssembly();
        string suffix = $".{key}.xaml";
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                 n.Contains("theme", StringComparison.OrdinalIgnoreCase))
            ?? asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resName is not null)
        {
            using Stream? rs = asm.GetManifestResourceStream(resName);
            if (rs is not null)
                return (ResourceDictionary)XamlReader.Load(rs);
        }

        return null;
    }

    public static double RelativeLuminance(Color c)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }

    public static Color GetContrastTextColor(Color bg)
    {
        double a = bg.A / 255.0;
        var opaque = Color.FromRgb(
            (byte)Math.Round(bg.R * a + 24 * (1 - a)),
            (byte)Math.Round(bg.G * a + 24 * (1 - a)),
            (byte)Math.Round(bg.B * a + 28 * (1 - a))
        );
        double lum = RelativeLuminance(opaque);
        double whiteContrast = 1.05 / (lum + 0.05);
        double darkContrast = (lum + 0.05) / 0.05;
        return whiteContrast >= darkContrast
            ? Color.FromRgb(245, 246, 250)
            : Color.FromRgb(17, 24, 39);
    }

    private static Color ExtractColor(ResourceDictionary dict, string key, Color fallback)
    {
        if (dict[key] is SolidColorBrush scb) return scb.Color;
        return fallback;
    }

    public double ChangeTheme(string themeName, bool preserveOpacity = false)
    {
        _currentTheme = !string.IsNullOrWhiteSpace(themeName) ? themeName.Trim().ToLowerInvariant() : "dark";
        if (_currentTheme == "50" && !File.Exists(Path.Combine(_themeDirectory, "50.xaml"))) _currentTheme = "50blue";
        else if (_currentTheme == "60" && !File.Exists(Path.Combine(_themeDirectory, "60.xaml"))) _currentTheme = "60green";
        else if (_currentTheme == "70" && !File.Exists(Path.Combine(_themeDirectory, "70.xaml"))) _currentTheme = "70orange";

        double targetOpacity = 1.0;
        if (_currentTheme.StartsWith("50")) targetOpacity = 0.5;
        else if (_currentTheme.StartsWith("60")) targetOpacity = 0.6;
        else if (_currentTheme.StartsWith("70")) targetOpacity = 0.7;

        var dict = LoadThemeDictionaryRaw(_currentTheme);
        if (dict is null) return targetOpacity;

        var appRes = Application.Current.Resources;
        appRes.MergedDictionaries.Clear();
        appRes.MergedDictionaries.Add(dict);
        foreach (var k in dict.Keys)
        {
            if (k is not null)
                appRes[k] = dict[k];
        }

        var winBg = ExtractColor(dict, "WindowBgBrush", Color.FromRgb(30, 30, 34));
        var panelBg = ExtractColor(dict, "BgAccentBrush", winBg);
        var ctrlBg = ExtractColor(dict, "ControlBgBrush", panelBg);
        var accentBg = ExtractColor(dict, "AccentBgBrush", Color.FromRgb(59, 130, 246));

        var winFg = GetContrastTextColor(winBg);
        var panelFg = GetContrastTextColor(panelBg);
        var ctrlFg = GetContrastTextColor(ctrlBg);
        var accentFg = GetContrastTextColor(accentBg);

        appRes["AppBgBrush"] = new SolidColorBrush(Color.FromRgb(winBg.R, winBg.G, winBg.B));
        appRes["PanelBgBrush"] = new SolidColorBrush(Color.FromRgb(panelBg.R, panelBg.G, panelBg.B));
        appRes["ControlBgBrush"] = new SolidColorBrush(Color.FromRgb(ctrlBg.R, ctrlBg.G, ctrlBg.B));
        appRes["AccentBrush"] = new SolidColorBrush(Color.FromRgb(accentBg.R, accentBg.G, accentBg.B));

        appRes["TextBrush"] = new SolidColorBrush(winFg);
        appRes["PanelTextBrush"] = new SolidColorBrush(panelFg);
        appRes["ControlTextBrush"] = new SolidColorBrush(ctrlFg);
        appRes["AccentTextBrush"] = new SolidColorBrush(accentFg);
        appRes["WindowFgBrush"] = new SolidColorBrush(winFg);
        appRes["AccentFgBrush"] = new SolidColorBrush(accentFg);

        var borderCol = ExtractColor(dict, "BorderBrush", Color.FromRgb(68, 68, 76));
        appRes["BorderBrushTheme"] = new SolidColorBrush(Color.FromRgb(borderCol.R, borderCol.G, borderCol.B));

        appRes[SystemColors.HighlightBrushKey] = new SolidColorBrush(Color.FromRgb(accentBg.R, accentBg.G, accentBg.B));
        appRes[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush(Color.FromRgb(accentBg.R, accentBg.G, accentBg.B));
        appRes[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(accentFg);
        appRes[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush(accentFg);

        foreach (Window win in Application.Current.Windows)
        {
            if (!preserveOpacity && win.AllowsTransparency)
                win.Opacity = targetOpacity;
            win.InvalidateVisual();
        }

        return targetOpacity;
    }

    public void ApplyLiveBrushOverride(string key, Color color)
    {
        var appRes = Application.Current.Resources;
        appRes[key] = new SolidColorBrush(color);

        var opaque = Color.FromRgb(color.R, color.G, color.B);
        var contrastFg = GetContrastTextColor(color);

        if (key is "WindowBgBrush" or "BgColor")
        {
            appRes["AppBgBrush"] = new SolidColorBrush(opaque);
            appRes["TextBrush"] = new SolidColorBrush(contrastFg);
            appRes["WindowFgBrush"] = new SolidColorBrush(contrastFg);
        }
        else if (key is "BgAccentBrush" or "BgMiddleColor")
        {
            appRes["PanelBgBrush"] = new SolidColorBrush(opaque);
            appRes["PanelTextBrush"] = new SolidColorBrush(contrastFg);
        }
        else if (key is "ControlBgBrush" or "BgLightBrush")
        {
            appRes["ControlBgBrush"] = new SolidColorBrush(opaque);
            appRes["ControlTextBrush"] = new SolidColorBrush(contrastFg);
        }
        else if (key is "AccentBgBrush" or "AccentColor" or "AccentColorBrush")
        {
            appRes["AccentBrush"] = new SolidColorBrush(opaque);
            appRes["AccentTextBrush"] = new SolidColorBrush(contrastFg);
            appRes["AccentFgBrush"] = new SolidColorBrush(contrastFg);
            appRes[SystemColors.HighlightBrushKey] = new SolidColorBrush(opaque);
            appRes[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush(opaque);
            appRes[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(contrastFg);
            appRes[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush(contrastFg);
        }
        else if (key is "BorderBrush" or "BorderColor")
        {
            appRes["BorderBrushTheme"] = new SolidColorBrush(opaque);
        }
        else if (key is "WindowFgBrush" or "FgColor")
        {
            appRes["TextBrush"] = new SolidColorBrush(opaque);
            appRes["PanelTextBrush"] = new SolidColorBrush(opaque);
            appRes["ControlTextBrush"] = new SolidColorBrush(opaque);
        }
        else if (key is "AccentFgBrush")
        {
            appRes["AccentTextBrush"] = new SolidColorBrush(opaque);
            appRes[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(opaque);
            appRes[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush(opaque);
        }

        foreach (Window win in Application.Current.Windows)
            win.InvalidateVisual();
    }

    public List<(string Key, string HexColor)> LoadThemeColorEntries(string themeName)
    {
        var entries = new List<(string Key, string HexColor)>();
        try
        {
            string key = !string.IsNullOrWhiteSpace(themeName) ? themeName.Trim().ToLowerInvariant() : "dark";
            string themeFilePath = Path.Combine(_themeDirectory, $"{key}.xaml");
            string? xamlText = File.Exists(themeFilePath) ? File.ReadAllText(themeFilePath) : null;

            if (string.IsNullOrWhiteSpace(xamlText))
            {
                var asm = Assembly.GetExecutingAssembly();
                string suffix = $".{key}.xaml";
                string? resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                         n.Contains("theme", StringComparison.OrdinalIgnoreCase));
                if (resName is not null)
                {
                    using var rs = asm.GetManifestResourceStream(resName);
                    if (rs is not null)
                    {
                        using var sr = new StreamReader(rs);
                        xamlText = sr.ReadToEnd();
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(xamlText))
            {
                var doc = XDocument.Parse(xamlText);
                foreach (var el in doc.Root?.Elements() ?? Enumerable.Empty<XElement>())
                {
                    if (el.Name.LocalName == "SolidColorBrush")
                    {
                        string? xKey = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
                        string? colorVal = el.Attribute("Color")?.Value;
                        if (!string.IsNullOrWhiteSpace(xKey) && !string.IsNullOrWhiteSpace(colorVal))
                            entries.Add((xKey, colorVal));
                    }
                }
            }
        }
        catch { }
        return entries;
    }

    public void SaveThemeColorEntries(string themeName, IEnumerable<(string Key, string HexColor)> entries)
    {
        if (string.IsNullOrWhiteSpace(themeName)) throw new ArgumentException("Theme name cannot be empty.");
        string safeName = themeName.Trim().ToLowerInvariant();
        Directory.CreateDirectory(_themeDirectory);

        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var root = new XElement(ns + "ResourceDictionary", new XAttribute(XNamespace.Xmlns + "x", xNs.NamespaceName));

        foreach (var (k, hex) in entries)
        {
            if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(hex)) continue;
            root.Add(new XElement(
                ns + "SolidColorBrush",
                new XAttribute(xNs + "Key", k),
                new XAttribute("Color", hex)));
        }

        new XDocument(root).Save(Path.Combine(_themeDirectory, $"{safeName}.xaml"));
    }

    public bool TryRestoreBuiltInTheme(string themeName)
    {
        try
        {
            string key = themeName.Trim().ToLowerInvariant();
            var asm = Assembly.GetExecutingAssembly();
            string suffix = $".{key}.xaml";
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                     n.Contains("theme", StringComparison.OrdinalIgnoreCase));
            if (resName is null) return false;

            using var rs = asm.GetManifestResourceStream(resName);
            if (rs is null) return false;

            Directory.CreateDirectory(_themeDirectory);
            using var fs = new FileStream(Path.Combine(_themeDirectory, $"{key}.xaml"), FileMode.Create, FileAccess.Write);
            rs.CopyTo(fs);
            return true;
        }
        catch { return false; }
    }

    public bool DeleteCustomTheme(string themeName)
    {
        if (IsBuiltInTheme(themeName)) return false;
        try
        {
            string path = Path.Combine(_themeDirectory, $"{themeName.Trim().ToLowerInvariant()}.xaml");
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch { }
        return false;
    }
}
