# WSL USB/IP input test scripts

End-to-end check of `Raw Input -> Bridge -> USB/IP -> Linux input` without a second PC.

## Prerequisites (inside WSL)

```bash
sudo apt-get update
sudo apt-get install -y usbip socat
```

The WSL kernel ships `vhci-hcd`, `usbhid`, `hid-generic` and `evdev`; the capture script loads them.

## 1. Start the server on Windows

From the repository root (pick the profile under test):

```powershell
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe run generic-mouse-passthrough --bind 0.0.0.0 --port 3241
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe run generic-keyboard-remap --bind 0.0.0.0 --port 3241
```

`generic-mouse` is the first matching HID mouse collection and `generic-keyboard` the first keyboard collection. With multiple receivers (e.g. Logitech `C52B` + `C548`) the first one may be the wrong physical device; select the concrete collection with `--device` (or `--source <selector>`):

```powershell
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe run generic-keyboard-remap --device 046D:C548
.\src\HidShaper.App\bin\Debug\net8.0-windows\hidshaper.exe run generic-keyboard-remap --device "pid_c548&mi_00"
```

Selector forms: catalog device id (e.g. `generic-keyboard`), `VID:PID` hex, full HID path, or a unique case-insensitive HID path substring. In the GUI you can pick the device explicitly.

## 2. Capture input in WSL

```bash
bash scripts/wsl/capture-input.sh 25 /dev/input/event0 /tmp/usbip-events.bin
```

While it runs, move/click the physical mouse or press keys on the physical keyboard. The script loads modules, starts a socat forward `127.0.0.2:3240 -> 127.0.0.1:3241`, attaches the virtual device with `usbip`, captures raw evdev events and detaches on exit.

Why socat: Linux `usbip` always connects to TCP **3240**, while on Windows that port is usually taken by `usbipd-win`; the forwarder also avoids the mirrored-networking port conflict. It assumes WSL `networkingMode=mirrored` so `127.0.0.1:3241` reaches the Windows server. For NAT mode set `USBIP_FORWARD_HOST=<windows-lan-ip>`.

Optional environment variables: `USBIP_WSL_LISTENER` (default `127.0.0.2`), `USBIP_FORWARD_HOST` (default `127.0.0.1`), `USBIP_FORWARD_PORT` (default `3241`), `USBIP_BUSID` (default `1-1`).

## 3. Parse the capture

```bash
bash scripts/wsl/parse-input-events.sh /tmp/usbip-events.bin
```

Pure bash + `od` + `awk`; prints `EV_KEY` / `EV_REL` / `EV_ABS` records and the event count.

## Expected results

- `generic-mouse-passthrough`: `EV_REL REL_X/REL_Y`, `REL_WHEEL`, `EV_KEY BTN_LEFT/BTN_RIGHT/...`.
- `generic-keyboard-remap` (`caps -> ctrl`, `w -> up`): pressing physical `W` yields `EV_KEY UP (103)`, pressing `CapsLock` yields `EV_KEY LEFTCTRL (29)`; other keys pass through by name.
