using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HidShaper.Core.Sources.Hid;

/// <summary>Enumerates present HID top-level collections via SetupAPI + hid.dll.</summary>
public static class HidEnumerator
{
    // {4d1e55b2-f16f-11cf-88cb-001111000030}
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    public static List<HidDeviceInfo> Enumerate()
    {
        var result = new List<HidDeviceInfo>();
        var hidGuid = GuidDevInterfaceHid;
        var set = HidNative.SetupDiGetClassDevsW(
            ref hidGuid, IntPtr.Zero, IntPtr.Zero, HidNative.DigcfPresent | HidNative.DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == new IntPtr(-1))
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException($"SetupDiGetClassDevs failed: {new Win32Exception(err).Message} (0x{err:x8})");
        }

        try
        {
            var iface = new HidNative.SpDeviceInterfaceData { CbSize = Marshal.SizeOf<HidNative.SpDeviceInterfaceData>() };
            for (var index = 0; ; index++)
            {
                if (!HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface))
                {
                    if (Marshal.GetLastWin32Error() == HidNative.ErrorNoMoreItems)
                        break;
                    break;
                }

                var path = GetDevicePath(set, ref iface);
                if (path is null)
                    continue;

                var info = ReadInfo(path);
                if (info is not null)
                    result.Add(info);
            }
        }
        finally
        {
            HidNative.SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    private static string? GetDevicePath(IntPtr set, ref HidNative.SpDeviceInterfaceData iface)
    {
        HidNative.SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
        if (required <= 0)
            return null;

        var detail = Marshal.AllocHGlobal(required);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize: 8 on x64 (padded), 6 on x86
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
            if (!HidNative.SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, required, out _, IntPtr.Zero))
                return null;
            return Marshal.PtrToStringUni(detail + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(detail);
        }
    }

    private static HidDeviceInfo? ReadInfo(string path)
    {
        using var handle = HidNative.CreateFileW(
            path, 0, HidNative.FileShareRead | HidNative.FileShareWrite, IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        var attrs = new HidNative.HiddAttributes { Size = Marshal.SizeOf<HidNative.HiddAttributes>() };
        if (!HidNative.HidD_GetAttributes(handle, ref attrs))
            return null;

        if (!HidNative.HidD_GetPreparsedData(handle, out var preparsed))
            return null;

        HidNative.HidpCaps caps;
        try
        {
            caps = new HidNative.HidpCaps();
            if (HidNative.HidP_GetCaps(preparsed, ref caps) != HidNative.HidpStatusSuccess)
                return null;
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }

        return new HidDeviceInfo(
            path,
            attrs.VendorId,
            attrs.ProductId,
            attrs.VersionNumber,
            caps.UsagePage,
            caps.Usage,
            ParseInterfaceNumber(path),
            ReadWideString(handle, HidNative.HidD_GetManufacturerString),
            ReadWideString(handle, HidNative.HidD_GetProductString),
            ReadWideString(handle, HidNative.HidD_GetSerialNumberString),
            caps.InputReportByteLength,
            caps.OutputReportByteLength,
            caps.FeatureReportByteLength);
    }

    private static string ReadWideString(SafeFileHandle handle, Func<SafeFileHandle, byte[], int, bool> api)
    {
        var buffer = new byte[512];
        if (!api(handle, buffer, buffer.Length))
            return "";

        var end = 0;
        while (end + 1 < buffer.Length && (buffer[end] != 0 || buffer[end + 1] != 0))
            end += 2;
        return Encoding.Unicode.GetString(buffer, 0, end);
    }

    /// <summary>Extracts the interface number from "\\?\hid#vid_..&amp;pid_..&amp;mi_02&amp;col01#..." (0 when absent).</summary>
    private static int ParseInterfaceNumber(string path)
    {
        var lower = path.ToLowerInvariant();
        var idx = lower.IndexOf("&mi_", StringComparison.Ordinal);
        if (idx < 0)
            return 0;
        var start = idx + 4;
        if (start + 2 > lower.Length)
            return 0;
        return int.TryParse(lower.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
