using System.Globalization;

namespace HidShaper.Core.Profiles;

public static class HexUtil
{
    /// <summary>Parses "1234" / "0x1234" into a 16-bit value.</summary>
    public static bool TryParseUInt16(string? text, out ushort value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            t = t[2..];
        if (t.Length is 0 or > 4)
            return false;

        return ushort.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    public static string FormatUInt16(ushort value) => value.ToString("X4", CultureInfo.InvariantCulture);
}
