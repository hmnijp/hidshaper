using System.Text.Json;
using HidShaper.Core.Profiles;
using HidShaper.Core.Profiles.Json;
using Xunit;
using HidShaper.Core.Translation;

namespace HidShaper.Core.Tests;

public class BridgeTests
{
    private static readonly ProfileCatalog Catalog = LoadCatalog();

    private static ProfileCatalog LoadCatalog()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        return ProfileLoader.Load(root!);
    }

    private sealed record Step(double T, string? In, string[] Out);

    private sealed record Fixture(string Profile, string ReferenceProfile, Step[] Steps);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static TheoryData<string> ProfileIds => new()
    {
        "spacepilot-to-spacemouse-pro-wireless",
        "spacepilot-to-spacemouse-enterprise",
        "spacepilot-to-spacepilot-pro",
        "spacepilot-identity",
    };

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

    [Theory]
    [MemberData(nameof(ProfileIds))]
    public void Matches_Reference_Fixture(string profileId)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "bridge", profileId + ".json");
        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), JsonOptions)!;
        Assert.Equal(profileId, fixture.Profile);
        Assert.NotEmpty(fixture.Steps);

        var bridge = CreateBridge(profileId);
        var output = new BridgeOutput();
        for (var i = 0; i < fixture.Steps.Length; i++)
        {
            var step = fixture.Steps[i];
            output.Clear();
            if (step.In is not null)
                bridge.SourceReport(HexBytes.Parse(step.In).Bytes, step.T, output);
            bridge.Tick(step.T, output);

            var actual = output.Reports.Select(r => Convert.ToHexString(r).ToLowerInvariant()).ToList();
            Assert.True(
                step.Out.SequenceEqual(actual),
                $"profile {profileId}, step {i} (t={step.T}, in={step.In ?? "-"}):\n" +
                $"  expected: {string.Join(", ", step.Out)}\n" +
                $"  actual:   {string.Join(", ", actual)}");
        }
    }

    [Fact]
    public void Smpro_GetReport_And_Led()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-pro-wireless");
        var output = new BridgeOutput();

        bridge.SourceReport(Report1(10, 20, 30), 1000, output);
        bridge.SourceReport(Report2(1, 2, 3), 1001, output);
        bridge.Tick(1002, output);
        output.Clear();
        bridge.SourceReport(Report3(1UL << 0), 1010, output);
        bridge.Tick(1010, output);

        var axes = bridge.GetReport(1);
        Assert.NotNull(axes);
        Assert.Equal(new byte[] { 10, 0, 20, 0, 30, 0, 1, 0, 2, 0, 3, 0 }, axes);
        Assert.Equal(new byte[] { 0x00, 0x10, 0x00, 0x00 }, bridge.GetReport(3));

        bridge.SetOutputReport(4, [0x5A]);
        Assert.Equal(new byte[] { 0x5A }, bridge.GetReport(4));
        Assert.Null(bridge.GetReport(9));
    }

    [Fact]
    public void Output_Is_Forwarded_To_Source_On_Every_Host_Write()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-pro-wireless");
        var output = new BridgeOutput();

        bridge.SetOutputReport(4, [0x01]);
        bridge.Tick(1000, output);
        Assert.Equal(new byte[] { 0x04, 0x01 }, output.SourceOutputReports.Single());

        output.Clear();
        bridge.Tick(1001, output);
        Assert.Empty(output.SourceOutputReports);

        bridge.SetOutputReport(4, [0x01]);
        bridge.Tick(1002, output);
        Assert.Equal(new byte[] { 0x04, 0x01 }, output.SourceOutputReports.Single());
        Assert.Empty(output.Reports);

        output.Clear();
        bridge.SetOutputReport(4, [0x00]);
        bridge.Tick(1003, output);
        Assert.Equal(new byte[] { 0x04, 0x00 }, output.SourceOutputReports.Single());
    }

    [Fact]
    public void Identity_Forwards_Output_To_Source()
    {
        var bridge = CreateBridge("spacepilot-identity");
        var output = new BridgeOutput();

        bridge.SetOutputReport(4, [0x0F]);
        bridge.Tick(1000, output);

        Assert.Equal(new byte[] { 0x04, 0x0F }, output.SourceOutputReports.Single());
    }

    [Fact]
    public void Features_Are_Forwarded_With_Scaling_And_Bits()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-enterprise");
        var output = new BridgeOutput();

        bridge.SetFeature(0x11, [0x64]); // 100% -> 63
        bridge.Tick(1000, output);
        Assert.Equal(new byte[] { 0x11, 0x3F }, Assert.Single(output.SourceFeatureReports));

        output.Clear();
        bridge.SetFeature(0x11, [0x32]); // 50% -> 32
        bridge.Tick(1001, output);
        Assert.Equal(new byte[] { 0x11, 0x20 }, Assert.Single(output.SourceFeatureReports));

        output.Clear();
        bridge.SetFeature(0x10, [0x05]); // invert + clock
        bridge.Tick(1002, output);
        Assert.Equal(new byte[] { 0x10, 0x05 }, Assert.Single(output.SourceFeatureReports));
    }

    [Fact]
    public void Manual_Feature_Fields_Override_Bridged_Values()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-enterprise");
        var output = new BridgeOutput();

        // Fully manual brightness: 3DxWare writes are not forwarded.
        bridge.SetManualFeatureField("brightness", "value", 20);
        bridge.SetFeature(0x11, [0x64]);
        bridge.Tick(1000, output);
        Assert.Empty(output.SourceFeatureReports);

        // Partial manual display field: backlight_off bit survives target updates.
        bridge.SetManualFeatureField("display", "backlight_off", 1);
        bridge.SetFeature(0x10, [0x01]);
        bridge.Tick(1001, output);
        Assert.Equal(new byte[] { 0x10, 0x03 }, Assert.Single(output.SourceFeatureReports));

        output.Clear();
        bridge.ClearManualFeatureField("brightness", "value");
        bridge.SetFeature(0x11, [0x32]);
        bridge.Tick(1002, output);
        Assert.Equal(new byte[] { 0x11, 0x20 }, Assert.Single(output.SourceFeatureReports));
    }

    [Fact]
    public void Manual_Output_Variable_Overrides_Forwarding_And_Sends_KeepAlive()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-pro-wireless");
        var output = new BridgeOutput();
        bridge.Tick(1000, output);
        output.Clear();

        // Host writes mask 0x05, but manual output:mask = 0x03 overrides it.
        bridge.SetOutputReport(4, [0x05]);
        bridge.SetManualOutput("mask", 0x03, enabled: true);
        bridge.Tick(1010, output);
        Assert.Equal(new byte[] { 0x04, 0x03 }, output.SourceOutputReports.SingleOrDefault());
        output.Clear();

        // Before 1500 ms no keep-alive is sent.
        bridge.Tick(2000, output);
        Assert.Null(output.SourceOutputReports.SingleOrDefault());
        output.Clear();

        // Keep-alive toggles the padding bit declared in the device report.
        bridge.Tick(2510, output);
        Assert.Equal(new byte[] { 0x04, 0x13 }, output.SourceOutputReports.SingleOrDefault());
        output.Clear();
        bridge.Tick(4010, output);
        Assert.Equal(new byte[] { 0x04, 0x03 }, output.SourceOutputReports.SingleOrDefault());
        output.Clear();

        // Releasing the manual value restores forwarding from the target state.
        bridge.SetManualOutput("mask", 0, enabled: false);
        bridge.Tick(4020, output);
        Assert.Equal(new byte[] { 0x04, 0x05 }, output.SourceOutputReports.SingleOrDefault());
    }

    [Fact]
    public void FeatureReportBuilder_Builds_Display_And_Brightness()
    {
        var catalog = TestProfiles.All;
        var source = catalog.Devices["spacepilot"].Document;
        var display = source.Features!.Set["display"];
        var brightness = source.Features.Set["brightness"];

        var displayReport = FeatureReportBuilder.Build(display, new Dictionary<string, int>
        {
            ["invert"] = 1,
            ["backlight_off"] = 0,
            ["clock"] = 1,
        });
        Assert.Equal(new byte[] { 0x10, 0x05 }, displayReport);

        var brightnessReport = FeatureReportBuilder.Build(brightness, new Dictionary<string, int> { ["value"] = 63 });
        Assert.Equal(new byte[] { 0x11, 0x3F }, brightnessReport);

        // Defaults from the profile: brightness 32, display bits 0.
        Assert.Equal(new byte[] { 0x11, 0x20 }, FeatureReportBuilder.Build(brightness, new Dictionary<string, int>()));
        Assert.Equal(new byte[] { 0x10, 0x00 }, FeatureReportBuilder.Build(display, new Dictionary<string, int>()));
    }

    [Fact]
    public void Manual_Output_Overrides_Forwarded_Value()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-enterprise");
        var output = new BridgeOutput();

        bridge.SetOutputReport(4, [0x05]);
        bridge.SetManualOutput("mask", 0x01, enabled: true);
        bridge.Tick(1000, output);
        Assert.Equal(new byte[] { 0x04, 0x01 }, output.SourceOutputReports.Single());

        output.Clear();
        bridge.SetManualOutput("mask", 0, enabled: false);
        bridge.Tick(1001, output);
        Assert.Equal(new byte[] { 0x04, 0x05 }, output.SourceOutputReports.Single());
    }

    [Fact]
    public void Split_GetReport_Returns_Current_Axes()
    {
        var bridge = CreateBridge("spacepilot-to-spacepilot-pro");
        bridge.SourceReport(Report1(10, 20, 30), 1000, new BridgeOutput());
        bridge.Tick(1000, new BridgeOutput());
        Assert.Equal(new byte[] { 10, 0, 20, 0, 30, 0 }, bridge.GetReport(1));
        Assert.Equal(new byte[4], bridge.GetReport(3));
    }

    [Fact]
    public void Detach_Stops_Output()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-pro-wireless");
        bridge.Detach();
        var output = new BridgeOutput();
        bridge.SourceReport(Report1(1, 2, 3), 1000, output);
        bridge.Tick(1000, output);
        Assert.Empty(output.Reports);
    }

    [Fact]
    public void Identity_Forwards_Any_Report()
    {
        var bridge = CreateBridge("spacepilot-identity");
        var output = new BridgeOutput();
        bridge.SourceReport(Report3(0x1F), 1000, output);
        bridge.Tick(1000, output);
        Assert.Equal(Report3(0x1F), Assert.Single(output.Reports));
    }

    [Fact]
    public void Feature_GetReport_Returns_Defaults_Then_Last_State()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-enterprise");

        Assert.Equal(new byte[] { 0x32 }, bridge.GetFeatureReport(0x11));
        Assert.Equal(new byte[] { 0x00 }, bridge.GetFeatureReport(0x10));
        Assert.Null(bridge.GetFeatureReport(0x12));

        bridge.SetFeature(0x11, [0x64, 0x99]);
        Assert.Equal(new byte[] { 0x64 }, bridge.GetFeatureReport(0x11));
    }

    [Fact]
    public void Feature_Set_Logs_Known_And_Unknown_Reports()
    {
        var bridge = CreateBridge("spacepilot-to-spacemouse-enterprise");
        var log = new List<string>();
        bridge.Log += log.Add;

        bridge.SetFeature(0x11, [0x64]);
        bridge.SetFeature(0x12, [0xAA, 0xBB]);

        Assert.Contains(log, line => line.Contains("set brightness id 0x11 len 1 data 64"));
        Assert.Contains(log, line => line.Contains("unknown id 0x12 len 2 data aabb"));
    }
}
