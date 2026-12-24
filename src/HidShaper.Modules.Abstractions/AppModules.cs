using System;
using System.Windows;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources.Hid;

namespace HidShaper.Modules.Abstractions;

/// <summary>Context supplied by the main window to GUI modules.</summary>
public sealed class AppModuleContext
{
    public required Func<ResolvedProfile?> CurrentProfile { get; init; }
    public required Func<string, HidDeviceInfo?> SelectedSourceInfoForRole { get; init; }
    public required Func<BridgeSession?> Session { get; init; }
    public required Func<string, string, int> GetFeatureFieldRaw { get; init; }
    public required Func<string> ManualOutputStatus { get; init; }
    public required Action<string> Log { get; init; }
}

/// <summary>A profile-enabled GUI module (tab content and its runtime behaviour).</summary>
public interface IAppModule
{
    string Id { get; }
    UIElement Content { get; }

    void Configure(ResolvedModule? module, AppModuleContext context);
    void RefreshSourceInfo();
    void Activate();
    void CloseDirectWriters();
    void Shutdown();
}
