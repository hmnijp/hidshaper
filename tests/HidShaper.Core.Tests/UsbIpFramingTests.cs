using System.Buffers.Binary;
using System.Text;
using HidShaper.Core.Profiles;
using HidShaper.Core.Profiles.Json;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class UsbIpFramingTests
{
    private static readonly ProfileCatalog Catalog = LoadCatalog();

    private static ProfileCatalog LoadCatalog()
    {
        var root = ProfileLocator.FindDefault();
        Assert.NotNull(root);
        return ProfileLoader.Load(root!);
    }

    private static UsbDescriptorSet Smpro() => UsbDescriptorSet.FromDevice(Catalog.Devices["spacemouse-pro-wireless"].Document);

    [Fact]
    public void Parse_Reads_Submit_Fields()
    {
        var setup = UsbIpTestFrames.Setup(0x80, 0x06, 0x0100, 0, 18);
        var header = UsbIpTestFrames.Submit(42, 0, true, 18, setup);

        var parsed = UsbIpFraming.Parse(header);

        Assert.Equal(UsbIpProtocol.CmdSubmit, parsed.Command);
        Assert.Equal(42u, parsed.Sequence);
        Assert.Equal(0u, parsed.Endpoint);
        Assert.Equal(18u, parsed.BufferLength);
        Assert.True(parsed.IsIn);
        Assert.True(parsed.IsControl);
        Assert.Equal(0x8006000100001200UL, parsed.Setup);
    }

    [Fact]
    public void Parse_Reads_Unlink_Target()
    {
        var parsed = UsbIpFraming.Parse(UsbIpTestFrames.Unlink(7, 3));

        Assert.Equal(UsbIpProtocol.CmdUnlink, parsed.Command);
        Assert.Equal(7u, parsed.Sequence);
        Assert.Equal(3u, parsed.TargetSequence);
    }

    [Fact]
    public void Endpoint_Address_Combines_Number_And_Direction()
    {
        var inFrame = UsbIpFraming.Parse(UsbIpTestFrames.Submit(1, 1, true, 64));
        var outFrame = UsbIpFraming.Parse(UsbIpTestFrames.Submit(2, 2, false, 1));

        Assert.Equal(0x81u, inFrame.EndpointAddress);
        Assert.Equal(0x02u, outFrame.EndpointAddress);
    }

    [Fact]
    public void Reply_Header_Is_48_Bytes_And_Big_Endian()
    {
        var reply = UsbIpFraming.BuildReply(UsbIpProtocol.RetSubmit, 9, UsbIpProtocol.StatusStall, [1, 2, 3]);

        Assert.Equal(UsbIpProtocol.HeaderLength + 3, reply.Length);
        Assert.Equal(UsbIpProtocol.RetSubmit, BinaryPrimitives.ReadUInt32BigEndian(reply));
        Assert.Equal(9u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(24)));
        Assert.Equal(-32, BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(28)));
        Assert.Equal(new byte[] { 1, 2, 3 }, reply[UsbIpProtocol.HeaderLength..]);
    }

    [Fact]
    public void Unlink_Reply_Has_No_Payload()
    {
        var reply = UsbIpFraming.BuildUnlinkReply(5);

        Assert.Equal(UsbIpProtocol.HeaderLength, reply.Length);
        Assert.Equal(UsbIpProtocol.RetUnlink, BinaryPrimitives.ReadUInt32BigEndian(reply));
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
    }

    [Fact]
    public void Device_List_Reply_Has_The_Expected_Layout()
    {
        var device = new VirtualDevice(Smpro());
        using var server = new UsbIpServer(device, "127.0.0.1", 0, "1-1");

        var reply = server.BuildDeviceListReply();

        // 8 header + 256 path + 32 busid + 12 speed + 6 vid/pid/bcd + 6 class bytes + 4 interface
        Assert.Equal(328, reply.Length);
        Assert.Equal(UsbIpProtocol.Version, BinaryPrimitives.ReadUInt16BigEndian(reply));
        Assert.Equal(UsbIpProtocol.OpRepDevList, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(8)));

        Assert.Equal("/sys/devices/virtual/usbip/hidshaper",
            Encoding.ASCII.GetString(reply, 12, 36));
        Assert.Equal("1-1", Encoding.ASCII.GetString(reply, 268, 3));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(300))); // busnum
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(304))); // devnum
        Assert.Equal(UsbIpProtocol.SpeedFull, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(308)));
        Assert.Equal(0x256Fu, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(312))); // vid
        Assert.Equal(0xC631u, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(314))); // pid
        Assert.Equal(0x0100, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(316))); // bcdDevice
        Assert.Equal(1, reply[321]); // bConfigurationValue
        Assert.Equal(1, reply[322]); // bNumConfigurations
        Assert.Equal(1, reply[323]); // bNumInterfaces
        Assert.Equal(0x03, reply[324]); // bInterfaceClass: HID
    }

    [Fact]
    public void Import_Reply_Has_No_Interface_Section()
    {
        var device = new VirtualDevice(Smpro());
        using var server = new UsbIpServer(device, "127.0.0.1", 0, "1-1");

        var reply = server.BuildImportReply();
        var failure = server.BuildImportFailureReply();

        Assert.Equal(320, reply.Length);
        Assert.Equal(UsbIpProtocol.OpRepImport, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));

        Assert.Equal(UsbIpProtocol.OpHeaderLength, failure.Length);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(failure.AsSpan(4)));
    }

    [Fact]
    public void Device_Descriptor_Comes_From_The_Present_Block()
    {
        var descriptors = Smpro();

        Assert.Equal(18, descriptors.DeviceDescriptor.Length);
        Assert.Equal(0x01, descriptors.DeviceDescriptor[1]);
        Assert.Equal(0x0200, BinaryPrimitives.ReadUInt16LittleEndian(descriptors.DeviceDescriptor.AsSpan(2)));
        Assert.Equal(0x256F, BinaryPrimitives.ReadUInt16LittleEndian(descriptors.DeviceDescriptor.AsSpan(8)));
        Assert.Equal(0xC631, BinaryPrimitives.ReadUInt16LittleEndian(descriptors.DeviceDescriptor.AsSpan(10)));
        Assert.Equal(1, descriptors.DeviceDescriptor[17]);
    }

    [Fact]
    public void Configuration_Descriptor_Lists_A_Hid_Interface_With_Two_Endpoints()
    {
        var descriptors = Smpro();
        var config = descriptors.ConfigurationDescriptor;

        Assert.Equal(41, config.Length);
        Assert.Equal(41, BinaryPrimitives.ReadUInt16LittleEndian(config.AsSpan(2)));
        Assert.Equal(1, config[4]); // bNumInterfaces
        Assert.Equal(0x04, config[10]); // INTERFACE descriptor
        Assert.Equal(2, config[13]); // bNumEndpoints
        Assert.Equal(0x03, config[14]); // bInterfaceClass: HID
        Assert.Equal(0x21, config[19]); // HID descriptor type
        Assert.Equal(descriptors.HidReportDescriptor.Length,
            BinaryPrimitives.ReadUInt16LittleEndian(config.AsSpan(25)));
        Assert.Equal(0x81, config[29]); // interrupt IN
        Assert.Equal(0x02, config[36]); // interrupt OUT
    }

    [Fact]
    public void Hid_Class_Descriptor_Reports_The_Report_Descriptor_Length()
    {
        var descriptors = Smpro();
        var hid = descriptors.HidClassDescriptor;

        Assert.Equal(9, hid.Length);
        Assert.Equal(0x21, hid[1]);
        Assert.Equal(0x22, hid[6]);
        Assert.Equal(descriptors.HidReportDescriptor.Length, BinaryPrimitives.ReadUInt16LittleEndian(hid.AsSpan(7)));
    }

    [Fact]
    public void String_Descriptors_Are_Utf16()
    {
        var descriptors = Smpro();

        Assert.Equal(new byte[] { 4, 0x03, 0x09, 0x04 }, descriptors.StringDescriptor(0));
        var manufacturer = descriptors.StringDescriptor(1);
        Assert.NotNull(manufacturer);
        Assert.Equal(0x03, manufacturer[1]);
        Assert.Equal("3Dconnexion", Encoding.Unicode.GetString(manufacturer, 2, manufacturer.Length - 2));
        Assert.Null(descriptors.StringDescriptor(9));
    }
}
