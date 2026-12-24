using HidShaper.Core.Profiles;

namespace HidShaper.Core.Sources.Hid;

/// <summary>Human-readable explanation of a HID top-level collection derived from usage and path.</summary>
public sealed record HidDeviceExplanation(
    string Vendor,
    string Product,
    string Category,
    string UsageText,
    bool IsInputDevice,
    string? Note,
    string Title);

public static class HidUsageNames
{
    public static string Describe(ushort usagePage, ushort usage)
    {
        if (IsVendorSpecific(usagePage))
            return "Vendor-defined HID";

        return (usagePage, usage) switch
        {
            (0x01, 0x00) => "Undefined HID",
            (0x01, 0x01) => "Pointer",
            (0x01, 0x02) => "Mouse",
            (0x01, 0x04) => "Joystick",
            (0x01, 0x05) => "Game Pad",
            (0x01, 0x06) => "Keyboard",
            (0x01, 0x07) => "Keypad",
            (0x01, 0x08) => "Multi-axis Controller",
            (0x01, 0x80) => "System Control",
            (0x02, _) => "Simulation Control",
            (0x0C, 0x01) => "Consumer Control",
            (0x0D, 0x01) => "Digitizer",
            (0x0D, 0x02) => "Pen",
            (0x0D, 0x04) => "Touch Screen",
            (0x0D, 0x05) => "Touch Pad",
            (0x01, _) => "Generic Desktop HID",
            (0x09, _) => "Button HID",
            _ => $"HID usage {usagePage:X4}/{usage:X4}",
        };
    }

    public static bool IsPrimaryInput(ushort usagePage, ushort usage) =>
        usagePage == 0x01 && usage is 0x01 or 0x02 or 0x04 or 0x05 or 0x06 or 0x07 or 0x08;

    public static bool IsVendorSpecific(ushort usagePage) => usagePage >= 0xFF00;

    public static HidDeviceExplanation Explain(HidDeviceInfo info, KnownDevice? known = null)
    {
        var category = Describe(info.UsagePage, info.Usage);
        var isInput = IsPrimaryInput(info.UsagePage, info.Usage);

        var noteParts = new List<string>();
        if (known is not null)
        {
            var knownDetail = known.Note is not null && known.Family is not null
                ? $"{known.Note} ({known.Family})"
                : known.Note ?? known.Family;
            if (knownDetail is not null)
                noteParts.Add(knownDetail);
        }

        if (!isInput)
        {
            var derivedNote = IsVendorSpecific(info.UsagePage)
                ? "vendor-specific, not an input device"
                : info.UsagePage == 0x01 && info.Usage == 0x00 &&
                  info.Product.Contains("LED", StringComparison.OrdinalIgnoreCase)
                    ? "not an input device (RGB/LED controller)"
                    : info.UsagePage == 0x01 && info.Usage == 0x80
                        ? "system control keys, not a primary input"
                        : info.UsagePage == 0x0C && info.Usage == 0x01
                            ? "media/consumer keys, not a primary input"
                            : "not a standard input device";
            if (!noteParts.Contains(derivedNote))
                noteParts.Add(derivedNote);
        }

        var note = noteParts.Count == 0 ? null : string.Join(" · ", noteParts);

        var vendor = known?.Vendor ?? (string.IsNullOrWhiteSpace(info.Manufacturer) ? "Unknown vendor" : info.Manufacturer);
        var product = known?.Product ?? (string.IsNullOrWhiteSpace(info.Product) ? category : info.Product);
        var title = $"{vendor} — {product} — {category} · {info.VidPid} · {info.UsageText} · iface {info.InterfaceNumber}";
        return new HidDeviceExplanation(vendor, product, category, info.UsageText, isInput, note, title);
    }
}
