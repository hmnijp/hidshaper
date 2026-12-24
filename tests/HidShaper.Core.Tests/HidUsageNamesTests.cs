using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class HidUsageNamesTests
{
    private static HidDeviceInfo Info(
        ushort vid, ushort pid, ushort usagePage, ushort usage, string product,
        string manufacturer = "", string path = "\\\\?\\hid#vid_test", int iface = 0) =>
        new(path, vid, pid, 0x0100, usagePage, usage, iface, manufacturer, product, "", 9, 2, 0);

    [Theory]
    [InlineData(0x0001, 0x0002, "Mouse")]
    [InlineData(0x0001, 0x0004, "Joystick")]
    [InlineData(0x0001, 0x0005, "Game Pad")]
    [InlineData(0x0001, 0x0006, "Keyboard")]
    [InlineData(0x0001, 0x0008, "Multi-axis Controller")]
    [InlineData(0x0001, 0x0000, "Undefined HID")]
    [InlineData(0x0001, 0x0080, "System Control")]
    [InlineData(0x000C, 0x0001, "Consumer Control")]
    [InlineData(0xFF00, 0x0001, "Vendor-defined HID")]
    public void Describes_Standard_Usages(ushort page, ushort usage, string expected)
    {
        Assert.Equal(expected, HidUsageNames.Describe(page, usage));
    }

    [Fact]
    public void Keyboard_Collection_Shows_Vendor_Product_And_Category()
    {
        var info = Info(0x046D, 0xC52B, 0x0001, 0x0006, "USB Receiver", "Logitech");
        var explanation = HidUsageNames.Explain(info);

        Assert.Equal("Logitech", explanation.Vendor);
        Assert.Equal("USB Receiver", explanation.Product);
        Assert.Equal("Keyboard", explanation.Category);
        Assert.True(explanation.IsInputDevice);
        Assert.Null(explanation.Note);
        Assert.Equal("Logitech — USB Receiver — Keyboard · 046D:C52B · 0001/0006 · iface 0", explanation.Title);
    }

    [Fact]
    public void Led_Controller_Is_Marked_As_Not_An_Input_Device()
    {
        var info = Info(0x26CE, 0x01A2, 0x0001, 0x0000, "LED Controller", "ASRock");
        var explanation = HidUsageNames.Explain(info);

        Assert.False(explanation.IsInputDevice);
        Assert.Equal("Undefined HID", explanation.Category);
        Assert.NotNull(explanation.Note);
        Assert.Contains("not an input device", explanation.Note);
        Assert.Contains("LED", explanation.Note);
        Assert.Equal("ASRock — LED Controller — Undefined HID · 26CE:01A2 · 0001/0000 · iface 0", explanation.Title);
    }

    [Fact]
    public void Vendor_Collection_Explains_It_Is_Not_An_Input_Device()
    {
        var info = Info(0x046D, 0xC52B, 0xFF00, 0x0001, "USB Receiver", "Logitech", iface: 2);
        var explanation = HidUsageNames.Explain(info);

        Assert.False(explanation.IsInputDevice);
        Assert.Equal("Vendor-defined HID", explanation.Category);
        Assert.NotNull(explanation.Note);
        Assert.Contains("vendor-specific", explanation.Note);
        Assert.Contains("iface 2", explanation.Title);
    }

    [Fact]
    public void Consumer_And_System_Collections_Are_Not_Primary_Input()
    {
        var consumer = HidUsageNames.Explain(Info(0x046D, 0xC52B, 0x000C, 0x0001, "USB Receiver", "Logitech", iface: 1));
        Assert.False(consumer.IsInputDevice);
        Assert.Contains("media/consumer", consumer.Note);

        var system = HidUsageNames.Explain(Info(0x046D, 0xC52B, 0x0001, 0x0080, "USB Receiver", "Logitech", iface: 1));
        Assert.False(system.IsInputDevice);
        Assert.Contains("system control", system.Note);
    }

    [Fact]
    public void Unknown_Product_Uses_Category_And_Unknown_Vendor()
    {
        var info = Info(0x1234, 0x5678, 0x0001, 0x0004, "", "");
        var explanation = HidUsageNames.Explain(info);

        Assert.Equal("Unknown vendor", explanation.Vendor);
        Assert.Equal("Joystick", explanation.Product);
        Assert.Equal("Joystick", explanation.Category);
    }
}
