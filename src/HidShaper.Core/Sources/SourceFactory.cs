using System.Globalization;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.HidHide;
using HidShaper.Core.Sources.Interception;
using HidShaper.Core.Sources.RawInput;
using HidShaper.Core.Sources.UsbIp;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Sources;

public static class SourceFactory
{
    /// <summary>
    /// Returns true when a existing HID collection satisfies the device's "source" block.
    /// Every field is optional: omitted fields are not compared, an empty block or
    /// <c>"any": true</c> matches any HID top-level collection.
    /// </summary>
    public static bool Matches(SourceBlock read, HidDeviceInfo info) =>
        SupportsPhysicalHidInfo(read.Transport) && MatchesCriteria(read, info);

    /// <summary>
    /// Compares only the VID/PID/usage/interface criteria, ignoring the transport. Used by
    /// the usbip client to find the local HID collection created by the attach.
    /// </summary>
    public static bool MatchesCriteria(SourceBlock read, HidDeviceInfo info)
    {
        if (read.Any)
            return true;

        if (!string.IsNullOrWhiteSpace(read.Vid))
        {
            if (!HexUtil.TryParseUInt16(read.Vid, out var vid) || info.VendorId != vid)
                return false;
        }

        if (!string.IsNullOrWhiteSpace(read.Pid))
        {
            if (!HexUtil.TryParseUInt16(read.Pid, out var pid) || info.ProductId != pid)
                return false;
        }

        if (read.UsagePage is not null)
        {
            if (!HexUtil.TryParseUInt16(read.UsagePage, out var usagePage) || info.UsagePage != usagePage)
                return false;
        }

        if (read.Usage is not null)
        {
            if (!HexUtil.TryParseUInt16(read.Usage, out var usage) || info.Usage != usage)
                return false;
        }

        if (read.Interface is { } itf && info.InterfaceNumber != itf)
            return false;
        return true;
    }

    /// <summary>Number of criteria in a source block; used to prefer specific devices over wildcards.</summary>
    public static int Specificity(SourceBlock read)
    {
        if (read.Any)
            return 0;
        var count = 0;
        if (!string.IsNullOrWhiteSpace(read.Vid))
            count++;
        if (!string.IsNullOrWhiteSpace(read.Pid))
            count++;
        if (read.UsagePage is not null)
            count++;
        if (read.Usage is not null)
            count++;
        if (read.Interface is not null)
            count++;
        return count;
    }

    public static List<HidDeviceInfo> FindHids(DeviceDocument device)
    {
        var read = ValidateSource(device);
        return HidEnumerator.Enumerate().Where(d => Matches(read, d)).ToList();
    }

    public static HidDeviceInfo FindHid(DeviceDocument device, string? selector = null)
    {
        var read = ValidateSource(device);
        if (IsUsbIp(read))
            throw new ProfileException(
                $"device '{device.Id}' uses source.transport \"usbip\": the remote device is attached by its " +
                "host/port/busId source block; a local HID selector (--device) is not used");
        var all = HidEnumerator.Enumerate();
        var candidates = all.Where(d => Matches(read, d)).ToList();
        if (candidates.Count == 0)
        {
            var hint = string.Equals(read.Transport, "hidhide", StringComparison.OrdinalIgnoreCase)
                ? " The device may be hidden by HidHide: allow-list this application in HidHide and press Refresh."
                : "";
            throw new ProfileException(
                $"source device '{device.Id}' not found ({Describe(read)}); present HID devices: {all.Count}.{hint}");
        }

        if (string.IsNullOrWhiteSpace(selector))
            return candidates[0];
        return SelectHid(candidates, selector.Trim());
    }

