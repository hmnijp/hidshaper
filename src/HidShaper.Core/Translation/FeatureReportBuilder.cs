using HidShaper.Core.Profiles;

namespace HidShaper.Core.Translation;

/// <summary>Builds a full HID feature report (report id + payload) from a feature definition and field values.</summary>
public static class FeatureReportBuilder
{
    public static int DefaultValue(FeatureField field) => field.Default ?? 0;

    public static byte[] Build(FeatureReportDefinition definition, IReadOnlyDictionary<string, int> values)
    {
        var report = new byte[ProfileValidator.FeatureReportLength(definition)];
        report[0] = (byte)definition.Id;
        foreach (var field in definition.Fields ?? [])
        {
            var value = values.TryGetValue(field.Name, out var current) ? current : DefaultValue(field);
            if (field.Bit is { } bit)
            {
                if (value != 0 && field.Offset + 1 < report.Length)
                    report[1 + field.Offset] |= (byte)(1 << bit);
                continue;
            }

            if (field.Type is null)
                continue;
            var unsigned = value < 0 ? 0UL : (ulong)value;
            if (field.Mask is { } mask)
                unsigned &= (ulong)mask;
            ReportCodec.WriteUnsigned(report.AsSpan(1), field.Offset, field.Type, unsigned);
        }

        return report;
    }
}
