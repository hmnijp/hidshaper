using HidShaper.Core.Profiles;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class NetworkBindTests
{
    [Fact]
    public void Repo_Profiles_Declare_Default_Bind_And_Port()
    {
        foreach (var entry in TestProfiles.All.Mappings.Values)
        {
            var profile = ProfileResolver.Resolve(TestProfiles.All, entry.Id);
            Assert.Equal(UsbIpNetwork.DefaultBind, profile.Bind);
            Assert.Equal(UsbIpNetwork.DefaultPort, profile.Port);
        }
    }

    [Fact]
    public void Profile_Bind_And_Port_Are_Parsed_And_Validated()
    {
        using var t = new TempProfiles()
            .Add(
                "profiles/custom-network.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "custom-network",
                  "from": "spacepilot",
                  "to": "spacemouse-pro-wireless",
                  "mode": "remap",
                  "variables": "same",
                  "bind": "0.0.0.0",
                  "port": 3250
                }
                """)
            .Add(
                "profiles/bad-network.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "bad-network",
                  "from": "spacepilot",
                  "to": "spacemouse-pro-wireless",
                  "mode": "remap",
                  "variables": "same",
                  "bind": "not-an-ip",
                  "port": 70000
                }
                """);
        var catalog = t.Load();
        var profile = ProfileResolver.Resolve(catalog, "custom-network");
        Assert.Equal("0.0.0.0", profile.Bind);
        Assert.Equal(3250, profile.Port);

        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-network.json" && p.Where == "bind" && p.Message.Contains("not a valid IP"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-network.json" && p.Where == "port" && p.Message.Contains("0..65535"));
    }

    [Fact]
    public void Network_Helpers_Format_Addresses_And_Attach_Commands()
    {
        Assert.True(UsbIpNetwork.TryValidateBind("127.0.0.1", out _, out _));
        Assert.True(UsbIpNetwork.TryValidateBind("0.0.0.0", out _, out _));
        Assert.False(UsbIpNetwork.TryValidateBind("localhost", out _, out var error));
        Assert.Contains("not a valid IP", error);

        Assert.True(UsbIpNetwork.IsLoopbackBind("127.0.0.1"));
        Assert.False(UsbIpNetwork.IsLoopbackBind("0.0.0.0"));
        Assert.True(UsbIpNetwork.IsAny("0.0.0.0"));
        Assert.Equal("127.0.0.1", UsbIpNetwork.AttachHost("0.0.0.0"));
        Assert.Equal("192.168.1.10", UsbIpNetwork.AttachHost("192.168.1.10"));
        Assert.Equal("127.0.0.1", UsbIpNetwork.AdvertisedHost("127.0.0.1"));

        Assert.Equal(
            "usbip -t 3241 attach -r 192.168.1.10 -b 1-1 --receive-mode=low-latency",
            UsbIpNetwork.UsbIpWinAttachCommand("192.168.1.10", 3241, "1-1"));
        Assert.Equal(
            "sudo usbip attach -r 192.168.1.10 -b 1-1",
            UsbIpNetwork.LinuxAttachCommand("192.168.1.10", "1-1"));
    }
}
