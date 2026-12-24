using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class UsbIpAttachTests
{
    private const string PortOutput = """
        Imported USB devices
        ====================
        Port 01: device in use at Full Speed(12Mbps)
                 3Dconnexion : SpaceMouse Pro Wireless (cabled) (256f:c631)
                   -> usbip://127.0.0.1:3241/1-1
                   -> remote bus/dev: 001/001
                   -> serial:
                   -> mode: low-latency
        Port 02: device in use at Full Speed(12Mbps)
                 3Dconnexion : SpaceMouse Pro Wireless (cabled) (256f:c631)
                   -> usbip://127.0.0.1:3242/1-1
        Port 03: device in use at Full Speed(12Mbps)
                 3Dconnexion : SpaceMouse Pro Wireless (cabled) (256f:c631)
                   -> usbip://127.0.0.1:3241/1-2
        """;

    [Fact]
    public void Finds_Only_Ports_Pointing_At_Our_Server_And_BusId()
    {
        Assert.Equal([1], UsbIpAttach.ParseAttachedPorts(PortOutput, "127.0.0.1", 3241, "1-1"));
        Assert.Equal([2], UsbIpAttach.ParseAttachedPorts(PortOutput, "127.0.0.1", 3242, "1-1"));
        Assert.Empty(UsbIpAttach.ParseAttachedPorts(PortOutput, "127.0.0.1", 3241, "1-9"));
    }

    [Fact]
    public void Empty_Output_Means_No_Ports()
    {
        Assert.Empty(UsbIpAttach.ParseAttachedPorts("", "127.0.0.1", 3241, "1-1"));
    }
}
