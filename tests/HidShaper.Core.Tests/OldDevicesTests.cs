using HidShaper.Core.Profiles;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class OldDevicesTests
{
    private static Bridge CreateBridge(string profileId)
    {
        var bridge = new Bridge(ProfileResolver.Resolve(TestProfiles.All, profileId));
        bridge.Attach();
        return bridge;
    }

    private static byte[]? Send(Bridge bridge, double t, byte[] report, int targetReportId)
    {
        var output = new BridgeOutput();
        bridge.SourceReport(report, t, output);
        bridge.Tick(t, output);
        return output.Reports.LastOrDefault(r => r.Length > 0 && r[0] == targetReportId);
    }

    private static byte[] AxisReport(byte id, int a, int b, int c)
    {
        var report = new byte[7];
        report[0] = id;
        report[1] = (byte)a;
        report[2] = (byte)(a >> 8);
        report[3] = (byte)b;
        report[4] = (byte)(b >> 8);
        report[5] = (byte)c;
        report[6] = (byte)(c >> 8);
        return report;
    }

    private static byte[] TargetAxisReport(int tx, int ty, int tz, int rx = 0, int ry = 0, int rz = 0)
    {
        var report = new byte[13];
        report[0] = 1;
        var values = new[] { tx, ty, tz, rx, ry, rz };
        for (var i = 0; i < values.Length; i++)
        {
            report[1 + i * 2] = (byte)values[i];
            report[2 + i * 2] = (byte)(values[i] >> 8);
        }
        return report;
    }

    [Fact]
    public void SpaceExplorer_Maps_Axes_And_Buttons_To_Smpro()
    {
        var bridge = CreateBridge("spaceexplorer-to-spacemouse-pro-wireless");
        Assert.Equal(TargetAxisReport(350, -350, 0), Send(bridge, 1, AxisReport(1, 350, -350, 0), 1));
        Assert.Equal(TargetAxisReport(350, -350, 0, 0, 250, -350),
            Send(bridge, 9, AxisReport(2, 0, 250, -350), 1));

        var buttons = Send(bridge, 17, [0x03, 0x01, 0x00], 3);
        Assert.Equal(new byte[] { 0x03, 0x00, 0x10, 0x00, 0x00 }, buttons);
    }

    [Fact]
    public void SpaceNavigator_Maps_Axes_And_Buttons_To_Smpro()
    {
        var bridge = CreateBridge("spacenavigator-to-spacemouse-pro-wireless");
        Assert.Equal(TargetAxisReport(100, 200, -300),
            Send(bridge, 1, AxisReport(1, 100, 200, -300), 1));
        Assert.Equal(TargetAxisReport(100, 200, -300, -120, 40, 350),
            Send(bridge, 9, AxisReport(2, -120, 40, 350), 1));

        var buttons = Send(bridge, 17, [0x03, 0x01, 0x00], 3);
        Assert.Equal(new byte[] { 0x03, 0x00, 0x10, 0x00, 0x00 }, buttons);
    }

    [Fact]
    public void SpaceBall5000_Scales_Axes_And_Maps_Alt_Buttons()
    {
        var bridge = CreateBridge("spaceball-5000-to-spacemouse-pro-wireless");
        Assert.Equal(TargetAxisReport(350, -350, 0),
            Send(bridge, 1, AxisReport(1, 500, -500, 0), 1));

        var button = Send(bridge, 9, [0x03, 0x00, 0x08], 3);
        Assert.Equal(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }, button);
    }

    [Fact]
    public void SpaceTraveler_Maps_Buttons_To_Smpro()
    {
        var bridge = CreateBridge("spacetraveler-to-spacemouse-pro-wireless");
        var button = Send(bridge, 1, [0x03, 0x80], 3);
        Assert.Equal(new byte[] { 0x03, 0x20, 0x00, 0x00, 0x00 }, button);
    }

    [Fact]
    public void SpacePilotPro_Maps_Separate_Axes_To_Sment_And_KeyId_LongPress()
    {
        var bridge = CreateBridge("spacepilot-pro-to-spacemouse-enterprise");
        Assert.Equal(TargetAxisReport(350, -350, 0),
            Send(bridge, 1, AxisReport(1, 500, -500, 0), 1));
        Assert.Equal(TargetAxisReport(350, -350, 0, 350, 0, -350),
            Send(bridge, 9, AxisReport(2, 500, 0, -500), 1));

        var p = ProfileResolver.Resolve(TestProfiles.All, "spacepilot-pro-to-spacemouse-enterprise");
        Assert.Equal(14, p.ButtonRules.Count(r => r.LongPressKeyId));
        Assert.Equal("v1", p.Buttons["minus"]);
        Assert.Equal("v2", p.Buttons["plus"]);
        Assert.Equal("v3", p.Buttons["dominant"]);
    }
}
