using System.ComponentModel;
using System.Runtime.InteropServices;

namespace HidShaper.Core.Sources.Hid;

/// <summary>
/// Reads a HID report descriptor from a present HID collection. Windows does not expose the
/// raw descriptor to HID clients, so the descriptor is reconstructed from the preparsed data
/// (capabilities grouped by report id and bit position), with input, output and feature reports.
/// </summary>
public static class HidReportDescriptorReader
{
    public const int MaxDescriptorLength = 4096;

    public static byte[] Read(HidDeviceInfo info)
    {
        using var handle = HidNative.CreateFileW(
            info.DevicePath,
            0,
            HidNative.FileShareRead | HidNative.FileShareWrite,
            IntPtr.Zero,
            HidNative.OpenExisting,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"cannot open HID device \"{info.Product}\" ({info.DevicePath}) to read its report descriptor: " +
                new Win32Exception(err).Message);
        }

        if (!HidNative.HidD_GetPreparsedData(handle, out var preparsed))
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"HidD_GetPreparsedData failed for \"{info.Product}\" ({info.VidPid}): {new Win32Exception(err).Message}");
        }

        try
        {
            return HidPreparsedDescriptor.Reconstruct(preparsed, info);
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
    }

    /// <summary>Reads the input report capabilities (report id, bit offsets, usages, ranges).</summary>
    public static IReadOnlyList<HidInputCap> ReadInputCaps(HidDeviceInfo info)
    {
        using var handle = HidNative.CreateFileW(
            info.DevicePath,
            0,
            HidNative.FileShareRead | HidNative.FileShareWrite,
            IntPtr.Zero,
            HidNative.OpenExisting,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"cannot open HID device \"{info.Product}\" ({info.DevicePath}) to read its capabilities: " +
                new Win32Exception(err).Message);
        }

        if (!HidNative.HidD_GetPreparsedData(handle, out var preparsed))
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"HidD_GetPreparsedData failed for \"{info.Product}\" ({info.VidPid}): {new Win32Exception(err).Message}");
        }

        try
        {
            return HidPreparsedDescriptor.ReadInputCaps(preparsed, info);
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
    }
}

/// <summary>
/// Reconstructs an equivalent HID report descriptor from the documented Windows preparsed
/// capabilities layout (the same approach as hidapi's Windows descriptor reconstruction):
/// capabilities are sorted by report id and bit offset, gaps are filled with constant padding.
/// Collection hierarchy, aliases and string/designator indices are flattened.
/// </summary>
internal static class HidPreparsedDescriptor
{
    private const int PreparsedCapsOffset = 44;
    private const int CapSize = 104;
    private const int ReportTypes = 3; // input, output, feature

    private const int ItemInput = 0x80;
    private const int ItemOutput = 0x90;
    private const int ItemFeature = 0xB0;
    private const int ItemCollection = 0xA0;
    private const int ItemCollectionEnd = 0xC0;
    private const int GlobalUsagePage = 0x04;
    private const int GlobalLogicalMin = 0x14;
    private const int GlobalLogicalMax = 0x24;
    private const int GlobalPhysicalMin = 0x34;
    private const int GlobalPhysicalMax = 0x44;
    private const int GlobalUnitExponent = 0x54;
    private const int GlobalUnit = 0x64;
    private const int GlobalReportSize = 0x74;
    private const int GlobalReportId = 0x84;
    private const int GlobalReportCount = 0x94;
    private const int LocalUsage = 0x08;
    private const int LocalUsageMin = 0x18;
    private const int LocalUsageMax = 0x28;

    private sealed record CapInfo(
        int ReportId, ushort UsagePage, bool IsButton, bool IsRange, bool IsPadding, bool IsAlias,
        int FirstBit, int LastBit, int ReportSize, int ReportCount, int UsageMin, int UsageMax,
        int LogicalMin, int LogicalMax, int PhysicalMin, int PhysicalMax, uint Units, uint UnitsExp,
        int BitField);

