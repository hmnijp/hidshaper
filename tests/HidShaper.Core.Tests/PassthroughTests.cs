using HidShaper.Core.Profiles;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;
using HidShaper.Core.Translation;
using Xunit;

namespace HidShaper.Core.Tests;

public class PassthroughTests
{
    private static readonly HidDeviceInfo KeyboardInfo = new(
        "\\\\?\\hid#vid_046d&pid_c31c", 0x046D, 0xC31C, 0x0100, 0x0001, 0x0006, 0, "Logitech", "USB Keyboard", "ABC123", 9, 2, 0);

    private static readonly byte[] KeyboardDescriptor =
        [0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0xC0];

    [Theory]
    [InlineData("generic-keyboard-passthrough")]
    [InlineData("generic-mouse-passthrough")]
    public void Repo_Passthrough_Profiles_Resolve_To_Raw_Mode(string id)
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, id);
        Assert.Equal(BridgeMode.Passthrough, profile.Mode);
        Assert.NotNull(profile.ToEntry);
        Assert.Empty(profile.Axes);
        Assert.Empty(profile.Buttons);
    }

    [Fact]
    public void Bridge_Copies_Keyboard_Reports_Without_Rewriting()
    {
        var profile = ProfileResolver.Resolve(TestProfiles.All, "generic-keyboard-passthrough");
        var bridge = new Bridge(profile);
        bridge.Attach();
        var output = new BridgeOutput();

        byte[] report = [0x02, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00];
        bridge.SourceReport(report, 1000, output);
        bridge.Tick(1000, output);

        Assert.Equal(report, Assert.Single(output.Reports));
    }

    [Fact]
    public void Passthrough_Rejects_Mismatched_Report_Framing()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-passthrough.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-passthrough",
              "from": "generic-keyboard",
              "to": "generic-mouse",
              "mode": "passthrough"
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-passthrough.json" && p.Where == "mode" &&
            p.Message.Contains("passthrough report 0 length differs"));
    }

    [Fact]
    public void Passthrough_Rejects_Button_Mappings()
    {
        using var t = new TempProfiles().Add(
            "profiles/bad-passthrough-buttons.json",
            """
            {
              "schemaVersion": 1,
              "appVersion": "0.1.0",
              "id": "bad-passthrough-buttons",
              "from": "generic-keyboard",
              "to": "generic-keyboard",
              "mode": "passthrough",
              "buttons": { "ctrl": "ctrl" }
            }
            """);
        var report = t.Validate();
        Assert.Contains(report.Problems, p =>
            p.File == "profiles/bad-passthrough-buttons.json" && p.Where == "buttons" &&
            p.Message.Contains("passthrough mode copies raw reports"));
    }

    [Fact]
    public void Generator_Writes_Valid_Self_Contained_Passthrough_Profile()
    {
        var root = Path.Combine(Path.GetTempPath(), "hidshaper-passthrough-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Create(Path.Combine(root, "app"), Path.Combine(root, "system"));
            var result = PassthroughProfileGenerator.Write(KeyboardInfo, KeyboardDescriptor, paths);

            Assert.Equal("hid-046d-c31c-0001-0006-0", result.DeviceId);
            Assert.Equal("hid-046d-c31c-0001-0006-0-passthrough", result.MappingId);
            Assert.True(File.Exists(result.DevicePath));
            Assert.True(File.Exists(result.MappingPath));

            var deviceText = File.ReadAllText(result.DevicePath);
            Assert.Contains("\"vid\": \"046D\"", deviceText);
            Assert.Contains("\"pid\": \"C31C\"", deviceText);
            Assert.Contains("\"mode\": \"passthrough\"", File.ReadAllText(result.MappingPath));

            var catalog = ProfileLoader.Load(paths.ProfilesRoot);
            Assert.Empty(catalog.Problems);
            var validation = ProfileValidator.Validate(catalog);
            Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));

            var profile = ProfileResolver.Resolve(catalog, result.MappingId);
            Assert.Equal(BridgeMode.Passthrough, profile.Mode);
            Assert.Same(profile.FromEntry, profile.ToEntry);
            Assert.Equal(KeyboardDescriptor, profile.To!.Target!.HidReportDescriptor!.Bytes);

            var second = PassthroughProfileGenerator.Write(KeyboardInfo, KeyboardDescriptor, paths, catalog);
            Assert.Equal("hid-046d-c31c-0001-0006-0-2", second.DeviceId);
            Assert.NotEqual(result.DevicePath, second.DevicePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Generator_Accepts_Sixteen_Bit_Usage_Page_Descriptors()
    {
        var descriptor = new byte[] { 0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0xC0 };
        var json = PassthroughProfileGenerator.BuildDeviceJson(KeyboardInfo, descriptor, "vendor-example");
        Assert.Contains("\"06 00 ff 09 01 a1 01 c0\"", json);
    }

    [Fact]
    public void Generated_Device_Passes_Validation_For_Sixteen_Bit_Usage_Page()
    {
        var root = Path.Combine(Path.GetTempPath(), "hidshaper-passthrough-vendor-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Create(Path.Combine(root, "app"), Path.Combine(root, "system"));
            var descriptor = new byte[] { 0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0xC0 };
            var info = KeyboardInfo with { UsagePage = 0xFF00, Usage = 0x0001, Product = "Vendor HID" };
            var result = PassthroughProfileGenerator.Write(info, descriptor, paths);
            var validation = ProfileValidator.Validate(ProfileLoader.Load(paths.ProfilesRoot));
            Assert.False(validation.HasErrors, string.Join(Environment.NewLine, validation.Problems));
            Assert.True(File.Exists(result.DevicePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
