using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class SourceSelectorTests
{
    private static HidDeviceInfo Device(string path, ushort vid, ushort pid, ushort usage) => new(
        path, vid, pid, 0x0100, 0x0001, usage, 0, "Logitech", "USB Receiver", "", 8, 0, 0);

    private static readonly HidDeviceInfo Keyboard52B = Device(
        @"\\?\hid#vid_046d&pid_c52b&mi_00#7&1111#{4d1e55b2-f16f-11cf-88cb-001111000030}\kbd", 0x046D, 0xC52B, 0x0006);
    private static readonly HidDeviceInfo Keyboard548 = Device(
        @"\\?\hid#vid_046d&pid_c548&mi_00#7&2222#{4d1e55b2-f16f-11cf-88cb-001111000030}\kbd", 0x046D, 0xC548, 0x0006);
    private static readonly HidDeviceInfo Mouse548 = Device(
        @"\\?\hid#vid_046d&pid_c548&mi_01&col01#7&3333#{4d1e55b2-f16f-11cf-88cb-001111000030}", 0x046D, 0xC548, 0x0002);

    [Fact]
    public void Selects_By_VidPid_Case_Insensitively()
    {
        var candidates = new[] { Keyboard52B, Keyboard548 };
        Assert.Equal("046D:C548", SourceFactory.SelectHid(candidates, "046D:C548").VidPid);
        Assert.Same(Keyboard548, SourceFactory.SelectHid(candidates, "046d:c548"));
        Assert.Same(Keyboard52B, SourceFactory.SelectHid(candidates, "046D:C52B"));
    }

    [Fact]
    public void Selects_By_Full_Path_Or_Unique_Substring()
    {
        var candidates = new[] { Keyboard52B, Keyboard548 };
        Assert.Same(Keyboard548, SourceFactory.SelectHid(candidates, Keyboard548.DevicePath));
        Assert.Same(Keyboard548, SourceFactory.SelectHid(candidates, "pid_c548"));
        Assert.Same(Keyboard52B, SourceFactory.SelectHid(candidates, "MI_00#7&1111"));
    }

    [Fact]
    public void Ambiguous_Substring_Or_Missing_Selector_Fails_With_Candidates()
    {
        var all = new[] { Keyboard52B, Keyboard548, Mouse548 };
        var ambiguous = Assert.Throws<ProfileException>(() => SourceFactory.SelectHid(all, "pid_c548"));
        Assert.Contains("matches 2", ambiguous.Message);

        var missing = Assert.Throws<ProfileException>(() => SourceFactory.SelectHid(all, "9999:0001"));
        Assert.Contains("no HID collection matches selector '9999:0001'", missing.Message);
        Assert.Contains("046D:C548", missing.Message);

        var missingPath = Assert.Throws<ProfileException>(() => SourceFactory.SelectHid(all, "pid_c999"));
        Assert.Contains("no HID collection matches selector", missingPath.Message);
    }
}
