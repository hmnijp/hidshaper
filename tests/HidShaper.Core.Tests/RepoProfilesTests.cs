using System.Security.Cryptography;
using HidShaper.Core.Profiles;
using Xunit;

namespace HidShaper.Core.Tests;

public class RepoProfilesTests
{
    private static readonly ProfileCatalog Catalog = LoadCatalog();

    private static ProfileCatalog LoadCatalog()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        return ProfileLoader.Load(root!);
    }

    [Fact]
    public void Loads_Without_Problems()
    {
        Assert.Empty(Catalog.Problems);
        var report = ProfileValidator.Validate(Catalog);
        Assert.False(report.HasErrors, string.Join(Environment.NewLine, report.Problems));
        Assert.Equal(17, Catalog.Devices.Count);
        Assert.Equal(19, Catalog.Mappings.Count);
    }

    [Theory]
    [InlineData("spacepilot-identity", BridgeMode.Passthrough)]
    [InlineData("spacepilot-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spacepilot-to-spacemouse-enterprise", BridgeMode.Remap)]
    [InlineData("spacepilot-to-spacepilot-pro", BridgeMode.Remap)]
    [InlineData("any-hid-monitor", BridgeMode.Monitor)]
    [InlineData("generic-keyboard-passthrough", BridgeMode.Passthrough)]
    [InlineData("generic-mouse-passthrough", BridgeMode.Passthrough)]
    [InlineData("generic-keyboard-remap", BridgeMode.Remap)]
    [InlineData("generic-mouse-remap", BridgeMode.Remap)]
    [InlineData("mouse-keyboard-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spacepilot-to-mouse-keyboard", BridgeMode.Remap)]
    [InlineData("logitech-f510-gamepad", BridgeMode.Remap)]
    [InlineData("spacepilot-pro-to-spacemouse-enterprise", BridgeMode.Remap)]
    [InlineData("spaceexplorer-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spacenavigator-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spacenavigator-notebooks-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spaceball-5000-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spaceball-5000-c622-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    [InlineData("spacetraveler-to-spacemouse-pro-wireless", BridgeMode.Remap)]
    public void Resolves_Mode(string id, BridgeMode expected)
    {
        var profile = ProfileResolver.Resolve(Catalog, id);
        Assert.Equal(expected, profile.Mode);
    }

    [Fact]
    public void Monitor_Profile_Has_No_Target()
    {
        var profile = ProfileResolver.Resolve(Catalog, "any-hid-monitor");
        Assert.Null(profile.ToEntry);
        Assert.Null(profile.To);
        Assert.Empty(profile.Axes);
        Assert.Empty(profile.Buttons);
        Assert.Empty(profile.Outputs);
        Assert.True(Catalog.Devices["any-hid"].Document.Source!.Any);
    }

    [Theory]
    [InlineData("spacepilot", 284, "9ba490253d5c59aea1bc264804b23656ee1f5d9f87d5e7fd49983c76b03b9c4f")]
    [InlineData("spacemouse-pro-wireless", 155, "ac9e5dade90a0e2bd71219fa091bc9b9cc7cb6db7d6a77b36db86b8f3d11c200")]
    [InlineData("spacemouse-enterprise", 211, "4e11e5025b7483c784139c43530c533fa02e9110b8f49259f3efa2737f86522d")]
    [InlineData("spacepilot-pro", 172, "c4a2a3d2088af5827a2cab21afac7668eb0918c4e1dd8b509ff6c45e0b0f5059")]
    public void Descriptors_Match_Reference(string id, int length, string sha256)
    {
        var bytes = Catalog.Devices[id].Document.Target!.HidReportDescriptor!.Bytes;
        Assert.Equal(length, bytes.Length);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    [Fact]
    public void Smpro_Mapping()
    {
        var p = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-pro-wireless");
        Assert.Equal(15, p.Buttons.Count);
        Assert.Equal("menu", p.Buttons["config"]);
        Assert.Equal("rotate", p.Buttons["3dlock"]);
        Assert.Equal("roll_cw", p.Buttons["left"]);
        Assert.DoesNotContain(p.ButtonRules, r => r.HasLongPress);
        Assert.Equal(6, p.Axes.Count);
        Assert.All(p.Axes, a => Assert.Equal(350, a.OutputMax));
        Assert.Equal(8, p.Timing.ReportIntervalMs);
    }

    [Fact]
    public void Sment_Mapping()
    {
        var p = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacemouse-enterprise");
        Assert.Equal(21, p.Buttons.Count);
        Assert.Equal("v1", p.Buttons["minus"]);
        Assert.Equal("v2", p.Buttons["plus"]);
        Assert.Equal("v3", p.Buttons["dominant"]);
        Assert.Equal("iso1", p.Buttons["panel"]);
        var keyIdRules = p.ButtonRules.Where(r => r.LongPressKeyId).ToList();
        Assert.Equal(14, keyIdRules.Count);
        Assert.All(keyIdRules, r => Assert.Null(r.LongPressTo));
        Assert.Contains(keyIdRules, r => r.Name == "minus");
        Assert.Contains(keyIdRules, r => r.Name == "top");
        Assert.Equal(350, p.Axes[0].OutputMax);
        Assert.NotEmpty(p.Outputs);
        Assert.Equal(2, p.Features.Count);
        Assert.Equal("brightness", p.Features["brightness"]);
    }

    [Fact]
    public void Sppro_Mapping()
    {
        var p = ProfileResolver.Resolve(Catalog, "spacepilot-to-spacepilot-pro");
        Assert.Equal(21, p.Buttons.Count);
        var alternates = p.ButtonRules
            .Where(r => r.LongPressTo is not null)
            .ToDictionary(r => r.Name, r => r.LongPressTo!, StringComparer.Ordinal);
        Assert.Equal(5, alternates.Count);
        Assert.Equal("bottom", alternates["top"]);
        Assert.Equal("back", alternates["front"]);
        Assert.Equal("left", alternates["right"]);
        Assert.Equal("iso2", alternates["panel"]);
        Assert.Equal("roll_ccw", alternates["left"]);
        Assert.All(p.Axes, a => Assert.Equal(500, a.OutputMax));
    }

    [Fact]
    public void Identity_Mapping()
    {
        var p = ProfileResolver.Resolve(Catalog, "spacepilot-identity");
        Assert.Equal(BridgeMode.Passthrough, p.Mode);
        Assert.Empty(p.Buttons);
        Assert.Empty(p.Axes);
        Assert.DoesNotContain(p.ButtonRules, r => r.HasLongPress);
        Assert.NotEmpty(p.Outputs);
    }

    [Fact]
    public void F510_Gamepad_Example_Mapping()
    {
        var p = ProfileResolver.Resolve(Catalog, "logitech-f510-gamepad");
        Assert.Equal(BridgeMode.Remap, p.Mode);
        Assert.Equal(3, p.Pins.Count);
        Assert.Equal(3, p.Axes.Count);
        Assert.Equal(10, p.ButtonRules.Count);
        Assert.Equal(900, p.Axes.Single(a => a.To == "x").OutputMax);
        Assert.Equal(3, p.Settings.Count);
    }

    [Fact]
    public void Old_Device_Profiles_Resolve_With_Expected_Targets()
    {
        AssertAll("spacepilot-pro-to-spacemouse-enterprise", "spacepilot-pro", "spacemouse-enterprise", 26);
        AssertAll("spaceexplorer-to-spacemouse-pro-wireless", "spaceexplorer", "spacemouse-pro-wireless", 15);
        AssertAll("spacenavigator-to-spacemouse-pro-wireless", "spacenavigator", "spacemouse-pro-wireless", 2);
        AssertAll("spacenavigator-notebooks-to-spacemouse-pro-wireless", "spacenavigator-notebooks", "spacemouse-pro-wireless", 2);
        AssertAll("spaceball-5000-to-spacemouse-pro-wireless", "spaceball-5000", "spacemouse-pro-wireless", 12);
        AssertAll("spaceball-5000-c622-to-spacemouse-pro-wireless", "spaceball-5000-c622", "spacemouse-pro-wireless", 12);
        AssertAll("spacetraveler-to-spacemouse-pro-wireless", "spacetraveler", "spacemouse-pro-wireless", 8);

        static void AssertAll(string profileId, string from, string to, int buttons)
        {
            var p = ProfileResolver.Resolve(Catalog, profileId);
            Assert.Equal(from, p.FromEntry.Id);
            Assert.Equal(to, p.ToEntry!.Id);
            Assert.Equal(buttons, p.Buttons.Count);
            Assert.Equal(6, p.Axes.Count);
        }
    }

    [Fact]
    public void Sppro_Sment_Mapping_Uses_KeyIds_And_Brightness_Defaults()
    {
        var p = ProfileResolver.Resolve(Catalog, "spacepilot-pro-to-spacemouse-enterprise");
        Assert.Equal(14, p.ButtonRules.Count(r => r.LongPressKeyId));
        Assert.Equal("v1", p.Buttons["minus"]);
        Assert.Equal("v2", p.Buttons["plus"]);
        Assert.Equal("v3", p.Buttons["dominant"]);
        Assert.Equal("display", Assert.Single(p.Features).Key);
        Assert.Equal(500, p.Axes[0].InputMax);
        Assert.Equal(350, p.Axes[0].OutputMax);
    }

    [Fact]
    public void Unknown_Profile_Throws()
    {
        var ex = Assert.Throws<ProfileException>(() => ProfileResolver.Resolve(Catalog, "no-such-profile"));
        Assert.Contains("unknown profile", ex.Message);
    }
}