    /// <summary>
    /// Selects one HID collection among candidates matching the device source block.
    /// Selector forms: <c>VID:PID</c> (hex, e.g. <c>1234:5678</c>), full HID path,
    /// or a unique case-insensitive path substring (e.g. <c>vid_1234&amp;pid_5678</c>).
    /// </summary>
    public static HidDeviceInfo SelectHid(IReadOnlyList<HidDeviceInfo> candidates, string selector)
    {
        if (candidates.Count == 0)
            throw new ProfileException($"no HID candidates to select '{selector}' from");

        if (TryParseVidPid(selector, out var vid, out var pid))
        {
            var matching = candidates
                .Where(c => c.VendorId == vid && c.ProductId == pid)
                .OrderBy(c => c.DevicePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matching.Count > 0)
                return matching[0];
        }
        else
        {
            var normalizedSelector = NormalizePath(selector);
            var exact = candidates.FirstOrDefault(c =>
                string.Equals(NormalizePath(c.DevicePath), normalizedSelector, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;

            var partial = candidates
                .Where(c => NormalizePath(c.DevicePath).Contains(normalizedSelector, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.DevicePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (partial.Count == 1)
                return partial[0];
            if (partial.Count > 1)
            {
                throw new ProfileException(
                    $"selector '{selector}' matches {partial.Count} HID collections; use a full path or VID:PID: " +
                    string.Join(", ", partial.Take(4).Select(c => c.DevicePath)));
            }
        }

        throw new ProfileException(
            $"no HID collection matches selector '{selector}'; candidates: " +
            string.Join(", ", candidates.Take(6).Select(c => $"{c.VidPid} {c.UsageText} {c.DevicePath}")));
    }

    private static bool TryParseVidPid(string selector, out ushort vid, out ushort pid)
    {
        vid = 0;
        pid = 0;
        var parts = selector.Split(':');
        if (parts.Length != 2 || parts[0].Length != 4 || parts[1].Length != 4)
            return false;
        return ushort.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid) &&
               ushort.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid);
    }

    private static string NormalizePath(string path) => path.Replace('/', '\\');

    public static ISourceDevice Create(DeviceDocument device)
    {
        var read = ValidateSource(device);
        if (IsUsbIp(read))
            return new UsbIpSourceDevice(read);
        var info = FindHid(device);
        return Create(read, info);
    }

    /// <summary>Creates the source selected by the device's read transport for an already chosen HID collection.</summary>
    public static ISourceDevice Create(DeviceDocument device, HidDeviceInfo info)
    {
        var read = ValidateSource(device);
        return IsUsbIp(read) ? new UsbIpSourceDevice(read) : Create(read, info);
    }

    /// <summary>Creates the source implementation selected by the profile's read transport.</summary>
    public static ISourceDevice Create(SourceBlock read, HidDeviceInfo info)
    {
        if (IsUsbIp(read))
            return new UsbIpSourceDevice(read);
        if (string.Equals(read.Transport, "rawinput", StringComparison.OrdinalIgnoreCase))
            return new RawInputSourceDevice(info);
        if (string.Equals(read.Transport, "hidhide", StringComparison.OrdinalIgnoreCase))
            return new HidHideSourceDevice(info);
        if (string.Equals(read.Transport, "interception", StringComparison.OrdinalIgnoreCase))
            return new InterceptionSourceDevice(info, read.SuppressOriginal == true);
        return new HidSourceDevice(info);
    }

    /// <summary>Creates a direct HID source (used for feature/LCD/output writes).</summary>
    public static ISourceDevice Create(HidDeviceInfo info) => new HidSourceDevice(info);

    public static bool UsesTransport(ResolvedProfile profile, string transport) =>
        profile.SourceRoles.Any(r =>
            r.Document.Source is { } read &&
            string.Equals(read.Transport, transport, StringComparison.OrdinalIgnoreCase));

    private static bool SupportsPhysicalHidInfo(string transport) =>
        string.Equals(transport, "hid", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transport, "rawinput", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transport, "hidhide", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transport, "interception", StringComparison.OrdinalIgnoreCase);

    public static bool IsUsbIp(SourceBlock read) =>
        string.Equals(read.Transport, "usbip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Short human-readable matcher description, e.g. <c>hid 1234:5678 usage 0001/0004</c>.</summary>
    public static string Describe(SourceBlock read)
    {
        var parts = new List<string> { read.Transport };
        if (IsUsbIp(read))
            parts.Add($"{read.Host}:{read.Port ?? UsbIpAttach.DefaultRemotePort}/{read.BusId}");
        if (read.Any)
            parts.Add("any");
        if (!string.IsNullOrWhiteSpace(read.Vid) || !string.IsNullOrWhiteSpace(read.Pid))
            parts.Add($"{(read.Vid ?? "*").ToUpperInvariant()}:{(read.Pid ?? "*").ToUpperInvariant()}");
        if (read.UsagePage is not null || read.Usage is not null)
            parts.Add($"usage {(read.UsagePage ?? "*").ToUpperInvariant()}/{(read.Usage ?? "*").ToUpperInvariant()}");
        if (read.Interface is { } itf)
            parts.Add($"interface {itf}");
        return string.Join(' ', parts);
    }

    private static SourceBlock ValidateSource(DeviceDocument device)
    {
        var read = device.Source ?? throw new ProfileException($"device '{device.Id}' has no 'source' block and cannot be used as a source");
        if (!SupportsPhysicalHidInfo(read.Transport) && !IsUsbIp(read))
            throw new ProfileException($"device '{device.Id}': unsupported source transport '{read.Transport}' (supported: hid, rawinput, hidhide, interception, usbip)");
        if (IsUsbIp(read))
        {
            if (!UsbIpAttach.IsValidHost(read.Host))
                throw new ProfileException($"device '{device.Id}': usbip source block requires a valid 'host'");
            if (!UsbIpAttach.IsValidBusId(read.BusId))
                throw new ProfileException($"device '{device.Id}': usbip source block requires a valid 'busId'");
            if (read.Port is { } port && port is < 1 or > 65535)
                throw new ProfileException($"device '{device.Id}': usbip source.port {port} out of range 1..65535");
            if (read.Any || (read.Vid is null && read.Pid is null &&
                             read.UsagePage is null && read.Usage is null && read.Interface is null))
                throw new ProfileException(
                    $"device '{device.Id}': usbip source block needs explicit local HID criteria (vid, pid, usagePage, usage, interface)");
        }

        if (!string.IsNullOrWhiteSpace(read.Vid) && !HexUtil.TryParseUInt16(read.Vid, out _))
            throw new ProfileException($"device '{device.Id}': invalid vid '{read.Vid}' in 'source' block");
        if (!string.IsNullOrWhiteSpace(read.Pid) && !HexUtil.TryParseUInt16(read.Pid, out _))
            throw new ProfileException($"device '{device.Id}': invalid pid '{read.Pid}' in 'source' block");
        return read;
    }
}
