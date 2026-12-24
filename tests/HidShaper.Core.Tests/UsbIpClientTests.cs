using System.Diagnostics;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.UsbIp;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class UsbIpClientTests
{
    private const string GoodRead = """
        {
          "transport": "usbip",
          "host": "127.0.0.1",
          "port": 3240,
          "busId": "1-1",
          "vid": "256F",
          "pid": "C633",
          "usagePage": "0001",
          "usage": "0008",
          "interface": 0
        }
        """;

    private static HidDeviceInfo Info(string path, ushort vid, ushort pid, ushort page, ushort usage) =>
        new(path, vid, pid, 0x0100, page, usage, 0, "Test", "Test device", "", 16, 0, 0);

    [Fact]
    public void Validation_Accepts_UsbIp_Read_Block()
    {
        using var t = new TempProfiles().Add(
            "devices/usbip-src.json",
            $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "usbip-src",
              "source": {{GoodRead}}
            }
            """);
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p => p.File == "devices/usbip-src.json");
    }

    [Theory]
    [InlineData("""{ "transport": "usbip", "busId": "1-1", "vid": "256F" }""", "source.host", "host")]
    [InlineData("""{ "transport": "usbip", "host": "127.0.0.1", "vid": "256F" }""", "source.busId", "busId")]
    [InlineData("""{ "transport": "usbip", "host": "bad host", "busId": "1-1", "vid": "256F" }""", "source.host", "host")]
    [InlineData("""{ "transport": "usbip", "host": "127.0.0.1", "busId": "1 1", "vid": "256F" }""", "source.busId", "busId")]
    [InlineData("""{ "transport": "usbip", "host": "127.0.0.1", "port": 0, "busId": "1-1", "vid": "256F" }""", "source.port", "1..65535")]
    [InlineData("""{ "transport": "usbip", "host": "127.0.0.1", "busId": "1-1" }""", "source", "local HID criterion")]
    [InlineData("""{ "transport": "usbip", "host": "127.0.0.1", "busId": "1-1", "any": true }""", "source.any", "any")]
    [InlineData("""{ "transport": "hid", "host": "127.0.0.1", "vid": "256F" }""", "source.host", "usbip")]
    public void Invalid_UsbIp_Source_Blocks_Are_Rejected(string readJson, string where, string message)
    {
        using var t = new TempProfiles().Add(
            "devices/usbip-bad.json",
            $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "usbip-bad",
              "source": {{readJson}}
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/usbip-bad.json" && p.Where == where && p.Message.Contains(message));
    }

    [Fact]
    public void SourceFactory_Creates_UsbIp_Source_Without_A_Local_Hid()
    {
        using var t = new TempProfiles().Add(
            "devices/usbip-src.json",
            $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "usbip-src",
              "source": {{GoodRead}}
            }
            """);
        var catalog = t.Load();
        using var source = SourceFactory.Create(catalog.Devices["usbip-src"].Document);

        var usbip = Assert.IsType<UsbIpSourceDevice>(source);
        Assert.Equal("127.0.0.1", usbip.Host);
        Assert.Equal(3240, usbip.Port);
        Assert.Equal("1-1", usbip.BusId);
        Assert.Equal("usbip 127.0.0.1:3240/1-1", source.Description);

        // The local HID selector must not treat the remote profile as a present HID collection.
        var read = catalog.Devices["usbip-src"].Document.Source!;
        var info = Info(@"\\?\hid#remote", 0x256F, 0xC633, 0x0001, 0x0008);
        Assert.False(SourceFactory.Matches(read, info));
        Assert.True(SourceFactory.MatchesCriteria(read, info));
        Assert.Equal("usbip 127.0.0.1:3240/1-1 256F:C633 usage 0001/0008 interface 0", SourceFactory.Describe(read));
    }

    [Fact]
    public void WaitForNewHid_Skips_Existing_Local_Device_And_Picks_The_Attached_One()
    {
        var read = new SourceBlock
        {
            Transport = "usbip",
            Host = "127.0.0.1",
            BusId = "1-1",
            Vid = "256F",
            Pid = "C633",
            UsagePage = "0001",
            Usage = "0008",
        };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\\?\hid#existing" };
        var old = Info(@"\\?\hid#existing", 0x256F, 0xC633, 0x0001, 0x0008);
        var wrong = Info(@"\\?\hid#other", 0x046D, 0xC625, 0x0001, 0x0008);
        var attached = Info(@"\\?\hid#attached", 0x256F, 0xC633, 0x0001, 0x0008);

        var calls = 0;
        var found = UsbIpSourceDevice.WaitForNewHid(
            existing,
            read,
            () =>
            {
                calls++;
                return calls == 1 ? [old, wrong] : [old, wrong, attached];
            },
            TimeSpan.FromSeconds(1),
            pollMs: 1);

        Assert.Equal(attached, found);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void WaitForNewHid_Returns_Null_On_Timeout()
    {
        var read = new SourceBlock
        {
            Transport = "usbip",
            Host = "127.0.0.1",
            BusId = "1-1",
            Vid = "256F",
            Pid = "C633",
        };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\\?\hid#existing" };
        var old = Info(@"\\?\hid#existing", 0x256F, 0xC633, 0x0001, 0x0008);

        var watch = Stopwatch.StartNew();
        var found = UsbIpSourceDevice.WaitForNewHid(
            existing,
            read,
            () => [old],
            TimeSpan.FromMilliseconds(20),
            pollMs: 1);

        Assert.Null(found);
        Assert.True(watch.ElapsedMilliseconds < 2000);
    }

    [Fact]
    public void Attach_Arguments_And_Host_BusId_Validation()
    {
        Assert.Equal(
            "-t 3240 attach -r 192.168.1.50 -b 1-1.2 --receive-mode=low-latency --once",
            UsbIpAttach.BuildAttachArguments("192.168.1.50", 3240, "1-1.2"));
        Assert.True(UsbIpAttach.IsValidHost("127.0.0.1"));
        Assert.True(UsbIpAttach.IsValidHost("usbip.example.local"));
        Assert.False(UsbIpAttach.IsValidHost("bad host"));
        Assert.False(UsbIpAttach.IsValidHost(""));
        Assert.True(UsbIpAttach.IsValidBusId("1-1"));
        Assert.True(UsbIpAttach.IsValidBusId("2-1.4"));
        Assert.False(UsbIpAttach.IsValidBusId("1 1"));
        Assert.False(UsbIpAttach.IsValidBusId(""));
    }
}
