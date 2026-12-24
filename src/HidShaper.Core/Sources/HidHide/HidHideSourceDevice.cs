using HidShaper.Core.Sources.Hid;

namespace HidShaper.Core.Sources.HidHide;

/// <summary>
/// Raw HID source for a device hidden by HidHide and allow-listed for this application.
/// Reads are identical to <see cref="HidSourceDevice"/>; access errors get HidHide-specific
/// hints instead of the Raw Input suggestion.
/// </summary>
public sealed class HidHideSourceDevice : ISourceDevice
{
    private readonly HidDeviceInfo _info;
    private readonly HidSourceDevice _inner;

    public HidHideSourceDevice(HidDeviceInfo info)
    {
        _info = info;
        _inner = new HidSourceDevice(info);
    }

    public string Description => $"hidhide {_info.VidPid} usage {_info.UsageText} \"{_info.Product}\"";

    public void Open()
    {
        try
        {
            _inner.Open();
        }
        catch (HidAccessDeniedException)
        {
            throw HidAccessDeniedException.ForHidHide(_info);
        }
    }

    public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length) =>
        _inner.Read(buffer, timeoutMs, out length);

    public void WriteOutput(ReadOnlySpan<byte> report) => _inner.WriteOutput(report);

    public void WriteFeature(ReadOnlySpan<byte> report) => _inner.WriteFeature(report);

    public void Dispose() => _inner.Dispose();
}
