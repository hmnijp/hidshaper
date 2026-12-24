# Keyboard reference

Built-in keyboard devices and profiles:

| Device | Role | File |
| --- | --- | --- |
| `generic-keyboard` | source (any system HID keyboard) and target (example USB boot keyboard) | `mappings/devices/generic-keyboard.json` |
| `mouse-keyboard` | composite target (mouse report 1 + keyboard report 2) | `mappings/devices/mouse-keyboard.json` |

## Boot keyboard protocol

Standard 8-byte input report, no report ID (`id: 0`, total length 8):

| Byte | Bits | Meaning |
| --- | --- | --- |
| 0 | 0..7 | modifiers: `ctrl` 0, `shift` 1, `alt` 2, `gui` 3, `rctrl` 4, `rshift` 5, `ralt` 6, `rgui` 7 |
| 1 | - | reserved (0) |
| 2..7 | 8 each | up to 6 simultaneous HID usage codes (page `0x07`) |

Modifier keys are bits in byte 0; normal keys occupy the 6 usage slots and are released by clearing their slot. The report is sent only when its bytes change. `generic-keyboard` decodes the same layout (modifier byte + key usage array at offset 2, count 6) and also carries a `target` block, so it can be used as a target as well: USB identity `046D:C31C` (Logitech / "Keyboard Example", serial `HIDSHAPERKBD`) with the standard boot keyboard report descriptor (modifier bits, reserved byte, 5 LED output bits, 6 key usage bytes, usage range `0x00..0x65`). `mouse-keyboard` uses the same keyboard layout as report id 2 (9-byte wire report: id + 8 bytes), with mouse buttons+axes as report id 1.

## HID usage names

Profiles address keyboard keys as `key:<name>` (multi-source: `<role>:key:<name>`). Standard HID keyboard usages are built in, notably: `a`..`z` (4..29), `1`..`9`, `0` (30..39), `enter`, `esc`, `backspace`, `tab`, `space`, `minus`, `equal`, `left_bracket`, `right_bracket`, `backslash`, `semicolon`, `apostrophe`, `grave`, `comma`, `dot`, `slash`, `caps` (57), `f1`..`f12` (58..69), `print_screen`, `scroll_lock`, `pause`, `insert`, `home`, `page_up`, `delete`, `end`, `page_down`, `right`, `left`, `down`, `up`, `num_lock`, `kp_slash`..`kp_dot`, `nonus_hash`, `nonus_backslash`, `application`. Custom names can be added with the device `keys` map (`{ "name": usage }`, 1..255). See the full list in `src/HidShaper.Core/Profiles/KeyboardUsages.cs` and the schema in [settings.md](settings.md#device-json).

## Source transport: Raw Input

Windows denies direct HID reads of system keyboards, so `generic-keyboard` uses `"source": { "transport": "rawinput", "usagePage": "0001", "usage": "0006" }`. Windows key events are converted into standard boot keyboard reports:

- modifier keys map to modifier bits (left/right Ctrl, Shift, Alt, Win);
- up to 6 normal keys are held at once (6KRO); extra keys are dropped;
- a report is emitted only when its bytes change;
- keyboard LEDs and feature reports are not supported.

Optional `vid`/`pid`/`interface` in `source` select a specific HID keyboard collection when several are present. `interception` is an alternative source with optional `suppressOriginal: true` (blocks the physical keyboard while the session runs; driver and admin required).

## Profiles

| Profile | Mode | What it does |
| --- | --- | --- |
| `generic-keyboard-passthrough` | `passthrough` | `generic-keyboard` -> `generic-keyboard` (target identity from `target`); raw reports copied byte-for-byte |
| `generic-keyboard-remap` | `remap` | `generic-keyboard` -> `generic-keyboard` (target identity from `target`); `"buttons": { "key:caps": "ctrl", "key:w": "up" }` (CapsLock acts as Ctrl modifier, W becomes Up; other keys pass through by usage code) |

Both use `bind: 127.0.0.1`, `port: 3241`. In `remap`, `buttons` can target either a target modifier bit/button name (`ctrl`, `shift`, ...) or a target key name from the target's keys report (`up`, `space`, ...); source keys use the `key:` namespace. The `keyboard` role is also used in multi-source profiles: `mouse-keyboard-to-spacemouse-pro-wireless` maps `keyboard:ctrl/shift/alt` and keys such as `keyboard:key:space`, `keyboard:key:1..4` to SpaceMouse buttons.

## Example check

Pressing `W` produced `UP`, `CapsLock` produced `LEFTCTRL`, other keys passed through by name; `generic-keyboard-passthrough` also works. If several keyboard collections match, pass `--device 046D:C548` or a path substring such as `--device "pid_c548&mi_00"` (see [manual](manual.md#cli)).
