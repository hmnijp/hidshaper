using System.Buffers.Binary;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

/// <summary>Collects replies sent to one connection, standing in for a socket.</summary>
internal sealed class RecordingChannel : IUrbChannel
{
    private readonly object _gate = new();
    private readonly List<byte[]> _chunks = [];

    public void Send(ReadOnlySpan<byte> data)
    {
        lock (_gate)
            _chunks.Add(data.ToArray());
    }

    public int Count
    {
        get { lock (_gate) return _chunks.Count; }
    }

    public IReadOnlyList<byte[]> Chunks
    {
        get { lock (_gate) return [.. _chunks]; }
    }

    public void Clear()
    {
        lock (_gate)
            _chunks.Clear();
    }

    public UrbReply Single()
    {
        lock (_gate)
        {
            Assert.Single(_chunks);
            return UrbReply.Parse(_chunks[0]);
        }
    }

    public UrbReply Last()
    {
        lock (_gate)
            return UrbReply.Parse(_chunks[^1]);
    }
}

internal readonly record struct UrbReply(uint Command, uint Sequence, int Status, int ActualLength, byte[] Data)
{
    public static UrbReply Parse(byte[] chunk)
    {
        Assert.True(chunk.Length >= UsbIpProtocol.HeaderLength, $"reply is only {chunk.Length} bytes");
        return new UrbReply(
            BinaryPrimitives.ReadUInt32BigEndian(chunk),
            BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(4)),
            unchecked((int)BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(28))),
            (int)BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(24)),
            chunk.Length > UsbIpProtocol.HeaderLength ? chunk[UsbIpProtocol.HeaderLength..] : []);
    }
}

/// <summary>Builds USB/IP command headers the way the host driver does.</summary>
internal static class UsbIpTestFrames
{
    public static byte[] Submit(uint sequence, uint endpoint, bool isIn, int bufferLength, byte[]? setup = null, byte[]? outData = null)
    {
        var header = new byte[UsbIpProtocol.HeaderLength];
        BinaryPrimitives.WriteUInt32BigEndian(header, UsbIpProtocol.CmdSubmit);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), isIn ? 1u : 0u);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), endpoint);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), (uint)bufferLength);
        setup?.CopyTo(header, 40);

        if (outData is null)
            return header;

        var frame = new byte[header.Length + outData.Length];
        header.CopyTo(frame, 0);
        outData.CopyTo(frame, header.Length);
        return frame;
    }

    public static byte[] Unlink(uint sequence, uint target)
    {
        var header = new byte[UsbIpProtocol.HeaderLength];
        BinaryPrimitives.WriteUInt32BigEndian(header, UsbIpProtocol.CmdUnlink);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), target);
        return header;
    }

    public static byte[] Setup(byte requestType, byte request, ushort value, ushort index, ushort length) =>
    [
        requestType, request,
        (byte)value, (byte)(value >> 8),
        (byte)index, (byte)(index >> 8),
        (byte)length, (byte)(length >> 8),
    ];
}
