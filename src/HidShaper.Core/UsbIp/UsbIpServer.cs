using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// Minimal USB/IP 1.1.1 server: answers OP_REQ_DEVLIST / OP_REQ_IMPORT and then
/// serves CMD_SUBMIT / CMD_UNLINK on the imported connection. One thread per
/// client, one accept thread; the device state is shared and thread-safe.
/// </summary>
public sealed class UsbIpServer : IDisposable
{
    private static readonly byte[] DevicePath = Encoding.ASCII.GetBytes("/sys/devices/virtual/usbip/hidshaper");

    private readonly VirtualDevice _device;
    private readonly TcpListener _listener;
    private readonly List<UsbIpConnection> _connections = [];
    private readonly object _connectionsGate = new();
    private Thread? _acceptThread;
    private volatile bool _running;
    private bool _disposed;

    public UsbIpServer(VirtualDevice device, string host, int port, string busId = "1-1")
    {
        _device = device;
        BusId = busId;
        _listener = new TcpListener(ResolveHost(host), port);
    }

    public string BusId { get; }

    /// <summary>Actual port; differs from the requested one when 0 was passed.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public bool Running => _running;

    /// <summary>Binds and starts accepting. Throws <see cref="SocketException"/> when the port is busy.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running)
            return;

        _listener.Start(8);
        _running = true;
        _acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = "usbip-accept",
        };
        _acceptThread.Start();
    }

    public void Stop()
    {
        if (!_running)
            return;

        _running = false;
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
        }

        List<UsbIpConnection> snapshot;
        lock (_connectionsGate)
            snapshot = [.. _connections];

        foreach (var connection in snapshot)
            connection.Dispose();

        _acceptThread?.Join(TimeSpan.FromSeconds(1));
        _acceptThread = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    /// <summary>OP_REP_DEVLIST for one device: header, path, busid, speed and the device fields.</summary>
    public byte[] BuildDeviceListReply()
    {
        var reply = new List<byte>(324);
        AddOpHeader(reply, UsbIpProtocol.OpRepDevList, 0);
        AddUInt32BigEndian(reply, 1); // number of exported devices
        AddDeviceBody(reply);
        reply.Add(0x03); // bInterfaceClass: HID
        reply.Add(0x00); // bInterfaceSubClass
        reply.Add(0x00); // bInterfaceProtocol
        reply.Add(0x00); // padding
        return [.. reply];
    }

    public byte[] BuildImportReply()
    {
        var reply = new List<byte>(320);
        AddOpHeader(reply, UsbIpProtocol.OpRepImport, 0);
        AddDeviceBody(reply);
        return [.. reply];
    }

    /// <summary>OP_REP_IMPORT with a non-zero status: the busid does not match.</summary>
    public byte[] BuildImportFailureReply()
    {
        var reply = new List<byte>(UsbIpProtocol.OpHeaderLength);
        AddOpHeader(reply, UsbIpProtocol.OpRepImport, 1);
        return [.. reply];
    }

    private void AddOpHeader(List<byte> reply, ushort code, uint status)
    {
        AddUInt16BigEndian(reply, UsbIpProtocol.Version);
        AddUInt16BigEndian(reply, code);
        AddUInt32BigEndian(reply, status);
    }

    private void AddDeviceBody(List<byte> reply)
    {
        AddPadded(reply, DevicePath, UsbIpProtocol.PathLength);
        AddPadded(reply, Encoding.ASCII.GetBytes(BusId), UsbIpProtocol.BusIdLength);
        AddUInt32BigEndian(reply, 1); // busnum
        AddUInt32BigEndian(reply, 1); // devnum
        AddUInt32BigEndian(reply, UsbIpProtocol.SpeedFull);

        var descriptors = _device.Descriptors;
        AddUInt16BigEndian(reply, descriptors.VendorId);
        AddUInt16BigEndian(reply, descriptors.ProductId);
        AddUInt16BigEndian(reply, descriptors.BcdDevice);

        reply.Add(0x00); // bDeviceClass: defined per interface
        reply.Add(0x00); // bDeviceSubClass
        reply.Add(0x00); // bDeviceProtocol
        reply.Add(0x01); // bConfigurationValue
        reply.Add(0x01); // bNumConfigurations
        reply.Add(0x01); // bNumInterfaces
    }

    private static void AddPadded(List<byte> reply, byte[] value, int length)
    {
        var copy = Math.Min(value.Length, length);
        reply.AddRange(value.AsSpan(0, copy).ToArray());
        for (var i = copy; i < length; i++)
            reply.Add(0);
    }

    private static void AddUInt16BigEndian(List<byte> reply, ushort value)
    {
        reply.Add((byte)(value >> 8));
        reply.Add((byte)value);
    }

    private static void AddUInt32BigEndian(List<byte> reply, uint value)
    {
        reply.Add((byte)(value >> 24));
        reply.Add((byte)(value >> 16));
        reply.Add((byte)(value >> 8));
        reply.Add((byte)value);
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }

            var connection = new UsbIpConnection(client);
            lock (_connectionsGate)
                _connections.Add(connection);

            var thread = new Thread(() => HandleClient(connection))
            {
                IsBackground = true,
                Name = "usbip-client",
            };
            thread.Start();
        }
    }

    private void HandleClient(UsbIpConnection connection)
    {
        try
        {
            var header = new byte[UsbIpProtocol.OpHeaderLength];
            if (!connection.ReadExact(header))
                return;

            var code = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
            switch (code)
            {
                case UsbIpProtocol.OpReqDevList:
                    connection.Send(BuildDeviceListReply());
                    return;

                case UsbIpProtocol.OpReqImport:
                {
                    var busId = new byte[UsbIpProtocol.BusIdLength];
                    if (!connection.ReadExact(busId))
                        return;

                    if (!MatchesBusId(busId))
                    {
                        connection.Send(BuildImportFailureReply());
                        return;
                    }

                    connection.Send(BuildImportReply());
                    _device.ConnectionOpened(connection);
                    try
                    {
                        UrbLoop(connection);
                    }
                    finally
                    {
                        _device.ConnectionClosed(connection);
                    }

                    return;
                }

                default:
                    return;
            }
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        finally
        {
            lock (_connectionsGate)
                _connections.Remove(connection);
            connection.Dispose();
        }
    }

    private void UrbLoop(UsbIpConnection connection)
    {
        var header = new byte[UsbIpProtocol.HeaderLength];
        while (_running)
        {
            if (!connection.ReadExact(header))
                return;

            var command = UsbIpFraming.Parse(header);
            byte[] outData = [];
            if (command.Command == UsbIpProtocol.CmdSubmit && !command.IsIn && command.BufferLength > 0)
            {
                if (command.BufferLength > UsbIpProtocol.MaxTransferLength)
                    return;
                outData = new byte[command.BufferLength];
                if (!connection.ReadExact(outData))
                    return;
            }

            switch (command.Command)
            {
                case UsbIpProtocol.CmdUnlink:
                    _device.Unlink(header, connection);
                    break;

                case UsbIpProtocol.CmdSubmit:
                    _device.Submit(header, outData, connection);
                    break;

                default:
                    return;
            }
        }
    }

    private bool MatchesBusId(byte[] busId)
    {
        var end = Array.IndexOf(busId, (byte)0);
        if (end < 0)
            end = busId.Length;
        return string.Equals(Encoding.ASCII.GetString(busId, 0, end), BusId, StringComparison.Ordinal);
    }

    private static IPAddress ResolveHost(string host)
    {
        if (IPAddress.TryParse(host, out var address))
            return address;

        var addresses = Dns.GetHostAddresses(host);
        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
    }
}

/// <summary>One TCP connection carrying USB/IP traffic; replies are serialized.</summary>
internal sealed class UsbIpConnection : IUrbChannel, IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly object _sendGate = new();
    private bool _disposed;

    public UsbIpConnection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        lock (_sendGate)
        {
            if (_disposed)
                return;
            try
            {
                _stream.Write(data);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public bool ReadExact(Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            int count;
            try
            {
                count = _stream.Read(buffer[read..]);
            }
            catch (IOException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            if (count <= 0)
                return false;
            read += count;
        }

        return true;
    }

    public void Dispose()
    {
        lock (_sendGate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        try
        {
            _stream.Dispose();
        }
        catch (IOException)
        {
        }

        _client.Dispose();
    }
}
