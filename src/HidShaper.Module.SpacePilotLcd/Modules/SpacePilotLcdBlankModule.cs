using System;
namespace HidShaper.Module.SpacePilotLcd.Modules;

internal sealed class SpacePilotLcdBlankModule : ISpacePilotLcdModule
{
    public string Id => "blank";
    public string Name => "Blank (clear LCD)";
    public int IntervalMs => 1000;

    public void Render(SpacePilotLcdFrame frame, DateTime now)
    {
        frame.Clear();
    }
}
