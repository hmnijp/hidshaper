namespace HidShaper.Core.Translation;

/// <summary>Reusable buffer for reports produced by one <see cref="Bridge"/> call.</summary>
public sealed class BridgeOutput
{
    /// <summary>Input reports for the emulated device, each including its report id.</summary>
    public List<byte[]> Reports { get; } = [];

    /// <summary>Output reports for the source device (LED, vibration, ...), each including its report id.</summary>
    public List<byte[]> SourceOutputReports { get; } = [];

    /// <summary>Feature reports for the source device (e.g. display, brightness), each including its report id.</summary>
    public List<byte[]> SourceFeatureReports { get; } = [];

    public void Clear()
    {
        Reports.Clear();
        SourceOutputReports.Clear();
        SourceFeatureReports.Clear();
    }
}
