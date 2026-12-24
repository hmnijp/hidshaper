using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HidShaper.Core.Profiles.Json;

/// <summary>
/// Hex byte sequence as written in profile files. Accepts either a single string
/// (<c>"05 01 09 08"</c>) or an array of lines; whitespace and commas are ignored and
/// tokens may carry a <c>0x</c> prefix.
/// </summary>
[JsonConverter(typeof(HexBytesConverter))]
public sealed class HexBytes
{
    public HexBytes(byte[] bytes) => Bytes = bytes;

    public byte[] Bytes { get; }

    public int Length => Bytes.Length;

    public static HexBytes Parse(string text)
    {
        var bytes = new List<byte>(text.Length / 2);
        char[] separators = [' ', '\t', '\r', '\n', ','];
        foreach (var token in text.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token;
            if (t.Length == 0 || t.Length % 2 != 0 || !IsHex(t))
                throw new FormatException($"'{token}' is not a hex byte sequence");
            for (var i = 0; i < t.Length; i += 2)
                bytes.Add(byte.Parse(t.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        return new HexBytes(bytes.ToArray());
    }

    public string ToHexString() => Convert.ToHexString(Bytes);

    public override string ToString() => ToHexString();

    private static bool IsHex(string s)
    {
        foreach (var c in s)
        {
            if (c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'))
                continue;
            return false;
        }

        return true;
    }
}

public sealed class HexBytesConverter : JsonConverter<HexBytes>
{
    public override HexBytes Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return Parse(reader.GetString() ?? "");

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var sb = new StringBuilder();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.String)
                    throw new JsonException("hex byte array must contain only strings");
                sb.Append(reader.GetString()).Append(' ');
            }

            return Parse(sb.ToString());
        }

        throw new JsonException("expected a hex string or an array of hex strings");
    }

    public override void Write(Utf8JsonWriter writer, HexBytes value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToHexString());

    private static HexBytes Parse(string text)
    {
        try
        {
            return HexBytes.Parse(text);
        }
        catch (FormatException e)
        {
            throw new JsonException(e.Message, e);
        }
    }
}
