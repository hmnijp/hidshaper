using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HidShaper.Core.UsbIp;

/// <summary>USB/IP bind address and port defaults/helpers.</summary>
public static class UsbIpNetwork
{
    public const string DefaultBind = "127.0.0.1";
    public const int DefaultPort = 3241;

    public static bool TryValidateBind(string? text, out IPAddress? address, out string error)
    {
        address = null;
        error = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "bind address is required";
            return false;
        }

        var trimmed = text.Trim();
        if (!IPAddress.TryParse(trimmed, out var parsed))
        {
            error = $"'{trimmed}' is not a valid IP address";
            return false;
        }

        address = parsed;
        return true;
    }

    public static bool IsAny(string bind)
    {
        if (!IPAddress.TryParse(bind.Trim(), out var address))
            return false;
        return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
    }

    public static bool IsLoopbackBind(string bind)
    {
        if (!IPAddress.TryParse(bind.Trim(), out var address))
            return false;
        return IPAddress.IsLoopback(address);
    }

    /// <summary>Host used by a local usbip.exe attach/detach for a given bind address.</summary>
    public static string AttachHost(string bind)
    {
        if (!IPAddress.TryParse(bind.Trim(), out var address))
            return DefaultBind;
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return DefaultBind;
        return address.ToString();
    }

    /// <summary>Address to show in remote attach commands (0.0.0.0 is replaced by a local IPv4).</summary>
    public static string AdvertisedHost(string bind)
    {
        if (!IPAddress.TryParse(bind.Trim(), out var address))
            return DefaultBind;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return LocalIPv4Addresses().FirstOrDefault() ?? DefaultBind;
        return address.ToString();
    }

    public static IReadOnlyList<string> LocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up ||
                    network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(unicast.Address))
                        continue;
                    var bytes = unicast.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254)
                        continue;
                    var text = unicast.Address.ToString();
                    if (!result.Contains(text, StringComparer.Ordinal))
                        result.Add(text);
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return result;
    }

    public static string UsbIpWinAttachCommand(string host, int port, string busId) =>
        $"usbip -t {port} attach -r {host} -b {busId} --receive-mode=low-latency";

    public static string LinuxAttachCommand(string host, string busId) =>
        $"sudo usbip attach -r {host} -b {busId}";
}
