using System;
using HidShaper.Core.Profiles;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>
/// Sends the LCD over SpacePilot HID feature reports: cursor, 7-column data / RLE pages
/// and the suppress report. Only changed pages are sent; the suppress report is refreshed
/// periodically.
/// </summary>
internal sealed class SpacePilotLcdSender
{
    private readonly Func<byte[], string?> _send;
    private readonly byte[][] _last;
    private readonly byte[] _cursorReport = new byte[SpacePilotLcdProtocol.CursorReportLength];
    private readonly byte[] _dataReport = new byte[1 + SpacePilotLcdProtocol.DataColumns];
    private readonly byte[] _rleReport = new byte[1 + SpacePilotLcdProtocol.RlePairs * SpacePilotLcdProtocol.RlePairSize];
    private readonly byte[] _suppressReport = new byte[1 + SpacePilotLcdProtocol.SuppressPayload.Length];
    private readonly int _keepAlivePeriodMs;
    private bool _haveLast;
    private bool _needSuppress = true;
    private DateTime _lastSuppress = DateTime.MinValue;

    public SpacePilotLcdSender(LcdBlock lcd, Func<byte[], string?> send)
    {
        _send = send;
        _keepAlivePeriodMs = Math.Max(0, lcd.Timing?.KeepAlivePeriodMs ?? SpacePilotLcdProtocol.DefaultKeepAlivePeriodMs);
        _cursorReport[0] = (byte)SpacePilotLcdProtocol.CursorReportId;
        _dataReport[0] = (byte)SpacePilotLcdProtocol.DataReportId;
        _rleReport[0] = (byte)SpacePilotLcdProtocol.RleReportId;
        _suppressReport[0] = (byte)SpacePilotLcdProtocol.SuppressReportId;
        SpacePilotLcdProtocol.SuppressPayload.CopyTo(_suppressReport, 1);
        _last = new byte[SpacePilotLcdProtocol.Pages][];
        for (var p = 0; p < SpacePilotLcdProtocol.Pages; p++)
            _last[p] = new byte[SpacePilotLcdProtocol.Width];
    }

    public string? LastError { get; private set; }

    public void Invalidate()
    {
        _haveLast = false;
        _needSuppress = true;
    }

    /// <summary>Sends changed pages. Returns the number of pages sent.</summary>
    public int SendFrame(SpacePilotLcdFrame frame, DateTime now)
    {
        LastError = null;
        if (_needSuppress ||
            (_keepAlivePeriodMs > 0 && (now - _lastSuppress).TotalMilliseconds >= _keepAlivePeriodMs))
        {
            if (!TrySend(_suppressReport))
                return 0;
            _needSuppress = false;
            _lastSuppress = now;
        }

        var sent = 0;
        for (var page = 0; page < SpacePilotLcdProtocol.Pages; page++)
        {
            var columns = frame.Page(page);
            if (_haveLast && SamePage(columns, _last[page], SpacePilotLcdProtocol.Width))
                continue;
            if (!SendPage(page, columns))
                return sent;
            Buffer.BlockCopy(columns, 0, _last[page], 0, SpacePilotLcdProtocol.Width);
            sent++;
        }

        _haveLast = true;
        return sent;
    }

    private bool SendPage(int page, byte[] columns)
    {
        _cursorReport[1] = (byte)page;
        _cursorReport[2] = 0;
        _cursorReport[3] = 0;
        if (!TrySend(_cursorReport))
            return false;

        const int width = SpacePilotLcdProtocol.Width;
        var start = 0;
        while (start < width)
        {
            var counts = new int[SpacePilotLcdProtocol.RlePairs];
            var patterns = new byte[SpacePilotLcdProtocol.RlePairs];
            var pk = 0;
            patterns[0] = columns[start];
            counts[0] = 1;
            var i = start + 1;
            for (; i < width; i++)
            {
                if (columns[i] == patterns[pk])
                {
                    counts[pk]++;
                }
                else
                {
                    pk++;
                    if (pk >= SpacePilotLcdProtocol.RlePairs)
                        break;
                    patterns[pk] = columns[i];
                    counts[pk] = 1;
                }
            }

            var advance = i - start;
            if (advance > SpacePilotLcdProtocol.DataColumns)
            {
                FillRle(counts, patterns);
                if (!TrySend(_rleReport))
                    return false;
                start += advance;
            }
            else
            {
                FillData(columns, start);
                if (!TrySend(_dataReport))
                    return false;
                start += SpacePilotLcdProtocol.DataColumns;
            }
        }

        return true;
    }

    private void FillData(byte[] columns, int start)
    {
        for (var k = 0; k < SpacePilotLcdProtocol.DataColumns; k++)
        {
            var index = start + k;
            _dataReport[1 + k] = index < SpacePilotLcdProtocol.Width ? columns[index] : (byte)0;
        }
    }

    private void FillRle(int[] counts, byte[] patterns)
    {
        for (var k = 0; k < SpacePilotLcdProtocol.RlePairs; k++)
        {
            var offset = 1 + k * SpacePilotLcdProtocol.RlePairSize;
            _rleReport[offset] = (byte)Math.Min(255, counts[k]);
            _rleReport[offset + 1] = patterns[k];
        }
    }

    private bool TrySend(byte[] report)
    {
        var error = _send(report);
        if (error is null)
            return true;
        LastError = error;
        Invalidate();
        return false;
    }

    private static bool SamePage(byte[] current, byte[] previous, int width)
    {
        for (var i = 0; i < width; i++)
        {
            if (current[i] != previous[i])
                return false;
        }

        return true;
    }
}
