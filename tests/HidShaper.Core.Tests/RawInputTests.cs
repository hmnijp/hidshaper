using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.RawInput;
using Xunit;

namespace HidShaper.Core.Tests;

public class RawInputTests
{
    [Fact]
    public void Keyboard_Builder_Synthesizes_Boot_Reports_With_Modifiers_And_Key_Up()
    {
        var builder = new BootKeyboardReportBuilder();

        // 'A' pressed (scan code 0x1E -> usage 4).
        Assert.Equal(new byte[] { 0, 0, 4, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x1E, 0, 0x41)));

        // Auto-repeat for a held key produces no new report.
        Assert.Null(builder.Process(new RawKeyboardInput(0x1E, 0, 0x41)));

        // Left Shift down (VK_LSHIFT), then 'W' pressed.
        Assert.Equal(new byte[] { 0x02, 0, 4, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x2A, 0, 0xA0)));
        Assert.Equal(new byte[] { 0x02, 0, 4, 26, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x11, 0, 0x57)));

        // Shift up, then keys released.
        Assert.Equal(new byte[] { 0, 0, 4, 26, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x2A, RawInputFlags.KeyBreak, 0xA0)));
        Assert.Equal(new byte[] { 0, 0, 26, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x1E, RawInputFlags.KeyBreak, 0x41)));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x11, RawInputFlags.KeyBreak, 0x57)));
    }

    [Fact]
    public void Keyboard_Builder_Maps_Extended_Keys_And_Right_Modifiers()
    {
        var builder = new BootKeyboardReportBuilder();

        // Up arrow: E0 + scan 0x48 -> usage 0x52.
        Assert.Equal(new byte[] { 0, 0, 0x52, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x48, RawInputFlags.KeyE0, 0x26)));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x48, RawInputFlags.KeyE0 | RawInputFlags.KeyBreak, 0x26)));

        // Right Ctrl (E0 + scan 0x1D) -> bit 4 (0x10).
        Assert.Equal(new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x1D, RawInputFlags.KeyE0, 0xA3)));

        // Keypad Enter (E0 + scan 0x1C) -> usage 0x58 (88).
        Assert.Equal(new byte[] { 0x10, 0, 88, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x1C, RawInputFlags.KeyE0, 0x0D)));
    }

    [Fact]
    public void Keyboard_Builder_Falls_Back_To_VKey_For_Unknown_Scan_Codes()
    {
        var builder = new BootKeyboardReportBuilder();
        // 'Z' with an unusual scan code still maps via VK_Z (0x5A -> usage 29).
        Assert.Equal(new byte[] { 0, 0, 29, 0, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x77, 0, 0x5A)));
        // Pause via E1.
        Assert.Equal(new byte[] { 0, 0, 29, 72, 0, 0, 0, 0 },
            builder.Process(new RawKeyboardInput(0x1D, RawInputFlags.KeyE1, 0x13)));
    }

    [Fact]
    public void Mouse_Builder_Handles_Buttons_Wheel_And_Relative_Movement()
    {
        var builder = new BootMouseReportBuilder();

        // Left button down.
        var reports = builder.Process(new RawMouseInput(0, RawInputFlags.ButtonLeftDown, 0, 0, 0));
        Assert.Equal(new byte[] { 0x01, 0, 0, 0 }, Assert.Single(reports));

        // Move right/up with wheel +1 while left stays pressed.
        reports = builder.Process(new RawMouseInput(0, RawInputFlags.Wheel, 1, 10, -5));
        Assert.Equal(new byte[] { 0x01, 10, unchecked((byte)-5), 1 }, Assert.Single(reports));

        // Release left, press right, wheel -1, no movement.
        reports = builder.Process(new RawMouseInput(0,
            RawInputFlags.ButtonLeftUp | RawInputFlags.ButtonRightDown | RawInputFlags.Wheel, -1, 0, 0));
        Assert.Equal(new byte[] { 0x02, 0, 0, unchecked((byte)-1) }, Assert.Single(reports));

        // Extra buttons 4/5 (back/forward) and release.
        reports = builder.Process(new RawMouseInput(0,
            RawInputFlags.ButtonRightUp | RawInputFlags.Button4Down | RawInputFlags.Button5Down, 0, 0, 0));
        Assert.Equal(new byte[] { 0x18, 0, 0, 0 }, Assert.Single(reports));
        reports = builder.Process(new RawMouseInput(0, RawInputFlags.Button4Up | RawInputFlags.Button5Up, 0, 0, 0));
        Assert.Equal(new byte[] { 0x00, 0, 0, 0 }, Assert.Single(reports));
    }

    [Fact]
    public void Mouse_Builder_Splits_Large_Deltas_And_Ignores_Absolute_Moves()
    {
        var builder = new BootMouseReportBuilder();
        var reports = builder.Process(new RawMouseInput(0, 0, 0, 300, -200));
        Assert.Equal(3, reports.Count);
        Assert.Equal(new byte[] { 0, 127, unchecked((byte)-127), 0 }, reports[0]);
        Assert.Equal(new byte[] { 0, 127, unchecked((byte)-73), 0 }, reports[1]);
        Assert.Equal(new byte[] { 0, 46, 0, 0 }, reports[2]);

        Assert.Empty(builder.Process(new RawMouseInput(RawInputFlags.MouseMoveAbsolute, 0, 0, 10, 10)));
    }

    [Fact]
    public void SourceFactory_Matches_RawInput_Source_Blocks()
    {
        var info = new HidDeviceInfo(
            @"\\?\hid#vid_1234&pid_5678#test", 0x1234, 0x5678, 0x0100,
            0x0001, 0x0006, 0, "Test", "Keyboard", "", 8, 0, 0);
        var read = new SourceBlock { Transport = "rawinput", UsagePage = "0001", Usage = "0006" };
        Assert.True(SourceFactory.Matches(read, info));
        Assert.False(SourceFactory.Matches(new SourceBlock { Transport = "rawinput", UsagePage = "0001", Usage = "0002" }, info));
        Assert.Equal("rawinput usage 0001/0006", SourceFactory.Describe(read));
    }

    [Fact]
    public void Validation_Rejects_Bad_RawInput_Source_Blocks()
    {
        using var t = new TempProfiles()
            .Add(
                "devices/raw-no-usage.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "raw-no-usage",
                  "source": { "transport": "rawinput", "usagePage": "0001" }
                }
                """)
            .Add(
                "devices/raw-any.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "raw-any",
                  "source": { "transport": "rawinput", "usagePage": "0001", "usage": "0006", "any": true }
                }
                """)
            .Add(
                "devices/raw-vendor.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "raw-vendor",
                  "source": { "transport": "rawinput", "usagePage": "0001", "usage": "0008" }
                }
                """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.File == "devices/raw-no-usage.json" && p.Where == "source.usage" && p.Message.Contains("requires usagePage and usage"));
        Assert.Contains(report.Problems, p => p.File == "devices/raw-any.json" && p.Where == "source.any" && p.Message.Contains("any"));
        Assert.Contains(report.Problems, p => p.File == "devices/raw-vendor.json" && p.Where == "source.usage" && p.Message.Contains("supports keyboard"));
    }

    [Fact]
    public void HidAccessDenied_Hint_Detects_System_Keyboard_And_Mouse()
    {
        HidDeviceInfo Info(ushort page, ushort usage) => new(
            @"\\?\hid#test", 0x1234, 0x5678, 0x0100, page, usage, 0, "Test", "Device", "", 8, 0, 0);

        Assert.True(HidAccessDeniedException.IsSystemKeyboardOrMouse(Info(0x0001, 0x0006)));
        Assert.True(HidAccessDeniedException.IsSystemKeyboardOrMouse(Info(0x0001, 0x0002)));
        Assert.False(HidAccessDeniedException.IsSystemKeyboardOrMouse(Info(0x0001, 0x0008)));
        var error = new HidAccessDeniedException(Info(0x0001, 0x0006));
        Assert.Contains("rawinput", error.Message);
        Assert.IsAssignableFrom<IOException>(error);
    }
}
