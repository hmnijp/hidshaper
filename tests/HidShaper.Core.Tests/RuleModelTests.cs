using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class RuleModelTests
{
    private const string PadDevice = """
        {
          "schemaVersion": 1,
          "appVersion": "0.1.0",
          "id": "test-pad",
          "label": "Test pad",
          "source": { "transport": "hid", "vid": "1234", "pid": "5678", "usagePage": "0001", "usage": "0005" },
          "reports": [
            {
              "id": 0, "kind": "variables", "length": 9,
              "variables": [
                { "name": "x", "offset": 0, "type": "int16le" },
                { "name": "y", "offset": 2, "type": "int16le" },
                { "name": "hat", "offset": 4, "bitOffset": 0, "bits": 4 },
                { "name": "accel", "offset": 5, "type": "uint8" },
                { "name": "z", "offset": 6, "bitOffset": 0, "bits": 12, "signed": true }
              ]
            },
            {
              "id": 0, "kind": "buttons", "offset": 8, "type": "uint8", "length": 9,
              "buttons": { "btn1": 0, "btn2": 1, "hat_center": 2 }
            }
          ]
        }
        """;

    private static TempProfiles WithPad() => new TempProfiles().Add("devices/test-pad.json", PadDevice);

    private static byte[] PadReport(short x = 0, short y = 0, int hat = 0, byte accel = 0, short z = 0, byte buttons = 0)
    {
        var report = new byte[9];
        report[0] = (byte)x;
        report[1] = (byte)(x >> 8);
        report[2] = (byte)y;
        report[3] = (byte)(y >> 8);
        report[4] = (byte)(hat & 0x0F);
        report[5] = accel;
        report[6] = (byte)(z & 0xFF);
        report[7] = (byte)((z >> 8) & 0x0F);
        report[8] = buttons;
        return report;
    }

    private static Bridge CreateBridge(string profileJson, string profileId)
    {
        using var t = WithPad().Add($"profiles/{profileId}.json", profileJson);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var bridge = new Bridge(ProfileResolver.Resolve(catalog, profileId));
        bridge.Attach();
        return bridge;
    }

    private static Bridge CreateBridge(string profileId, string sourceDevice, string targetDevice, string mode, string extra)
    {
        var profile = $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "{{profileId}}",
              "from": "{{sourceDevice}}",
              "to": "{{targetDevice}}",
              "mode": "{{mode}}",
              {{extra}}
            }
            """;
        return CreateBridge(profile, profileId);
    }

    private static byte[]? LastReport(BridgeOutput output, byte reportId) =>
        output.Reports.LastOrDefault(r => r.Length > 0 && r[0] == reportId);

    [Fact]
    public void Variables_Bit_Fields_And_Unsigned_Are_Remapped()
    {
        var bridge = CreateBridge("pad-bitfields", "test-pad", "mouse-keyboard", "remap", """
            "variables": {
              "x": {
                "from": "@hat",
                "map": { "2": 1, "4": 1, "6": -1, "8": -1 },
                "default": 0,
                "scale": 600,
                "mode": "velocity"
              },
              "y": {
                "from": "@accel",
                "inputRange": [0, 255],
                "outputRange": [-100, 100],
                "mode": "absolute"
              },
              "wheel": {
                "from": "@z",
                "inputRange": [-2048, 2047],
                "outputRange": [-50, 50],
                "mode": "absolute"
              }
            },
            "buttons": {
              "btn2": "space",
              "hat_center": "mouse_left",
              "accel_click": { "from": "@accel", "mode": "switch", "on": 200, "off": 50, "to": "ctrl" },
              "btn1": "mouse_right"
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // hat = 2 (right), accel = 255 (full), z = -2048 (12-bit signed min), btn2 + hat_center pressed.
        bridge.SourceReport(PadReport(hat: 2, accel: 255, z: -2048, buttons: 0x06), 0, output);
        bridge.Tick(100, output);

        var mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        // buttons: hat_center -> mouse_left (bit 0); x = 600 * 0.1 = 60; y = +100; wheel = -50 (0xCE).
        Assert.Equal(new byte[] { 0x01, 0x01, 60, 100, 0xCE }, mouse);

        var keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        // ctrl modifier bit 0, space usage 0x2C in first key slot.
        Assert.Equal(new byte[] { 0x02, 0x01, 0, 0x2C, 0, 0, 0, 0, 0 }, keyboard);
    }

    [Fact]
    public void Button_Switch_Uses_Hysteresis()
    {
        var bridge = CreateBridge("pad-switch", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": {
              "trigger_click": { "from": "@accel", "mode": "switch", "on": 180, "off": 80, "to": "space" }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(accel: 200), 0, output);
        bridge.Tick(8, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();

        // Still above off threshold -> remains pressed (no new report).
        bridge.SourceReport(PadReport(accel: 100), 16, output);
        bridge.Tick(16, output);
        Assert.Null(LastReport(output, 2));
        output.Clear();

        bridge.SourceReport(PadReport(accel: 50), 24, output);
        bridge.Tick(24, output);
        Assert.Equal(0, LastReport(output, 2)![3]);
    }

    [Fact]
    public void Button_Toggle_Pulse_And_Repeat()
    {
        var toggle = CreateBridge("pad-toggle", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "mode": "toggle", "to": "space" } }
            """);
        var output = new BridgeOutput();
        toggle.Tick(0, output);
        output.Clear();

        toggle.SourceReport(PadReport(buttons: 0x01), 0, output);
        toggle.Tick(8, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();

        toggle.SourceReport(PadReport(buttons: 0), 16, output);
        toggle.Tick(16, output);
        toggle.SourceReport(PadReport(buttons: 0x01), 24, output);
        toggle.Tick(24, output);
        Assert.Equal(0, LastReport(output, 2)![3]);

        var pulse = CreateBridge("pad-pulse", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "mode": "pulse", "holdMs": 50, "to": "space" } }
            """);
        output.Clear();
        pulse.Tick(0, output);
        output.Clear();
        pulse.SourceReport(PadReport(buttons: 0x01), 0, output);
        pulse.Tick(10, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();
        pulse.Tick(70, output);
        Assert.Equal(0, LastReport(output, 2)![3]);

        var repeat = CreateBridge("pad-repeat", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "mode": "repeat", "holdMs": 20, "intervalMs": 50, "initialDelayMs": 100, "to": "space" } }
            """);
        output.Clear();
        repeat.Tick(0, output);
        output.Clear();
        repeat.SourceReport(PadReport(buttons: 0x01), 0, output);
        repeat.Tick(10, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();
        repeat.Tick(30, output);
        Assert.Equal(0, LastReport(output, 2)![3]);
        output.Clear();
        repeat.Tick(100, output);
        Assert.Null(LastReport(output, 2));
        repeat.Tick(110, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();
        repeat.Tick(140, output);
        Assert.Equal(0, LastReport(output, 2)![3]);
        output.Clear();
        repeat.Tick(160, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
    }

    [Fact]
    public void NextDue_Follows_LongPress_Pulse_And_Repeat_Timers()
    {
        var output = new BridgeOutput();
        var longPress = CreateBridge("pad-nextdue-long", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "to": "space", "longPress": { "to": "esc", "ms": 100 } } }
            """);
        longPress.Tick(0, output);
        Assert.True(double.IsPositiveInfinity(longPress.NextDueMs(0)));

        longPress.SourceReport(PadReport(buttons: 0x01), 0, output);
        longPress.Tick(0, output);
        Assert.Equal(100, longPress.NextDueMs(0));

        longPress.Tick(100, output);
        Assert.True(double.IsPositiveInfinity(longPress.NextDueMs(100)));

        longPress.SourceReport(PadReport(buttons: 0), 160, output);
        longPress.Tick(160, output);
        Assert.True(double.IsPositiveInfinity(longPress.NextDueMs(160)));

        var pulse = CreateBridge("pad-nextdue-pulse", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "mode": "pulse", "holdMs": 50, "to": "space" } }
            """);
        pulse.Tick(0, output);
        pulse.SourceReport(PadReport(buttons: 0x01), 10, output);
        pulse.Tick(10, output);
        Assert.Equal(60, pulse.NextDueMs(10));
        pulse.Tick(70, output);
        Assert.True(double.IsPositiveInfinity(pulse.NextDueMs(70)));

        var repeat = CreateBridge("pad-nextdue-repeat", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": { "btn1": { "mode": "repeat", "holdMs": 20, "intervalMs": 50, "initialDelayMs": 100, "to": "space" } }
            """);
        repeat.Tick(0, output);
        repeat.SourceReport(PadReport(buttons: 0x01), 10, output);
        repeat.Tick(10, output);
        Assert.Equal(30, repeat.NextDueMs(10));
        repeat.Tick(30, output);
        Assert.Equal(110, repeat.NextDueMs(30));
        repeat.Tick(110, output);
        Assert.Equal(130, repeat.NextDueMs(110));
        repeat.Tick(130, output);
        Assert.Equal(160, repeat.NextDueMs(130));
        repeat.SourceReport(PadReport(buttons: 0), 170, output);
        repeat.Tick(170, output);
        Assert.True(double.IsPositiveInfinity(repeat.NextDueMs(170)));
    }

    private static byte[] SmproReport(BridgeOutput output) => LastReport(output, 1)!;

    private static short ShortAt(byte[] report, int offset) =>
        (short)(report[offset] | (report[offset + 1] << 8));

    [Fact]
    public void Combine_Can_Difference_And_Sum_Sources()
    {
        var bridge = CreateBridge("pad-combine", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": {
                "from": ["@x", "@y"],
                "mode": "combine",
                "op": "difference",
                "inputRange": [-1000, 1000],
                "outputRange": [-350, 350]
              },
              "ty": {
                "from": ["@x", "@y"],
                "mode": "combine",
                "op": "sum",
                "scale": 0.5
              }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(x: 100, y: 40), 1, output);
        bridge.Tick(1, output);
        var report = SmproReport(output);
        // difference = 60 -> normalized 0.06 of the output span -> 21; sum = 140 * 0.5 = 70.
        Assert.Equal(21, ShortAt(report, 1));
        Assert.Equal(70, ShortAt(report, 3));
    }

    [Fact]
    public void Follow_Limits_Rate_Of_Change()
    {
        var bridge = CreateBridge("pad-follow", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": {
                "from": "@x",
                "inputRange": [-1000, 1000],
                "outputRange": [-1000, 1000],
                "mode": "follow",
                "maxRate": 500
              }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(x: 1000), 0, output);
        bridge.Tick(100, output);
        Assert.Equal(50, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(200, output);
        Assert.Equal(100, ShortAt(SmproReport(output), 1));
    }

    [Fact]
    public void Spring_Follows_Input_And_Returns_To_Center_When_Released()
    {
        var bridge = CreateBridge("pad-spring", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": {
                "from": "@x",
                "scale": 1,
                "mode": "spring",
                "decayMs": 100,
                "releaseTimeoutMs": 50
              }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(x: 500), 0, output);
        bridge.Tick(40, output);
        Assert.Equal(165, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.SourceReport(PadReport(x: 500), 40, output);
        bridge.Tick(80, output);
        Assert.Equal(275, ShortAt(SmproReport(output), 1));
        output.Clear();

        // No reports for 60 ms > releaseTimeoutMs: the axis springs back toward zero.
        bridge.Tick(100, output);
        Assert.Equal(225, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(1000, output);
        Assert.Equal(0, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(2000, output);
        Assert.Null(LastReport(output, 1));
    }

    [Fact]
    public void Step_Quantizes_Output()
    {
        var bridge = CreateBridge("pad-step", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": {
                "from": "@x",
                "inputRange": [-1000, 1000],
                "outputRange": [-300, 300],
                "mode": "step",
                "step": 50
              }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(x: 520), 1, output);
        bridge.Tick(1, output);
        // 0.52 * 300 = 156 -> nearest multiple of 50 = 150.
        Assert.Equal(150, ShortAt(SmproReport(output), 1));
    }

    [Fact]
    public void Jog_Emits_Step_Pulses_While_Held()
    {
        var bridge = CreateBridge("pad-jog", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": { "from": "@x", "mode": "jog", "step": 25, "repeatMs": 100 }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(PadReport(x: 1), 0, output);
        bridge.Tick(50, output);
        Assert.Equal(25, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(150, output);
        Assert.Equal(50, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(250, output);
        Assert.Equal(75, ShortAt(SmproReport(output), 1));
    }

    [Fact]
    public void Accumulate_Integrates_Relative_Source_And_Decays()
    {
        var bridge = CreateBridge("mouse-accumulate", "generic-mouse", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": { "from": "@x", "mode": "accumulate", "scale": 2, "decayMs": 100 }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport([0x00, 10, 0, 0], 0, output);
        bridge.Tick(16, output);
        Assert.Equal(20, ShortAt(SmproReport(output), 1));
        output.Clear();
        bridge.Tick(116, output);
        Assert.Equal(7, ShortAt(SmproReport(output), 1));
    }

    [Fact]
    public void Validation_Rejects_Conflicting_Scale_And_Ranges()
    {
        using var t = WithPad().Add(
            "profiles/bad-scale.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-scale",
              "from": "test-pad",
              "to": "mouse-keyboard",
              "mode": "remap",
              "variables": {
                "x": { "from": "@x", "scale": 1, "inputRange": [-100, 100], "outputRange": [-100, 100] },
                "y": { "from": "@y", "outputRange": [-100, 100] }
              },
              "buttons": {
                "bad_switch": { "from": "@accel", "mode": "switch", "on": 10, "off": 20, "to": "space" },
                "bad_level": { "from": "@accel", "mode": "level", "to": "ctrl" }
              }
            }
            """);
        var report = t.Validate();
        var problems = report.Problems.Where(p => p.File == "profiles/bad-scale.json").ToList();
        Assert.Contains(problems, p => p.Where == "variables.x" && p.Message.Contains("use either 'scale' or 'inputRange'"));
        Assert.Contains(problems, p => p.Where == "variables.y" && p.Message.Contains("outputRange requires inputRange"));
        Assert.Contains(problems, p => p.Where == "buttons.bad_switch" && p.Message.Contains("'off'"));
        Assert.Contains(problems, p => p.Where == "buttons.bad_level" && p.Message.Contains("requires 'in', 'min' or 'max'"));
    }

    [Fact]
    public void Validation_Rejects_Unknown_Mode_And_Combine_Without_Two_Sources()
    {
        using var t = WithPad().Add(
            "profiles/bad-modes.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-modes",
              "from": "test-pad",
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "variables": {
                "tx": { "from": "@x", "mode": "warp" },
                "ty": { "from": "@y", "mode": "combine" },
                "rx": { "from": ["@x", "@y"], "mode": "combine", "op": "xor" },
                "rz": { "from": "@x", "mode": "jog" }
              },
              "buttons": {
                "bad_mode": { "from": "@accel", "mode": "latch", "to": "fit" }
              }
            }
            """);
        var report = t.Validate();
        var problems = report.Problems.Where(p => p.File == "profiles/bad-modes.json").ToList();
        Assert.Contains(problems, p => p.Where == "variables.tx.mode" && p.Message.Contains("expected absolute"));
        Assert.Contains(problems, p => p.Where == "variables.ty" && p.Message.Contains("at least two source variables"));
        Assert.Contains(problems, p => p.Where == "variables.rx.op" && p.Message.Contains("expected sum"));
        Assert.Contains(problems, p => p.Where == "variables.rz" && p.Message.Contains("requires 'step' > 0"));
        Assert.Contains(problems, p => p.Where == "buttons.bad_mode.mode" && p.Message.Contains("unknown button mode 'latch'"));
    }

    [Fact]
    public void Pins_From_Raw_Variables_Work_In_Axes_And_Buttons()
    {
        using var t = WithPad().Add("profiles/pad-pins.json", """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "pad-pins",
              "from": "test-pad",
              "to": "mouse-keyboard",
              "mode": "remap",
              "pins": {
                "hat_x": {
                  "from": "@hat",
                  "map": { "2": 1, "3": 1, "4": 1, "6": -1, "7": -1, "8": -1 },
                  "default": 0,
                  "type": "float"
                },
                "hat_up": { "from": "@hat", "in": [1, 2, 8], "type": "bool" },
                "scaled": {
                  "from": "@x",
                  "inputRange": [-1000, 1000],
                  "outputRange": [-1, 1],
                  "type": "float"
                }
              },
              "variables": {
                "x": { "from": "@hat_x", "scale": 600, "mode": "velocity" },
                "y": { "from": "@scaled", "scale": 1000, "mode": "velocity" }
              },
              "buttons": {
                "pin_up": { "from": "@hat_up", "to": "space" },
                "pin_left": { "from": "@hat_x", "in": [-1], "to": "mouse_left" }
              }
            }
            """);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var resolved = ProfileResolver.Resolve(catalog, "pad-pins");
        Assert.Equal(3, resolved.Pins.Count);
        Assert.Equal(RuleValueType.Float, resolved.Pins.Single(p => p.Name == "hat_x").Type);
        Assert.Equal(RuleValueType.Bool, resolved.Pins.Single(p => p.Name == "hat_up").Type);
        Assert.Equal("hat_x", resolved.Axes.Single(a => a.To == "x").From);
        Assert.Equal("scaled", resolved.Axes.Single(a => a.To == "y").From);

        var bridge = new Bridge(resolved);
        bridge.Attach();
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // hat = right (2): hat_x = 1, hat_up = true; x = 500 -> scaled = 0.5.
        bridge.SourceReport(PadReport(x: 500, hat: 2), 0, output);
        bridge.Tick(100, output);
        var mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        // x = 600 * 0.1 = 60; y = 0.5 * 1000 * 0.1 = 50; pin_left is false.
        Assert.Equal(new byte[] { 0x01, 0x00, 60, 50, 0 }, mouse);
        var keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Equal(new byte[] { 0x02, 0, 0, 0x2C, 0, 0, 0, 0, 0 }, keyboard);
        output.Clear();

        // hat = left (6): hat_x = -1, hat_up = false, scaled = 0 -> pin_left -> mouse_left, no key.
        bridge.SourceReport(PadReport(x: 0, hat: 6), 100, output);
        bridge.Tick(200, output);
        mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(new byte[] { 0x01, 0x01, 0xC4, 0, 0 }, mouse);
        keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Equal(0, keyboard[3]);
    }

    [Fact]
    public void Multi_Source_Pins_Use_Role_Prefixes()
    {
        using var t = WithPad().Add("profiles/pad-role-pins.json", """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "pad-role-pins",
              "from": { "pad": "test-pad" },
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "pins": {
                "pad:hat_x": {
                  "from": "pad:hat",
                  "map": { "2": 1, "4": 1, "6": -1, "8": -1 },
                  "default": 0,
                  "type": "float"
                },
                "pad:hat_up": { "from": "pad:hat", "in": [1, 2, 8], "type": "bool" },
                "pad:btn_pin": { "from": "pad:btn1", "type": "bool" }
              },
              "variables": {
                "tx": { "from": "pad:hat_x", "scale": 350 },
                "ty": { "from": "pad:btn_pin", "scale": 100 }
              },
              "buttons": {
                "pad:fit": { "from": "@pad:hat_up", "to": "fit" }
              }
            }
            """);
        var catalog = t.Load();
        var validation = ProfileValidator.Validate(catalog);
        Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
        var resolved = ProfileResolver.Resolve(catalog, "pad-role-pins");
        Assert.Equal(["pad:hat_x", "pad:hat_up", "pad:btn_pin"], resolved.Pins.Select(p => p.Name));
        Assert.Equal("pad:hat_x", resolved.Axes.Single(a => a.To == "tx").From);
        Assert.Equal("pad:btn_pin", resolved.Axes.Single(a => a.To == "ty").From);

        var bridge = new Bridge(resolved);
        bridge.Attach();
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport("pad", PadReport(hat: 2, buttons: 0x01), 1, output);
        bridge.Tick(1, output);
        var axes = LastReport(output, 1);
        Assert.NotNull(axes);
        Assert.Equal(350, ShortAt(axes, 1));
        Assert.Equal(100, ShortAt(axes, 3));
        var buttons = LastReport(output, 3);
        Assert.NotNull(buttons);
        // fit = bit 1 of the 32-bit buttons report.
        Assert.Equal(new byte[] { 0x03, 0x02, 0x00, 0x00, 0x00 }, buttons);
    }

    [Fact]
    public void Output_Type_Controls_Axis_Output()
    {
        var bridge = CreateBridge("pad-output-type", "test-pad", "spacemouse-pro-wireless", "remap", """
            "variables": {
              "tx": {
                "from": "@x",
                "inputRange": [-1000, 1000],
                "outputRange": [-100, 100],
                "type": "uint"
              },
              "ty": { "from": "@x", "type": "bool" },
              "tz": { "from": "@x", "type": "int", "scale": 0.5 }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // x = -500: tx would be -50, uint clamps to 0; ty bool -> 1; tz int -> -250.
        bridge.SourceReport(PadReport(x: -500), 1, output);
        bridge.Tick(1, output);
        var report = SmproReport(output);
        Assert.Equal(0, ShortAt(report, 1));
        Assert.Equal(1, ShortAt(report, 3));
        Assert.Equal(-250, ShortAt(report, 5));
        output.Clear();

        // x = 500: tx = 50; bool stays 1; tz = 250.
        bridge.SourceReport(PadReport(x: 500), 10, output);
        bridge.Tick(10, output);
        report = SmproReport(output);
        Assert.Equal(50, ShortAt(report, 1));
        Assert.Equal(1, ShortAt(report, 3));
        Assert.Equal(250, ShortAt(report, 5));
        output.Clear();

        // x = 0: tx = 0; bool -> 0; tz = 0.
        bridge.SourceReport(PadReport(x: 0), 20, output);
        bridge.Tick(20, output);
        report = SmproReport(output);
        Assert.Equal(0, ShortAt(report, 1));
        Assert.Equal(0, ShortAt(report, 3));
        Assert.Equal(0, ShortAt(report, 5));
    }

    [Fact]
    public void Validation_Rejects_Invalid_Pins_And_Output_Types()
    {
        using var t = WithPad().Add("profiles/bad-pins.json", """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-pins",
              "from": "test-pad",
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "pins": {
                "x": { "from": "@x", "scale": 1 },
                "numeric": { "from": "@x", "scale": 1, "inputRange": [-10, 10], "outputRange": [-1, 1] },
                "cond": { "from": "@hat", "in": [1], "scale": 2 },
                "from_pin": { "from": "@numeric" },
                "bad_type": { "from": "@y", "type": "complex" },
                "out_only": { "from": "@y", "outputRange": [-1, 1] }
              },
              "variables": {
                "tx": { "from": "@x", "type": "complex" }
              }
            }
            """);
        var report = t.Validate();
        var problems = report.Problems.Where(p => p.File == "profiles/bad-pins.json").ToList();
        Assert.Contains(problems, p => p.Where == "pins.x" && p.Message.Contains("collides with source variable 'x'"));
        Assert.Contains(problems, p => p.Where == "pins.numeric.scale" && p.Message.Contains("use either 'scale' or 'inputRange'"));
        Assert.Contains(problems, p => p.Where == "pins.cond" && p.Message.Contains("cannot be combined with numeric modifiers"));
        Assert.Contains(problems, p => p.Where == "pins.from_pin.from" && p.Message.Contains("has no raw variable 'numeric'"));
        Assert.Contains(problems, p => p.Where == "pins.bad_type.type" && p.Message.Contains("expected float, int, uint or bool"));
        Assert.Contains(problems, p => p.Where == "pins.out_only.outputRange" && p.Message.Contains("outputRange requires inputRange"));
        Assert.Contains(problems, p => p.Where == "variables.tx.type" && p.Message.Contains("expected float, int, uint or bool"));
    }

    [Fact]
    public void Source_Buttons_Can_Be_Referenced_From_Axes_Pins_And_Buttons()
    {
        var bridge = CreateBridge("pad-crossref", "test-pad", "mouse-keyboard", "remap", """
            "pins": {
              "btn_pin": { "from": "@btn1", "type": "bool" }
            },
            "variables": {
              "x": { "from": "@btn1", "scale": 600, "mode": "velocity" },
              "y": { "from": "@btn_pin", "scale": 300, "mode": "velocity" }
            },
            "buttons": {
              "btn_hold": { "from": "@btn2", "to": "mouse_right" }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // btn1 is both an axis source (x and pin btn_pin -> y) and btn2 is a button source.
        bridge.SourceReport(PadReport(buttons: 0x03), 0, output);
        bridge.Tick(100, output);
        var mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        // mouse_right bit 1; x = 600 * 0.1 = 60; y = 300 * 0.1 = 30.
        Assert.Equal(new byte[] { 0x01, 0x02, 60, 30, 0 }, mouse);
        output.Clear();

        bridge.SourceReport(PadReport(buttons: 0), 100, output);
        bridge.Tick(200, output);
        mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(new byte[] { 0x01, 0x00, 0, 0, 0 }, mouse);
    }

    [Fact]
    public void Source_Keys_Are_Addressable_With_Key_Namespace()
    {
        var bridge = CreateBridge("keys-namespace", "generic-keyboard", "mouse-keyboard", "remap", """
            "variables": {
              "x": { "from": "@key:space", "scale": 100, "mode": "velocity" }
            },
            "buttons": {
              "key:w": "up",
              "key:a": "space"
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // Generic keyboard report (id 0): modifiers 0, reserved 0, keys [W=26, A=4], rest 0.
        bridge.SourceReport([0x00, 0x00, 26, 4, 0, 0, 0, 0], 0, output);
        bridge.Tick(100, output);
        var keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Contains((byte)82, keyboard); // key:w -> up usage 82
        Assert.Contains((byte)44, keyboard); // key:a -> space usage 44
        output.Clear();

        // Space held as a numeric source drives mouse x at 100 px/s -> 10 px in 100 ms.
        bridge.SourceReport([0x00, 0x00, 44, 0, 0, 0, 0, 0], 100, output);
        bridge.Tick(200, output);
        var mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(10, mouse[2]);
    }

    [Fact]
    public void Remap_LongPress_Modifier_Switches_Primary_To_Long_Target()
    {
        var bridge = CreateBridge("pad-longpress", "test-pad", "mouse-keyboard", "remap", """
            "variables": {},
            "buttons": {
              "btn1": { "to": "space", "longPress": { "to": "esc", "ms": 100 } },
              "btn2": { "to": "mouse_left", "longPress": "mouse_right" }
            }
            """);
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // Press: primary space is active immediately.
        bridge.SourceReport(PadReport(buttons: 0x01), 0, output);
        bridge.Tick(0, output);
        var keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Equal(new byte[] { 0x02, 0, 0, 0x2C, 0, 0, 0, 0, 0 }, keyboard);
        output.Clear();

        // Before the 100 ms threshold nothing changes.
        bridge.Tick(50, output);
        Assert.Null(LastReport(output, 2));
        output.Clear();

        // Held past 100 ms: primary removed, long target esc active.
        bridge.Tick(100, output);
        keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Equal(new byte[] { 0x02, 0, 0, 0x29, 0, 0, 0, 0, 0 }, keyboard);
        output.Clear();

        // Still held: nothing changes.
        bridge.Tick(150, output);
        Assert.Null(LastReport(output, 2));
        output.Clear();

        // Release clears the long target.
        bridge.SourceReport(PadReport(buttons: 0), 160, output);
        bridge.Tick(160, output);
        keyboard = LastReport(output, 2);
        Assert.NotNull(keyboard);
        Assert.Equal(0, keyboard[3]);
        output.Clear();

        // Short press does not trigger the long target.
        bridge.SourceReport(PadReport(buttons: 0x01), 200, output);
        bridge.Tick(220, output);
        Assert.Equal(0x2C, LastReport(output, 2)![3]);
        output.Clear();
        bridge.SourceReport(PadReport(buttons: 0), 230, output);
        bridge.Tick(230, output);
        Assert.Equal(0, LastReport(output, 2)![3]);
        output.Clear();

        // Target button alternate: mouse_left (bit 0) then mouse_right (bit 1) using timing.longPressMs (500).
        bridge.SourceReport(PadReport(buttons: 0x02), 300, output);
        bridge.Tick(400, output);
        var mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(0x01, mouse[1]);
        output.Clear();
        bridge.Tick(900, output);
        mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(0x02, mouse[1]);
        output.Clear();
        bridge.SourceReport(PadReport(buttons: 0), 910, output);
        bridge.Tick(910, output);
        mouse = LastReport(output, 1);
        Assert.NotNull(mouse);
        Assert.Equal(0x00, mouse[1]);
    }

    [Fact]
    public void Cross_Reference_Validation_Rejects_Name_Collisions()
    {
        using var t = WithPad()
            .Add("devices/bad-collision.json", """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "bad-collision",
                  "source": { "transport": "hid", "any": true },
                  "reports": [
                    { "id": 0, "kind": "variables", "variables": [
                      { "name": "x", "offset": 0, "type": "int8" },
                      { "name": "btn1", "offset": 1, "type": "uint8" }
                    ] },
                    { "id": 0, "kind": "buttons", "offset": 2, "type": "uint8",
                      "buttons": { "btn1": 0 } }
                  ]
                }
                """)
            .Add("profiles/bad-crossref.json", """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "bad-crossref",
                  "from": "test-pad",
                  "to": "spacemouse-pro-wireless",
                  "mode": "remap",
                  "pins": {
                    "btn1": { "from": "@btn2" }
                  },
                  "variables": {
                    "tx": { "from": "@btn1", "scale": 1 }
                  }
                }
                """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/bad-collision.json" && p.Message.Contains("already used by a variable"));
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-crossref.json" && p.Where == "pins.btn1" &&
            p.Message.Contains("collides with source button 'btn1'"));
    }
}
