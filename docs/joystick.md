# Joystick, gamepad and HOTAS reference

Built-in devices:

| Device | File | Notes |
| --- | --- | --- |
| `generic-joystick` | `mappings/devices/generic-joystick.json` | source placeholder for HID Joystick (`usagePage 0001`, `usage 0004`); no reports - scan/generate a concrete device before using |
| `generic-gamepad` | `mappings/devices/generic-gamepad.json` | source placeholder for HID Game Pad (`0001/0005`); no reports |
| `logitech-f510` | `mappings/devices/logitech-f510.json` | example: Logitech F510 Gamepad (XInput), `046D:C21E`, source + target |

Example profile: `mappings/profiles/logitech-f510-gamepad.json`.

## `devices scan` - creating a device from real hardware

`devices scan <selector> [--id ID] [--label TEXT] [--seconds N] [--force] [--verbose]` reads the HID input capabilities of a gamepad/joystick, observes live reports while you press buttons and move axes (default 15 s) and writes two files into the write root (`mappings`):

- `devices/<id>.json` - `source` block, capabilities-derived `reports` (`variables` with bit fields for hats/12-bit axes, unsigned 8/16/32-bit axes, buttons; Simulation Controls page `0x02` usages get names like `accelerator`, `brake`, `throttle`, `rudder`) and observed ranges printed only as diagnostics (`--verbose` prints all capabilities);
- `profiles/<id>-monitor.json` - a valid monitor profile template.

`--force` overwrites an existing device id. The default generated id is `hid-<vid>-<pid>-<usagePage>-<usage>-<interface>`. System keyboards/mice are rejected by scan (use the `generic-keyboard` / `generic-mouse` rawinput devices).

## Logitech F510 (`046D:C21E`) example

`logitech-f510.json` was created from a hardware scan and checked with live reports:

- `source`: `hid`, `vid 046D`, `pid C21E`, `usagePage 0001`, `usage 0005`, `interface 0`;
- `target`: USB/IP identity copied from the device (`046D:C21E`, product "Controller (Rumble Gamepad F510)", manufacturer "Unknown", serial `HIDSHAPER046DC21E`, 14-byte input report descriptor);
- actual input report length is **14 bytes** (numbered report id 0? the device sends report id 0 with a 14-byte input report; fields below use offsets from the payload start after the id byte).

Report layout:

| Field | Offset | Type | Observed / notes |
| --- | --- | --- | --- |
| `x` (left stick X) | 0 | `uint16le` | 0..65535 (center ≈ 32767) |
| `y` (left stick Y) | 2 | `uint16le` | 0..65535 |
| `rx` (right stick X) | 4 | `uint16le` | 0..65535 |
| `ry` (right stick Y) | 6 | `uint16le` | 0..65535 |
| `z` (triggers) | 8 | `uint16le` | 0..65535; triggers move both directions |
| `btn1`..`btn10` | 10 (bit 0..9) | `uint16le` | all 10 buttons observed |
| `hat` | 11, `bitOffset` 2, `bits` 4 | 4-bit bit field | center 0; directions 1..7 observed; 8 not seen |

`logitech-f510-gamepad` profile (`mode: remap`, target `mouse-keyboard`): pins `stick_x`/`stick_y`/`look_y` normalise `@x/@y/@ry` from `[0,65535]` to `[-1,1]`; variables `x`/`y` and `wheel` drive relative pointer axes with velocity rules (`outputRange ±900` and `±240`, dead zones `0.08`/`0.1`, exponents `1.4`, ramps 100/80 ms); buttons map to `mouse_left, mouse_right, mouse_middle, space, ctrl, shift, alt, esc, tab, backspace`; settings adjust pointer speed (`variables.x/y.outputRange`, symmetric 100..20000), dead zone (`variables.x/y.deadzone` 0..0.5) and wheel speed (`variables.wheel.outputRange`, symmetric 30..1200). Result: axes move the pointer, wheel scrolls, buttons click/act as mapped.

## Using other joysticks / HOTAS

1. Connect the device and find its selector:

   ```powershell
   hidshaper devices detect --all
   hidshaper devices scan "VID:PID" --seconds 20 --verbose
   ```

2. Check the generated device JSON `source`/`reports` (axes ranges, hat, button bits). Edit names/offsets if needed.
3. Create a profile in `mappings/profiles/` with `from` = the new device id:
   - target `mouse-keyboard` for pointer/keys (see F510 example);
   - target `spacemouse-pro-wireless`/`spacemouse-enterprise`/`spacepilot-pro` for SpaceMouse emulation: map absolute axes to `tx..rz` with `inputRange`/`outputRange`, hat/buttons via `buttons` and `pins` (e.g. `hat` map `{ "2": 1, "6": -1 }` for direction buttons);
   - two-stick HOTAS can use a role map (`"from": { "stick": "...", "throttle": "..." }`, `mode: "remap"`) with `role:axis` / `role:button` names.
4. Validate and run: `hidshaper profiles validate`, then `hidshaper run <profile-id> --attach` (or use the GUI).

A ready-made HOTAS profile is not included; use the steps above to create one from your scanned device and profile example.
