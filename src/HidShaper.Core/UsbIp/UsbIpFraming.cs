using System.Buffers.Binary;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// The 48-byte command header used by CMD_SUBMIT / CMD_UNLINK. The layout is
/// <c>command, seqnum, devid, direction, ep</c> followed by a union of the
/// submit and unlink bodies, so <see cref="TargetSequence"/> and
/// <see cref="BufferLength"/> overlap different commands.
/// </summary>
public readonly record struct UsbIpCommandHeader(
    uint Command,
    uint Sequence,
    uint DeviceId,
    uint Direction,
    uint Endpoint,
    uint TargetSequence,
    uint BufferLength,
    ulong Setup)
{
    public bool IsIn => Direction == 1;

    /// <summary>Endpoint 0 is the control pipe; its direction lives in setup[0] bit 7.</summary>
    public bool IsControl => Endpoint == 0;

    /// <summary>USB endpoint address rebuilt from the number and the direction flag (0x81 = IN).</summary>
    public uint EndpointAddress => (Endpoint & 0x0F) | (IsIn ? 0x80u : 0u);
}

public static class UsbIpFraming
{
    public static UsbIpCommandHeader Parse(ReadOnlySpan<byte> header)
    {
        if (header.Length < UsbIpProtocol.HeaderLength)
            throw new ArgumentException($"USB/IP header must be {UsbIpProtocol.HeaderLength} bytes", nameof(header));

        return new UsbIpCommandHeader(
            Command: BinaryPrimitives.ReadUInt32BigEndian(header),
            Sequence: BinaryPrimitives.ReadUInt32BigEndian(header[4..]),
            DeviceId: BinaryPrimitives.ReadUInt32BigEndian(header[8..]),
            Direction: BinaryPrimitives.ReadUInt32BigEndian(header[12..]),
            Endpoint: BinaryPrimitives.ReadUInt32BigEndian(header[16..]),
            TargetSequence: BinaryPrimitives.ReadUInt32BigEndian(header[20..]),
            BufferLength: BinaryPrimitives.ReadUInt32BigEndian(header[24..]),
            Setup: BinaryPrimitives.ReadUInt64BigEndian(header[40..]));
    }

    /// <summary>Writes a 48-byte reply header; the caller appends the payload.</summary>
    public static void WriteReply(Span<byte> destination, uint command, uint sequence, int status, int actualLength)
    {
        if (destination.Length < UsbIpProtocol.HeaderLength)
            throw new ArgumentException($"reply header needs {UsbIpProtocol.HeaderLength} bytes", nameof(destination));

        var header = destination[..UsbIpProtocol.HeaderLength];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, command);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], sequence);
        BinaryPrimitives.WriteUInt32BigEndian(header[24..], unchecked((uint)actualLength));
        BinaryPrimitives.WriteUInt32BigEndian(header[28..], unchecked((uint)status));
    }

    public static byte[] BuildReply(uint command, uint sequence, int status, ReadOnlySpan<byte> data)
    {
        var reply = new byte[UsbIpProtocol.HeaderLength + data.Length];
        WriteReply(reply, command, sequence, status, data.Length);
        data.CopyTo(reply.AsSpan(UsbIpProtocol.HeaderLength));
        return reply;
    }

    public static byte[] BuildUnlinkReply(uint sequence) =>
        BuildReply(UsbIpProtocol.RetUnlink, sequence, UsbIpProtocol.StatusOk, []);
}
