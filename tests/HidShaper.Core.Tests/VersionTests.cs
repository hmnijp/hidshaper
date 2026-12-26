using HidShaper.Core.Profiles;
using Xunit;

namespace HidShaper.Core.Tests;

public class VersionTests
{
    [Fact]
    public void Repo_Profiles_And_Devices_Declare_Valid_App_Version()
    {
        Assert.True(AppVersion.TryParse(AppVersion.CurrentText, out _));
        foreach (var entry in TestProfiles.All.Devices.Values)
            Assert.True(AppVersion.IsValidProfileVersion(entry.Document.AppVersion, out var deviceError), $"{entry.Id}: {deviceError}");
        foreach (var entry in TestProfiles.All.Mappings.Values)
            Assert.True(AppVersion.IsValidProfileVersion(entry.Document.AppVersion, out var mappingError), $"{entry.Id}: {mappingError}");
    }

    [Fact]
    public void Passthrough_Generator_Writes_App_Version()
    {
        var json = PassthroughProfileGenerator.BuildMappingJson("device-id", "device-id-passthrough");
        Assert.Contains($"\"appVersion\": \"{AppVersion.CurrentText}\"", json);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1")]
    [InlineData("0.1.x")]
    [InlineData("0.1.0-beta")]
    [InlineData("")]
    public void Invalid_Version_Strings_Are_Rejected(string text)
    {
        Assert.False(AppVersion.TryParse(text, out _));
        Assert.False(AppVersion.IsValidProfileVersion(text, out _));
    }

    [Theory]
    [InlineData("0.0.1", true)]
    [InlineData("0.1", true)]
    [InlineData("0.1.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("1.0.0.0", true)]
    [InlineData("1.0.0.5", true)]
    [InlineData("1.0.1", true)]
    [InlineData("1.0.1.0", true)]
    [InlineData("1.0.2", true)]
    [InlineData("1.0.2.5", false)]
    [InlineData("99.0.0", false)]
    public void Compatibility_Requires_Profile_Version_Not_Newer_Than_App(string text, bool valid)
    {
        Assert.Equal(valid, AppVersion.IsValidProfileVersion(text, out _));
    }

    [Fact]
    public void Validation_Rejects_Invalid_Newer_And_Missing_AppVersion()
    {
        using var t = new TempProfiles()
            .Add(
                "profiles/bad-app-version.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "not-a-version",
                  "id": "bad-app-version",
                  "from": "spacepilot",
                  "to": "spacemouse-pro-wireless",
                  "mode": "auto",
                  "variables": "same"
                }
                """)
            .Add(
                "profiles/newer-app-version.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "99.0.0",
                  "id": "newer-app-version",
                  "from": "spacepilot",
                  "to": "spacemouse-pro-wireless",
                  "mode": "auto",
                  "variables": "same"
                }
                """)
            .Add(
                "profiles/missing-app-version.json",
                """
                {
                  "schemaVersion": 1,
                  "id": "missing-app-version",
                  "from": "spacepilot",
                  "to": "spacemouse-pro-wireless",
                  "mode": "auto",
                  "variables": "same"
                }
                """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p => p.File == "profiles/bad-app-version.json" && p.Where == "appVersion" && p.Message.Contains("invalid version"));
        Assert.Contains(report.Problems, p => p.File == "profiles/newer-app-version.json" && p.Where == "appVersion" && p.Message.Contains("requires application version"));
        Assert.Contains(report.Problems, p => p.File == "profiles/missing-app-version.json" && p.Where == "appVersion" && p.Message.Contains("required"));
    }
}
