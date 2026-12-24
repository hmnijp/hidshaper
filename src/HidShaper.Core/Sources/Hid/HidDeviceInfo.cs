namespace HidShaper.Core.Sources.Hid;

/// <summary>One HID top-level collection found on the system.</summary>
public sealed record HidDeviceInfo(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort VersionNumber,
    ushort UsagePage,
    ushort Usage,
    int InterfaceNumber,
    string Manufacturer,
    string Product,
    string SerialNumber,
    int InputReportLength,
    int OutputReportLength,
    int FeatureReportLength)
{
    public string VidPid => $"{VendorId:X4}:{ProductId:X4}";

    public string UsageText => $"{UsagePage:X4}/{Usage:X4}";
}
