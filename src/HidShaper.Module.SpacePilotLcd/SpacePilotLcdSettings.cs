using System;
using System.IO;
using System.Text.Json;
using HidShaper.Core.Storage;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>Persisted SpacePilot LCD module settings (per-user, not in profile JSON).</summary>
internal sealed class SpacePilotLcdSettings
{
    public string ModuleId { get; set; } = "clock:HourMinute";
    public bool Enabled { get; set; } = true;
    public string FontFamily { get; set; } = "";
    public bool FontBold { get; set; } = true;
    public bool FontItalic { get; set; }
    public int DateHeight { get; set; } = 14;
    public bool DateAtBottom { get; set; }
    public bool ShowWeekday { get; set; }

    public static SpacePilotLcdSettings Load()
    {
        var paths = AppPaths.Current;
        try
        {
            var path = paths.FindExistingFile(AppPaths.SpacePilotLcdSettingsFileName);
            if (path is not null)
            {
                var settings = JsonSerializer.Deserialize<SpacePilotLcdSettings>(File.ReadAllText(path));
                if (settings is not null)
                    return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return new SpacePilotLcdSettings();
    }

    public void Save(Action<string>? log = null)
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        AppPaths.Current.TryWriteAllText(
            AppPaths.SpacePilotLcdSettingsFileName,
            json,
            message => log?.Invoke("warning: " + message));
    }
}