    public static List<HidInputCap> ReadInputCaps(IntPtr preparsed, HidDeviceInfo info)
    {
        ValidateMagic(preparsed, info);
        var firstCaps = ReadUInt16(preparsed, 16);
        var lastCaps = ReadUInt16(preparsed, 16 + 4);
        var result = new List<HidInputCap>();
        for (var index = firstCaps; index < lastCaps; index++)
        {
            var cap = ReadCap(preparsed, PreparsedCapsOffset + index * CapSize);
            if (cap is null)
                continue;
            result.Add(new HidInputCap(
                cap.ReportId, cap.UsagePage, cap.IsButton, cap.IsRange, cap.IsPadding, cap.IsAlias,
                cap.FirstBit, cap.LastBit, cap.ReportSize, cap.ReportCount, cap.UsageMin, cap.UsageMax,
                cap.LogicalMin, cap.LogicalMax, cap.BitField));
        }

        return result;
    }

    private static void ValidateMagic(IntPtr preparsed, HidDeviceInfo info)
    {
        // The magic key guards against layout changes in the undocumented preparsed structure.
        if (Marshal.ReadInt32(preparsed, 0) != 0x50646948 || Marshal.ReadInt32(preparsed, 4) != 0x52444B20)
            throw new IOException($"unsupported HID preparsed data layout for \"{info.Product}\"");
    }

    public static byte[] Reconstruct(IntPtr preparsed, HidDeviceInfo info)
    {
        ValidateMagic(preparsed, info);

        var firstCaps = new int[ReportTypes];
        var lastCaps = new int[ReportTypes];
        var byteLengths = new int[ReportTypes];
        for (var t = 0; t < ReportTypes; t++)
        {
            var offset = 16 + t * 8;
            firstCaps[t] = ReadUInt16(preparsed, offset);
            lastCaps[t] = ReadUInt16(preparsed, offset + 4);
            byteLengths[t] = ReadUInt16(preparsed, offset + 6);
        }

        var groups = new List<CapInfo>[ReportTypes];
        var usesReportIds = false;
        for (var t = 0; t < ReportTypes; t++)
        {
            groups[t] = [];
            for (var index = firstCaps[t]; index < lastCaps[t]; index++)
            {
                var cap = ReadCap(preparsed, PreparsedCapsOffset + index * CapSize);
                if (cap is null)
                    continue;
                groups[t].Add(cap);
                if (cap.ReportId != 0)
                    usesReportIds = true;
            }
        }

        var descriptor = new DescriptorWriter();
        descriptor.WriteItem(GlobalUsagePage, info.UsagePage);
        descriptor.WriteItem(LocalUsage, info.Usage);
        descriptor.WriteItem(ItemCollection, 0x01); // Application

        for (var t = 0; t < ReportTypes; t++)
        {
            foreach (var report in groups[t].GroupBy(c => c.ReportId).OrderBy(g => g.Key))
            {
                var ordered = report
                    .OrderBy(c => c.FirstBit)
                    .ThenBy(c => c.IsAlias ? 1 : 0)
                    .ToList();
                if (usesReportIds)
                    descriptor.WriteItem(GlobalReportId, (ulong)report.Key);

                var cursorBit = 0;
                var lastUsagePage = -1;
                foreach (var cap in ordered)
                {
                    // Aliased capabilities repeat the same bits: only the last (preferred)
                    // entry carries the bits in the report descriptor.
                    if (cap.IsAlias)
                        continue;
                    if (cap.FirstBit < cursorBit)
                        continue;

                    if (cap.FirstBit > cursorBit)
                    {
                        WritePadding(descriptor, t, cap.FirstBit - cursorBit);
                        cursorBit = cap.FirstBit;
                    }

                    if (cap.UsagePage != lastUsagePage)
                    {
                        descriptor.WriteItem(GlobalUsagePage, cap.UsagePage);
                        lastUsagePage = cap.UsagePage;
                    }


                    if (cap.IsPadding)
                    {
                        descriptor.WriteItem(GlobalReportSize, (ulong)Math.Max(1, cap.ReportSize));
                        descriptor.WriteItem(GlobalReportCount, (ulong)Math.Max(1, cap.ReportCount));
                        descriptor.WriteItem(MainItem(t), 0x03); // Constant, Array, Absolute
                    }
                    else
                    {
                        WriteCap(descriptor, t, cap);
                    }

                    cursorBit = cap.LastBit + 1;
                }

                // Pad each report to a whole byte.
                var remainder = cursorBit % 8;
                if (remainder != 0)
                {
                    WritePadding(descriptor, t, 8 - remainder);
                    cursorBit += 8 - remainder;
                }

                // Unnumbered devices have exactly one report per type: preserve trailing
                // constant bytes known from the report byte length (includes the id byte).
                if (!usesReportIds && byteLengths[t] > 1)
                {
                    var targetBits = (byteLengths[t] - 1) * 8;
                    if (targetBits > cursorBit)
                        WritePadding(descriptor, t, targetBits - cursorBit);
                }
            }
        }

        descriptor.WriteItem(ItemCollectionEnd, 0);
        if (descriptor.Length == 0 || descriptor.Length > HidReportDescriptorReader.MaxDescriptorLength)
        {
            throw new IOException(
                $"reconstructed HID report descriptor for \"{info.Product}\" has unsupported length {descriptor.Length}");
        }

        return descriptor.ToArray();
    }

