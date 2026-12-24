using HidShaper.Core.Profiles;
using Xunit;

namespace HidShaper.Core.Tests;

public class ValidationTests
{
    [Fact]
    public void Unknown_Source_Button()
    {
        using var t = new TempProfiles().Replace("profiles/spacepilot-to-spacemouse-pro-wireless.json", "\"1\": \"1\",", "\"bogus\": \"1\",");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/spacepilot-to-spacemouse-pro-wireless.json" && p.Where == "buttons.bogus" && p.Message.Contains("has no button 'bogus'"));
    }

    [Fact]
    public void Unknown_Target_Button()
    {
        using var t = new TempProfiles().Replace("profiles/spacepilot-to-spacemouse-pro-wireless.json", "\"1\": \"1\",", "\"1\": \"bogus\",");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.Where == "buttons.1" && p.Message.Contains("has no button, key or key code 'bogus'"));
    }

    [Fact]
    public void Duplicate_Target_Button()
    {
        using var t = new TempProfiles().Replace("profiles/spacepilot-to-spacemouse-pro-wireless.json", "\"2\": \"2\",", "\"2\": \"1\",");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.Where == "buttons.2" && p.Message.Contains("already mapped from '1'"));
    }

    [Fact]
    public void Device_Without_Source_Cannot_Be_Source()
    {
        using var t = new TempProfiles().Replace("profiles/spacepilot-to-spacemouse-pro-wireless.json", "\"from\": \"spacepilot\"", "\"from\": \"spacemouse-pro-wireless\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.Where == "from" && p.Message.Contains("no 'source' block"));
    }

    [Fact]
    public void Invalid_Hex_Is_A_Load_Problem()
    {
        using var t = new TempProfiles().Replace("devices/spacemouse-pro-wireless.json", "\"05 01 09 08 a1 01 a1 00 85 01 16 a2 fe 26 5e 01\"", "\"05 zz 09 08\"");
        var catalog = t.Load();
        Assert.Contains(catalog.Problems, p => p.File == "devices/spacemouse-pro-wireless.json" && p.Message.Contains("not a hex byte sequence"));
        var report = ProfileValidator.Validate(catalog);
        Assert.True(report.HasErrors);
    }

    [Fact]
    public void Unknown_Json_Property_Is_A_Load_Problem()
    {
        using var t = new TempProfiles().Replace(
            "devices/spacemouse-pro-wireless.json",
            "\"label\": \"SpaceMouse Pro Wireless (cabled)\",",
            "\"label\": \"x\",\n  \"lable\": \"y\",");
        var catalog = t.Load();
        Assert.Contains(catalog.Problems, p => p.File == "devices/spacemouse-pro-wireless.json" && p.Message.Contains("lable"));
    }

    [Fact]
    public void Unknown_Field_Type()
    {
        using var t = new TempProfiles().Replace("devices/spacepilot.json", "\"type\": \"int16le\"", "\"type\": \"float\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "reports[0].variables[0].type" && p.Message.Contains("unknown field type 'float'"));
    }

    [Fact]
    public void Legacy_Top_Level_LongPress_Is_Rejected()
    {
        using var t = new TempProfiles().Add(
            "profiles/legacy-lp.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "legacy-lp",
              "from": "spacepilot",
              "to": "spacepilot-pro",
              "buttons": { "top": "top" },
              "longPress": { "top": "bottom" }
            }
            """);
        var catalog = t.Load();
        Assert.Contains(catalog.Problems, p => p.File == "profiles/legacy-lp.json" && p.Message.Contains("longPress"));
        Assert.True(ProfileValidator.Validate(catalog).HasErrors);
    }

    [Fact]
    public void Alternate_LongPress_Is_Valid_In_Remap()
    {
        using var t = new TempProfiles().Add(
            "profiles/alt-lp-remap.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "alt-lp-remap",
              "from": "spacepilot",
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "buttons": { "top": { "to": "top", "longPress": "right" } }
            }
            """);
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p => p.File == "profiles/alt-lp-remap.json");
    }

    [Fact]
    public void KeyId_LongPress_Requires_KeyIds()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-lp.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-lp",
              "from": "spacepilot",
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "buttons": { "top": { "to": "top", "longPress": { "keyId": true } } }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-lp.json" && p.Where == "buttons.top.longPress" &&
            p.Message.Contains("requires a target device with 'keyIds'"));
    }

    [Fact]
    public void LongPress_Modifier_Validation_Rejects_Conflicts()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-lp-conflicts.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-lp-conflicts",
              "from": "spacepilot",
              "to": "spacepilot-pro",
              "mode": "remap",
              "buttons": {
                "1": { "to": "1", "mode": "toggle", "longPress": "2" },
                "top": { "to": "top", "longPress": { "to": "top" } },
                "front": { "to": "front", "longPress": { "to": "top" } },
                "esc": { "to": "esc", "longPress": { "to": "bottom", "ms": 0 } },
                "alt": { "to": "alt", "longPress": { "to": "bottom", "keyId": true } }
              }
            }
            """);
        var report = t.Validate();
        var problems = report.Problems.Where(p => p.File == "profiles/bad-lp-conflicts.json").ToList();
        Assert.Contains(problems, p => p.Where == "buttons.1.longPress" && p.Message.Contains("only supported in level mode"));
        Assert.Contains(problems, p => p.Where == "buttons.top.longPress" && p.Message.Contains("identical to the primary target"));
        Assert.Contains(problems, p => p.Where == "buttons.front.longPress" && p.Message.Contains("already mapped from 'top'"));
        Assert.Contains(problems, p => p.Where == "buttons.esc.longPress.ms" && p.Message.Contains("1..60000"));
        Assert.Contains(problems, p => p.Where == "buttons.alt.longPress" && p.Message.Contains("use either 'to' or 'keyId'"));
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("merge")]
    [InlineData("split")]
    public void Legacy_Modes_Are_Rejected(string mode)
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-legacy.json",
            $$"""
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-legacy",
              "from": "spacepilot",
              "to": "spacemouse-pro-wireless",
              "mode": "{{mode}}"
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-legacy.json" && p.Where == "mode" &&
            p.Message.Contains($"unknown mode '{mode}'"));
    }

    [Fact]
    public void Id_Must_Match_File_Name()
    {
        using var t = new TempProfiles().Add(
            "profiles/wrong-name.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "other-name",
              "from": "spacepilot",
              "to": "spacemouse-pro-wireless"
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/wrong-name.json" && p.Where == "id" && p.Message.Contains("does not match file name"));
    }

    [Fact]
    public void Resolve_Throws_On_Invalid_Profile()
    {
        using var t = new TempProfiles().Replace("profiles/spacepilot-to-spacemouse-pro-wireless.json", "\"1\": \"1\",", "\"1\": \"bogus\",");
        var catalog = t.Load();
        var ex = Assert.Throws<ProfileException>(() => ProfileResolver.Resolve(catalog, "spacepilot-to-spacemouse-pro-wireless"));
        Assert.Contains("is not valid", ex.Message);
        Assert.NotEmpty(ex.Problems);
    }

    [Fact]
    public void Output_Binding_Requires_A_Source_Output_Variable()
    {
        using var t = new TempProfiles().Replace(
            "profiles/spacepilot-to-spacemouse-pro-wireless.json",
            "\"binding\": \"output:mask\"",
            "\"binding\": \"output:bogus\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/spacepilot-to-spacemouse-pro-wireless.json" && p.Where == "settings[4].binding" &&
            p.Message.Contains("has no output variable 'bogus'"));
    }

    [Fact]
    public void Outputs_Require_A_Source_Output_Variable()
    {
        using var t = new TempProfiles().Replace(
            "profiles/spacepilot-to-spacemouse-pro-wireless.json",
            "\"outputs\": { \"mask\": { \"from\": \"mask\" } }",
            "\"outputs\": { \"bogus\": { \"from\": \"mask\" } }");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/spacepilot-to-spacemouse-pro-wireless.json" && p.Where == "outputs.bogus" &&
            p.Message.Contains("has no output variable 'bogus'"));
    }

    [Fact]
    public void Outputs_Require_A_Target_Output_Variable()
    {
        using var t = new TempProfiles().Replace("devices/spacemouse-pro-wireless.json", "\"name\": \"mask\"", "\"name\": \"bogus\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/spacepilot-to-spacemouse-pro-wireless.json" && p.Where == "outputs.mask.from" &&
            p.Message.Contains("target device 'spacemouse-pro-wireless' has no output variable 'mask'"));
    }

    [Fact]
    public void Feature_Mapping_Requires_A_Source_Feature()
    {
        using var t = new TempProfiles().Replace(
            "profiles/spacepilot-to-spacemouse-pro-wireless.json",
            "\"display\": \"display\"",
            "\"bogus\": \"display\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/spacepilot-to-spacemouse-pro-wireless.json" && p.Where == "features.bogus" &&
            p.Message.Contains("source device 'spacepilot' has no set feature 'bogus'"));
    }

    [Fact]
    public void Feature_Default_Must_Fit_Range()
    {
        using var t = new TempProfiles().Replace(
            "devices/spacepilot.json",
            "\"range\": [0, 63], \"default\": 32",
            "\"range\": [0, 63], \"default\": 64");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Message.Contains("default 64 is outside range [0, 63]"));
    }

    [Fact]
    public void Lcd_Display_Validation_Accepts_Color_Format()
    {
        using var t = new TempProfiles().Replace(
            "devices/spacepilot.json",
            "\"pixelFormat\": \"mono1\"",
            "\"pixelFormat\": \"rgb565\"");
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where.StartsWith("lcd.", StringComparison.Ordinal));
    }

    [Fact]
    public void Lcd_Display_Validation_Rejects_Unknown_Format_And_Bad_Timing()
    {
        using var t = new TempProfiles()
            .Replace("devices/spacepilot.json", "\"pixelFormat\": \"mono1\"", "\"pixelFormat\": \"rgb999\"")
            .Replace("devices/spacepilot.json", "\"keepAlivePeriodMs\": 5000", "\"keepAlivePeriodMs\": -1");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.pixelFormat" &&
            p.Message.Contains("unsupported pixel format"));
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.timing.keepAlivePeriodMs");
    }

    [Fact]
    public void Lcd_Display_Validation_Checks_Kind_And_Layout()
    {
        using var t = new TempProfiles()
            .Replace("devices/spacepilot.json", "\"kind\": \"bitmap\"", "\"kind\": \"segment\"")
            .Replace("devices/spacepilot.json", "\"pageHeight\": 8", "\"pageHeight\": 65")
            .Replace("devices/spacepilot.json", "\"bitOrder\": \"lsb-top\"", "\"bitOrder\": \"sideways\"");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.kind" && p.Message.Contains("unsupported display kind"));
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.layout.pageHeight");
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.layout.bitOrder" && p.Message.Contains("unknown bit order"));
    }

    [Fact]
    public void Lcd_Display_Validation_Checks_Size_Range()
    {
        using var t = new TempProfiles()
            .Replace("devices/spacepilot.json", "\"width\": 240", "\"width\": 0")
            .Replace("devices/spacepilot.json", "\"height\": 64", "\"height\": 4097");
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.width");
        Assert.Contains(report.Problems, p =>
            p.File == "devices/spacepilot.json" && p.Where == "lcd.height");
    }
}
