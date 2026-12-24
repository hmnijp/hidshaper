namespace HidShaper.Core.UsbIp;

/// <summary>
/// Byte sink for replies on one USB/IP connection. Implemented by a socket
/// connection in the server and by an in-memory recorder in tests.
/// </summary>
public interface IUrbChannel
{
    void Send(ReadOnlySpan<byte> data);
}