    private static void WriteCap(DescriptorWriter descriptor, int reportType, CapInfo cap)
    {
        var main = MainItem(reportType);
        if (cap.IsButton)
        {
            if (cap.IsRange)
            {
                descriptor.WriteItem(LocalUsageMin, (ulong)cap.UsageMin);
                descriptor.WriteItem(LocalUsageMax, (ulong)cap.UsageMax);
            }
            else
            {
                descriptor.WriteItem(LocalUsage, (ulong)cap.UsageMin);
            }

            var logicalMin = cap.LogicalMin;
            var logicalMax = cap.LogicalMax;
            if (logicalMin == 0 && logicalMax == 0)
                logicalMax = 1;
            descriptor.WriteItem(GlobalLogicalMin, (long)logicalMin, signed: true);
            descriptor.WriteItem(GlobalLogicalMax, (long)logicalMax, signed: true);
            descriptor.WriteItem(GlobalPhysicalMin, 0, signed: true);
            descriptor.WriteItem(GlobalPhysicalMax, 0, signed: true);
            descriptor.WriteItem(GlobalUnitExponent, 0);
            descriptor.WriteItem(GlobalUnit, 0);
            descriptor.WriteItem(GlobalReportSize, (ulong)Math.Max(1, cap.ReportSize));
            descriptor.WriteItem(GlobalReportCount, (ulong)Math.Max(1, cap.ReportCount));
            descriptor.WriteItem(main, (ulong)(cap.BitField != 0 ? cap.BitField : 0x02));
            return;
        }

        if (cap.IsRange)
        {
            descriptor.WriteItem(LocalUsageMin, (ulong)cap.UsageMin);
            descriptor.WriteItem(LocalUsageMax, (ulong)cap.UsageMax);
        }
        else
        {
            descriptor.WriteItem(LocalUsage, (ulong)cap.UsageMin);
        }

        descriptor.WriteItem(GlobalLogicalMin, (long)cap.LogicalMin, signed: true);
        descriptor.WriteItem(GlobalLogicalMax, (long)cap.LogicalMax, signed: true);
        descriptor.WriteItem(GlobalPhysicalMin, (long)cap.PhysicalMin, signed: true);
        descriptor.WriteItem(GlobalPhysicalMax, (long)cap.PhysicalMax, signed: true);
        descriptor.WriteItem(GlobalUnitExponent, cap.UnitsExp);
        descriptor.WriteItem(GlobalUnit, cap.Units);
        descriptor.WriteItem(GlobalReportSize, (ulong)Math.Max(1, cap.ReportSize));
        descriptor.WriteItem(GlobalReportCount, (ulong)Math.Max(1, cap.ReportCount));
        descriptor.WriteItem(main, (ulong)cap.BitField);
    }

    private static void WritePadding(DescriptorWriter descriptor, int reportType, int bits)
    {
        if (bits <= 0)
            return;
        if (bits % 8 == 0)
        {
            descriptor.WriteItem(GlobalReportSize, 8);
            descriptor.WriteItem(GlobalReportCount, (ulong)(bits / 8));
        }
        else
        {
            descriptor.WriteItem(GlobalReportSize, 1);
            descriptor.WriteItem(GlobalReportCount, (ulong)bits);
        }

        descriptor.WriteItem(MainItem(reportType), 0x03); // Constant, Array, Absolute
    }

