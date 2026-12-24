using HidShaper.Core.Profiles;
using HidShaper.Core.Profiles.Json;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

internal static class TestProfiles
{
    private static readonly Lazy<ProfileCatalog> Catalog = new(Load);

    public static ProfileCatalog All => Catalog.Value;

    public static DeviceDocument Device(string id) => All.Devices[id].Document;

    public static UsbDescriptorSet Descriptors(string id) => UsbDescriptorSet.FromDevice(Device(id));

    private static ProfileCatalog Load()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        return ProfileLoader.Load(root!);
    }
}

public class VirtualDeviceTests
{
    private sealed class FakeFeatures : IFeatureReports, IOutputReports
    {
        public Dictionary<int, byte[]> Reports { get; } = [];

        public Dictionary<int, byte[]> FeatureReports { get; } = [];

        public List<(int ReportId, byte[] Payload)> Outputs { get; } = [];

        public List<(int ReportId, byte[] Payload)> Features { get; } = [];

        public byte[]? GetReport(int reportId) => Reports.TryGetValue(reportId, out var value) ? value : null;

        public byte[]? GetFeatureReport(int reportId) => FeatureReports.TryGetValue(reportId, out var value) ? value : null;

        public void SetOutputReport(int reportId, ReadOnlySpan<byte> payload)
        {
            Outputs.Add((reportId, payload.ToArray()));
        }

        public void SetFeature(int reportId, ReadOnlySpan<byte> payload)
        {
            Features.Add((reportId, payload.ToArray()));
        }
    }

    private static (VirtualDevice Device, RecordingChannel Channel, FakeFeatures Features) Create(string deviceId = "spacemouse-pro-wireless")
    {
        var features = new FakeFeatures();
        var device = new VirtualDevice(TestProfiles.Descriptors(deviceId), features, outputReportIds: [4]);
        return (device, new RecordingChannel(), features);
    }

