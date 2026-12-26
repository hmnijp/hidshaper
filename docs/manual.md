# HidShaper manual

HidShaper is a Windows program that lets one USB device act like another. For example, you can use a SpacePilot as a SpaceMouse, turn a gamepad into a mouse and keyboard, or make an old 3D mouse work with modern software. It can also monitor and record what a USB HID device sends.

One executable, `hidshaper.exe`, is both the GUI and the CLI:

- `hidshaper.exe` (no arguments) or `hidshaper.exe --gui` - window and tray icon;
- `hidshaper.exe <command> [options]` - command line.

Administrator rights are required (the app manifest requests elevation; needed for USB/IP attach, HID access and driver tools).

## In simple terms

- **Source** - the USB device you already have.
- **Target** - the device you want Windows to see instead.
- **Profile** - a ready-made JSON file that describes how to translate one source device into another target virtual device.
- **USB/IP** - the transport HidShaper uses to show the virtual target device to Windows apps.
- **Module tab** - an extra tab enabled by a profile, for example the LCD tab for SpacePilot.

Usually you only need to choose a ready-made profile, select your source device and press **Start**. Editing JSON files is only needed for custom devices or translation rules.

## Requirements and dependencies

Required:

- Windows 10/11 x64
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) - needed to run the framework-dependent `hidshaper.exe`.
- [usbip-win2](https://github.com/vadimgrn/usbip-win2) (>= 0.9.8.0) - `usbip.exe`; needed for USB/IP bridging (without it, profiles, scan, dump and replay still work)

Optional tools, needed only for matching profiles:

- [HidHide](https://github.com/nefarius/HidHide) (>= 1.4.186) - needed only for `source.transport: "hidhide"`: hides a HIDClass device from other apps while HidShaper reads it.
- [Interception](https://github.com/oblitum/Interception) - needed only for `source.transport: "interception"`: keyboard/mouse capture with optional blocking of the original input.

Install dependencies with `winget`:

```powershell
winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --accept-package-agreements --accept-source-agreements
winget install --id vadimgrn.usbip-win2 -e --accept-package-agreements --accept-source-agreements
winget install --id Nefarius.HidHide -e --accept-package-agreements --accept-source-agreements
```

Dependencies are checked automatically:

- the GUI checks `usbip-win2` and `HidHide` on startup and before Start, and shows the Dependencies dialog with a green/red status, minimum versions, project links and direct download links; the same dialog is available via **Dependencies** on the Control tab;
- missing or outdated tools can be installed with `winget` using the **Install via winget** / **Update via winget** button next to the download link: `winget` runs in a visible console window; without `winget`, use the direct download links;
- the installer's first page lists `.NET 8 Desktop Runtime`, `usbip-win2` and optional `HidHide` with project links, direct installer links, copyable `winget CLI setup` commands and `Installed` / `Not detected` statuses; **Recheck statuses** refreshes them;
- CLI: `hidshaper deps` lists statuses/versions, homepage, download and release links, and install hints; `run` and `measure` print warnings when a dependency is missing or outdated.

Details:

- HidHide does not hide system keyboards/mice; use `source.transport: "rawinput"` for them. After enabling hiding, reconnect the device.
- Interception requires its driver, x64 `interception.dll`, and administrator rights.

## Quick start

1. Download a release from [github.com/hmnijp/hidshaper/releases](https://github.com/hmnijp/hidshaper/releases) and run the installer or unpack the portable zip.
2. Start `hidshaper.exe`, choose a ready-made profile under **Target profile** and select your device under **Source device**.
3. Leave **Auto attach** on and press **Start**. The target device is exposed as a virtual USB device over USB/IP.
4. If a dependency is missing, the Dependencies dialog offers to install it via `winget` or shows a direct download link.

The setup executable installs only HidShaper; its first page lists dependency links and copyable `winget` commands. The portable zip contains only `hidshaper.exe` and `mappings/`. Profiles and devices are read from `mappings` next to `hidshaper.exe` and from `%LOCALAPPDATA%\HidShaper\mappings`; see [settings.md](settings.md#storage-and-files).

## Profiles

A profile is a JSON file in `mappings/profiles/` that binds a source device (`from`) to a target device (`to`), selects a translation mode (`passthrough`, `remap`, `auto` or `monitor` for dump-only profiles) and describes button/axis mapping, outputs, features, timing, settings and optional GUI modules. Device descriptions (reports, descriptors, features, LCD) live separately in `mappings/devices/`.

- Ready-made profiles ship with HidShaper and can be used as is or copied as a starting point.
- To create your own, copy a similar device/profile pair, edit the JSON and validate it with `hidshaper profiles validate` (or press **Reload** in the GUI).
- Profile schema and fields: [settings.md](settings.md#profile-json); examples: `mappings/profiles/`.

## GUI

![HidShaper main window](images/app.jpg)

### Control tab

On the Control tab, the card under the tabs has the **Configs** button on the left; it opens the configs folder (`%LOCALAPPDATA%\HidShaper\mappings` for the default Program Files install, `<exe>\mappings` for portable). Next to it are **Start with Windows** and **Minimize to tray**; a small **GitHub** link is aligned to the right edge.

- **Start with Windows**: per-user Scheduled Task `HidShaper-<SID>` (logon, highest privileges, no UAC prompt) runs `hidshaper.exe --autostart`. At logon HidShaper starts in the background (window hidden, only the tray icon is shown), automatically starts the server with the last selected source device and profile, and attaches when **Auto attach** is enabled. Moving the exe requires re-toggling (to recreate the task with the new path).
- **Minimize to tray** (off by default): when checked, closing hides the window to the tray; otherwise closing exits the app. Tray menu: Show window, Start/Stop, Exit; double-click restores the window.
- **Source device**: HID collections matching a device `source` block; **Refresh** re-enumerates. **Input only** filters to input collections. **Generate passthrough** reads the selected device's HID descriptor and writes `mappings\devices\<id>.json` + `<id>-passthrough.json` into the write root, then selects it (for system keyboard/mouse collections a note recommends the `rawinput` generic profiles). For multi-source profiles extra role selectors appear (one per source role).
- **Dependencies**: opens the common dependency dialog for `usbip-win2` and `HidHide` (same dialog is offered on startup/before Start if something is missing or outdated). Each row shows a green/red status, a clickable dependency name linking to its project homepage, a direct download link and, next to it, an **Install via winget** / **Update via winget** button that runs `winget` in a visible console window; without `winget` the button is disabled and direct download links are available.
- **Target profile**: all profiles; incompatible ones are greyed out. **Reload** re-reads JSON from disk (profile folders are also watched and auto-reloaded).
- **Bind**, **Port**, **Start/Stop** and **Auto attach** are on one row. **Bind** defaults to `127.0.0.1` (the list includes `0.0.0.0` and local IPv4), **Port** defaults to `3241`. **Auto attach** (on by default) runs `usbip.exe` after listening and detaches only this server's ports on stop.
- **Log**: **Status** (latency stats, on), **Trace** (sent-report trace lines, off), **Write Log** (`status.log`; errors/warnings and unhandled errors are always logged with recent history), **Write Trace** (`trace.log`, new per Start; lines `HH:mm:ss.fff SRC[role] <hex>` and `TGT <hex>`), and **Copy log** are right-aligned on the **Log** header row.
- **Settings tab** (shown when the profile has the `settings` module): generated from the profile's `settings` array (sliders, number boxes, checkboxes). Rows with `"override": true` have an **Override** checkbox: unchecked means the profile (or vendor app) owns the value and the JSON default is used; checked applies the user value. Changes are saved in `settings.json` and applied live (rules are hot-swapped without reattaching; feature/output overrides are written to the source and re-applied on Start). **Reset to defaults** clears the profile's stored settings.
- **LCD tab** (optional SpacePilot module): shown when the profile enables it and the source has a compatible `lcd` block. It can show a clock, settings summary or blank screen on the SpacePilot LCD and lets you choose the font, date position and other display options.
- **Profile tab**: read-only description of the profile: source/target devices, buttons, variables, pins, long press, features, outputs, timing/options and settings table; unmapped items are marked.

## CLI

Global options (`--profiles <dir>`, `--version`, `--help`) must precede the command. `HIDSHAPER_PROFILES` sets the default mappings folder. Exit codes: `0` success, `1` argument/data/validation error, `2` profile load/resolve error (or `measure` without `usbip.exe`).

```
hidshaper [--profiles <dir>] profiles list | show <id> | validate
hidshaper [--profiles <dir>] devices list | show <id> | detect [--all]
hidshaper [--profiles <dir>] devices descriptor <source-device-id> [--id <new-id>]
hidshaper [--profiles <dir>] devices scan <selector> [--id ID] [--label TEXT] [--seconds N] [--force] [--verbose]
hidshaper [--profiles <dir>] dump <device-id> [--seconds N] [--max N] [--out FILE] [--quiet]
hidshaper replay <dump-file> [--fast] [--quiet]
hidshaper [--profiles <dir>] run <profile-id> [options]
hidshaper [--profiles <dir>] measure <profile-id> [options]
hidshaper deps
```

Per-command help: `hidshaper <command> --help`.

### `profiles`

- `profiles list` - table `ID`, resolved `MODE`, `FROM`, `TO`, `LABEL`.
- `profiles show <id>` - validates the profile and prints resolved devices, button/variable/pin/long-press/feature/output tables and timing.
- `profiles validate` - validates all devices and profiles; prints errors/warnings and a summary (`OK: ...` on success), exits 1 on errors.

### `devices`

- `devices list` - `ID`, roles (`source`, `target`, `source+target`), `VID:PID`, label.
- `devices show <id>` - source matcher, target identity/descriptor size, report tables, button maps, key codes/ids; exits 1 on validation errors.
- `devices detect [--all]` - lists HID collections: `VID:PID`, usage, interface, vendor/product (via `known-devices.json`), description, matched device id. By default only collections matched by a catalog device are shown; `--all` lists all HID collections.
- `devices descriptor <source-device-id> [--id <new-id>]` - prints a ready device JSON (`source`, `target`, copied HID report descriptor); default id `hid-<vid>-<pid>-<usagePage>-<usage>-<interface>`.
- `devices scan <selector> [--id ID] [--label TEXT] [--seconds N] [--force] [--verbose]` - reads HID capabilities, observes live reports for N seconds (default 15), writes `mappings/devices/<id>.json` and `<id>-monitor.json` into the write root; `--force` overwrites; `--verbose` prints raw capabilities. System keyboards/mice are rejected - use `generic-keyboard`/`generic-mouse` with `rawinput`.

Selector forms (`--device`, `--source`, `scan`, `descriptor`): catalog device id (e.g. `generic-keyboard`), `VID:PID` hex (`1234:5678`), full HID path, or a unique case-insensitive path substring (`pid_c548&mi_00`).

### `dump` and `replay`

`dump <device-id> [--seconds N] [--max N] [--out FILE] [--quiet]` reads a device's `source` (all transports) until timeout/Ctrl+C/`--max`; prints `<t> <hex>`. `--out FILE` writes JSON Lines:

```json
{"schema":1,"device":"generic-mouse","start":"2026-12-22T12:00:00+03:00"}
{"t":0.123456,"data":"01000000000000"}
```

`replay <dump-file> [--fast] [--quiet]` plays a dump with original timestamps (or immediately with `--fast`). Useful to debug profiles without hardware (`run <profile> --replay dump.jsonl`).

### `run <profile-id>`

Reads the profile's source and serves the target over USB/IP.

| Option | Meaning |
| --- | --- |
| `--port N`, `--bind ADDR` | TCP port/bind (default from profile: `3241`, `127.0.0.1`) |
| `--attach` | runs `usbip.exe` attach after listening; on exit detaches own ports and stops reattach attempts |
| `--stats` | latency summary every 2 s (`src->send`, `urb-wait`) |
| `--trace [FILE]` | log each sent input report `t_send t_src hex`; no FILE or `-` = console, FILE = append to file |
| `--log FILE` | append all console output to a file |
| `--interval-ms N` | minimum spacing between axis reports; default `8`; `0` = use profile `timing.reportIntervalMs` |
| `--replay FILE` | feed a dump instead of the source device |
| `--dump FILE` | monitor mode only: JSONL path (default `dump.jsonl`) |
| `--source ROLE=ID` | multi-source profiles: override device for a role |
| `--device SELECTOR`, `--source SELECTOR` | single-source profiles: choose the HID collection |

Monitor profiles (`mode: "monitor"`) only write the dump; no USB/IP server is started and `--port/--bind/--attach` are ignored. On non-loopback binds a security warning (USB/IP has no authentication/encryption), attach commands and a firewall hint are printed. Ctrl+C stops the session and cleans up only this server's attachment.

### `measure <profile-id>`

Measures end-to-end latency: attaches the virtual device, reads it through the HID stack and compares each report with the moment the server wrote it. Requires usbip-win2 and an elevated shell; `profile-id` is required and selects the profile to measure. Options: `--host ADDR` (default 127.0.0.1), `--port N` (default 3241), `--seconds N` (default 6), `--interval-ms N` (default 8), `--replay FILE`, `--log FILE`, `--no-attach` (device already attached). Prints min/avg/p50/p95/p99/max for `server send -> hid read` and `source read -> hid read`, then detaches its ports.

### `deps`

`hidshaper deps` prints `usbip-win2` and `HidHide` status/version, minimum versions, winget package id, install command, homepage, direct download and release URLs. Exit code is 0 even if a dependency is missing (use the status table).

## Sources (input transports)

A device JSON `source` block selects the transport. Omitted criteria (`vid`/`pid`/`usagePage`/`usage`/`interface`) are not compared; each transport may require specific criteria. For device-specific details see [keyboard.md](keyboard.md), [mouse.md](mouse.md), [joystick.md](joystick.md) and [settings.md](settings.md#device-json).

| Transport | Use for | Limitations and notes |
| --- | --- | --- |
| `hid` | Any HID collection read directly (gamepads, joysticks, vendor devices) | Needs at least one criterion or `"any": true`. Windows denies direct access to system keyboard/mouse collections. Access denied otherwise: close the exclusive owner or use `hidhide`/`rawinput`. |
| `rawinput` | System keyboards (`0001/0006`) and mice (`0001/0002`) | `usagePage`+`usage` required and restricted to those pairs; no `any`. Supplies standard boot keyboard/mouse reports, no LED/feature writes. |
| `hidhide` | Hidden HIDClass device with HidHide allow-list | Explicit criteria required (no `any`). Allow-list `hidshaper.exe`, hide device, start server, physically reconnect device, refresh/retry. Not for system keyboards/mice. |
| `interception` | Keyboard/mouse via Interception driver | `usagePage`/`usage` `0001/0006` or `0001/0002`; `suppressOriginal: true` blocks original input until Stop; needs driver, `interception.dll`, admin. |
| `usbip` | Device exported by a remote USB/IP server (another PC or another HidShaper) | Needs `host`, `busId`, optional `port` (default 3240) and local HID criteria (`vid`/`pid`/`usagePage`/`usage`/`interface`; no `any`). Runs `usbip.exe attach`, reads the new local HID collection, detaches its port on stop. Requires `usbip.exe` + admin. Attached device is visible to all local apps while attached; only HIDClass collections readable via `hid.dll` work (not system keyboard/mouse). |

`source.transport: "usbip"` example (remote HID device):

```json
"source": {
  "transport": "usbip", "host": "192.168.1.50", "port": 3240, "busId": "1-1",
  "vid": "1234", "pid": "5678", "usagePage": "0001", "usage": "0004", "interface": 0
}
```

The client uses `usbip.exe` to attach and detach the remote export; see the `usbip` row above.

## USB/IP

### Server

HidShaper speaks USB/IP 1.1.1 over TCP. Defaults: listen `127.0.0.1:3241` (profile `bind`/`port`, GUI fields or CLI `--bind`/`--port` override), bus id `1-1`, exported path `/sys/devices/virtual/usbip/hidshaper`. Only one virtual device is exported per server. It describes one HID interface with interrupt IN endpoint `0x81`, interrupt OUT endpoint `0x02` (64 bytes each), descriptors and HID report descriptor built from the device's `target` block.

Supported protocol: `OP_REQ_DEVLIST`/`OP_REP_DEVLIST`, `OP_REQ_IMPORT`/`OP_REP_IMPORT`, `CMD_SUBMIT`/`RET_SUBMIT`, `CMD_UNLINK`/`RET_UNLINK`; standard GET_DESCRIPTOR / SET_CONFIGURATION and HID class SET_IDLE/SET_PROTOCOL, SET_REPORT (output and feature), GET_REPORT (input and feature). Input reports are delivered to parked interrupt-IN URBs or queued; output/feature reports go back to the source device through profile rules (e.g. LED ring, LCD control, brightness). The server has no authentication or encryption - only expose it on a trusted network and bind back to `127.0.0.1` afterwards.

Attach (elevated):

```powershell
& "C:\Program Files\USBip\usbip.exe" -t 3241 attach -r 127.0.0.1 -b 1-1 --receive-mode=low-latency --once
& "C:\Program Files\USBip\usbip.exe" port
& "C:\Program Files\USBip\usbip.exe" detach -p <port-number>
```

HidShaper's auto attach uses the same command wrapped with `attach --stop-all` (before and after), because usbip-win2 otherwise keeps queued reattach attempts that create extra devices. On stop only ports whose URL matches this server are detached, then `attach --stop-all` clears the rest.

### Client

The USB/IP client lets HidShaper read a HID device exported by another PC or another HidShaper. It attaches the remote device with local `usbip.exe`, reads the new local HID collection through the selected profile and serves the virtual target as usual. See the `usbip` row above and the example `source` block.

## Troubleshooting and tips

- **Access denied for a HID device**: system keyboards/mice must use `rawinput`; other devices may be held exclusively by another app (close it) or hidden by HidHide (allow-list `hidshaper.exe`, reconnect).
- **Port busy**: 3240 may be occupied by another USB/IP service; try another port (default 3241, `--port 3242`).
- **usbip.exe not found / outdated**: install or update usbip-win2 via the GUI Dependencies dialog (`winget`) or its direct download link; without it, profiles, scanning, `dump` and `replay` still work.
- **HidHide missing/outdated**: use the same Dependencies dialog (`winget` or direct download link) or `hidshaper deps`; HidHide is optional and only needed for `hidhide` transport profiles.
- **winget not found**: install App Installer from Microsoft Store or use the direct download links shown in the Dependencies dialog and on the installer first page.
- **.NET 8 missing (portable)**: install .NET 8 Desktop Runtime from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/8.0) or use the setup executable, which checks/installs it.
- **Run as administrator**: elevation is required by the manifest; use an elevated PowerShell for attach/measure/HidHide/Interception.
- **No hardware**: capture with `dump --out dump.jsonl` and test with `run <profile> --replay dump.jsonl`; use `replay` to inspect a dump; use monitor profile `any-hid-monitor` to trace arbitrary HID devices.
- **Duplicate input**: the physical device stays visible while bridged unless hidden (HidHide) or connected on another host/VM. When testing on the same PC, prefer targets with a different VID/PID.
- **Profiles not found**: pass `--profiles <dir>` or set `HIDSHAPER_PROFILES`; see [settings.md](settings.md#storage-and-files).
- **Profile mistakes**: run `hidshaper profiles validate` or `profiles show <id>`.

## Building

See [building.md](building.md).

## References

General projects and specifications useful for HidShaper (device-specific protocol references are in the device docs, e.g. [3dconnexion.md](3dconnexion.md#references)):

- [usbip-win2](https://github.com/vadimgrn/usbip-win2)
- [Linux USB/IP protocol documentation](https://docs.kernel.org/us/usbip_protocol.html)
- [HidHide](https://github.com/nefarius/HidHide), [Interception](https://github.com/oblitum/Interception)
- [HID Remapper](https://github.com/jfedor2/hid-remapper) - generic HID remapping reference
- [TinyUSB](https://github.com/hathach/tinyusb) - HID descriptor/example reference
- [USB-IF HID specifications and usage tables](https://www.usb.org/hid)
- Microsoft Learn: [HID](https://learn.microsoft.com/windows/win32/hid/), [Raw Input](https://learn.microsoft.com/windows/win32/inputdev/raw-input)

Documentation map: [manual](manual.md) (this page), [JSON schemas and settings](settings.md), [building](building.md), device notes: [3Dconnexion](3dconnexion.md), [keyboard](keyboard.md), [mouse](mouse.md), [joystick/gamepad](joystick.md).
