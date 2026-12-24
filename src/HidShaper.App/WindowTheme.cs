using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace HidShaper.App;

/// <summary>
/// Applies lightweight native window polish (Windows 11 DWM rounded corners and light caption
/// colors). Unsupported attributes are ignored on older Windows versions.
/// </summary>
internal static class WindowTheme
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwcpRound = 2;

    // COLORREF is 0x00BBGGRR.
    private const int CaptionColor = 0x00F8F6F5; // #F5F6F8
    private const int BorderColor = 0x00EAE5E2;  // #E2E5EA
    private const int TextColor = 0x002A2522;    // #22252A

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var corner = DwmwcpRound;
        TrySet(hwnd, DwmwaWindowCornerPreference, ref corner);
        var caption = CaptionColor;
        TrySet(hwnd, DwmwaCaptionColor, ref caption);
        var border = BorderColor;
        TrySet(hwnd, DwmwaBorderColor, ref border);
        var text = TextColor;
        TrySet(hwnd, DwmwaTextColor, ref text);
    }

    private static void TrySet(IntPtr hwnd, int attribute, ref int value)
    {
        try
        {
            _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }
}
