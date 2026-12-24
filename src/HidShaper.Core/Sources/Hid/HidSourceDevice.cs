using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HidShaper.Core.Sources.Hid;

/// <summary>HID input source on Win32 (overlapped ReadFile, cancellable by timeout).</summary>
public sealed class HidSourceDevice : ISourceDevice
{
    private readonly HidDeviceInfo _info;
    private SafeFileHandle? _handle;
    private IntPtr _readEvent;
    private byte[]? _readBuffer;
    private GCHandle _bufferPin;
    private bool _disposed;

    public HidSourceDevice(HidDeviceInfo info) => _info = info;

    public HidDeviceInfo Info => _info;

    public string Description => $"hid {_info.VidPid} usage {_info.UsageText} \"{_info.Product}\"";

    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handle is not null)
            return;

        var handle = HidNative.CreateFileW(
            _info.DevicePath,
            HidNative.GenericRead | HidNative.GenericWrite,
            HidNative.FileShareRead | HidNative.FileShareWrite,
            IntPtr.Zero,
            HidNative.OpenExisting,
            HidNative.FileFlagOverlapped,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err == 5)
                throw new HidAccessDeniedException(_info);
            throw new IOException($"cannot open HID device \"{_info.Product}\" ({_info.DevicePath}): {Win32Message(err)}");
        }

        var ev = HidNative.CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
        if (ev == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"CreateEvent failed: {Win32Message(err)}");
        }

        var length = _info.InputReportLength > 0 ? _info.InputReportLength : 64;
        _readBuffer = new byte[Math.Max(length, 64)];
        _bufferPin = GCHandle.Alloc(_readBuffer, GCHandleType.Pinned);
        _handle = handle;
        _readEvent = ev;
    }

    public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
    {
        length = 0;
        ObjectDisposedException.ThrowIf(_disposed, this);
        var handle = _handle ?? throw new InvalidOperationException("device is not open");

        var overlapped = new HidNative.Overlapped { HEvent = _readEvent };
        if (!HidNative.ResetEvent(_readEvent))
            throw new IOException($"ResetEvent failed: {Win32Message(Marshal.GetLastWin32Error())}");

        var bufferPtr = _bufferPin.AddrOfPinnedObject();
        if (HidNative.ReadFile(handle, bufferPtr, _readBuffer!.Length, out var read, ref overlapped))
            return CopyOut(buffer, read, out length);

        var err = Marshal.GetLastWin32Error();
        if (err != HidNative.ErrorIoPending)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(HidSourceDevice));
            throw new IOException($"ReadFile failed: {Win32Message(err)}");
        }

        var wait = HidNative.WaitForSingleObject(_readEvent, timeoutMs < 0 ? HidNative.Infinite : (uint)timeoutMs);
        if (wait == HidNative.WaitTimeout)
        {
            // Timeout: cancel the pending IRP and wait for it to complete before reusing the event.
            HidNative.CancelIoEx(handle, ref overlapped);
            if (HidNative.GetOverlappedResult(handle, ref overlapped, out read, true))
                return CopyOut(buffer, read, out length);

            err = Marshal.GetLastWin32Error();
            if (err == HidNative.ErrorOperationAborted)
                return SourceReadResult.Timeout;
            if (_disposed)
                throw new ObjectDisposedException(nameof(HidSourceDevice));
            throw new IOException($"overlapped read failed: {Win32Message(err)}");
        }

        if (wait != HidNative.WaitObject0)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(HidSourceDevice));
            throw new IOException($"WaitForSingleObject failed: {Win32Message(Marshal.GetLastWin32Error())}");
        }

        if (!HidNative.GetOverlappedResult(handle, ref overlapped, out read, false))
        {
            err = Marshal.GetLastWin32Error();
            if (_disposed)
                throw new ObjectDisposedException(nameof(HidSourceDevice));
            throw new IOException($"overlapped read failed: {Win32Message(err)}");
        }

        return CopyOut(buffer, read, out length);
    }

    public void WriteOutput(ReadOnlySpan<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var handle = _handle ?? throw new InvalidOperationException("device is not open");
        var copy = report.ToArray();
        if (!HidNative.HidD_SetOutputReport(handle, copy, copy.Length))
            throw new IOException($"HidD_SetOutputReport failed: {Win32Message(Marshal.GetLastWin32Error())}");
    }

    public void WriteFeature(ReadOnlySpan<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var handle = _handle ?? throw new InvalidOperationException("device is not open");
        var length = Math.Max(_info.FeatureReportLength, report.Length);
        var copy = new byte[length];
        report.CopyTo(copy);
        if (!HidNative.HidD_SetFeature(handle, copy, copy.Length))
            throw new IOException($"HidD_SetFeature failed: {Win32Message(Marshal.GetLastWin32Error())}");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_handle is { } handle)
        {
            if (!handle.IsInvalid)
                HidNative.CancelAllIo(handle, IntPtr.Zero);
            handle.Dispose();
            _handle = null;
        }

        if (_readEvent != IntPtr.Zero)
        {
            HidNative.CloseHandle(_readEvent);
            _readEvent = IntPtr.Zero;
        }

        if (_bufferPin.IsAllocated)
            _bufferPin.Free();
        _readBuffer = null;
    }

    private SourceReadResult CopyOut(Span<byte> buffer, int read, out int length)
    {
        if (read <= 0)
        {
            length = 0;
            return SourceReadResult.Timeout;
        }

        length = Math.Min(read, buffer.Length);
        if (length > 0 && _readBuffer![0] == 0)
        {
            // Windows prepends a zero report-id byte to HID devices that do not use
            // report IDs. Profiles model such reports as id 0 without the ID byte, and
            // USB/IP interrupt-IN reports for unnumbered collections also omit it.
            length--;
            if (length == 0)
                return SourceReadResult.Timeout;
            _readBuffer.AsSpan(1, length).CopyTo(buffer);
            return SourceReadResult.Report;
        }

        _readBuffer.AsSpan(0, length).CopyTo(buffer);
        return SourceReadResult.Report;
    }

    private static string Win32Message(int err) => $"{new Win32Exception(err).Message} (0x{err:x8})";
}
