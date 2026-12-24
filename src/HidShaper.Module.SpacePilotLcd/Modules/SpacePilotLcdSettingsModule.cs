using System;
using System.Collections.Generic;
using System.Linq;
namespace HidShaper.Module.SpacePilotLcd.Modules;

/// <summary>LCD summary of the current application/device settings (pixel font, 5x7).</summary>
internal sealed class SpacePilotLcdSettingsModule : ISpacePilotLcdModule
{
    private readonly Func<IReadOnlyList<string>> _lines;

    public SpacePilotLcdSettingsModule(Func<IReadOnlyList<string>> lines)
    {
        _lines = lines;
    }

    public string Id => "settings";
    public string Name => "Settings summary";
    public int IntervalMs => 2000;

    public void Render(SpacePilotLcdFrame frame, DateTime now)
    {
        var lines = _lines().Take(5).ToList();
        if (lines.Count == 0)
            lines.Add("SPACEPILOT");

        frame.Clear();

        var scale = 1;
        var maxLen = lines.Max(line => line.Length);
        if (SpacePilotLcdPixelFont.MeasureWidth(new string('A', maxLen), 2) <= SpacePilotLcdFrame.Width - 4 &&
            (lines.Count * SpacePilotLcdPixelFont.GlyphHeight + (lines.Count - 1) * 2) * 2 <= SpacePilotLcdFrame.Height - 2)
        {
            scale = 2;
        }

        var glyphH = SpacePilotLcdPixelFont.GlyphHeight * scale;
        var n = lines.Count;
        var step = n > 1
            ? Math.Min(glyphH + 4, (SpacePilotLcdFrame.Height - glyphH - 2) / (n - 1))
            : 0;
        if (n > 1 && step < glyphH + 1)
            step = glyphH + 1;
        var total = glyphH + step * (n - 1);
        var y = Math.Max(0, (SpacePilotLcdFrame.Height - total) / 2);

        foreach (var line in lines)
        {
            SpacePilotLcdPixelFont.Draw(frame, line, 2, y, scale);
            y += step;
        }
    }
}
