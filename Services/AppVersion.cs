using System.Reflection;

namespace VoiceBalabolka.Services;

public static class AppVersion
{
    public const string ProductName = "VoiceBalabolka";
    public static string Tag { get; } = ResolveVersionTag();
    public static string DisplayName => $"{ProductName} {Tag}";

    private static string ResolveVersionTag()
    {
        var infoVer = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrWhiteSpace(infoVer))
            return "V100";

        int plusIdx = infoVer.IndexOf('+');
        string clean = plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
        return clean.StartsWith("V", StringComparison.OrdinalIgnoreCase)
            ? clean
            : $"V{clean}";
    }
}
