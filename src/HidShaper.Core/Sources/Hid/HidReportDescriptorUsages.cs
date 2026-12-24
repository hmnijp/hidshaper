using System;
using System.Collections.Generic;

namespace HidShaper.Core.Sources.Hid;

/// <summary>
/// Extracts top-level collection usages (Usage Page + Usage pairs) from a HID report
/// descriptor. Used to recognise the HID collections exposed by an emulated target device.
/// </summary>
public static class HidReportDescriptorUsages
{
    public static IReadOnlyList<(ushort UsagePage, ushort Usage)> TopLevel(ReadOnlySpan<byte> descriptor)
    {
        var result = new List<(ushort, ushort)>();
        var localUsages = new List<uint>();
        ushort usagePage = 0;
        var depth = 0;

        var i = 0;
        while (i < descriptor.Length)
        {
            var prefix = descriptor[i++];
            if (prefix == 0xFE)
            {
                // Long item: bDataSize, bLongItemTag, data.
                if (i + 2 > descriptor.Length)
                    break;
                var dataSize = descriptor[i++];
                i++;
                i += dataSize;
                continue;
            }

            var sizeCode = prefix & 0x03;
            var size = sizeCode == 3 ? 4 : sizeCode;
            if (i + size > descriptor.Length)
                break;

            uint value = 0;
            for (var b = 0; b < size; b++)
                value |= (uint)descriptor[i + b] << (8 * b);
            i += size;

            var type = (prefix >> 2) & 0x03;
            var tag = (prefix >> 4) & 0x0F;
            switch (type)
            {
                case 1: // Global
                    if (tag == 0)
                        usagePage = (ushort)(value & 0xFFFF);
                    break;

                case 2: // Local
                    if (tag == 0)
                        localUsages.Add(value);
                    break;

                case 0: // Main
                    if (tag == 0x0A) // Collection
                    {
                        if (depth == 0)
                        {
                            foreach (var raw in localUsages)
                            {
                                if (raw <= 0xFFFF)
                                    result.Add((usagePage, (ushort)raw));
                                else
                                    result.Add(((ushort)(raw >> 16), (ushort)(raw & 0xFFFF)));
                            }
                        }

                        depth++;
                    }
                    else if (tag == 0x0C && depth > 0) // End Collection
                    {
                        depth--;
                    }

                    localUsages.Clear();
                    break;
            }
        }

        return result;
    }
}
