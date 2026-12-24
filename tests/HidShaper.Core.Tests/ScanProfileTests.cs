using System.Buffers.Binary;
using System.Text.Json.Nodes;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class ScanProfileTests
{
    private static HidInputCap Axis(int reportId, int usage, int firstBit, int size, int min, int max, int page = 0x01) =>
        new(reportId, page, false, false, false, false, firstBit, firstBit + size - 1, size, 1,
            usage, usage, min, max, 0x02);

    private static HidInputCap Buttons(int reportId, int usageMin, int count, int firstBit) =>
        new(reportId, 0x09, true, true, false, false, firstBit, firstBit + count - 1, 1, count,
            usageMin, usageMin + count - 1, 0, 1, 0x02);

    private static HidDeviceInfo Info(ushort usage = 0x0004) => new(
        @"\\?\hid#vid_1234&pid_5678#test", 0x1234, 0x5678, 0x0100,
        0x0001, usage, 0, "Test", "Joystick", "", 16, 0, 0);

    [Fact]
    public void Builds_Reports_Axes_And_Buttons_From_Caps()
    {
        var caps = new[]
        {
            Axis(1, 0x30, 0, 16, -32768, 32767),   // X
            Axis(1, 0x31, 16, 16, -32768, 32767),  // Y
            Axis(1, 0x35, 32, 16, -32768, 32767),  // Rz
            Buttons(1, 1, 3, 48),                  // 3 buttons in byte 6
        };
        var profile = ScanProfile.FromCaps(caps);
        var report = Assert.Single(profile.Reports);
        Assert.Equal(1, report.Id);
        Assert.Equal(7, report.PayloadLength);
        Assert.Equal(8, report.Length);
        Assert.Equal(["x", "y", "rz"], report.Axes.Select(a => a.Name));
        Assert.Equal([0, 2, 4], report.Axes.Select(a => a.Offset));
        Assert.All(report.Axes, a => Assert.Equal("int16le", a.Type));
        Assert.Equal(6, report.ButtonsOffset);
        Assert.Equal("uint8", report.ButtonsType);
        Assert.Equal(["btn1", "btn2", "btn3"], report.Buttons.Select(b => b.Name));
        Assert.Equal([0, 1, 2], report.Buttons.Select(b => b.Bit));
    }

    [Fact]
    public void Observes_Changes_And_Presses()
    {
        var caps = new[]
        {
            Axis(1, 0x30, 0, 16, -32768, 32767),
            Axis(1, 0x31, 16, 16, -32768, 32767),
            Buttons(1, 1, 3, 48),
        };
        var profile = ScanProfile.FromCaps(caps);

        var payload = new byte[7];
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0), -100);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), 200);
        payload[6] = 0x05; // btn1 + btn3
        var report = new byte[8];
        report[0] = 1;
        payload.CopyTo(report, 1);
        profile.Observe(report);

        payload.AsSpan().Clear();
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0), 100);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), 200);
        payload[6] = 0x05;
        payload.CopyTo(report, 1);
        profile.Observe(report);

        var scanReport = Assert.Single(profile.Reports);
        var x = scanReport.Axes.Single(a => a.Name == "x");
        Assert.True(x.Observed);
        Assert.True(x.Changed);
        Assert.Equal(-100, x.ObservedMin);
        Assert.Equal(100, x.ObservedMax);
        var y = scanReport.Axes.Single(a => a.Name == "y");
        Assert.True(y.Observed);
        Assert.False(y.Changed);
        Assert.Equal(200, y.ObservedMin);
        Assert.True(scanReport.Buttons.Single(b => b.Name == "btn1").Observed);
        Assert.True(scanReport.Buttons.Single(b => b.Name == "btn3").Observed);
        Assert.False(scanReport.Buttons.Single(b => b.Name == "btn2").Observed);
    }

    [Fact]
    public void Unnumbered_Report_Length_Excludes_Id_Byte()
    {
        var caps = new[]
        {
            Axis(0, 0x30, 0, 8, -127, 127),
            Buttons(0, 1, 2, 8),
        };
        var profile = ScanProfile.FromCaps(caps);
        Assert.False(profile.UsesReportIds);
        var report = Assert.Single(profile.Reports);
        Assert.Equal(0, report.Id);
        Assert.Equal(2, report.PayloadLength);
        Assert.Equal(2, report.Length);
        Assert.Equal(1, report.ButtonsOffset);

        profile.Observe([0x05, 0x03]);
        Assert.True(report.Buttons.Single(b => b.Name == "btn1").Observed);
        Assert.True(report.Buttons.Single(b => b.Name == "btn2").Observed);
    }

    [Fact]
    public void Bit_Packed_Unsigned_And_Simulation_Axes_Are_Scanned()
    {
        var caps = new[]
        {
            Axis(1, 0x30, 0, 16, -2048, 2047),              // X, byte-aligned signed
            Axis(1, 0x31, 16, 8, 0, 255),                   // Y, byte-aligned unsigned
            Axis(1, 0x35, 32, 12, -2048, 2047),             // Rz, bit-packed signed 12-bit
            Axis(1, 0x39, 44, 4, 1, 8),                     // hat, bit-packed 4-bit
            Axis(1, 0xC5, 48, 8, 0, 255, page: 0x02),       // Simulation Controls: Brake
            Axis(1, 0xBB, 56, 8, 0, 255, page: 0x02),       // Simulation Controls: Throttle
            Buttons(1, 1, 10, 64),                          // 10 buttons in bytes 8..9
            new HidInputCap(1, 0x07, false, true, false, false, 80, 87, 8, 1, 0, 101, 0, 101, 0x02),
        };
        var profile = ScanProfile.FromCaps(caps);
        var report = Assert.Single(profile.Reports);
        Assert.Equal(["x", "y", "rz", "hat", "brake", "throttle"], report.Axes.Select(a => a.Name));

        var x = report.Axes.Single(a => a.Name == "x");
        Assert.Equal("int16le", x.Type);
        Assert.Equal(0, x.Offset);
        Assert.Null(x.Bits);

        var y = report.Axes.Single(a => a.Name == "y");
        Assert.Equal("uint8", y.Type);
        Assert.False(y.Signed);

        var rz = report.Axes.Single(a => a.Name == "rz");
        Assert.Equal("", rz.Type);
        Assert.Equal(4, rz.Offset);
        Assert.Equal(0, rz.BitOffset);
        Assert.Equal(12, rz.Bits);
        Assert.True(rz.Signed);

        var hat = report.Axes.Single(a => a.Name == "hat");
        Assert.Equal(5, hat.Offset);
        Assert.Equal(4, hat.BitOffset);
        Assert.Equal(4, hat.Bits);
        Assert.False(hat.Signed);
        Assert.Equal(0x01, hat.UsagePage);
        Assert.Equal(0x39, hat.Usage);

        Assert.Equal("brake", report.Axes.Single(a => a.UsagePage == 0x02 && a.Usage == 0xC5).Name);
        Assert.Equal("throttle", report.Axes.Single(a => a.UsagePage == 0x02 && a.Usage == 0xBB).Name);
        Assert.Equal("uint8", report.Axes.Single(a => a.Name == "brake").Type);
        Assert.Contains(profile.Warnings, w => w.Contains("keyboard usage page"));
        Assert.Equal(10, report.Buttons.Count);
    }

    [Fact]
    public void Observes_Hat_BitFields_And_Unsigned_Triggers()
    {
        var caps = new[]
        {
            Axis(1, 0x30, 0, 16, -32768, 32767),
            Axis(1, 0x32, 16, 16, 0, 1023),           // unsigned trigger 0..1023
            Axis(1, 0x39, 34, 4, 1, 8),               // hat at bit 34 (byte 4, bit 2)
            Axis(1, 0xC4, 40, 8, 0, 255, page: 0x02), // accelerator at byte 5
            Buttons(1, 1, 2, 32),
        };
        var profile = ScanProfile.FromCaps(caps);
        var report = Assert.Single(profile.Reports);
        var hat = report.Axes.Single(a => a.Name == "hat");
        Assert.Equal(4, hat.Offset);
        Assert.Equal(2, hat.BitOffset);

        var payload = new byte[7];
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0), -123);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 900);
        // buttons + hat: btn1 = 1, hat value = 6 (binary 0110) at bit 2 of byte 4: 0x18
        payload[4] = (byte)(0x01 | (6 << 2));
        payload[5] = 200;
        payload[6] = 0;
        var wire = new byte[8];
        wire[0] = 1;
        payload.CopyTo(wire, 1);
        profile.Observe(wire);

        // second sample: hat = 4 (0x10), button 2 pressed (bit 1)
        payload[4] = (byte)(0x02 | (4 << 2));
        payload.CopyTo(wire, 1);
        profile.Observe(wire);

        var x = report.Axes.Single(a => a.Name == "x");
        Assert.Equal(-123, x.ObservedMin);
        var z = report.Axes.Single(a => a.Name == "z");
        Assert.Equal(900, z.ObservedMax);
        Assert.True(z.Changed is false);
        Assert.True(hat.Observed);
        Assert.Equal(4, hat.ObservedMin);
        Assert.Equal(6, hat.ObservedMax);
        Assert.Equal(200, report.Axes.Single(a => a.Name == "accelerator").ObservedMax);
        Assert.True(report.Buttons.Single(b => b.Name == "btn1").Observed);
        Assert.True(report.Buttons.Single(b => b.Name == "btn2").Observed);
    }

    [Fact]
    public void Signed_Bit_Field_Is_Sign_Extended()
    {
        var caps = new[]
        {
            Axis(1, 0x35, 0, 12, -2048, 2047),
        };
        var profile = ScanProfile.FromCaps(caps);
        var report = Assert.Single(profile.Reports);
        var rz = report.Axes.Single();
        Assert.True(rz.Signed);
        Assert.Equal(12, rz.Bits);

        // -1 in 12 bits = 0xFFF at bits 0..11 -> bytes FF 0F
        profile.ObservePayload(1, [0xFF, 0x0F]);
        Assert.Equal(-1, rz.ObservedMin);

        // -2048 = 0x800 -> bytes 00 08
        profile.ObservePayload(1, [0x00, 0x08]);
        Assert.Equal(-2048, rz.ObservedMin);
        Assert.Equal(-1, rz.ObservedMax);
    }

    [Fact]
    public void Generates_Valid_Device_And_Monitor_Profile_Json()
    {
        var caps = new[]
        {
            Axis(1, 0x30, 0, 16, -32768, 32767),
            Axis(1, 0x31, 16, 16, -32768, 32767),
            Buttons(1, 1, 2, 32),
        };
        var profile = ScanProfile.FromCaps(caps);
        var info = Info();
        var descriptor = TestProfiles.Device("generic-mouse").Target!.HidReportDescriptor!.Bytes;
        var deviceJson = profile.BuildDeviceJson(info, descriptor, "scan-joystick", "Scanned joystick");
        var node = JsonNode.Parse(deviceJson)!.AsObject();
        Assert.Equal("scan-joystick", node["id"]!.GetValue<string>());
        Assert.Equal("hid", node["source"]!["transport"]!.GetValue<string>());
        var reports = node["reports"]!.AsArray();
        Assert.Equal(2, reports.Count);
        Assert.Equal("variables", reports[0]!["kind"]!.GetValue<string>());
        Assert.Equal("buttons", reports[1]!["kind"]!.GetValue<string>());
        Assert.Equal("uint8", reports[1]!["type"]!.GetValue<string>());

        using var t = new TempProfiles()
            .Add("devices/scan-joystick.json", deviceJson)
            .Add("profiles/scan-joystick-monitor.json",
                ScanProfile.BuildMonitorMappingJson("scan-joystick", "scan-joystick-monitor"));
        var validation = t.Validate();
        Assert.DoesNotContain(validation.Problems, p => p.File is "devices/scan-joystick.json" or "profiles/scan-joystick-monitor.json");

        var catalog = t.Load();
        var resolved = ProfileResolver.Resolve(catalog, "scan-joystick-monitor");
        Assert.Equal(BridgeMode.Monitor, resolved.Mode);
        Assert.Equal("scan-joystick", resolved.From.Id);
    }

    [Fact]
    public void Multiple_Buttons_Reports_Get_Globally_Unique_Names()
    {
        var caps = new[]
        {
            Buttons(1, 1, 1, 0),
            Buttons(2, 1, 1, 0),
        };
        var profile = ScanProfile.FromCaps(caps);
        var names = profile.Reports.SelectMany(r => r.Buttons).Select(b => b.Name).ToList();
        Assert.Equal(["btn1", "btn1_2"], names);
    }
}
