using HidShaper.Core.Profiles;
using Xunit;

namespace HidShaper.Core.Tests;

public class ModulesTests
{
    private const string SettingsId = "settings";
    private const string LcdId = "spacepilot-lcd";
    private static readonly ProfileCatalog Catalog = TestProfiles.All;

    private static readonly IReadOnlyList<ProfileModuleDefinition> Modules =
    [
        new(SettingsId, "Settings", SupportsSource: false, Validate: (context, err) =>
        {
            if (context.Selection.Options.Additional is { Count: > 0 } extra)
                err(context.Where, $"unknown option(s) for module '{context.Definition.Id}': {string.Join(", ", extra.Keys)}");
            if ((context.Entry.Document.Settings ?? []).Length == 0)
                err(context.Where, $"module '{context.Definition.Id}' requires a non-empty 'settings' array");
        }),
        new(LcdId, "LCD", SupportsSource: true, Validate: (context, err) =>
        {
            if (context.Selection.Options.Additional is { Count: > 0 } extra)
                err(context.Where, $"unknown option(s) for module '{context.Definition.Id}': {string.Join(", ", extra.Keys)}");
            if (context.Role is { } role && role.Document.Lcd is null)
                err($"{context.Where}.source", $"source device '{role.Entry.Id}' has no 'lcd' block");
        }),
    ];

    [Fact]
    public void Repo_Profiles_Resolve_Declared_Modules_In_Declaration_Order()
    {
        var profile = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise", null, Modules);
        Assert.Equal([SettingsId, LcdId], profile.Modules.Select(m => m.Id));
        Assert.Equal("Settings", profile.Modules[0].Label);
        Assert.Equal("LCD", profile.Modules[1].Label);
        Assert.Equal("", profile.Modules[1].Role);
        Assert.Null(profile.Modules[1].Options);

        var pointer = ProfileResolver.Resolve(Catalog, "spacepilot-to-mouse-keyboard", null, Modules);
        Assert.Contains(pointer.Modules, m => m.Id == SettingsId);
        Assert.Contains(pointer.Modules, m => m.Id == LcdId);

        Assert.Empty(ProfileResolver.Resolve(Catalog, "mouse-keyboard-to-spacemouse-pro-wireless", null, Modules).Modules);
        Assert.Empty(ProfileResolver.Resolve(Catalog, "any-hid-monitor", null, Modules).Modules);
    }

    [Fact]
    public void Module_Tab_Order_Follows_Profile_Declaration_Order()
    {
        using var t = new TempProfiles().Add(
            "profiles/reversed-modules.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "reversed-modules",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "remap",
              "variables": "same",
              "settings": [
                {
                  "id": "report-interval-ms",
                  "label": "Report interval",
                  "type": "number",
                  "targets": ["timing.reportIntervalMs"],
                  "min": 1,
                  "max": 50
                }
              ],
              "modules": {
                "spacepilot-lcd": true,
                "settings": true
              },
              "timing": { "reportIntervalMs": 8 }
            }
            """);
        var profile = ProfileResolver.Resolve(t.Load(), "reversed-modules", null, Modules);
        Assert.Equal([LcdId, SettingsId], profile.Modules.Select(m => m.Id));
    }

    [Fact]
    public void Module_Options_Override_Label_And_Disabled_Modules_Are_Skipped()
    {
        using var t = new TempProfiles().Add(
            "profiles/custom-modules.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "custom-modules",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "remap",
              "variables": "same",
              "settings": [
                {
                  "id": "report-interval-ms",
                  "label": "Report interval",
                  "type": "number",
                  "targets": ["timing.reportIntervalMs"],
                  "min": 1,
                  "max": 50
                }
              ],
              "modules": {
                "settings": false,
                "spacepilot-lcd": { "label": "Screen", "source": "from" }
              },
              "timing": { "reportIntervalMs": 8 }
            }
            """);
        var profile = ProfileResolver.Resolve(t.Load(), "custom-modules", null, Modules);
        var module = Assert.Single(profile.Modules);
        Assert.Equal(LcdId, module.Id);
        Assert.Equal("Screen", module.Label);
        Assert.Equal("", module.Role);
        Assert.Null(module.Options);
    }

    [Fact]
    public void Validation_Rejects_Unknown_Modules_And_Invalid_Lcd_Sources()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-modules.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-modules",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "remap",
              "variables": "same",
              "modules": {
                "lcd": true,
                "settings": true,
                "spacepilot-lcd": { "source": "missing" }
              }
            }
            """).Add(
            "profiles/no-lcd-module.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "no-lcd-module",
              "from": "generic-keyboard",
              "to": "spacemouse-pro-wireless",
              "mode": "remap",
              "modules": { "spacepilot-lcd": true }
            }
            """);
        var report = t.Validate(Modules);
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-modules.json" && p.Where == "modules.lcd" && p.Message.Contains("unknown module"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-modules.json" && p.Where == "modules.settings" && p.Message.Contains("non-empty 'settings'"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-modules.json" && p.Where == "modules.spacepilot-lcd.source" && p.Message.Contains("unknown source role"));
        Assert.Contains(report.Problems, p => p.File == "profiles/no-lcd-module.json" && p.Where == "modules.spacepilot-lcd.source" && p.Message.Contains("no 'lcd' block"));
    }

    [Fact]
    public void Module_Custom_Options_Are_Resolved_As_Raw_Json()
    {
        var definitions = Modules
            .Append(new ProfileModuleDefinition("custom-tab", "Custom", SupportsSource: false))
            .ToList();
        using var t = new TempProfiles().Add(
            "profiles/custom-options.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "custom-options",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "remap",
              "variables": "same",
              "modules": {
                "custom-tab": { "label": "Tools", "speed": 42, "nested": { "enabled": true } }
              }
            }
            """);
        var catalog = t.Load();
        Assert.DoesNotContain(catalog.Problems, p => p.File == "profiles/custom-options.json");

        var profile = ProfileResolver.Resolve(catalog, "custom-options", null, definitions);
        var module = Assert.Single(profile.Modules);
        Assert.Equal("Tools", module.Label);
        Assert.NotNull(module.Options);
        Assert.Equal(42, module.Options!.Value.GetProperty("speed").GetInt32());
        Assert.True(module.Options.Value.GetProperty("nested").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void Module_Validates_Its_Own_Options()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-module-option.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-module-option",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "remap",
              "variables": "same",
              "modules": { "spacepilot-lcd": { "bogus": true } }
            }
            """);
        var catalog = t.Load();
        Assert.DoesNotContain(catalog.Problems, p => p.File == "profiles/bad-module-option.json");

        var report = ProfileValidator.Validate(catalog, Modules);
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-module-option.json" &&
            p.Where == "modules.spacepilot-lcd" &&
            p.Message.Contains("unknown option(s)"));
    }
}
