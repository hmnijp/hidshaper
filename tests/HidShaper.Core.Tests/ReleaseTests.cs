using System.Text;
using HidShaper.Core.Dependencies;
using HidShaper.Core.Profiles;
using HidShaper.Core.Storage;
using Xunit;

namespace HidShaper.Core.Tests;

public class ReleaseTests
{
    [Fact]
    public void Schema_Files_Are_Ignored_By_Loader_And_Validator()
    {
        using var t = new TempProfiles()
            .Add("devices/ignored.schema.json", """{ "this": "is not a device" }""")
            .Add("profiles/ignored.schema.json", """{ "this": "is not a profile" }""")
            .Add("devices/unknown.json", """{ "schemaVersion": 1, "appVersion": "1.0.0", "id": "unknown" }""")
            .Add("profiles/ignored2.schema.json", """{ "schemaVersion": 99 }""");
        var catalog = t.Load();
        Assert.Equal(18, catalog.Devices.Count); // 17 repo devices + unknown.json; *.schema.json skipped
        Assert.Equal(19, catalog.Mappings.Count);
        Assert.DoesNotContain(catalog.Problems, p => p.File.EndsWith(".schema.json"));
        Assert.DoesNotContain(t.Validate().Problems, p => p.File.EndsWith(".schema.json"));
    }

    [Fact]
    public void Repo_Mappings_Contain_Device_And_Profile_Schemas_With_Docs_Links()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        var deviceSchema = File.ReadAllText(Path.Combine(root!, "device.schema.json"));
        var profileSchema = File.ReadAllText(Path.Combine(root!, "profile.schema.json"));
        Assert.Contains("docs/settings.md#device-json", deviceSchema);
        Assert.Contains("docs/settings.md#profile-json", profileSchema);
        Assert.Contains("\"$schema\"", deviceSchema);
        Assert.Contains("\"$schema\"", profileSchema);
    }

    [Fact]
    public void MappingsBootstrap_Extracts_Nested_Files_Without_Overwrite()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hidshaper-bootstrap-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "devices"));
            File.WriteAllText(Path.Combine(dir, "devices", "keep.json"), "existing");
            var files = new Dictionary<string, byte[]>
            {
                ["devices/input-device.json"] = Encoding.UTF8.GetBytes("new-device"),
                ["profiles/input-to-output.json"] = Encoding.UTF8.GetBytes("new-profile"),
                ["device.schema.json"] = Encoding.UTF8.GetBytes("{}"),
                ["devices/keep.json"] = Encoding.UTF8.GetBytes("overwritten"),
                ["../escape.json"] = Encoding.UTF8.GetBytes("bad"),
            };
            var written = MappingsBootstrap.ExtractFiles(files, dir, _ => { });
            Assert.Equal(3, written);
            Assert.Equal("new-device", File.ReadAllText(Path.Combine(dir, "devices", "input-device.json")));
            Assert.Equal("new-profile", File.ReadAllText(Path.Combine(dir, "profiles", "input-to-output.json")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(dir, "device.schema.json")));
            Assert.Equal("existing", File.ReadAllText(Path.Combine(dir, "devices", "keep.json")));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(dir)!, "escape.json")));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppPaths_Treats_ProgramFiles_As_Installed_Not_Portable()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(programFiles))
            return;
        var appRoot = Path.Combine(programFiles, "HidShaper");
        var systemRoot = Path.Combine(Path.GetTempPath(), "hidshaper-sys-" + Guid.NewGuid().ToString("N"));
        Assert.True(AppPaths.IsInstalledLocation(appRoot));
        Assert.False(AppPaths.IsInstalledLocation(Path.Combine(programFiles, "OtherHidShaper")));
        var paths = AppPaths.Create(appRoot, systemRoot);
        Assert.Equal(Path.GetFullPath(systemRoot), paths.WriteRoot);
        Assert.False(paths.IsPortable);
        Assert.Equal(Path.Combine(Path.GetFullPath(appRoot), "mappings"), paths.ProfileRoots[0]);
        Assert.Equal(Path.Combine(Path.GetFullPath(systemRoot), "mappings"), paths.ProfileRoots[1]);
        Assert.Equal(Path.GetFullPath(appRoot), paths.AppRoot);
    }

    [Theory]
    [InlineData("0.9.8.1", "0.9.8.1")]
    [InlineData("USBip 0.9.8.1 (x64)", "0.9.8.1")]
    [InlineData("1.5.230.0", "1.5.230.0")]
    [InlineData("1.5.230", "1.5.230.0")]
    [InlineData("no version", null)]
    [InlineData("", null)]
    public void Dependency_Versions_Are_Parsed(string text, string? expected)
    {
        var version = DependencyChecker.ParseVersion(text);
        if (expected is null)
            Assert.Null(version);
        else
            Assert.Equal(Version.Parse(expected), version);
    }

    [Theory]
    [InlineData("0.9.8.1", true, false, false)]
    [InlineData("0.9.8.0", true, false, false)]
    [InlineData("0.9.7.8", false, true, true)]
    public void UsbIp_Minimum_Version_Rules(string version, bool supported, bool outdated, bool needsAttention)
    {
        var status = DependencyChecker.CheckUsbIp(@"C:\Tools\usbip.exe", Version.Parse(version));
        Assert.True(status.Installed);
        Assert.Equal(supported, status.Supported);
        Assert.Equal(outdated, status.Outdated);
        Assert.Equal(needsAttention, status.NeedsAttention);
        Assert.Contains("vadimgrn.usbip-win2", status.InstallCommand);
    }

    [Theory]
    [InlineData("1.5.230.0", true, false)]
    [InlineData("1.4.186.0", true, false)]
    [InlineData("1.4.100.0", false, true)]
    public void HidHide_Minimum_Version_Rules(string version, bool supported, bool outdated)
    {
        var status = DependencyChecker.CheckHidHide(@"C:\Program Files\HidHide\HidHideCLI.exe", Version.Parse(version));
        Assert.True(status.Installed);
        Assert.Equal(supported, status.Supported);
        Assert.Equal(outdated, status.Outdated);
        Assert.Equal(outdated, status.NeedsAttention);
    }

    [Fact]
    public void Missing_Dependencies_Need_Attention()
    {
        var usbip = DependencyChecker.CheckUsbIp(null, null, installed: false);
        Assert.False(usbip.Installed);
        Assert.True(usbip.NeedsAttention);
        var hidhide = DependencyChecker.CheckHidHide(null, null, installed: false);
        Assert.False(hidhide.Installed);
        Assert.True(hidhide.NeedsAttention);
    }

    [Fact]
    public void Dependency_Links_Use_Project_Homepages_And_Direct_Installers()
    {
        var usbip = DependencyChecker.CheckUsbIp(null, null, installed: false);
        Assert.Equal("https://github.com/vadimgrn/usbip-win2", usbip.HomepageUrl);
        Assert.Equal(
            "https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe",
            usbip.DownloadUrl);
        Assert.DoesNotContain("--silent", usbip.InstallCommand);
        Assert.DoesNotContain("--disable-interactivity", usbip.InstallCommand);

        var hidhide = DependencyChecker.CheckHidHide(null, null, installed: false);
        Assert.Equal("https://github.com/nefarius/HidHide", hidhide.HomepageUrl);
        Assert.Equal(
            "https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe",
            hidhide.DownloadUrl);
        Assert.DoesNotContain("--silent", hidhide.InstallCommand);
        Assert.DoesNotContain("--disable-interactivity", hidhide.InstallCommand);
    }
}
