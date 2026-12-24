using System.Text.Json;
using HidShaper.Core.Profiles;
using HidShaper.Core.Storage;
using Xunit;

namespace HidShaper.Core.Tests;

public class SettingsTests
{
    private static readonly ProfileCatalog Catalog = TestProfiles.All;

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void Repo_Profiles_Declare_Settings_With_Defaults_In_Ui_Units()
    {
        var profile = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise");
        Assert.Equal(7, profile.Settings.Count);

        var brightness = profile.Settings.Single(s => s.Definition.Id == "brightness");
        Assert.Equal(32 / 0.63, brightness.DefaultValue.GetDouble(), 3);
        Assert.True(brightness.Definition.Override);
        Assert.Equal(0.63, brightness.Definition.Scale);

        // backlight_off raw default 0 -> inverted UI "Backlight" is on.
        var backlight = profile.Settings.Single(s => s.Definition.Id == "display-backlight");
        Assert.True(backlight.DefaultValue.GetBoolean());

        var led = profile.Settings.Single(s => s.Definition.Id == "led-ring");
        Assert.Equal("output:mask", led.Definition.Binding);
        Assert.Equal(15, led.Definition.OnValue);
        Assert.False(led.DefaultValue.GetBoolean());

        var pointer = ProfileResolver.Resolve(Catalog, "spacepilot-to-mouse-keyboard");
        Assert.Equal(6, pointer.Settings.Count);
        Assert.All(pointer.Axes, a => Assert.Equal(AxisMode.Velocity, a.Mode));
        var invertY = pointer.Settings.Single(s => s.Definition.Id == "pointer-invert-y");
        Assert.Equal(pointer.Axes.Single(a => a.To == "y").Invert, invertY.DefaultValue.GetBoolean());
    }

    [Fact]
    public void Resolver_Applies_Scoped_Overrides_To_Mapping_And_Source_Device()
    {
        var overrides = new Dictionary<string, JsonElement>
        {
            ["long-press-ms"] = Json(700.0),
            ["report-interval-ms"] = Json(4.0),
            ["brightness"] = Json(100.0),
            ["display-invert"] = Json(true),
            ["display-backlight"] = Json(false),
        };
        var profile = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise", overrides);

        Assert.Equal(700, profile.Timing.LongPressMs);
        Assert.Equal(4, profile.Timing.ReportIntervalMs);

        var fields = profile.From.Features!.Set["brightness"].Fields!;
        Assert.Equal(63, fields.Single(f => f.Name == "value").Default);
        var display = profile.From.Features.Set["display"].Fields!;
        Assert.Equal(1, display.Single(f => f.Name == "invert").Default);
        Assert.Equal(1, display.Single(f => f.Name == "backlight_off").Default);
        Assert.Equal(0, display.Single(f => f.Name == "clock").Default);
    }

    [Fact]
    public void Resolver_Applies_Velocity_Setting_Overrides()
    {
        var overrides = new Dictionary<string, JsonElement>
        {
            ["pointer-speed"] = Json(1500.0),
            ["pointer-deadzone"] = Json(0.2),
            ["pointer-exponent"] = Json(2.0),
            ["wheel-speed"] = Json(600.0),
        };
        var profile = ProfileResolver.Resolve(Catalog, "spacepilot-to-mouse-keyboard", overrides);
        var x = profile.Axes.Single(a => a.To == "x");
        var y = profile.Axes.Single(a => a.To == "y");
        var wheel = profile.Axes.Single(a => a.To == "wheel");
        Assert.Equal(-1500, x.OutputMin);
        Assert.Equal(1500, x.OutputMax);
        Assert.Equal(-1500, y.OutputMin);
        Assert.Equal(1500, y.OutputMax);
        Assert.Equal(0.2, x.Deadzone);
        Assert.Equal(2.0, x.Exponent);
        Assert.Equal(-600, wheel.OutputMin);
        Assert.Equal(600, wheel.OutputMax);
        Assert.Equal(0.1, wheel.Deadzone);
    }

