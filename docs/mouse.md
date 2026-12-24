# Mouse reference

Built-in mouse devices and profiles:

| Device | Role | File |
| --- | --- | --- |
| `generic-mouse` | source (any system HID mouse) and target (example 5-button mouse with wheel) | `mappings/devices/generic-mouse.json` |
| `mouse-keyboard` | composite target: mouse (report 1) + keyboard (report 2) | `mappings/devices/mouse-keyboard.json` |

## Input protocol

Unnumbered boot mouse layout (`id: 0`, 4 bytes total):

| Byte | Type | Meaning |
| --- | --- | --- |
| 0 | `uint8` | buttons: left 0, right 1, middle 2, back (button 4) 3, forward (button 5) 4 |
| 1 | `int8` | X delta (right positive) |
| 2 | `int8` | Y delta (down positive) |
| 3 | `int8` | wheel delta (vertical; + away/up) |

This is exactly `generic-mouse` (`buttons` + `variables` with `relative: true`), and its `target` block makes it usable as a target too: 5-button mouse with wheel, USB identity `046D:C077` (Logitech / "Mouse Example", serial `HIDSHAPERMSE`) and the matching input descriptor (5 buttons, X/Y/Wheel relative signed 8-bit). The composite `mouse-keyboard` target uses report id 1 for the same mouse layout (5-byte wire report: id + 4 bytes, button names `mouse_left`, `mouse_right`, `mouse_middle`, `mouse_back`, `mouse_forward`) and report id 2 for an 8-byte boot keyboard (see [keyboard.md](keyboard.md)).

HID usages: Generic Desktop page `0001`, Mouse usage `0002`; X `0x30`, Y `0x31`, Wheel `0x38`.

## Source transport: Raw Input

`generic-mouse` uses `"source": { "transport": "rawinput", "usagePage": "0001", "usage": "0002" }`. Windows mouse events are converted into 4-byte boot mouse reports:

- button flags update the button byte (left/right/middle/back/forward);
- relative X/Y deltas larger than ±127 are split across multiple reports so the full displacement is delivered; a report is emitted only when something changes;
- wheel data is reported as a vertical wheel delta (clamped to ±127 per report); horizontal wheel and absolute-mouse coordinates are ignored;
- mouse LEDs and feature reports are not supported.

Optional `vid`/`pid`/`interface` criteria narrow which HID mouse collection is matched. Multiple physical mice can match; `--device 046D:C548` or a path substring selects one (see [manual](manual.md#cli)).

## Profiles

| Profile | Mode | What it does |
| --- | --- | --- |
| `generic-mouse-passthrough` | `passthrough` | `generic-mouse` -> `generic-mouse` (target identity from `target`); raw 4-byte reports copied byte-for-byte |
| `generic-mouse-remap` | `remap` | `generic-mouse` -> `generic-mouse` (target identity from `target`); `"buttons": { "left": "right", "middle": "back" }`; X/Y/wheel pass through by variable name |
| `spacepilot-to-mouse-keyboard` | `remap` | SpacePilot -> `mouse-keyboard`; buttons `1`→`mouse_left`, `2`→`mouse_right`, `3`→`mouse_middle`, `4`→`mouse_back`, `5`→`mouse_forward`, `6`→`space`, navigation keys → keys/modifiers; axes `tx/ty/rz` → pointer `x/y` and `wheel` via velocity rules with settings (`pointer-speed`, `pointer-invert-y`, `pointer-deadzone`, `pointer-exponent`, `wheel-speed`, `report-interval-ms`) |
| `mouse-keyboard-to-spacemouse-pro-wireless` | `remap` | multi-source (`mouse` + `keyboard`) -> `spacemouse-pro-wireless`: mouse buttons → SpaceMouse buttons, `mouse:x/y` → `tx/ty` (scaled `[-350,350]`), keyboard modifiers/keys → SpaceMouse buttons, timing `relativeDecayMs: 140` |

Note: `spacepilot-to-mouse-keyboard` is a handy fallback for using a SpacePilot without 3DxWare - cap motion moves the pointer and scrolls, buttons act as mouse buttons/keys.

## Caveats

- A virtual mouse on the same desktop as the physical mouse produces duplicate pointer movement only if both report at once; for keyboard targets remember keys also reach the focused window - prefer a distinct target identity or another host/VM for live tests.
- No horizontal wheel or extra feature/output reports are modelled by the generic device JSON; extend a device file with more `variables` if a specific mouse needs them.
