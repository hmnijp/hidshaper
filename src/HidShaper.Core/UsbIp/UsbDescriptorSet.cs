using System.Buffers.Binary;
using System.Text;
using HidShaper.Core.Profiles;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// USB descriptors for the emulated device, built from the target device's
/// <c>target</c> block: one HID interface with an interrupt IN and an
/// interrupt OUT endpoint, exactly like the reference implementation.
/// </summary>
public sealed class UsbDescriptorSet
{
    private const int DeviceDescriptorLength = 18;
    private const int ConfigurationDescriptorLength = 41;
    private const int HidClassDescriptorLength = 9;

    private readonly byte[]?[] _strings = new byte[]?[4];

    private UsbDescriptorSet(
        ushort vendorId,
        ushort productId,
        ushort bcdDevice,
        string manufacturer,
        string product,
        string serial,
        byte[] hidReportDescriptor)
    {
        VendorId = vendorId;
        ProductId = productId;
        BcdDevice = bcdDevice;
        Manufacturer = manufacturer;
        Product = product;
        Serial = serial;
        HidReportDescriptor = hidReportDescriptor;
        DeviceDescriptor = BuildDeviceDescriptor();
        ConfigurationDescriptor = BuildConfigurationDescriptor();
        HidClassDescriptor = BuildHidClassDescriptor();

        _strings[0] = [4, 0x03, 0x09, 0x04];
        _strings[1] = StringDescriptor(manufacturer);
        _strings[2] = StringDescriptor(product);
        _strings[3] = StringDescriptor(serial);
    }

    public ushort VendorId { get; }

    public ushort ProductId { get; }

    public ushort BcdDevice { get; }

    public string Manufacturer { get; }

    public string Product { get; }

    public string Serial { get; }

    public byte[] DeviceDescriptor { get; }

    public byte[] ConfigurationDescriptor { get; }

    public byte[] HidClassDescriptor { get; }

    public byte[] HidReportDescriptor { get; }

    public static UsbDescriptorSet FromDevice(DeviceDocument device)
    {
        var target = device.Target
            ?? throw new ProfileException($"device '{device.Id}' has no 'target' block and cannot be emulated over USB/IP");

        if (!string.Equals(target.Transport, "usbip", StringComparison.OrdinalIgnoreCase))
            throw new ProfileException($"device '{device.Id}': unsupported target transport '{target.Transport}' (supported: usbip)");

        if (!HexUtil.TryParseUInt16(target.Vid, out var vid) || !HexUtil.TryParseUInt16(target.Pid, out var pid))
            throw new ProfileException($"device '{device.Id}': invalid vid/pid in 'target' block");

        if (!HexUtil.TryParseUInt16(target.BcdDevice, out var bcd))
            throw new ProfileException($"device '{device.Id}': invalid bcdDevice '{target.BcdDevice}' in 'target' block");

        var report = target.HidReportDescriptor
            ?? throw new ProfileException($"device '{device.Id}': 'target.hidReportDescriptor' is required");
        if (report.Length == 0)
            throw new ProfileException($"device '{device.Id}': 'target.hidReportDescriptor' is empty");

        return new UsbDescriptorSet(
            vid, pid, bcd,
            target.Manufacturer ?? "",
            target.Product ?? "",
            target.Serial ?? "",
            report.Bytes);
    }

    /// <summary>String descriptor by index; index 0 is the language list, 4+ is unknown.</summary>
    public byte[]? StringDescriptor(int index) => index >= 0 && index < _strings.Length ? _strings[index] : null;

    private byte[] BuildDeviceDescriptor()
    {
        var d = new byte[DeviceDescriptorLength];
        d[0] = DeviceDescriptorLength;
        d[1] = 0x01; // DEVICE
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(2), 0x0200); // bcdUSB 2.00
        d[4] = 0x00; // bDeviceClass: defined per interface
        d[5] = 0x00; // bDeviceSubClass
        d[6] = 0x00; // bDeviceProtocol
        d[7] = 0x40; // bMaxPacketSize0
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(8), VendorId);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(10), ProductId);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(12), BcdDevice);
        d[14] = 1; // iManufacturer
        d[15] = 2; // iProduct
        d[16] = 3; // iSerialNumber
        d[17] = 1; // bNumConfigurations
        return d;
    }

    private byte[] BuildConfigurationDescriptor()
    {
        var d = new byte[ConfigurationDescriptorLength];
        var offset = 0;

        // configuration
        d[offset + 0] = 9;
        d[offset + 1] = 0x02; // CONFIGURATION
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(offset + 2), ConfigurationDescriptorLength);
        d[offset + 4] = 1; // bNumInterfaces
        d[offset + 5] = 1; // bConfigurationValue
        d[offset + 6] = 0; // iConfiguration
        d[offset + 7] = 0xA0; // bmAttributes: bus powered, remote wakeup
        d[offset + 8] = 50; // bMaxPower: 100 mA
        offset += 9;

        // interface
        d[offset + 0] = 9;
        d[offset + 1] = 0x04; // INTERFACE
        d[offset + 2] = 0; // bInterfaceNumber
        d[offset + 3] = 0; // bAlternateSetting
        d[offset + 4] = 2; // bNumEndpoints
        d[offset + 5] = 0x03; // bInterfaceClass: HID
        d[offset + 6] = 0x00; // bInterfaceSubClass
        d[offset + 7] = 0x00; // bInterfaceProtocol
        d[offset + 8] = 0; // iInterface
        offset += 9;

        // HID descriptor
        var hid = BuildHidClassDescriptor();
        hid.CopyTo(d, offset);
        offset += hid.Length;

        // interrupt IN
        d[offset + 0] = 7;
        d[offset + 1] = 0x05; // ENDPOINT
        d[offset + 2] = 0x81;
        d[offset + 3] = 0x03; // interrupt
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(offset + 4), 64);
        d[offset + 6] = 1; // bInterval
        offset += 7;

        // interrupt OUT
        d[offset + 0] = 7;
        d[offset + 1] = 0x05;
        d[offset + 2] = 0x02;
        d[offset + 3] = 0x03;
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(offset + 4), 64);
        d[offset + 6] = 1;

        return d;
    }

    private byte[] BuildHidClassDescriptor()
    {
        var d = new byte[HidClassDescriptorLength];
        d[0] = HidClassDescriptorLength;
        d[1] = 0x21; // HID
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(2), 0x0101); // bcdHID 1.01
        d[4] = 0x00; // bCountryCode
        d[5] = 0x01; // bNumDescriptors
        d[6] = 0x22; // REPORT
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(7), (ushort)Math.Min(HidReportDescriptor.Length, ushort.MaxValue));
        return d;
    }

    private static byte[] StringDescriptor(string text)
    {
        var data = Encoding.Unicode.GetBytes(text);
        var d = new byte[2 + data.Length];
        d[0] = (byte)Math.Min(d.Length, byte.MaxValue);
        d[1] = 0x03; // STRING
        data.CopyTo(d, 2);
        return d;
    }
}
