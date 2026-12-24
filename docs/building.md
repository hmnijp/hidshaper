# Building and project structure

## Requirements

- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

The application projects reference only the .NET/WPF/WinForms libraries (no NuGet packages). The test project uses xUnit packages. Runtime and external tool requirements are in the [manual](manual.md#requirements-and-dependencies).

## Build and test

```powershell
dotnet build HidShaper.sln
dotnet test HidShaper.sln
```

Build output is `src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe` (the `mappings\` folder is copied next to the executable by the project). Warnings are treated as errors (`TreatWarningsAsErrors` in `Directory.Build.props`), `<Version>` is `1.0.0`.

## Running

`hidshaper.exe` is a single entry point with two modes:

- no arguments (or `--gui`) - WPF GUI and tray icon;
- any other arguments - console CLI.

```powershell
# GUI
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe

# CLI
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe --help
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe profiles validate
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe run spacepilot-to-spacemouse-pro-wireless --attach

# or through the SDK
dotnet run --project src\HidShaper.App -- profiles validate
```

`HidShaper.App` is built as a console subsystem executable so CLI output works normally in PowerShell/cmd and redirection; when started as GUI without an existing console, the owned console window is hidden. The app manifest requires administrator privileges (`requireAdministrator`). See [manual.md](manual.md) for GUI/CLI usage.

## Project structure

```
src/
  HidShaper.Core/           class library
    Profiles/               DTOs, strict JSON loader, validator, resolver, describer,
                            scan/passthrough generators, known device catalog
    Sources/                ISourceDevice, Hid, RawInput, HidHide, Interception,
                            UsbIp client, DumpFile/Replay
    Dependencies/           dependency detection and minimum versions (usbip-win2, HidHide)
    Translation/            Bridge, RemapEngine, ReportCodec, FeatureReportBuilder
    Runtime/                BridgeSession, MonitorSession
    UsbIp/                  UsbIpServer, VirtualDevice, descriptors, framing, attach
    Storage/                AppPaths, SettingsStore, MappingsBootstrap
    Win32/                  TimerResolution
  HidShaper.Modules.Abstractions/  module contract: IAppModule, AppModuleContext
  HidShaper.Module.SpacePilotLcd/  SpacePilot LCD module: panel, service, sender, framebuffer,
                            pixel font, clock/settings/blank modules, settings
  HidShaper.App/            GUI + CLI entry point -> hidshaper.exe
    Cli/                    CLI commands and console helpers
    ModuleCatalog.cs        built-in module registry (settings, SpacePilot LCD)
    Themes/                 WPF theme resources (Modern.xaml)
    DependencyInstaller.cs  winget / GitHub release dependency installation
tests/
  HidShaper.Core.Tests/     xUnit tests
  fixtures/bridge/          golden regression traces for SpacePilot example profiles
mappings/
  device.schema.json        JSON Schema for devices/*.json
  profile.schema.json       JSON Schema for profiles/*.json
  devices/                  device descriptions (source / target / reports / features / lcd)
  profiles/                 mapping profiles (from / to / rules / settings / modules)
  known-devices.json        commercial device names for VID/PID pairs
installer/                  custom WinForms installer (Setup.cs, compiled with built-in csc)
scripts/
  release.ps1               publish + portable zip + setup exe
  wsl/                      WSL USB/IP input capture/parse scripts and WSL.md
docs/                       project documentation
```

## Release build

`scripts\release.ps1` expects the .NET 8 SDK and the .NET Framework 4.8 `csc.exe` built into Windows. It publishes a framework-dependent single-file `hidshaper.exe` for `win-x64` and creates in `release\`:

- `hidshaper-1.0.0-portable.zip` - `hidshaper.exe` + `mappings/` only;
- `hidshaper-1.0.0-setup.exe` - the same `hidshaper.exe` embedded into the custom installer (install folder, shortcuts, Apps & features entry, uninstaller, dependency checkboxes for .NET 8 Desktop Runtime / usbip-win2 / HidHide). The installer puts only `hidshaper.exe` and `Uninstall.exe` into `C:\Program Files\HidShaper`; first launch extracts built-in mappings into `%LOCALAPPDATA%\HidShaper\mappings`.

Default mappings are also embedded inside `hidshaper.exe` and extracted into the write root's `mappings/` only when no mappings directory is found.

## Where to go next

- [manual.md](manual.md) - manual: usage, GUI, CLI commands, dependencies, USB/IP, troubleshooting
- [settings.md](settings.md) - JSON schemas for devices, profiles and settings files
- [3dconnexion.md](3dconnexion.md), [keyboard.md](keyboard.md), [mouse.md](mouse.md), [joystick.md](joystick.md) - device references
- [scripts/wsl/WSL.md](../scripts/wsl/WSL.md) - WSL USB/IP test chain
