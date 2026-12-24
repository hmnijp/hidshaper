using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Modules.Abstractions;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>
/// SpacePilot LCD GUI module: owns the panel, SpacePilot LCD protocol/sender and all
/// device-specific wiring for the <c>spacepilot-lcd</c> profile module.
/// </summary>
public sealed class SpacePilotLcdModule : IAppModule
{
    /// <summary>Profile module metadata and validation owned by this module.</summary>
    public static ProfileModuleDefinition Definition { get; } = new(
        "spacepilot-lcd",
        "LCD",
        SupportsSource: true,
        Validate: ValidateProfileModule);

    private readonly SpacePilotLcdPanel _panel;
    private readonly object _sendGate = new();

    private AppModuleContext? _context;
    private ResolvedModule? _module;
    private string _role = "";
    private volatile HidDeviceInfo? _sourceInfo;
    private ISourceDevice? _directWriter;
    private string? _directWriterPath;

    public SpacePilotLcdModule()
    {
        _panel = new SpacePilotLcdPanel(GetSummaryLines);
    }

    public string Id => Definition.Id;

    public UIElement Content => _panel;

    public void Configure(ResolvedModule? module, AppModuleContext context)
    {
        _context = context;
        _module = module;
        _role = module?.Role ?? "";
        CloseDirectWriters();

        var lcd = ResolveLcd(module, context);
        if (lcd is not null)
        {
            RefreshSourceInfo();
            _panel.Configure(lcd, SendReport, context.Log);
        }
        else
        {
            _sourceInfo = null;
            _panel.Configure(null, _ => "LCD is not available");
        }
    }

    private static LcdBlock? ResolveLcd(ResolvedModule? module, AppModuleContext context)
    {
        if (module is null)
            return null;
        var profile = context.CurrentProfile();
        var role = profile?.SourceRoles.FirstOrDefault(r =>
            string.Equals(r.Role, module.Role, StringComparison.Ordinal));
        return role?.Document.Lcd;
    }

    private static void ValidateProfileModule(ProfileModuleContext context, Action<string, string> err)
    {
        if (context.Selection.Options.Additional is { Count: > 0 } extra)
            err(context.Where, $"unknown option(s) for module '{Definition.Id}': {string.Join(", ", extra.Keys)}");
        if (context.Role is { } role && role.Document.Lcd is null)
            err($"{context.Where}.source", $"source device '{role.Entry.Id}' has no 'lcd' block");
    }

    public void RefreshSourceInfo()
    {
        if (_module is null || _context is null)
        {
            _sourceInfo = null;
            return;
        }

        _sourceInfo = _context.SelectedSourceInfoForRole(_role);
    }

    public void Activate() => _panel.Activate();

    public void CloseDirectWriters()
    {
        lock (_sendGate)
            CloseDirectWriterLocked();
    }

    public void Shutdown()
    {
        CloseDirectWriters();
        _panel.Shutdown();
    }

    private string? SendReport(byte[] report)
    {
        var context = _context;
        if (context is null)
            return "LCD module is not configured";

        if (context.Session() is { } session)
            return session.SendSourceFeature(_role, report, log: false) ? null : "source feature write failed";

        if (_sourceInfo is not { } info)
            return "no source device selected";

        lock (_sendGate)
        {
            try
            {
                if (_directWriter is null || _directWriterPath != info.DevicePath)
                {
                    CloseDirectWriterLocked();
                    var writer = SourceFactory.Create(info);
                    writer.Open();
                    _directWriter = writer;
                    _directWriterPath = info.DevicePath;
                }

                _directWriter.WriteFeature(report);
                return null;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ProfileException or ObjectDisposedException)
            {
                CloseDirectWriterLocked();
                return ex.Message;
            }
        }
    }

    private void CloseDirectWriterLocked()
    {
        try
        {
            _directWriter?.Dispose();
        }
        catch (Exception)
        {
        }

        _directWriter = null;
        _directWriterPath = null;
    }

    private IReadOnlyList<string> GetSummaryLines()
    {
        var context = _context;
        var lines = new List<string> { "SPACEPILOT" };
        var profile = context?.CurrentProfile();
        lines.Add($"PROFILE {profile?.Id ?? "-"}");
        var info = context?.SelectedSourceInfoForRole("");
        lines.Add($"SOURCE {info?.VidPid ?? "-"}");
        var features = profile?.From.Features?.Set;
        var hasBrightness = features?.ContainsKey("brightness") == true;
        var bright = hasBrightness && context is not null
            ? context.GetFeatureFieldRaw("brightness", "value").ToString(CultureInfo.InvariantCulture)
            : "-";
        var outputs = context?.ManualOutputStatus() ?? "-";
        lines.Add($"BRIGHT {bright} OUTPUTS {outputs}");
        var hasDisplay = features?.ContainsKey("display") == true;
        var bl = !hasDisplay || context is null
            ? "-"
            : context.GetFeatureFieldRaw("display", "backlight_off") == 0 ? "ON" : "OFF";
        var inv = !hasDisplay || context is null
            ? "-"
            : context.GetFeatureFieldRaw("display", "invert") != 0 ? "ON" : "OFF";
        var clk = !hasDisplay || context is null
            ? "-"
            : context.GetFeatureFieldRaw("display", "clock") != 0 ? "ON" : "OFF";
        lines.Add($"DISP BL {bl} INV {inv} CLK {clk}");
        return lines;
    }
}
