using System;
using System.Globalization;

namespace HidShaper.Module.SpacePilotLcd.Modules;

internal enum SpacePilotLcdClockPreset
{
    HourMinute,
    HourMinuteSecond,
    DateHourMinute,
    DateHourMinuteSecond,
}

internal sealed class SpacePilotLcdClockModule : ISpacePilotLcdModule
{
    public SpacePilotLcdClockPreset Preset { get; set; }
    public string FontFamily { get; set; } = SpacePilotLcdGlyphFactory.PickDefaultClockFont();
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public int DateHeight { get; set; } = 14;
    public bool DateAtBottom { get; set; }
    public bool ShowWeekday { get; set; }

    public const int DateHeightMin = 7;
    public const int DateHeightMax = 28;

    public SpacePilotLcdClockModule(SpacePilotLcdClockPreset preset)
    {
        Preset = preset;
    }

    public string Id => "clock:" + Preset;

    public string Name => Preset switch
    {
        SpacePilotLcdClockPreset.HourMinute => "Clock  HH:mm",
        SpacePilotLcdClockPreset.HourMinuteSecond => "Clock  HH:mm:ss",
        SpacePilotLcdClockPreset.DateHourMinute => "Clock  date + HH:mm",
        SpacePilotLcdClockPreset.DateHourMinuteSecond => "Clock  date + HH:mm:ss",
        _ => "Clock",
    };

    private bool HasSeconds => Preset is SpacePilotLcdClockPreset.HourMinuteSecond or SpacePilotLcdClockPreset.DateHourMinuteSecond;
    private bool HasDate => Preset is SpacePilotLcdClockPreset.DateHourMinute or SpacePilotLcdClockPreset.DateHourMinuteSecond;

    public int IntervalMs => HasSeconds ? 200 : 1000;

    public void Render(SpacePilotLcdFrame frame, DateTime now)
    {
        var time = now.ToString(HasSeconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
        var date = "";
        if (HasDate)
        {
            date = now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (ShowWeekday)
            {
                var weekday = now.ToString("ddd", CultureInfo.CurrentCulture).TrimEnd('.');
                if (!string.IsNullOrWhiteSpace(weekday))
                    date = weekday + " " + date;
            }
        }

        var family = string.IsNullOrWhiteSpace(FontFamily) ? SpacePilotLcdGlyphFactory.PickDefaultClockFont() : FontFamily;

        frame.Clear();

        if (!HasDate)
        {
            var bigSet = SpacePilotLcdGlyphFactory.ChooseSet(family, Bold, Italic, time, SpacePilotLcdFrame.Width - 8, SpacePilotLcdFrame.Height - 8);
            var x = (SpacePilotLcdFrame.Width - bigSet.MeasureWidth(time)) / 2;
            var y = (SpacePilotLcdFrame.Height - bigSet.InkHeight) / 2;
            frame.DrawText(bigSet, time, x, y);
            return;
        }

        // Date is a small line: built-in 5x7 pixel font, height in whole pixels.
        var dateH = Math.Clamp(DateHeight, DateHeightMin, DateHeightMax);
        while (dateH > DateHeightMin && SpacePilotLcdPixelFont.MeasureWidthSized(date, dateH) > SpacePilotLcdFrame.Width - 4)
            dateH--;
        const int gap = 3;
        var maxTimeH = Math.Max(12, SpacePilotLcdFrame.Height - dateH - gap - 2);
        var timeSet = SpacePilotLcdGlyphFactory.ChooseSet(family, Bold, Italic, time, SpacePilotLcdFrame.Width - 8, maxTimeH);
        var total = dateH + gap + timeSet.InkHeight;
        var top = Math.Max(0, (SpacePilotLcdFrame.Height - total) / 2);

        var tx = (SpacePilotLcdFrame.Width - timeSet.MeasureWidth(time)) / 2;
        var dx = (SpacePilotLcdFrame.Width - SpacePilotLcdPixelFont.MeasureWidthSized(date, dateH)) / 2;
        if (DateAtBottom)
        {
            frame.DrawText(timeSet, time, tx, top);
            SpacePilotLcdPixelFont.DrawSized(frame, date, dx, top + timeSet.InkHeight + gap, dateH);
        }
        else
        {
            SpacePilotLcdPixelFont.DrawSized(frame, date, dx, top, dateH);
            frame.DrawText(timeSet, time, tx, top + dateH + gap);
        }
    }
}
