namespace HidShaper.Core.Sources.Hid;

/// <summary>One input capability from Windows HID preparsed data.</summary>
public sealed record HidInputCap(
    int ReportId,
    int UsagePage,
    bool IsButton,
    bool IsRange,
    bool IsPadding,
    bool IsAlias,
    int FirstBit,
    int LastBit,
    int ReportSize,
    int ReportCount,
    int UsageMin,
    int UsageMax,
    int LogicalMin,
    int LogicalMax,
    int BitField);
