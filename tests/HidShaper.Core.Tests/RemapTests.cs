using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class RemapTests
{
    private static Bridge CreateBridge(string profileId)
    {
        var bridge = new Bridge(ProfileResolver.Resolve(TestProfiles.All, profileId));
        bridge.Attach();
        return bridge;
    }

    private static byte[] Keyboard(byte modifiers, params byte[] keys)
    {
        var report = new byte[8];
        report[0] = modifiers;
        for (var i = 0; i < keys.Length && i < 6; i++)
            report[2 + i] = keys[i];
        return report;
    }

    private static List<byte[]> Send(Bridge bridge, double t, byte[]? input)
    {
        var output = new BridgeOutput();
        if (input is not null)
            bridge.SourceReport(input, t, output);
        bridge.Tick(t, output);
        return output.Reports;
    }

    [Fact]
    public void Keyboard_Remap_Translates_Keys_And_Modifiers_And_Passes_Unlisted_Keys()
    {
        var bridge = CreateBridge("generic-keyboard-remap");

        // Initial zero state on attach.
        Assert.Equal(Keyboard(0), Assert.Single(Send(bridge, 0, null)));

        // Caps Lock -> Ctrl modifier; W -> Up; A is unlisted and passes through.
        var report = Assert.Single(Send(bridge, 1, Keyboard(0, 57, 26, 4)));
        Assert.Equal(Keyboard(0x01, 82, 4), report);

        // Source Shift modifier passes through unchanged.
        report = Assert.Single(Send(bridge, 2, Keyboard(0x02, 4)));
        Assert.Equal(Keyboard(0x02, 4), report);

        // Repeated state is not resent.
        Assert.Empty(Send(bridge, 3, Keyboard(0x02, 4)));

        // Release all keys.
        Assert.Equal(Keyboard(0), Assert.Single(Send(bridge, 4, Keyboard(0))));
    }

    [Fact]
    public void Keyboard_Remap_Does_Not_Double_Send_Zero_Reports()
    {
        var bridge = CreateBridge("generic-keyboard-remap");
        Assert.Single(Send(bridge, 0, null));
        Assert.Empty(Send(bridge, 1, null));
    }

    [Fact]
    public void Mouse_Remap_Translates_Buttons_And_Passes_Relative_Axes()
    {
        var bridge = CreateBridge("generic-mouse-remap");
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Assert.Single(Send(bridge, 0, null)));

        // Left -> Right; X/Y/Wheel pass through as signed int8.
        var moved = Assert.Single(Send(bridge, 1, [0x01, 10, 0xFB, 1]));
        Assert.Equal(new byte[] { 0x02, 10, 0xFB, 1 }, moved);

        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Assert.Single(Send(bridge, 2, [0, 0, 0, 0])));

        // Right passes through (bit 1), Middle -> Back (bit 3).
        var buttons = Assert.Single(Send(bridge, 3, [0x06, 0, 0, 0]));
        Assert.Equal(new byte[] { 0x0A, 0, 0, 0 }, buttons);
    }

    [Fact]
    public void Mouse_Remap_Accumulates_Relative_Deltas_Until_Tick()
    {
        var bridge = CreateBridge("generic-mouse-remap");
        var output = new BridgeOutput();
        bridge.SourceReport([0x00, 10, 0, 0], 1, output);
        bridge.SourceReport([0x00, 5, 0, 0], 2, output);
        bridge.Tick(2, output);

        Assert.Equal(new byte[] { 0x00, 15, 0, 0 }, Assert.Single(output.Reports));

        output.Clear();
        bridge.Tick(3, output);
        Assert.Empty(output.Reports);
    }

    [Fact]
    public void Remap_Reloads_Axes_With_Scale_Invert_And_Clamp()
    {
        using var t = new TempProfiles().Add(
            "profiles/mouse-scaled.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "mouse-scaled",
              "from": "generic-mouse",
              "to": "generic-mouse",
              "variables": {
                "x": { "from": "x", "inputRange": [-20, 20], "outputRange": [-10, 10], "invert": true },
                "y": "y",
                "wheel": "wheel"
              }
            }
            """);
        var catalog = t.Load();
        var profile = ProfileResolver.Resolve(catalog, "mouse-scaled");
        Assert.Equal(BridgeMode.Remap, profile.Mode); // inferred from explicit axes rules
        var bridge = new Bridge(profile);
        bridge.Attach();

        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport([0x00, 12, 5, 0], 1, output);
        bridge.Tick(1, output);
        Assert.Equal(new byte[] { 0, unchecked((byte)-6), 5, 0 }, Assert.Single(output.Reports));

        output.Clear();
        // -30 * 0.5 = -15, clamped to -10.
        bridge.SourceReport([0x00, 30, 0, 0], 2, output);
        bridge.Tick(2, output);
        Assert.Equal(new byte[] { 0, unchecked((byte)-10), 0, 0 }, Assert.Single(output.Reports));
    }

    [Fact]
    public void Auto_Mode_Selects_Remap_When_Key_Rules_Are_Present()
    {
        using var t = new TempProfiles().Add(
            "profiles/keyboard-auto-remap.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "keyboard-auto-remap",
              "from": "generic-keyboard",
              "to": "generic-keyboard",
              "buttons": { "key:w": "up" }
            }
            """);
        var catalog = t.Load();
        var profile = ProfileResolver.Resolve(catalog, "keyboard-auto-remap");
        Assert.Equal(BridgeMode.Remap, profile.Mode);
        Assert.Equal("up", profile.Buttons["key:w"]);
    }

    [Fact]
    public void Remap_Rejects_Unknown_Source_Key()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-key-remap.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-key-remap",
              "from": "generic-keyboard",
              "to": "generic-keyboard",
              "mode": "remap",
              "buttons": { "key:bogus": "up" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-key-remap.json" && p.Where == "buttons.key:bogus" &&
            p.Message.Contains("has no button 'key:bogus' (or key)"));
    }

    [Fact]
    public void Remap_Rejects_Unknown_Target_Key()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-key-target.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-key-target",
              "from": "generic-keyboard",
              "to": "generic-keyboard",
              "mode": "remap",
              "buttons": { "key:w": "bogus" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-key-target.json" && p.Where == "buttons.key:w" &&
            p.Message.Contains("target device 'generic-keyboard' has no button, key or key code 'bogus'"));
    }

    [Fact]
    public void Key_Rules_Require_Remap_Mode()
    {
        using var t = new TempProfiles().Add(
            "profiles/keys-without-remap.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "keys-without-remap",
              "from": "generic-keyboard",
              "to": "generic-keyboard",
              "mode": "passthrough",
              "buttons": { "key:w": "up" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/keys-without-remap.json" && p.Where == "buttons" &&
            p.Message.Contains("button mappings are not supported"));
    }

    [Fact]
    public void Duplicate_Report_Id_Is_Allowed_For_Different_Kinds()
    {
        var device = TestProfiles.All.Devices["generic-keyboard"].Document;
        Assert.Contains(device.Reports, r => r.Id == 0 && (r.Kind ?? "variables") == "buttons");
        Assert.Contains(device.Reports, r => r.Id == 0 && r.Kind == "keys");
        Assert.Equal(8, ProfileValidator.ReportLength(device.Reports[0]));
        Assert.Equal(8, ProfileValidator.ReportLength(device.Reports[1]));
    }

    [Fact]
    public void Duplicate_Report_Id_Is_Rejected_For_The_Same_Kind()
    {
        using var t = new TempProfiles().Add(
            "devices/bad-duplicate.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-duplicate",
              "source": { "any": true },
              "reports": [
                { "id": 0, "kind": "buttons", "offset": 0, "type": "uint8", "length": 2, "buttons": { "a": 0 } },
                { "id": 0, "kind": "buttons", "offset": 1, "type": "uint8", "length": 2, "buttons": { "b": 1 } }
              ]
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/bad-duplicate.json" && p.Message.Contains("duplicate buttons report for report id 0"));
    }
}