    private static int MainItem(int reportType) => reportType switch
    {
        0 => ItemInput,
        1 => ItemOutput,
        _ => ItemFeature,
    };

    private static CapInfo? ReadCap(IntPtr preparsed, int offset)
    {
        var reportId = Marshal.ReadByte(preparsed, offset + 2);
        var bitPosition = Marshal.ReadByte(preparsed, offset + 3);
        var reportSize = ReadUInt16(preparsed, offset + 4);
        var reportCount = ReadUInt16(preparsed, offset + 6);
        var bytePosition = ReadUInt16(preparsed, offset + 8);
        var flags = Marshal.ReadByte(preparsed, offset + 24);
        var isPadding = (flags & 0x02) != 0;
        var isButton = (flags & 0x04) != 0;
        var isRange = (flags & 0x10) != 0;
        var isAlias = (flags & 0x20) != 0;
        var usagePage = ReadUInt16(preparsed, offset + 0);
        var bitField = Marshal.ReadInt32(preparsed, offset + 12);

        // Skip caps that carry no bits (for example pure collection markers).
        if (reportSize == 0 || reportCount == 0)
            return null;

        var firstBit = (bytePosition - 1) * 8 + bitPosition;
        var lastBit = firstBit + reportSize * reportCount - 1;
        if (firstBit < 0 || lastBit < firstBit)
            return null;

        var usageMin = ReadUInt16(preparsed, offset + 60);
        var usageMax = ReadUInt16(preparsed, offset + 62);
        if (!isRange)
            usageMax = usageMin;

        int logicalMin, logicalMax, physicalMin, physicalMax;
        if (isButton)
        {
            logicalMin = Marshal.ReadInt32(preparsed, offset + 76);
            logicalMax = Marshal.ReadInt32(preparsed, offset + 80);
            physicalMin = 0;
            physicalMax = 0;
        }
        else
        {
            logicalMin = Marshal.ReadInt32(preparsed, offset + 80);
            logicalMax = Marshal.ReadInt32(preparsed, offset + 84);
            physicalMin = Marshal.ReadInt32(preparsed, offset + 88);
            physicalMax = Marshal.ReadInt32(preparsed, offset + 92);
        }

        var units = (uint)Marshal.ReadInt32(preparsed, offset + 96);
        var unitsExp = (uint)Marshal.ReadInt32(preparsed, offset + 100);
        return new CapInfo(
            reportId, usagePage, isButton, isRange, isPadding, isAlias,
            firstBit, lastBit, reportSize, Math.Max(1, (int)reportCount), usageMin, usageMax,
            logicalMin, logicalMax, physicalMin, physicalMax, units, unitsExp, bitField);
    }

    private static ushort ReadUInt16(IntPtr ptr, int offset) =>
        unchecked((ushort)Marshal.ReadInt16(ptr, offset));

    private sealed class DescriptorWriter
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public byte[] ToArray() => [.. _bytes];

        public void WriteItem(int baseCode, ulong data) => WriteItem(baseCode, unchecked((long)data), signed: false);

        public void WriteItem(int baseCode, long data, bool signed)
        {
            if ((baseCode & 0x03) != 0)
                throw new ArgumentException("HID item prefix must have zero size bits", nameof(baseCode));
            if (baseCode == ItemCollectionEnd)
            {
                _bytes.Add((byte)ItemCollectionEnd);
                return;
            }

            int size;
            if (signed)
            {
                size = data is >= -128 and <= 127 ? 1 : data is >= -32768 and <= 32767 ? 2 : 4;
            }
            else
            {
                size = data is >= 0 and <= 0xFF ? 1 : data is >= 0 and <= 0xFFFF ? 2 : 4;
            }

            _bytes.Add((byte)(baseCode + size));
            var value = data;
            for (var i = 0; i < size; i++)
            {
                _bytes.Add((byte)(value & 0xFF));
                value >>= 8;
            }
        }
    }
}
