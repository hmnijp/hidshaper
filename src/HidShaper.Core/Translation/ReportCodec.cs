using HidShaper.Core.Profiles;

namespace HidShaper.Core.Translation;

/// <summary>Reads and writes typed fields inside a HID report payload (after the report id byte).</summary>
internal static class ReportCodec
{
    public static int TypeSize(string? type) => ProfileValidator.TryReportType(type, out var size, out _) ? size : 0;

    public static long ReadSigned(ReadOnlySpan<byte> payload, int offset, string type)
    {
        var size = TypeSize(type);
        if (size <= 0 || offset < 0 || offset + size > payload.Length)
            return 0;

        var big = type.EndsWith("be", StringComparison.Ordinal);
        ulong raw = 0;
        for (var i = 0; i < size; i++)
        {
            var b = payload[offset + (big ? size - 1 - i : i)];
            raw |= (ulong)b << (8 * i);
        }

        if (type.StartsWith("uint", StringComparison.Ordinal))
            return (long)raw;
        var shift = 64 - size * 8;
        return (long)(raw << shift) >> shift;
    }

    /// <summary>Reads an unsigned value; missing trailing bytes are treated as zero.</summary>
    public static ulong ReadUnsigned(ReadOnlySpan<byte> payload, int offset, string type)
    {
        var size = TypeSize(type);
        if (size <= 0 || offset < 0 || offset >= payload.Length)
            return 0;

        var big = type.EndsWith("be", StringComparison.Ordinal);
        var available = Math.Min(size, payload.Length - offset);
        ulong raw = 0;
        if (big)
        {
            for (var i = 0; i < available; i++)
                raw = (raw << 8) | payload[offset + i];
            raw <<= (size - available) * 8;
        }
        else
        {
            for (var i = 0; i < available; i++)
                raw |= (ulong)payload[offset + i] << (8 * i);
        }

        return raw;
    }

    /// <summary>Reads a bit-packed value LSB-first. When signed, sign-extends from bitCount.</summary>
    public static long ReadBits(ReadOnlySpan<byte> payload, int byteOffset, int bitOffset, int bitCount, bool signed)
    {
        if (bitCount is <= 0 or > 32 || byteOffset < 0 || bitOffset is < 0 or > 7)
            return 0;

        ulong raw = 0;
        for (var i = 0; i < bitCount; i++)
        {
            var absolute = byteOffset * 8 + bitOffset + i;
            var index = absolute / 8;
            if (index >= payload.Length)
                break;
            if (((payload[index] >> (absolute % 8)) & 1) != 0)
                raw |= 1UL << i;
        }

        if (signed && bitCount < 32)
        {
            var sign = 1UL << (bitCount - 1);
            if ((raw & sign) != 0)
                raw |= ~((1UL << bitCount) - 1) & 0xFFFFFFFFUL;
            return (int)(uint)raw;
        }

        return (long)raw;
    }

    public static void WriteBits(Span<byte> payload, int byteOffset, int bitOffset, int bitCount, long value)
    {
        if (bitCount is <= 0 or > 32 || byteOffset < 0 || bitOffset is < 0 or > 7)
            return;

        for (var i = 0; i < bitCount; i++)
        {
            var absolute = byteOffset * 8 + bitOffset + i;
            var index = absolute / 8;
            if (index >= payload.Length)
                break;
            var bit = 1 << (absolute % 8);
            if ((((ulong)value >> i) & 1UL) != 0)
                payload[index] |= (byte)bit;
            else
                payload[index] &= (byte)~bit;
        }
    }

    /// <summary>Reads a report variable (byte-aligned type or bit-packed field).</summary>
    public static long ReadField(ReadOnlySpan<byte> payload, ReportField field)
    {
        if (field.IsBitField)
            return ReadBits(payload, field.Offset, field.BitOffset ?? 0, field.Bits ?? 0, field.Signed);

        if (string.IsNullOrEmpty(field.Type))
            return 0;
        return field.Type.StartsWith("uint", StringComparison.Ordinal)
            ? (long)ReadUnsigned(payload, field.Offset, field.Type)
            : ReadSigned(payload, field.Offset, field.Type);
    }

    /// <summary>Writes a report variable, clamping to its type/bit width (unsigned fields never go negative).</summary>
    public static void WriteField(Span<byte> payload, ReportField field, int value)
    {
        if (field.IsBitField)
        {
            var bits = field.Bits ?? 1;
            var min = field.Signed ? -(1 << (bits - 1)) : 0;
            var max = field.Signed ? (1 << (bits - 1)) - 1 : (1 << bits) - 1;
            var clamped = Math.Clamp(value, min, max);
            WriteBits(payload, field.Offset, field.BitOffset ?? 0, bits, field.Signed ? clamped : clamped);
            return;
        }

        if (string.IsNullOrEmpty(field.Type))
            return;
        if (TryTypeLimits(field.Type, out var lo, out var hi))
            value = Math.Clamp(value, (int)lo, (int)hi);
        WriteSigned(payload, field.Offset, field.Type, value);
    }

    public static bool TryTypeLimits(string type, out long min, out long max)
    {
        min = 0;
        max = 0;
        if (!ProfileValidator.TryReportType(type, out var size, out var signed) || size > 4)
            return false;
        if (signed)
        {
            min = -(1L << (size * 8 - 1));
            max = (1L << (size * 8 - 1)) - 1;
        }
        else
        {
            min = 0;
            max = (1L << (size * 8)) - 1;
        }

        return true;
    }

    public static void WriteSigned(Span<byte> payload, int offset, string type, int value)
    {
        var size = TypeSize(type);
        if (size <= 0 || offset < 0 || offset + size > payload.Length)
            return;

        var big = type.EndsWith("be", StringComparison.Ordinal);
        var raw = unchecked((uint)value);
        for (var i = 0; i < size; i++)
        {
            var b = (byte)(raw >> (8 * i));
            payload[offset + (big ? size - 1 - i : i)] = b;
        }
    }

    public static void WriteUnsigned(Span<byte> payload, int offset, string type, ulong value)
    {
        var size = TypeSize(type);
        if (size <= 0 || offset < 0 || offset + size > payload.Length)
            return;

        var big = type.EndsWith("be", StringComparison.Ordinal);
        for (var i = 0; i < size; i++)
        {
            var b = (byte)(value >> (8 * i));
            payload[offset + (big ? size - 1 - i : i)] = b;
        }
    }
}
