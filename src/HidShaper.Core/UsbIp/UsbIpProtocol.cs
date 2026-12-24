namespace HidShaper.Core.UsbIp;

/// <summary>USB/IP 1.1.1 wire constants (see the kernel's usbip_protocol.h).</summary>
public static class UsbIpProtocol
{
    public const ushort Version = 0x0111;

    public const ushort OpReqImport = 0x8003;
    public const ushort OpReqDevList = 0x8005;
    public const ushort OpRepDevList = 0x0005;
    public const ushort OpRepImport = 0x0003;

    public const uint CmdSubmit = 0x0001;
    public const uint CmdUnlink = 0x0002;
    public const uint RetSubmit = 0x0003;
    public const uint RetUnlink = 0x0004;

    /// <summary>Status field values; errors are negative errno values.</summary>
    public const int StatusOk = 0;

    /// <summary>-EPIPE: the host sees the request as a protocol stall.</summary>
    public const int StatusStall = -32;

    public const int OpHeaderLength = 8;
    public const int HeaderLength = 48;

    public const int PathLength = 256;
    public const int BusIdLength = 32;

    /// <summary>usb_device_speed: 1 = low, 2 = full, 3 = high.</summary>
    public const uint SpeedFull = 2;

    /// <summary>Endpoint addresses of the emulated HID interface.</summary>
    public const uint InterruptIn = 0x81;
    public const uint InterruptOut = 0x02;

    /// <summary>Sanity limit for OUT payloads; larger requests are refused instead of allocated.</summary>
    public const int MaxTransferLength = 64 * 1024;
}
