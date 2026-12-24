using HidShaper.Core.Sources.Hid;
using Xunit;

namespace HidShaper.Core.Tests;

public class HidReportDescriptorUsagesTests
{
    [Fact]
    public void Keyboard_Descriptor_Has_Keyboard_TopLevel_Usage()
    {
        var descriptor = TestProfiles.Device("generic-keyboard").Target!.HidReportDescriptor!.Bytes;
        var usages = HidReportDescriptorUsages.TopLevel(descriptor);

        Assert.Contains(usages, u => u.UsagePage == 0x0001 && u.Usage == 0x0006);
    }

    [Fact]
    public void Composite_MouseKeyboard_Descriptor_Has_Both_TopLevel_Usages()
    {
        var descriptor = TestProfiles.Device("mouse-keyboard").Target!.HidReportDescriptor!.Bytes;
        var usages = HidReportDescriptorUsages.TopLevel(descriptor);

        Assert.Contains(usages, u => u.UsagePage == 0x0001 && u.Usage == 0x0002);
        Assert.Contains(usages, u => u.UsagePage == 0x0001 && u.Usage == 0x0006);
    }

    [Fact]
    public void MultiAxis_Descriptor_Has_MultiAxis_TopLevel_Usage()
    {
        var descriptor = TestProfiles.Device("spacemouse-pro-wireless").Target!.HidReportDescriptor!.Bytes;
        var usages = HidReportDescriptorUsages.TopLevel(descriptor);

        Assert.Contains(usages, u => u.UsagePage == 0x0001 && u.Usage == 0x0008);
    }
}
