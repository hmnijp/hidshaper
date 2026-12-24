using System;
namespace HidShaper.Module.SpacePilotLcd.Modules;

internal interface ISpacePilotLcdModule
{
    string Id { get; }
    string Name { get; }
    int IntervalMs { get; }

    void Render(SpacePilotLcdFrame frame, DateTime now);
}
