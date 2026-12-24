using HidShaper.Core.Sources.HidHide;

namespace HidShaper.Core.Sources.Hid;

/// <summary>
/// Thrown when Windows denies access (Win32 error 5) to a HID collection. System keyboard
/// and mouse collections are reserved by Windows; profiles with <c>transport: "rawinput"</c>
/// read them through Raw Input, while <c>transport: "hidhide"</c> expects the device to be
/// allow-listed in HidHide.
/// </summary>
public sealed class HidAccessDeniedException : IOException
{
    public HidAccessDeniedException(HidDeviceInfo info)
        : this(info, DefaultHint(info))
    {
    }

    public HidAccessDeniedException(HidDeviceInfo info, string hint)
        : base(BuildMessage(info, hint))
    {
        Info = info;
        Hint = hint;
    }

    public HidDeviceInfo Info { get; }

    public string Hint { get; }

    public static HidAccessDeniedException ForHidHide(HidDeviceInfo info) =>
        new(info, HidHideEnvironment.AccessDeniedHint);

    public static bool IsSystemKeyboardOrMouse(HidDeviceInfo info) =>
        info.UsagePage == 0x0001 && info.Usage is 0x0006 or 0x0002;

    private static string DefaultHint(HidDeviceInfo info) =>
        IsSystemKeyboardOrMouse(info)
            ? "Windows reserves system keyboard/mouse HID collections for exclusive use; " +
              "use a profile with source.transport \"rawinput\" (generic-keyboard / generic-mouse). " +
              "HidHide does not hide system keyboards/mice."
            : "The device may be opened exclusively by another application; close it, or hide/forward " +
              "the device through HidHide and use transport \"hidhide\".";

    private static string BuildMessage(HidDeviceInfo info, string hint) =>
        $"cannot open HID device \"{info.Product}\" ({info.VidPid} usage {info.UsageText}, {info.DevicePath}): " +
        $"Access is denied (0x00000005). {hint}";
}
