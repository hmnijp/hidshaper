namespace HidShaper.Core;

/// <summary>
/// Answers feature / GET_REPORT requests coming from the host for the emulated
/// device. Implemented by the translation bridge, which knows the target reports.
/// </summary>
public interface IFeatureReports
{
    /// <summary>Report payload without the report id, or null when the report is unknown.</summary>
    byte[]? GetReport(int reportId);

    /// <summary>
    /// Answers GET_REPORT for a feature report: the last state written by the host, or the
    /// target definitions defaults, or null when the feature report is unknown.
    /// </summary>
    byte[]? GetFeatureReport(int reportId);

    /// <summary>Handles a HID feature report written by the host (payload without the report id).</summary>
    void SetFeature(int reportId, ReadOnlySpan<byte> payload);
}

/// <summary>Handles HID output reports written by the host (payload without the report id).</summary>
public interface IOutputReports
{
    void SetOutputReport(int reportId, ReadOnlySpan<byte> payload);
}
