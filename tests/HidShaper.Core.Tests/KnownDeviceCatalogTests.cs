using HidShaper.Core.Profiles;
using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class KnownDeviceCatalogTests
{
    private static readonly string Root = ProfileLocator.FindDefault()
        ?? throw new InvalidOperationException("profiles directory not found");

    private static HidDeviceInfo Info(
        ushort vid, ushort pid, ushort usagePage, ushort usage, string product,
        string manufacturer = "", string path = "\\\\?\\hid#vid_test", int iface = 0) =>
        new(path, vid, pid, 0x0100, usagePage, usage, iface, manufacturer, product, "", 9, 2, 0);

    [Fact]
    public void Repo_Known_Devices_Load_Without_Problems_And_Are_Unique()
    {
        var catalog = KnownDeviceCatalog.Load([Root]);
        Assert.Empty(catalog.Problems);
        Assert.True(catalog.Count >= 100);
        Assert.Null(catalog.Find(0x046D, 0xFFFF));
    }

    [Theory]
    [InlineData(0x046D, 0xC52B, "Logitech", "Unifying Receiver", "Unifying")]
    [InlineData(0x046D, 0xC548, "Logitech", "Logi Bolt Receiver", "Bolt")]
    [InlineData(0x046D, 0xC21E, "Logitech", "F510 Gamepad (XInput)", "Gamepad")]
    [InlineData(0x046D, 0xC625, "3Dconnexion", "SpacePilot", "CAD 3D mouse")]
    [InlineData(0x256F, 0xC633, "3Dconnexion", "SpaceMouse Enterprise", "CAD 3D mouse")]
    [InlineData(0x256F, 0xC635, "3Dconnexion", "SpaceMouse Compact", "CAD 3D mouse")]
    [InlineData(0x256F, 0xC654, "3Dconnexion", "CadMouse Pro Wireless", "CAD mouse")]
    [InlineData(0x046D, 0xC626, "3Dconnexion", "SpaceNavigator", "CAD 3D mouse")]
    [InlineData(0x046D, 0xC215, "Logitech", "Extreme 3D Pro", "Flight stick")]
    [InlineData(0x044F, 0xB10A, "Thrustmaster", "T.16000M Joystick", "Flight stick")]
    [InlineData(0x044F, 0x0402, "Thrustmaster", "HOTAS Warthog Joystick", "HOTAS")]
    [InlineData(0x06A3, 0x0762, "Saitek", "X52 Pro Flight Control System", "HOTAS")]
    [InlineData(0x068E, 0x00F3, "CH Products", "Fighterstick", "Flight stick")]
    [InlineData(0x045E, 0x001B, "Microsoft", "SideWinder Force Feedback 2 Joystick", "Joystick")]
    [InlineData(0x0738, 0x2215, "Mad Catz (Saitek)", "X-55 Rhino Stick", "HOTAS")]
    [InlineData(0x26CE, 0x01A2, "ASRock", "LED Controller", "RGB lighting")]
    public void Repo_Contains_Cad_Joystick_And_Receiver_Names(
        ushort vid, ushort pid, string vendor, string product, string family)
    {
        var catalog = KnownDeviceCatalog.Load([Root]);
        var known = catalog.Find(vid, pid);
        Assert.NotNull(known);
        Assert.Equal(vendor, known!.Vendor);
        Assert.Equal(product, known.Product);
        Assert.Equal(family, known.Family);
    }

    [Fact]
    public void Explain_Uses_Known_Receiver_Name_And_Family()
    {
        var catalog = KnownDeviceCatalog.Load([Root]);
        var info = Info(0x046D, 0xC548, 0x0001, 0x0006, "USB Receiver", "Logitech");
        var explanation = HidUsageNames.Explain(info, catalog.Find(0x046D, 0xC548));

        Assert.Equal("Logitech", explanation.Vendor);
        Assert.Equal("Logi Bolt Receiver", explanation.Product);
        Assert.Equal("Logitech — Logi Bolt Receiver — Keyboard · 046D:C548 · 0001/0006 · iface 0", explanation.Title);
        Assert.Equal("wireless receiver (Bolt)", explanation.Note);
    }

    [Fact]
    public void Explain_Identifies_Cad_Device_And_Joystick()
    {
        var catalog = KnownDeviceCatalog.Load([Root]);
        var cad = HidUsageNames.Explain(
            Info(0x256F, 0xC633, 0x0001, 0x0008, "SpaceMouse Enterprise", "3Dconnexion"),
            catalog.Find(0x256F, 0xC633));
        Assert.Equal("3Dconnexion — SpaceMouse Enterprise — Multi-axis Controller · 256F:C633 · 0001/0008 · iface 0", cad.Title);
        Assert.Equal("6DoF CAD controller (CAD 3D mouse)", cad.Note);
        Assert.True(cad.IsInputDevice);

        var joystick = HidUsageNames.Explain(
            Info(0x044F, 0xB10A, 0x0001, 0x0004, "Joystick", ""),
            catalog.Find(0x044F, 0xB10A));
        Assert.Equal("Thrustmaster", joystick.Vendor);
        Assert.Equal("T.16000M Joystick", joystick.Product);
        Assert.Equal("flight simulator joystick (Flight stick)", joystick.Note);

        var gamepad = HidUsageNames.Explain(
            Info(0x046D, 0xC21E, 0x0001, 0x0005, "Controller (Rumble Gamepad F510)", ""),
            catalog.Find(0x046D, 0xC21E));
        Assert.Equal("Logitech", gamepad.Vendor);
        Assert.Equal("F510 Gamepad (XInput)", gamepad.Product);
        Assert.Equal("Gamepad", gamepad.Note);
    }

    [Fact]
    public void Explain_Combines_Known_And_Usage_Notes()
    {
        var catalog = KnownDeviceCatalog.Load([Root]);
        var led = HidUsageNames.Explain(
            Info(0x26CE, 0x01A2, 0x0001, 0x0000, "LED Controller", "ASRock"),
            catalog.Find(0x26CE, 0x01A2));
        Assert.Equal("RGB lighting · not an input device (RGB/LED controller)", led.Note);
        Assert.False(led.IsInputDevice);
    }

    [Fact]
    public void Earlier_Root_Wins_And_Invalid_Entries_Are_Reported()
    {
        var rootA = Path.Combine(Path.GetTempPath(), "hidshaper-known-a-" + Guid.NewGuid().ToString("N"));
        var rootB = Path.Combine(Path.GetTempPath(), "hidshaper-known-b-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootA);
        Directory.CreateDirectory(rootB);
        try
        {
            File.WriteAllText(Path.Combine(rootA, "known-devices.json"),
                """
                {
                  "schemaVersion": 1,
                  "devices": [
                    { "vid": "046D", "pid": "C548", "vendor": "Logitech", "product": "Bolt Receiver (custom)" }
                  ]
                }
                """);
            File.WriteAllText(Path.Combine(rootB, "known-devices.json"),
                """
                {
                  "schemaVersion": 1,
                  "devices": [
                    { "vid": "046D", "pid": "C548", "vendor": "Logitech", "product": "Other Bolt" },
                    { "vid": "zzzz", "pid": "0001", "vendor": "Bad" },
                    { "vid": "1234", "pid": "5678", "vendor": "Good", "product": "Valid Device" }
                  ]
                }
                """);

            var catalog = KnownDeviceCatalog.Load([rootA, rootB, Path.Combine(rootB, "missing")]);
            Assert.Equal("Bolt Receiver (custom)", catalog.Find(0x046D, 0xC548)!.Product);
            Assert.Equal("Valid Device", catalog.Find(0x1234, 0x5678)!.Product);
            Assert.Contains(catalog.Problems, p => p.Severity == ProblemSeverity.Warning && p.Message.Contains("duplicate known device 046D:C548"));
            Assert.Contains(catalog.Problems, p => p.Where == "devices[1].vid" && p.Message.Contains("not a 16-bit hex value"));
        }
        finally
        {
            Directory.Delete(rootA, recursive: true);
            Directory.Delete(rootB, recursive: true);
        }
    }

    [Fact]
    public void Unknown_Json_Property_Is_Reported()
    {
        var root = Path.Combine(Path.GetTempPath(), "hidshaper-known-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "known-devices.json"),
                """
                {
                  "schemaVersion": 1,
                  "devices": [
                    { "vid": "046D", "pid": "C548", "vendor": "Logitech", "product": "Bolt", "bogus": 1 }
                  ]
                }
                """);
            var catalog = KnownDeviceCatalog.Load([root]);
            Assert.Contains(catalog.Problems, p => p.File == "known-devices.json" && p.Message.Contains("bogus"));
            Assert.Null(catalog.Find(0x046D, 0xC548));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
