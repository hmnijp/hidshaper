using System.Globalization;

namespace HidShaper.Core;

/// <summary>Application version shared by the CLI, GUI and profile validation.</summary>
public static class AppVersion
{
    private static readonly Version CurrentVersion = Normalize(
        typeof(AppVersion).Assembly.GetName().Version ?? new Version(0, 1, 0));

    /// <summary>Current application version (major.minor.patch).</summary>
    public static string CurrentText => CurrentVersion.ToString(3);

    public static Version Current => CurrentVersion;

    /// <summary>
    /// Validates a profile/device <c>appVersion</c> value: it must be a valid
    /// major.minor[.patch[.revision]] version and must not be newer than the application.
    /// Older versions are accepted (the field is the minimum application version required).
    /// </summary>
    public static bool IsValidProfileVersion(string? text, out string error)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"required (current application version is {CurrentText})";
            return false;
        }

        if (!TryParse(text, out var required))
        {
            error = $"invalid version '{text}' (expected major.minor or major.minor.patch)";
            return false;
        }

        if (required > CurrentVersion)
        {
            error = $"profile requires application version {Format(required)}, current is {CurrentText}";
            return false;
        }

        error = "";
        return true;
    }

    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        var parts = trimmed.Split('.');
        if (parts.Length is < 2 or > 4)
            return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || !part.All(char.IsAsciiDigit))
                return false;
        }

        if (!Version.TryParse(trimmed, out var parsed))
            return false;
        if (parsed.Major < 0 || parsed.Minor < 0)
            return false;

        version = Normalize(parsed);
        return true;
    }

    public static string Format(Version version)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}");
        text += "." + Math.Max(0, version.Build).ToString(CultureInfo.InvariantCulture);
        if (version.Revision > 0)
            text += "." + version.Revision.ToString(CultureInfo.InvariantCulture);
        return text;
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
}
