using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class VelocityTests
{
    private static byte[] Report1(short tx, short ty, short tz) =>
        [0x01, (byte)tx, (byte)(tx >> 8), (byte)ty, (byte)(ty >> 8), (byte)tz, (byte)(tz >> 8)];

    private static byte[] Report2(short rx, short ry, short rz) =>
        [0x02, (byte)rx, (byte)(rx >> 8), (byte)ry, (byte)(ry >> 8), (byte)rz, (byte)(rz >> 8)];

    private static Bridge CreateBridge(string profileId)
    {
        var bridge = new Bridge(ProfileResolver.Resolve(TestProfiles.All, profileId));
        bridge.Attach();
        return bridge;
    }

    [Fact]
    public void Deflection_Below_Deadzone_Does_Not_Move()
    {
        var bridge = CreateBridge("spacepilot-to-mouse-keyboard");
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // tx = 30 of 500 = 6% < 8% deadzone.
        bridge.SourceReport(Report1(30, 0, 0), 0, output);
        bridge.Tick(8, output);
        Assert.Empty(output.Reports);
        bridge.Tick(16, output);
        Assert.Empty(output.Reports);
    }

    [Fact]
    public void Partial_Deflection_Uses_Deadzone_Exponent_And_Ramp()
    {
        var bridge = CreateBridge("spacepilot-to-mouse-keyboard");
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        // tx = 250 = 50% deflection; after deadzone: (0.5 - 0.08) / 0.92 = 0.4565;
        // exponent 1.6 -> 0.285; speed 900 -> 256.5 px/s; ramp 100/120 -> 213.8 px/s;
        // over 100 ms -> 21 px.
        bridge.SourceReport(Report1(250, 0, 0), 0, output);
        bridge.Tick(100, output);
        Assert.Equal(new byte[] { 0x01, 0, 21, 0, 0 }, Assert.Single(output.Reports));
    }

    [Fact]
    public void ReleaseTimeout_Stops_Movement_When_Source_Report_Is_Stale()
    {
        using var t = new TempProfiles().Add(
            "profiles/velocity-timeout.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "velocity-timeout",
              "from": "spacepilot",
              "to": "mouse-keyboard",
              "mode": "remap",
              "variables": {
                "x": { "from": "tx", "inputRange": [-500, 500], "outputRange": [-1000, 1000], "mode": "velocity", "releaseTimeoutMs": 50 },
                "y": "ty",
                "wheel": "rz"
              }
            }
            """);
        var profile = ProfileResolver.Resolve(t.Load(), "velocity-timeout");
        Assert.Equal(50, profile.Axes.Single(a => a.To == "x").ReleaseTimeoutMs);
        var bridge = new Bridge(profile);
        bridge.Attach();
        var output = new BridgeOutput();
        bridge.Tick(0, output);
        output.Clear();

        bridge.SourceReport(Report1(500, 0, 0), 0, output);
        bridge.Tick(20, output);
        // 1000 px/s * 20 ms = 20 px.
        Assert.Equal(new byte[] { 0x01, 0, 20, 0, 0 }, Assert.Single(output.Reports));
        output.Clear();

        // No new source report for 100 ms > releaseTimeoutMs (50): movement stops; one zero
        // delta is emitted because the previous report had moved.
        bridge.Tick(100, output);
        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0 }, Assert.Single(output.Reports));
        output.Clear();

        bridge.Tick(108, output);
        Assert.Empty(output.Reports);
    }
}
