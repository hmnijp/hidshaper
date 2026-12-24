using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.HidHide;
using Xunit;

namespace HidShaper.Core.Tests;

public class HidHideTests
{
    [Fact]
    public void SourceFactory_Matches_HidHide_Source_Blocks()
    {
        var info = new HidDeviceInfo(
            @"\\?\hid#vid_046d&pid_c548#test", 0x046D, 0xC548, 0x0100,
            0x0001, 0x0006, 0, "Logitech", "Keyboard", "", 8, 0, 0);
        var read = new SourceBlock
        {
            Transport = "hidhide",
            Vid = "046D",
            Pid = "C548",
            UsagePage = "0001",
            Usage = "0006",
        };
        Assert.True(SourceFactory.Matches(read, info));
        Assert.Equal("hidhide 046D:C548 usage 0001/0006", SourceFactory.Describe(read));

        var wrongVid = new SourceBlock { Transport = "hidhide", Vid = "1234", Pid = "C548", UsagePage = "0001", Usage = "0006" };
        Assert.False(SourceFactory.Matches(wrongVid, info));
    }

    [Fact]
    public void HidHide_AccessDenied_Exception_Carries_HidHide_Hint()
    {
        var info = new HidDeviceInfo(
            @"\\?\hid#vid_046d&pid_c548#test", 0x046D, 0xC548, 0x0100,
            0x0001, 0x0006, 0, "Logitech", "Keyboard", "", 8, 0, 0);
        var error = HidAccessDeniedException.ForHidHide(info);
        Assert.Equal(HidHideEnvironment.AccessDeniedHint, error.Hint);
        Assert.Contains("allow-list", error.Message);
        Assert.Contains("HidHide", error.Message);
        Assert.Contains("rawinput", error.Message);
        Assert.IsAssignableFrom<IOException>(error);
    }

    [Fact]
    public void Validation_Accepts_HidHide_And_Rejects_Any_Or_Empty_Criteria()
    {
        using var t = new TempProfiles()
            .Add(
                "devices/hidhide-ok.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "hidhide-ok",
                  "source": { "transport": "hidhide", "vid": "046D", "pid": "C548", "usagePage": "0001", "usage": "0006" }
                }
                """)
            .Add(
                "devices/hidhide-any.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "hidhide-any",
                  "source": { "transport": "hidhide", "vid": "046D", "any": true }
                }
                """)
            .Add(
                "devices/hidhide-empty.json",
                """
                {
                  "schemaVersion": 1,
                  "appVersion": "0.1.0",
                  "id": "hidhide-empty",
                  "source": { "transport": "hidhide" }
                }
                """);
        var report = t.Validate();
        Assert.DoesNotContain(report.Problems, p => p.File == "devices/hidhide-ok.json");
        Assert.Contains(report.Problems, p => p.File == "devices/hidhide-any.json" && p.Where == "source.any" && p.Message.Contains("any"));
        Assert.Contains(report.Problems, p => p.File == "devices/hidhide-empty.json" && p.Where == "source" && p.Message.Contains("at least one device criterion"));
    }
}
