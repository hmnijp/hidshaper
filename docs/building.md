# Building and project structure

## Requirements

- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe`; winget `JRSoftware.InnoSetup`) - needed only to build the setup executable

The application projects reference only the .NET/WPF/WinForms libraries (no NuGet packages). The test project uses xUnit packages. Runtime and external tool requirements are in the [manual](manual.md#requirements-and-dependencies).

## Build and test

```powershell
dotnet build HidShaper.sln
dotnet test HidShaper.sln
```

Build output is `src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe` (the `mappings\` folder is copied next to the executable by the project). Warnings are treated as errors (`TreatWarningsAsErrors` in `Directory.Build.props`), `<Version>` is `1.0.2`.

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
    DependencyInstaller.cs  winget launcher (visible console; no downloads)
tests/
  HidShaper.Core.Tests/     xUnit tests
  fixtures/bridge/          golden regression traces for SpacePilot example profiles
mappings/
  device.schema.json        JSON Schema for devices/*.json
  profile.schema.json       JSON Schema for profiles/*.json
  devices/                  device descriptions (source / target / reports / features / lcd)
  profiles/                 mapping profiles (from / to / rules / settings / modules)
  known-devices.json        commercial device names for VID/PID pairs
installer/                  Inno Setup 6 script (HidShaper.iss: dependency links and copyable winget commands, installs hidshaper.exe only)
scripts/
  release.ps1               publish + portable zip + Inno Setup exe + checksums
  wsl/                      WSL USB/IP input capture/parse scripts and WSL.md
docs/                       project documentation
```

## Release build

`scripts\release.ps1` expects the .NET 8 SDK and Inno Setup 6 (`ISCC.exe` in `%LOCALAPPDATA%\Programs\Inno Setup 6`, Program Files or `PATH`). By default it signs `hidshaper.exe` and the setup executable with `signtool.exe`: set `HIDSHAPER_SIGN_THUMBPRINT` or `HIDSHAPER_SIGN_PFX` together with `HIDSHAPER_SIGN_PFX_PASSWORD`. For a local unsigned build pass `-SkipSign`.

The script publishes a framework-dependent single-file `hidshaper.exe` for `win-x64` and creates in `release\`:

- `hidshaper-<version>-portable.zip` - `hidshaper.exe` + `mappings/` only;
- `hidshaper-<version>-setup.exe` - Inno Setup installer. Its first page shows `.NET 8 Desktop Runtime`, `usbip-win2` and optional `HidHide` with clickable homepages, direct installer links, an `Installed` / `Not detected` status (checked from files, registry and `PATH`), copyable `winget CLI setup` commands and a **Recheck statuses** button; the installer does not install or download dependencies. It puts only `hidshaper.exe` into `C:\Program Files\HidShaper` and uses the standard Inno uninstaller; on upgrade it removes the old custom `Uninstall.exe` and uninstall registry key;
- `SHA256SUMS.txt` - SHA-256 checksums of the portable zip and setup executable.

Default mappings are also embedded inside `hidshaper.exe` and extracted into the write root's `mappings/` only when no mappings directory is found.

## Where to go next

- [manual.md](manual.md) - manual: usage, GUI, CLI commands, dependencies, USB/IP, troubleshooting
- [settings.md](settings.md) - JSON schemas for devices, profiles and settings files
- [3dconnexion.md](3dconnexion.md), [keyboard.md](keyboard.md), [mouse.md](mouse.md), [joystick.md](joystick.md) - device references
- [scripts/wsl/WSL.md](../scripts/wsl/WSL.md) - WSL USB/IP test chain
