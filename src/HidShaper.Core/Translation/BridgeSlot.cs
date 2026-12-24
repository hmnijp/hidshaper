namespace HidShaper.Core.Translation;

/// <summary>
/// Stable <see cref="IFeatureReports"/> endpoint for the virtual device. The active
/// <see cref="Bridge"/> can be swapped at runtime (hot-reload of profile settings).
/// </summary>
internal sealed class BridgeSlot : IFeatureReports, IOutputReports
{
    private volatile Bridge? _bridge;

    public Bridge? Current => _bridge;

    public void Set(Bridge bridge) => _bridge = bridge;

    public byte[]? GetReport(int reportId) => _bridge?.GetReport(reportId);

    public byte[]? GetFeatureReport(int reportId) => _bridge?.GetFeatureReport(reportId);

    public void SetFeature(int reportId, ReadOnlySpan<byte> payload) => _bridge?.SetFeature(reportId, payload);

    public void SetOutputReport(int reportId, ReadOnlySpan<byte> payload) => _bridge?.SetOutputReport(reportId, payload);
}