    private static void Enable(VirtualDevice device, RecordingChannel channel)
    {
        var setup = UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0);
        device.Submit(UsbIpTestFrames.Submit(1, 0, false, 0, setup), [], channel);
        channel.Clear();
        Assert.True(device.Enabled);
    }

    [Fact]
    public void Get_Descriptor_Returns_The_Device_Descriptor()
    {
        var (device, channel, _) = Create();
        var setup = UsbIpTestFrames.Setup(0x80, 0x06, 0x0100, 0, 18);

        device.Submit(UsbIpTestFrames.Submit(3, 0, true, 18, setup), [], channel);

        var reply = channel.Single();
        Assert.Equal(UsbIpProtocol.RetSubmit, reply.Command);
        Assert.Equal(3u, reply.Sequence);
        Assert.Equal(UsbIpProtocol.StatusOk, reply.Status);
        Assert.Equal(18, reply.ActualLength);
        Assert.Equal(device.Descriptors.DeviceDescriptor, reply.Data);
    }

    [Fact]
    public void Get_Descriptor_Truncates_To_WLength()
    {
        var (device, channel, _) = Create();
        var setup = UsbIpTestFrames.Setup(0x80, 0x06, 0x0100, 0, 8);

        device.Submit(UsbIpTestFrames.Submit(4, 0, true, 8, setup), [], channel);

        Assert.Equal(8, channel.Single().Data.Length);
    }

    [Fact]
    public void Get_Report_Descriptor_Returns_The_Profile_Descriptor()
    {
        var (device, channel, _) = Create();
        var setup = UsbIpTestFrames.Setup(0x81, 0x06, 0x2200, 0, 1024);

        device.Submit(UsbIpTestFrames.Submit(5, 0, true, 1024, setup), [], channel);

        var reply = channel.Single();
        Assert.Equal(device.Descriptors.HidReportDescriptor.Length, reply.ActualLength);
        Assert.Equal(device.Descriptors.HidReportDescriptor, reply.Data);
    }

    [Fact]
    public void Unknown_Descriptor_Stalls()
    {
        var (device, channel, _) = Create();
        var setup = UsbIpTestFrames.Setup(0x80, 0x06, 0x0500, 0, 8);

        device.Submit(UsbIpTestFrames.Submit(6, 0, true, 8, setup), [], channel);

        var reply = channel.Single();
        Assert.Equal(UsbIpProtocol.StatusStall, reply.Status);
        Assert.Empty(reply.Data);
    }

    [Fact]
    public void Reports_Are_Dropped_Until_The_Host_Configures_The_Device()
    {
        var (device, channel, _) = Create();

        device.PushInput([0x03, 0x01]);
        Assert.Equal(0, device.PendingCount);
        Assert.Equal(0, channel.Count);

        Enable(device, channel);
        device.PushInput([0x03, 0x01]);
        Assert.Equal(1, device.PendingCount);
    }

    [Fact]
    public void Interrupt_In_Parks_Until_A_Report_Is_Available()
    {
        var (device, channel, _) = Create();
        Enable(device, channel);

        device.Submit(UsbIpTestFrames.Submit(7, 1, true, 64), [], channel);
        Assert.Equal(0, channel.Count);
        Assert.Equal(1, device.WaiterCount);

        device.PushInput([0x01, 0x64, 0x00, 0xCE, 0xFF]);

        var reply = channel.Single();
        Assert.Equal(7u, reply.Sequence);
        Assert.Equal(5, reply.ActualLength);
        Assert.Equal(new byte[] { 0x01, 0x64, 0x00, 0xCE, 0xFF }, reply.Data);
        Assert.Equal(0, device.WaiterCount);
        Assert.Equal(1, device.ReportsSent);
    }

    [Fact]
    public void Interrupt_In_Truncates_The_Report_To_The_Buffer_Length()
    {
        var (device, channel, _) = Create();
        Enable(device, channel);

        device.Submit(UsbIpTestFrames.Submit(8, 1, true, 2), [], channel);
        device.PushInput([0x01, 0x64, 0x00, 0xCE, 0xFF]);

        var reply = channel.Single();
        Assert.Equal(2, reply.ActualLength);
        Assert.Equal(new byte[] { 0x01, 0x64 }, reply.Data);
    }

    [Fact]
    public void Queued_Report_Is_Served_By_The_Next_Submit()
    {
        var (device, channel, _) = Create();
        Enable(device, channel);

        device.PushInput([0x03, 0x00, 0x10, 0x00]);
        Assert.Equal(1, device.PendingCount);

        device.Submit(UsbIpTestFrames.Submit(9, 1, true, 64), [], channel);

        var reply = channel.Single();
        Assert.Equal(9u, reply.Sequence);
        Assert.Equal(4, reply.ActualLength);
        Assert.Equal(0, device.PendingCount);
    }

    [Fact]
    public void Unlink_Drops_The_Parked_Urb_And_Acknowledges()
    {
        var (device, channel, _) = Create();
        Enable(device, channel);
        device.Submit(UsbIpTestFrames.Submit(10, 1, true, 64), [], channel);

        device.Unlink(UsbIpTestFrames.Unlink(11, 10), channel);

        var reply = channel.Single();
        Assert.Equal(UsbIpProtocol.RetUnlink, reply.Command);
        Assert.Equal(11u, reply.Sequence);
        Assert.Equal(0, device.WaiterCount);
        Assert.Equal(1, device.UnlinkCount);
    }

    [Fact]
    public void Set_Report_Output_Stores_The_Led_Mask()
    {
        var (device, channel, features) = Create();
        var setup = UsbIpTestFrames.Setup(0x21, 0x09, 0x0204, 0, 1);

        device.Submit(UsbIpTestFrames.Submit(12, 0, false, 1, setup), [0x5A], channel);

        var output = Assert.Single(features.Outputs);
        Assert.Equal(4, output.ReportId);
        Assert.Equal(new byte[] { 0x5A }, output.Payload);
        Assert.Equal(UsbIpProtocol.StatusOk, channel.Single().Status);
    }

    [Fact]
    public void Interrupt_Out_Forwards_Report_Id_And_Payload()
    {
        var (device, channel, features) = Create();

        device.Submit(UsbIpTestFrames.Submit(13, 2, false, 2), [0x04, 0x42], channel);

        var output = Assert.Single(features.Outputs);
        Assert.Equal(4, output.ReportId);
        Assert.Equal(new byte[] { 0x42 }, output.Payload);
        Assert.Equal(0, channel.Single().Status);
    }

    [Fact]
    public void Set_Report_Feature_Passes_Payload_Without_Report_Id()
    {
        var (device, channel, features) = Create("spacemouse-enterprise");
        var setup = UsbIpTestFrames.Setup(0x21, 0x09, 0x0311, 0, 2);

        device.Submit(UsbIpTestFrames.Submit(18, 0, false, 2, setup), [0x11, 0x64], channel);

        var feature = Assert.Single(features.Features);
        Assert.Equal(0x11, feature.ReportId);
        Assert.Equal(new byte[] { 0x64 }, feature.Payload);
        Assert.Equal(0, channel.Single().Status);
    }

    [Fact]
    public void Get_Report_Asks_The_Bridge_And_Pads_To_WLength()
    {
        var (device, channel, features) = Create();
        features.Reports[3] = [0xAA, 0xBB];
        var setup = UsbIpTestFrames.Setup(0xA1, 0x01, 0x0103, 0, 4);

        device.Submit(UsbIpTestFrames.Submit(14, 0, true, 4, setup), [], channel);

        Assert.Equal(new byte[] { 0xAA, 0xBB, 0x00, 0x00 }, channel.Single().Data);
    }

    [Fact]
    public void Get_Report_Feature_Uses_GetFeatureReport()
    {
        var (device, channel, features) = Create("spacemouse-enterprise");
        features.FeatureReports[0x11] = [0x20];
        var setup = UsbIpTestFrames.Setup(0xA1, 0x01, 0x0311, 0, 2);

        device.Submit(UsbIpTestFrames.Submit(15, 0, true, 2, setup), [], channel);

        Assert.Equal(new byte[] { 0x20, 0x00 }, channel.Single().Data);
    }

    [Fact]
    public void Disconnect_Clears_Queues_And_Disables_The_Device()
    {
        var (device, channel, _) = Create();
        device.ConnectionOpened(channel);
        Enable(device, channel);
        device.Submit(UsbIpTestFrames.Submit(15, 1, true, 64), [], channel);
        device.PushInput([0x01, 0x01]);
        device.PushInput([0x01, 0x02]);

        device.ConnectionClosed(channel);

        Assert.False(device.Enabled);
        Assert.Equal(0, device.WaiterCount);
        Assert.Equal(0, device.PendingCount);
        Assert.Equal(0, device.LiveConnectionCount);
    }

    [Fact]
    public void Requests_On_Other_Endpoints_Stall()
    {
        var (device, channel, _) = Create();

        device.Submit(UsbIpTestFrames.Submit(16, 5, true, 64), [], channel);

        Assert.Equal(UsbIpProtocol.StatusStall, channel.Single().Status);
    }
}
