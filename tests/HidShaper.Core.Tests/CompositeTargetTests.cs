using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class CompositeTargetTests
{
    private static readonly ProfileCatalog Catalog = TestProfiles.All;

    private static Bridge CreateBridge(string profileId)
    {
        var bridge = new Bridge(ProfileResolver.Resolve(Catalog, profileId));
        bridge.Attach();
        return bridge;
    }

    private static byte[] Report1(short tx, short ty, short tz) =>
        [0x01, (byte)tx, (byte)(tx >> 8), (byte)ty, (byte)(ty >> 8), (byte)tz, (byte)(tz >> 8)];

    private static byte[] Report2(short rx, short ry, short rz) =>
        [0x02, (byte)rx, (byte)(rx >> 8), (byte)ry, (byte)(ry >> 8), (byte)rz, (byte)(rz >> 8)];

    private static byte[] Report3(ulong mask) =>
        [0x03, (byte)mask, (byte)(mask >> 8), (byte)(mask >> 16), 0, 0, 0];

    private static byte[]? Report(BridgeOutput output, int reportId) =>
        output.Reports.FirstOrDefault(r => r.Length > 0 && r[0] == reportId);

    [Fact]
    public void Composite_Device_Merges_Per_Report_Buttons_Maps()
    {
        var device = Catalog.Devices["mouse-keyboard"].Document;
        var buttons = ProfileValidator.AllButtons(device);
        Assert.Equal(13, buttons.Count);
        Assert.Equal(0, buttons["mouse_left"]);
        Assert.Equal(4, buttons["mouse_forward"]);
        Assert.Equal(1, buttons["shift"]);
        Assert.Equal(3, buttons["gui"]);
        Assert.All(device.Reports.Where(r => (r.Kind ?? "variables") == "buttons"), r => Assert.NotNull(r.Buttons));
    }

    [Fact]
    public void Resolves_Composite_Target_With_Button_To_Key_Mapping()
    {
        var profile = ProfileResolver.Resolve(Catalog, "spacepilot-to-mouse-keyboard");
        Assert.Equal(BridgeMode.Remap, profile.Mode);
        Assert.False(profile.UsesRolePrefixes);
        Assert.Equal("mouse-keyboard", profile.To!.Id);
        Assert.Equal("mouse_left", profile.Buttons["1"]);
        Assert.Equal("space", profile.Buttons["6"]);
        Assert.Equal("gui", profile.Buttons["config"]);
        Assert.Equal(3, profile.Axes.Count);
        Assert.Equal(-900, profile.Axes.Single(a => a.To == "x").OutputMin);
        Assert.Equal(900, profile.Axes.Single(a => a.To == "x").OutputMax);
    }

    [Fact]
    public void SpacePilot_Axes_Become_Relative_Mouse_Movement_And_Wheel()
    {
        var bridge = CreateBridge("spacepilot-to-mouse-keyboard");
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0 }, Report(output, 1));
        Assert.Equal(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0 }, Report(output, 2));
        output.Clear();

        // Full deflection: velocity mode integrates continuously. After 100 ms with the
        // 120 ms ramp the speed is 900 * 100/120 = 750 px/s -> 75 px; the profile currently
        // has y.invert = false, so ty moves the cursor in the same positive direction.
        bridge.SourceReport(Report1(500, 500, 0), 0, output);
        bridge.Tick(100, output);
        Assert.Equal(new byte[] { 0x01, 0, 75, 75, 0 }, Assert.Single(output.Reports));
        output.Clear();

        // Next 8 ms report still moves: ramp is now 108/120 = 0.9, so 900 * 0.9 * 0.008 s = 6.48 -> 6 px.
        bridge.Tick(108, output);
        Assert.Equal(new byte[] { 0x01, 0, 6, 6, 0 }, Assert.Single(output.Reports));
        output.Clear();

        // Releasing the stick stops movement and emits one zero delta.
        bridge.SourceReport(Report1(0, 0, 0), 112, output);
        bridge.Tick(116, output);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0 }, Assert.Single(output.Reports));
        output.Clear();
        bridge.Tick(124, output);
        Assert.Empty(output.Reports);

        // Full rz deflection drives the wheel at 240 units/s; after the 100 ms ramp -> 24.
        bridge.SourceReport(Report2(0, 0, 500), 200, output);
        bridge.Tick(300, output);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 24 }, Assert.Single(output.Reports));
    }

    [Fact]
    public void SpacePilot_Buttons_Become_Mouse_Buttons_Keyboard_Keys_And_Modifiers()
    {
        var bridge = CreateBridge("spacepilot-to-mouse-keyboard");
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // Button 1 -> mouse left.
        bridge.SourceReport(Report3(1UL << 0), 1, output);
        bridge.Tick(1, output);
        Assert.Equal(new byte[] { 0x01, 0x01, 0, 0, 0 }, Assert.Single(output.Reports));
        output.Clear();

        // Button 6 -> keyboard Space (usage 0x2C), button 1 released.
        bridge.SourceReport(Report3(1UL << 5), 2, output);
        bridge.Tick(2, output);
        Assert.Equal(new byte[] { 0x01, 0x00, 0, 0, 0 }, Report(output, 1));
        Assert.Equal(new byte[] { 0x02, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x00 }, Report(output, 2));
        output.Clear();

        // SpacePilot Shift -> keyboard modifier shift (bit 1); button 6 released.
        bridge.SourceReport(Report3(1UL << 12), 3, output);
        bridge.Tick(3, output);
        Assert.Null(Report(output, 1));
        Assert.Equal(new byte[] { 0x02, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, Report(output, 2));
        output.Clear();

        // Config -> GUI modifier (bit 3); Shift released.
        bridge.SourceReport(Report3(1UL << 20), 4, output);
        bridge.Tick(4, output);
        Assert.Equal(new byte[] { 0x02, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, Report(output, 2));
    }

    [Fact]
    public void Multiple_Buttons_Reports_Without_Per_Report_Maps_Are_Rejected()
    {
        using var t = new TempProfiles().Add(
            "devices/bad-multi-buttons.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-multi-buttons",
              "source": { "any": true },
              "reports": [
                { "id": 1, "kind": "buttons", "offset": 0, "type": "uint8" },
                { "id": 2, "kind": "buttons", "offset": 0, "type": "uint8" }
              ]
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/bad-multi-buttons.json" && p.Message.Contains("multiple buttons reports require a 'buttons' map"));
    }

    [Fact]
    public void Button_Names_Must_Be_Unique_Across_Reports()
    {
        using var t = new TempProfiles().Add(
            "devices/bad-button-names.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-button-names",
              "source": { "any": true },
              "reports": [
                { "id": 1, "kind": "buttons", "offset": 0, "type": "uint8", "buttons": { "a": 0 } },
                { "id": 2, "kind": "buttons", "offset": 0, "type": "uint8", "buttons": { "a": 1 } }
              ]
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/bad-button-names.json" && p.Where == "reports[1].buttons.a" &&
            p.Message.Contains("already declared"));
    }
}