    [Fact]
    public void SettingsStore_RoundTrips_Raw_Values_And_Overrides()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hidshaper-settings-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "settings.json");
        try
        {
            var baseline = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise");
            var store = SettingsStore.Load(path);
            store.SetValue("spacepilot-to-spacemouse-enterprise", "brightness", Json(63.0));
            store.SetOverride("spacepilot-to-spacemouse-enterprise", "brightness", true);
            store.SetValue("spacepilot-to-spacemouse-enterprise", "long-press-ms", Json(700.0));
            store.SetOverride("spacepilot-to-spacemouse-enterprise", "led-ring", true);
            store.SelectedProfile = "spacepilot-to-spacemouse-enterprise";
            store.SelectedSource = @"\\?\hid#vid_046d&pid_c625#test";
            store.Save();

            var reloaded = SettingsStore.Load(path);
            Assert.Equal("spacepilot-to-spacemouse-enterprise", reloaded.SelectedProfile);
            Assert.Equal(@"\\?\hid#vid_046d&pid_c625#test", reloaded.SelectedSource);
            var effective = reloaded.EffectiveValues(baseline);
            Assert.Equal(100.0, effective["brightness"].GetDouble(), 3);
            Assert.Equal(700.0, effective["long-press-ms"].GetDouble());
            Assert.False(effective.ContainsKey("display-invert")); // override not enabled
            Assert.False(effective.ContainsKey("led-ring")); // binding is not a JSON override

            reloaded.SetOverride("spacepilot-to-spacemouse-enterprise", "display-invert", true);
            var withDisplay = reloaded.EffectiveValues(baseline);
            Assert.False(withDisplay["display-invert"].GetBoolean()); // default raw 0 -> UI false

            var resolved = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise", effective);
            Assert.Equal(700, resolved.Timing.LongPressMs);
            Assert.Equal(63, resolved.From.Features!.Set["brightness"].Fields!.Single(f => f.Name == "value").Default);

            reloaded.ResetProfile("spacepilot-to-spacemouse-enterprise");
            Assert.Equal("spacepilot-to-spacemouse-enterprise", reloaded.SelectedProfile);
            var afterReset = reloaded.EffectiveValues(baseline);
            // Settings without an "override" switch always override, falling back to their JSON default.
            Assert.Equal(500.0, afterReset["long-press-ms"].GetDouble());
            Assert.Equal(8.0, afterReset["report-interval-ms"].GetDouble());
            Assert.False(afterReset.ContainsKey("brightness"));
            Assert.False(afterReset.ContainsKey("display-invert"));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SettingsStore_Merges_Override_Default_Value_Without_Stored_Value()
    {
        var baseline = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise");
        var path = Path.Combine(Path.GetTempPath(), "hidshaper-missing-" + Guid.NewGuid().ToString("N") + ".json");
        var store = SettingsStore.Load(path);
        store.SetOverride("spacepilot-to-spacemouse-enterprise", "display-backlight", true);
        var effective = store.EffectiveValues(baseline);
        Assert.True(effective["display-backlight"].GetBoolean());
    }

    [Fact]
    public void Validation_Rejects_Bad_Settings_Declarations()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-settings.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-settings",
              "from": "spacepilot",
              "to": "spacemouse-enterprise",
              "mode": "auto",
              "variables": "same",
              "timing": { "longPressMs": 500 },
              "settings": [
                {
                  "id": "bad-path",
                  "label": "Missing field",
                  "type": "checkbox",
                  "targets": ["from:features.set.display.fields.nope.default"]
                },
                {
                  "id": "no-range",
                  "label": "No bounds",
                  "type": "range",
                  "targets": ["timing.longPressMs"]
                },
                {
                  "id": "bad-inverted",
                  "label": "Inverted range",
                  "type": "range",
                  "inverted": true,
                  "targets": ["timing.longPressMs"],
                  "min": 1,
                  "max": 10
                }
              ]
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-settings.json" && p.Where == "settings[0].targets[0]" && p.Message.Contains("no array element"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-settings.json" && p.Where == "settings[1]" && p.Message.Contains("min"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-settings.json" && p.Where == "settings[2].inverted");
    }

    [Fact]
    public void Validation_Rejects_Invalid_Velocity_Axes()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-velocity.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-velocity",
              "from": "spacepilot",
              "to": "mouse-keyboard",
              "mode": "remap",
              "variables": {
                "x": { "from": "tx", "mode": "velocity" },
                "y": { "from": "ty", "mode": "velocity", "inputRange": [-500, 500], "outputRange": [-500, 500], "deadzone": 0.99 },
                "wheel": { "from": "rz", "mode": "velocity", "scale": 100 }
              }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-velocity.json" && p.Where == "variables.x" && p.Message.Contains("scale"));
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-velocity.json" && p.Where == "variables.y.deadzone");
    }
}
