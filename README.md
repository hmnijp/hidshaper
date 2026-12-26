# HidShaper

**Universal HID translator & USB/IP emulator** for Windows on .NET 8.

HidShaper lets you present one USB HID device as another virtual USB HID device: remap buttons, translate axes and forward data using simple JSON profiles, with USB/IP as the transport under the hood. It was originally created to give legacy 3Dconnexion devices a second life after modern software support ended, presenting them as a similar current device, and was later extended to redirect input from any HID device.

```mermaid
flowchart LR
    source{{"Source device<br/>(e.g. SpacePilot)"}} --> hidshaper[["HidShaper<br/>(JSON mapping)"]]
    remote@{ shape: cloud, label: "Remote device<br/>(client mode)" } -. "USB/IP over TCP" .-> hidshaper
    hidshaper -- "USB/IP over TCP" --> local{{"Local virtual<br/>target device"}}
    hidshaper -. "USB/IP over TCP" .-> remoteTarget@{ shape: cloud, label: "Remote virtual<br/>target device" }
    local --> apps["Windows<br/>applications"]
    remoteTarget --> remoteApps["Remote PC or VM<br/>(Linux or Windows)"]
```

## Documentation

- [Manual](docs/manual.md) - GUI, CLI commands, profiles, sources/transports, USB/IP, dependencies, troubleshooting
- [JSON schemas and settings](docs/settings.md) - device, profile and settings files
- Devices: [3Dconnexion](docs/3dconnexion.md), [keyboard](docs/keyboard.md), [mouse](docs/mouse.md), [joystick/gamepad](docs/joystick.md)
- [Build from source and project structure](docs/building.md)

## Quick start

Download a release from [github.com/hmnijp/hidshaper/releases](https://github.com/hmnijp/hidshaper/releases), run `hidshaper.exe`, choose one of the ready-made [profiles](docs/manual.md#profiles) or create your own, select the source device and press **Start**.

CLI:
```powershell
.\hidshaper.exe run generic-mouse-passthrough --attach
```

All commands are in the [manual](docs/manual.md#cli).

## Requirements and dependencies

- Windows 10/11 x64
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- [usbip-win2](https://github.com/vadimgrn/usbip-win2) (>= 0.9.8.0) - `usbip.exe`; needed for USB/IP bridging (without it, profiles, scan, dump and replay still work)

Optional tools:
- [HidHide](https://github.com/nefarius/HidHide) (>= 1.4.186) - hide HIDClass devices from other applications while `hidshaper` reads them
- [Interception](https://github.com/oblitum/Interception) - keyboard/mouse capture with optional suppression of the original input


## License

Licensed under **GPL-3.0-or-later**. See [LICENSE](LICENSE).

Copyright (c) 2026 hmnijp.
