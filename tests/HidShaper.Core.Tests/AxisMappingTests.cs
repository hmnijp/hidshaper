using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class AxisMappingTests
{
    private static byte[] Report1(short tx, short ty, short tz) =>
        [0x01, (byte)tx, (byte)(tx >> 8), (byte)ty, (byte)(ty >> 8), (byte)tz, (byte)(tz >> 8)];

    [Fact]
    public void Omitted_Target_Axes_Are_Allowed_And_Stay_Zero()
    {
        using var t = new TempProfiles().Add(
            "profiles/only-x.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "only-x",
              "from": "spacepilot",
              "to": "mouse-keyboard",
              "mode": "remap",
              "variables": {
                "x": { "from": "tx", "inputRange": [-500, 500], "outputRange": [-1000, 1000], "mode": "velocity" }
              }
            }
            """);
        var catalog = t.Load();
        var report = ProfileValidator.Validate(catalog);
        Assert.False(report.HasErrors, string.Join(Environment.NewLine, report.Problems));

        var profile = ProfileResolver.Resolve(catalog, "only-x");
        var rule = Assert.Single(profile.Axes);
        Assert.Equal("x", rule.To);

        var bridge = new Bridge(profile);
        bridge.Attach();
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // Full deflection on both tx and ty: only x moves, y and wheel remain zero.
        bridge.SourceReport(Report1(500, 500, 0), 0, output);
        bridge.Tick(100, output);
        var moved = Assert.Single(output.Reports);
        Assert.Equal(new byte[] { 0x01, 0, 100, 0, 0 }, moved);
    }

    [Fact]
    public void Off_Axis_Mode_Disables_The_Axis_Without_A_Source()
    {
        using var t = new TempProfiles().Add(
            "profiles/off-axes.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "off-axes",
              "from": "spacepilot",
              "to": "mouse-keyboard",
              "mode": "remap",
              "variables": {
                "x": { "from": "tx", "inputRange": [-500, 500], "outputRange": [-1000, 1000], "mode": "velocity" },
                "y": { "mode": "off" },
                "wheel": { "mode": "off" }
              }
            }
            """);
        var catalog = t.Load();
        var problems = ProfileValidator.Validate(catalog);
        Assert.False(problems.HasErrors, string.Join(Environment.NewLine, problems.Problems));

        var profile = ProfileResolver.Resolve(catalog, "off-axes");
        var rule = Assert.Single(profile.Axes);
        Assert.Equal("x", rule.To);

        var bridge = new Bridge(profile);
        bridge.Attach();
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(Report1(500, 0, 500), 0, output);
        bridge.Tick(100, output);
        var moved = Assert.Single(output.Reports);
        Assert.Equal(new byte[] { 0x01, 0, 100, 0, 0 }, moved);
    }
}
