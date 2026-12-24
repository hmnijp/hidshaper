using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HidShaper.Core.UsbIp;
using Xunit;

namespace HidShaper.Core.Tests;

public class UsbIpServerTests
{
    private const string BusId = "1-1";

    private static byte[] ReadExact(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            Assert.True(n > 0, "the server closed the connection");
            read += n;
        }

        return buffer;
    }

    private static TcpClient Connect(UsbIpServer server)
    {
        var client = new TcpClient { ReceiveTimeout = 5000 };
        client.Connect(IPAddress.Loopback, server.Port);
        return client;
    }

    private static byte[] OpRequest(ushort code)
    {
        var request = new byte[UsbIpProtocol.OpHeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(request, UsbIpProtocol.Version);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), code);
        return request;
    }

    private static byte[] ImportRequest(string busId)
    {
        var request = new byte[UsbIpProtocol.OpHeaderLength + UsbIpProtocol.BusIdLength];
        OpRequest(UsbIpProtocol.OpReqImport).CopyTo(request, 0);
        Encoding.ASCII.GetBytes(busId).CopyTo(request, UsbIpProtocol.OpHeaderLength);
        return request;
    }

    private static (UsbIpServer Server, VirtualDevice Device) StartServer()
    {
        var device = new VirtualDevice(TestProfiles.Descriptors("spacemouse-pro-wireless"));
        var server = new UsbIpServer(device, "127.0.0.1", 0, BusId);
        server.Start();
        return (server, device);
    }

    [Fact]
    public void Answers_Device_List()
    {
        var (server, _) = StartServer();
        using (server)
        {
            using var client = Connect(server);
            var stream = client.GetStream();

            stream.Write(OpRequest(UsbIpProtocol.OpReqDevList));
            var reply = ReadExact(stream, 328);

            Assert.Equal(UsbIpProtocol.OpRepDevList, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(8)));
            Assert.Equal(BusId, Encoding.ASCII.GetString(reply, 268, BusId.Length));
        }
    }

    [Fact]
    public void Import_Then_Serve_A_Report()
    {
        var (server, device) = StartServer();
        using (server)
        {
            using var client = Connect(server);
            var stream = client.GetStream();

            stream.Write(ImportRequest(BusId));
            var import = ReadExact(stream, 320);
            Assert.Equal(UsbIpProtocol.OpRepImport, BinaryPrimitives.ReadUInt16BigEndian(import.AsSpan(2)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(import.AsSpan(4)));

            // the host must configure the device before it accepts reports
            var setConfiguration = UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0);
            stream.Write(UsbIpTestFrames.Submit(1, 0, false, 0, setConfiguration));
            var configured = ReadExact(stream, UsbIpProtocol.HeaderLength);
            Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(configured.AsSpan(28)));
            Assert.True(device.Enabled);

            byte[] report = [0x01, 0x64, 0x00, 0xCE, 0xFF, 0x00, 0x00];
            stream.Write(UsbIpTestFrames.Submit(2, 1, true, 64));
            device.PushInput(report);

            var reply = ReadExact(stream, UsbIpProtocol.HeaderLength + report.Length);
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
            Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(28)));
            Assert.Equal(report.Length, BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(24)));
            Assert.Equal(report, reply[UsbIpProtocol.HeaderLength..]);
        }
    }

    [Fact]
    public void Rejects_An_Unknown_BusId()
    {
        var (server, _) = StartServer();
        using (server)
        {
            using var client = Connect(server);
            var stream = client.GetStream();

            stream.Write(ImportRequest("9-9"));
            var reply = ReadExact(stream, UsbIpProtocol.OpHeaderLength);

            Assert.Equal(UsbIpProtocol.OpRepImport, BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
        }
    }

    [Fact]
    public void Serves_A_Second_Import_Connection()
    {
        var (server, device) = StartServer();
        using (server)
        {
            using var first = Connect(server);
            var firstStream = first.GetStream();
            firstStream.Write(ImportRequest(BusId));
            ReadExact(firstStream, 320);

            using var second = Connect(server);
            var secondStream = second.GetStream();
            secondStream.Write(ImportRequest(BusId));
            ReadExact(secondStream, 320);

            var setConfiguration = UsbIpTestFrames.Setup(0x00, 0x09, 1, 0, 0);
            secondStream.Write(UsbIpTestFrames.Submit(1, 0, false, 0, setConfiguration));
            ReadExact(secondStream, UsbIpProtocol.HeaderLength);
            Assert.True(device.Enabled);

            // a reply must go back on the connection that parked the URB
            secondStream.Write(UsbIpTestFrames.Submit(2, 1, true, 64));
            device.PushInput([0x03, 0x01, 0x00, 0x00]);

            var reply = ReadExact(secondStream, UsbIpProtocol.HeaderLength + 4);
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)));
        }
    }
}
