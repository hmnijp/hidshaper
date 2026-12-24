# 3Dconnexion 6-DOF devices

HidShaper started as a bridge for the legacy **SpacePilot** (`046d:c625`) and keeps SpacePilot/3Dconnexion devices as worked examples of a concrete device family. The protocol notes below are collected from open-source projects and hardware observations (links at the end); no vendor software was decompiled. All multi-byte values are little-endian.

Protocol facts are stored in the device JSON files (`spacepilot.json` for the SpacePilot source and emulated target, `spacemouse-pro-wireless.json`, `spacemouse-enterprise.json` and `spacepilot-pro.json` for the other emulated targets) and applied by profile rules; formats are documented in [settings.md](settings.md).

## Known 3Dconnexion USB devices

The table lists 3Dconnexion 6-DOF devices known to HidShaper; additional devices listed in `mappings/known-devices.json` are recognised by `devices detect` for names only.

| Device | USB ID | Summary | Axes | Key numbering | In HidShaper |
| --- | --- | --- | --- | --- | --- |
| SpaceMouse Plus XT | `046d:c603` | 6 axes, buttons | see axis note | sequential | known list only |
| CadMan | `046d:c605` | 6 axes, buttons | see axis note | sequential | known list only |
| SpaceMouse Classic | `046d:c606` | 6 axes, 9 buttons | see axis note | sequential | known list only |
| SpaceBall 5000 | `046d:c621`, `046d:c622` | 6 axes, 12 buttons | see axis note | sequential | source `spaceball-5000` / `spaceball-5000-c622` |
| Space Traveler | `046d:c623` | 6 axes, 8 buttons | see axis note | sequential | source `spacetraveler` |
| **SpacePilot** | `046d:c625` | 6 axes, 21 buttons, LCD 240×64, ring light | see axis note | own 21-bit table | source `spacepilot`, target `spacepilot` |
| SpaceNavigator | `046d:c626` | 6 axes, 2 buttons | see axis note | sequential | source `spacenavigator` |
| SpaceExplorer | `046d:c627` | 6 axes, 15 buttons | see axis note | sequential | source `spaceexplorer` |
| SpaceNavigator for Notebooks | `046d:c628` | 6 axes, 2 buttons | see axis note | sequential | source `spacenavigator-notebooks` |
| **SpacePilot Pro** | `046d:c629` | 6 axes, 21 physical keys (31 V3DK bits), colour LCD | see axis note | V3DK | source + target `spacepilot-pro` |
| SpaceMouse Pro | `046d:c62b` | 6 axes, 15 buttons | see axis note | V3DK | known list only (supported natively by 3DxWare 10) |
| NuLOOQ | `046d:c640` | 6 axes, buttons | see axis note | sequential | known list only |
| SpaceMouse Wireless | `256f:c62e` (cabled), `c62f` (receiver), `c63a` (BT) | 6 axes, 2 buttons, wireless | standard | sequential | known list only |
| **SpaceMouse Pro Wireless** | `256f:c631` (cabled), `c632` (receiver), `c638` (BT) | 6 axes, 15 buttons, wireless | standard | V3DK | target `spacemouse-pro-wireless` |
| **SpaceMouse Enterprise** | `256f:c633` | 6 axes, 31 buttons, key-ID reports | standard | V3DK (sparse) | target `spacemouse-enterprise` |
| SpaceMouse Compact | `256f:c635` | 6 axes, 2 buttons | standard | sequential | known list only |
| SpaceMouse Module | `256f:c636` | 6 axes, 2 buttons | standard | sequential | known list only |

- **Axes:** HID reports expose X/Y/Z (translation) and Rx/Ry/Rz (rotation) as signed 16-bit values, but older tools disagree on signs and Y/Z order for early models. HidShaper maps raw HID usage values and allows per-axis `invert` and scaling in each profile; use the motion direction check in the GUI if your device moves an axis the other way.
- **Sequential keys:** bit *n* is the *n*-th key in layout order (no gaps); mapping the *n*-th key to the *n*-th SpaceMouse Pro key is exact for 2-button devices and a best-effort default for others.
- **V3DK keys:** 3Dconnexion key numbering with gaps where a model has fewer keys (table below).
- Other commercial devices (receivers, CadMouse, wheels, joysticks, HOTAS) are catalogued in `mappings/known-devices.json` for `devices detect` names.

## Protocol

### Input reports (device -> host)

Classic 3Dconnexion HID layout shared by the USB family up to SpaceMouse Pro:

| Report ID | Payload | Content |
| --- | --- | --- |
| 1 | 6 or 12 bytes | `tx, ty, tz` as `int16le` (translation); 12 bytes = all six axes combined |
| 2 | 6 bytes | `rx, ry, rz` as `int16le` (rotation) |
| 3 | variable | button bitmask, bit *n* = button *n*, LSB first (1-4 bytes) |
| 4 (output) | 1 byte | LED / ring light mask |

The classic reports are 7 bytes on the wire (report id + 6 payload bytes) for report 1 and 2. Report 3 length depends on the button count: SpaceNavigator, SpaceExplorer and SpaceBall 5000 use two payload bytes (report length 3); SpacePilot uses three payload bytes padded to a 7-byte input report; SpacePilot Pro can use four payload bytes. Some firmware revisions send all six axes in a 13-byte report 1 (id + 12 bytes) instead. Values are signed 16-bit with nominal range -350...350; SpaceBall 5000 reports a -500...500 logical range. SpaceNavigator declares its axis reports relative in the HID descriptor, although the values behave as absolute positions and are mapped directly by HidShaper.

### Axis conventions

The six axes are named `tx, ty, tz` (`translation` group) and `rx, ry, rz` (`rotation` group). Raw values come directly from the device; scaling, ranges and optional `invert` are configured per profile in `variables` rules (for example `spacepilot-to-spacemouse-enterprise` maps raw `[-500,500]` to `[-350,350]`, `spacepilot-to-spacemouse-pro-wireless` uses `[-350,350]`, and `spacepilot-to-spacepilot-pro` keeps `[-500,500]`).

3Dconnexion 6-DOF devices use one of two layouts for axis transactions:

1. **Combined (single report):** one input report carries all six axes `tx, ty, tz, rx, ry, rz` (SpaceMouse Pro Wireless and SpaceMouse Enterprise, report 1, 12 payload bytes).
2. **Separate (two reports):** report 1 carries translation `tx, ty, tz` and report 2 carries rotation `rx, ry, rz` (SpacePilot and SpacePilot Pro). In device JSON these reports are marked `group: "translation"` and `group: "rotation"`; each transaction contains only its own three axes.

In HidShaper the layout is declared by the device JSON `reports`: the source device describes the reports it sends, and the target device describes the reports to emit. A `mode: "remap"` profile decodes incoming source reports and encodes target reports from the same variable names (`tx`..`rz`) mapped in `variables`; source and target layouts may differ freely. The built-in profiles cover both directions:

- separate source -> combined target: `spacepilot-to-spacemouse-pro-wireless.json` and `spacepilot-to-spacemouse-enterprise.json` combine SpacePilot reports 1 and 2 into the target's single six-axis report;
- separate source -> separate target: `spacepilot-to-spacepilot-pro.json` maps the same six variables and emits the target's translation and rotation reports independently.

### Button numbering and V3DK codes

- **SpacePilot:** own 21-button layout, contiguous bits 0..20 (table below).
- **Sequential devices:** bits 0..n-1 in layout order.
- **V3DK devices** (SpacePilot Pro, SpaceMouse Pro Wireless, SpaceMouse Enterprise): 3Dconnexion key numbering, bit = key code - 1, gaps where a key is absent. SpacePilot Pro fills bits 0..30 contiguously; SpaceMouse Pro keeps only the SMP subset; Enterprise is sparse.

V3DK key codes (bit = code - 1 for codes 1..31):

| Bit in report 3 | Key id code | Key | Bit in report 3 | Key id code | Key |
| --- | --- | --- | --- | --- | --- |
| 0 | 1 | Menu | 16 | 17 | 5 |
| 1 | 2 | Fit | 17 | 18 | 6 |
| 2 | 3 | Top (T) | 18 | 19 | 7 |
| 3 | 4 | Left (L) | 19 | 20 | 8 |
| 4 | 5 | Right (R) | 20 | 21 | 9 |
| 5 | 6 | Front (F) | 21 | 22 | 10 |
| 6 | 7 | Bottom (B) | 22 | 23 | Esc |
| 7 | 8 | Back (Bk) | 23 | 24 | Alt |
| 8 | 9 | Roll CW | 24 | 25 | Shift |
| 9 | 10 | Roll CCW | 25 | 26 | Ctrl |
| 10 | 11 | ISO1 | 26 | 27 | 3D lock / Rotate |
| 11 | 12 | ISO2 | 27 | 28 | PanZoom |
| 12 | 13 | 1 | 28 | 29 | Dominant (Dom) |
| 13 | 14 | 2 | 29 | 30 | Plus (+) |
| 14 | 15 | 3 | 30 | 31 | Minus (-) |
| 15 | 16 | 4 | | | |

Key-id codes with no bit in report 3: `36` Enter, `37` Delete, `77` key 11, `78` key 12, `103` V1, `104` V2, `105` V3, `175` Tab, `176` Space.

**Enterprise width:** a real Enterprise key mask is sparse and wider than 32 bits (its `Space` key reaches bit 175 in evdev terms), so a source parser for a real Enterprise must not assume a 32-bit mask. The emulated target uses the 32-bit report 3 plus the key-id arrays below.

### Interfaces

- **SpacePilot Pro:** interface 0 is vendor-specific (class `0xFF`), carrying the colour LCD and its bezel keys (ignored by HidShaper); interface 1 is HID usage `0001/0008` (Multi-axis Controller) with motion and 31 keys.
- **SpacePilot, SpaceExplorer, SpaceNavigator, SpaceNavigator for Notebooks, SpaceBall 5000, SpaceTraveler:** single HID interface with usage `0001/0008` (Multi-axis Controller) carrying motion and button reports. SpaceNavigator and SpaceMouse Wireless also expose an LED output report 4 and vendor feature reports (5..19); SpacePilot's monochrome LCD uses feature reports on vendor collection `0xFF00`.

### Output report 4 - LED and ring light (host -> device)

| Report | Payload | Meaning |
| --- | --- | --- |
| 4 | 1 byte | bit 0 = LED on (3DxWare); bits 0..3 = ring light mask: 1 = 12 o'clock, 2 = 3 o'clock, 4 = 6 o'clock, 8 = 9 o'clock, `0x0F` = all four |

Sent as control `SET_REPORT(Output, 4)` with the report id as the first data byte.

Hardware note: after a single `0x04` report the SpacePilot switches the ring off in about 3 seconds. Re-sending the same mask periodically alone does not keep it lit reliably - repeating it while alternating unused padding bit 4 (`0x10`) makes the report value change and re-arms the timer. HidShaper's SpacePilot device JSON implements this as `keepAlive: { offset: 0, bit: 4, periodMs: 1500 }`; the GUI LED ring override sends mask `15` (`0x0F`) while checked (alternating bit 4 on repeats).

### HID feature reports (vendor collection `0xFF00`)

Feature reports are device-specific: report IDs, field layouts, ranges and defaults are declared per device in device JSON (`features.set`) and may differ between devices. Profiles address features by name and field, not by raw report ID. Concrete feature reports are documented in each device section below, for example [SpacePilot feature reports](#spacepilot-feature-reports-vendor-collection-0xff00).

### Long press, key IDs and OSD

- **SpaceMouse Enterprise:** report `0x03` is the 32-bit V3DK bitmask; report `0x1C` is a **short-press key-id** array and `0x1D` a **long-press key-id** array - each 6 × `uint16` LE V3DK codes (`bit + 1`, 0 = empty slot, 103/104/105 for V1/V2/V3). A real Enterprise sends `0x1C` after each mask change. For long-press capable keys the press is hidden while waiting for the threshold (default 500 ms); an early release produces a short pulse (`0x03` + `0x1C` for about 50 ms), holding past the threshold sends the key's code in `0x1D` (without `0x03`/`0x1C` during the hold) and clears it on release. In 3DxWare this triggers the "blue" alternate function, and holding keys 1..6 opens the Virtual LCD / On-Screen Display popup. In HidShaper's `spacepilot-to-spacemouse-enterprise`, keys 1..6 use `longPress: { "keyId": true }`.
- **SpacePilot Pro:** has no `0x1C`/`0x1D`. Its "blue" actions are ordinary separate V3DK bits in `0x03`: Top→Bottom (bit 6), Front→Back (bit 7), Right→Left (bit 3), ISO1→ISO2 (bit 11), Roll CW→Roll CCW (bit 9). Long-press is emulated by hiding the primary bit while waiting and sending the alternate bit instead once held; early release pulses the primary bit. Keys 1..6 and V1..V3 have no alternate Pro bits - they are ordinary keys. `spacepilot-to-spacepilot-pro` uses `longPress` alternates (`top`→`bottom`, `left`→`roll_ccw`, `right`→`left`, `front`→`back`, `panel`→`iso2`).
- **SpaceMouse Pro Wireless:** no long-press support in the profile; buttons use SMP bits only.

## Devices

### SpacePilot (`046d:c625`)

![SpacePilot](images/spacepilot.jpg)

- HID interface: usage page `0001`, usage `0008` (Multi-axis Controller), interface 0.
- Input reports: 1 (tx,ty,tz `int16le` at offsets 0,2,4), 2 (rx,ry,rz), 3 (buttons `uint24le`, 21 bits, 7-byte wire report), output 4 (`mask` `uint8`).
- `spacepilot.json`: `source` block `hid 046D:C625 usage 0001/0008 interface 0`, `target` copied from the hardware identity and observed HID report descriptor, `keepAlive` bit 4 / 1500 ms on report 4, `features.set` `display` (id 16) and `brightness` (id 17), full `lcd` block.
- 21 buttons (bit in report 3, physical button):

| Bit | Button | Bit | Button |
| --- | --- | --- | --- |
| 0 | 1 | 11 | Alt |
| 1 | 2 | 12 | Shift |
| 2 | 3 | 13 | Ctrl |
| 3 | 4 | 14 | Fit |
| 4 | 5 | 15 | Panel |
| 5 | 6 | 16 | + |
| 6 | T (Top) | 17 | - |
| 7 | L (Left) | 18 | Dom (Dominant) |
| 8 | R (Right) | 19 | 3D lock |
| 9 | F (Front) | 20 | Config |
| 10 | Esc | | |

Profile `spacepilot-identity` passes SpacePilot reports through unchanged and enables the Settings and LCD modules (see [LCD tab module](#lcd-tab-module-spacepilot-lcd)).

#### SpacePilot feature reports (vendor collection `0xFF00`)

Every feature `SET_REPORT` on the wire is an 8-byte data stage: report id + up to 7 payload bytes, zero padded (Windows `FeatureReportByteLength = 8`, the maximum across SpacePilot feature reports). Reports shorter than 8 bytes are zero padded.

| Report | Payload | Meaning / status |
| --- | --- | --- |
| `0x05`, `0x06`, `0x07` | 1 byte | accepted, no visible effect observed (`00`/`01`) |
| `0x08`, `0x09`, `0x0A` | 7 bytes | rejected (STALL, `ERROR_GEN_FAILURE`) |
| `0x0B` | 1 byte | rejected (STALL) |
| `0x0F` | 1 byte | accepted, no visible effect observed |
| `0x10` | 1 byte | display control: bit 0 invert, bit 1 backlight off, bit 2 firmware clock/timer on; bits 3..7 no visible effect |
| `0x11` | 1 byte | LCD contrast/brightness, low 6 bits (`value & 0x3F`, 0..63); bits 6-7 ignored |

LCD drawing reports (`0x0C`, `0x0D`, `0x0E`, `0x12`) are described in [LCD protocol](#lcd-protocol) below.

`0x11` brightness levels measured on a real SpacePilot: scale 0..63, `0` = black screen/off, `16` = very dim, `24` = dim but readable, `32` (`0x20`) = normal, `40-47` = brighter, `48+` = bright/poor readability, `63` = maximum (low 6 bits only). HidShaper's `spacepilot.json` declares `display` (id 16, fields `invert`, `backlight_off`, `clock`) and `brightness` (id 17, `value` 0..63, default 32).

`0x10` bit 2 enables the built-in firmware clock/timer: it counts uptime since power-up/reset with a small fixed font drawn over the GRAM contents (clear the screen first for a clean face). No register for setting or offsetting the time was found.

#### LCD protocol

The SpacePilot monochrome LCD is **240 × 64 pixels, 1 bit per pixel**, driven by the LCD feature reports below (see also [SpacePilot feature reports](#spacepilot-feature-reports-vendor-collection-0xff00)).

**Framebuffer layout**

- 8 pages of 8 pixel rows × 240 columns = **1920 bytes**;
- page = `y >> 3` (0..7), bit = `y & 7` (bit 0 is the top row of the page);
- one byte per column, bit set = pixel on (`bitOrder: "lsb-top"` in JSON);
- frame bytes are `page[0][0..239]`, `page[1][0..239]`, ..., `page[7][0..239]`.

**Reports**

| Report | Payload | Meaning |
| --- | --- | --- |
| `0x0C` | 3 bytes | cursor: `[page 0..7, column 0..239, 0]`; auto-advances after each data report |
| `0x0D` | 7 bytes | data: 7 plain column bytes (bit 0 = top pixel of the 8-pixel page) |
| `0x0E` | 6 bytes | RLE: up to 3 × `(count 0..255, column byte)` pairs |
| `0x12` | 6 bytes | suppress firmware redraws: payload `00 00 2F 00 00 00` |

**Rules**

- `0x0D` and `0x0E` may be mixed on one page; the column cursor advances by the number of columns covered; columns past 239 are ignored. Always start a page with `0x0C` (column 0).
- `0x12` suppresses the firmware's own redraw; send it at the first frame and periodically (HidShaper's `spacepilot-lcd` module uses `keepAlivePeriodMs` from the device `lcd` block, default 5000 ms) while a host image is shown.
- Do not send `0x10` unless you intentionally control backlight/invert or the firmware clock; while bit 2 is set, incoming LCD frames and `0x12` are ineffective for the clock (the clock takes over the display).
- Send only changed pages. A full frame is up to ~288 control transfers. If another client redraws the screen, simply redraw on your next update ("last frame wins", no locks or ownership).
- Device JSON `lcd` block layout:

```json
"lcd": {
  "kind": "bitmap",
  "width": 240, "height": 64, "pixelFormat": "mono1",
  "layout": { "pageHeight": 8, "bitOrder": "lsb-top" },
  "timing": { "keepAlivePeriodMs": 5000 }
}
```

#### LCD tab module (`spacepilot-lcd`)

The LCD tab is a SpacePilot-specific GUI module. A profile enables it with `"modules": { "spacepilot-lcd": true }` (optional `label` and `source` role); the selected source device must declare an `lcd` block. The tab (default label `LCD`) renders one of the built-in modules - clock presets (`HH:mm`, `HH:mm:ss`, date + time variants), settings summary or blank - and lets you enable/disable it, choose the clock font (installed Windows fonts), Bold/Italic, date line height (7..28 px) and position (above/below time), show the weekday, redraw now or preview the frame. Changed pages are sent using the LCD feature reports above; with no running session a temporary HID handle is used and device errors are shown in the status line.

Settings are stored in `spacepilot-lcd.json` (same file-search priority as other data files, see [settings.md](settings.md#storage-and-files)); corrupt JSON falls back to defaults:

```
spacepilot-lcd.json {
  ModuleId?: "clock:HourMinute" | "clock:HourMinuteSecond" |
             "clock:DateHourMinute" | "clock:DateHourMinuteSecond" | "settings" | "blank",
  Enabled?: bool = true,
  FontFamily?: string = "",              // installed Windows font; empty = default pick
  FontBold?: bool = true, FontItalic?: bool = false,
  DateHeight?: 7..28 = 14,               // date line pixel font height
  DateAtBottom?: bool = false,           // false = date above time
  ShowWeekday?: bool = false
}
```

PascalCase keys.

### SpacePilot Pro (`046d:c629`)

![SpacePilot Pro](images/spacepilotpro.jpg)

- **SpacePilot Pro:** Two interfaces: 0 = vendor-specific colour LCD and bezel keys (not emulated), 1 = HID `0001/0008` motion + 31 V3DK keys.
- Separate axis reports: report 1 (`tx,ty,tz`) and report 2 (`rx,ry,rz`), each 6 payload bytes (7-byte wire reports); report 3 is a 32-bit V3DK mask (bits 0..30); output report 4.
- Supported as both source and target in `spacepilot-pro.json`: the source block matches interface 1 and reuses the report layout above; the target emulates VID `046D`, PID `C629`, manufacturer `Logitech`, product `SpacePilot Pro`, separate translation/rotation reports, 31 V3DK bits and `display` feature (id 16); no brightness feature.
- Profiles: `spacepilot-to-spacepilot-pro` uses `remap` and alternate-bit long-press (`Top`→`Bottom`, `Front`→`Back`, `Right`→`Left`, `ISO1`→`ISO2`, `Roll CW`→`Roll CCW`); key 6 works too. `spacepilot-pro-to-spacemouse-enterprise` maps SpacePilot Pro to SpaceMouse Enterprise (`spacemouse-enterprise`) with display forwarding, LED ring override and key-ID long-press on the physical keys (21 physical keys, 26 named V3DK bits).

Buttons (bits 0..30 of report 3):

| Bit | Key | Bit | Key | Bit | Key |
| --- | --- | --- | --- | --- | --- |
| 0 | Menu | 11 | ISO2 | 22 | Esc |
| 1 | Fit | 12 | 1 | 23 | Alt |
| 2 | Top | 13 | 2 | 24 | Shift |
| 3 | Left | 14 | 3 | 25 | Ctrl |
| 4 | Right | 15 | 4 | 26 | 3D lock |
| 5 | Front | 16 | 5 | 27 | PanZoom |
| 6 | Bottom | 17 | 6 | 28 | Dominant |
| 7 | Back | 18 | 7 | 29 | Plus |
| 8 | Roll CW | 19 | 8 | 30 | Minus |
| 9 | Roll CCW | 20 | 9 | | |
| 10 | ISO1 | 21 | 10 | | |

### SpaceExplorer (`046d:c627`)

- HID usage `0001/0008` (Multi-axis Controller).
- Input reports: report 1 (`tx,ty,tz`) and report 2 (`rx,ry,rz`), each 6 payload bytes (7-byte wire report); report 3 is a 15-bit button mask in a 16-bit payload (`uint16le`).
- `spaceexplorer.json` declares the source block and report layout. Profile `spaceexplorer-to-spacemouse-pro-wireless` maps the six axes and 15 buttons to SpaceMouse Pro Wireless (`spacemouse-pro-wireless`); `left` maps to `roll_cw`, `panel` to `menu`, `plus`/`minus` to `3`/`4`, and `2d` to `rotate`.
- This layout is confirmed by a real 4380-report SpaceExplorer USB capture and by two independent device tables.

Report 3 button bits:

| Bit | Button | Bit | Button | Bit | Button |
| --- | --- | --- | --- | --- | --- |
| 0 | 1 | 5 | Front | 10 | Fit |
| 1 | 2 | 6 | Esc | 11 | Panel |
| 2 | Top | 7 | Alt | 12 | Plus |
| 3 | Left | 8 | Shift | 13 | Minus |
| 4 | Right | 9 | Ctrl | 14 | 2D |

### SpaceNavigator (`046d:c626`) and SpaceNavigator for Notebooks (`046d:c628`)

- HID usage `0001/0008` (Multi-axis Controller); the SpaceNavigator HID descriptor is 217 bytes.
- Input reports: report 1 (`tx,ty,tz`, 6 payload bytes), report 2 (`rx,ry,rz`, 6 payload bytes), report 3 (button mask, two buttons in the first payload byte; 2 payload bytes). Logical axis range is -350...350.
- Reports 1 and 2 are declared relative in the HID descriptor; values behave as absolute positions and are mapped directly. Output report 4 controls the LED; feature reports 5..19 are vendor-specific and not needed by HidShaper.
- `spacenavigator.json` and `spacenavigator-notebooks.json` declare the source blocks; profiles `spacenavigator-to-spacemouse-pro-wireless` and `spacenavigator-notebooks-to-spacemouse-pro-wireless` map `left` to button `1` and `right` to button `2`.

Button bits (report 3): bit 0 = Left, bit 1 = Right.

### SpaceBall 5000 (`046d:c621`, `046d:c622`)

- HID usage `0001/0008` (Multi-axis Controller).
- Input reports: report 1 (`tx,ty,tz`, 7-byte wire report), report 2 (`rx,ry,rz`, 7-byte wire report), report 3 (12-bit button mask in a 16-bit payload). Logical axis range is -500...500.
- `spaceball-5000.json` matches `046d:c621`; `spaceball-5000-c622.json` matches the alternate `046d:c622` id. Profiles `spaceball-5000-to-spacemouse-pro-wireless` and `spaceball-5000-c622-to-spacemouse-pro-wireless` scale axes from -500...500 to -350...350 and map the 12 buttons (`1..9, A, B, C`) to `spacemouse-pro-wireless`.
- Report 3 button bits are LSB first: `1`..`9` = bits 0..8, `A` = bit 9, `B` = bit 10, `C` = bit 11.

### SpaceTraveler (`046d:c623`)

- HID usage `0001/0008` (Multi-axis Controller).
- Common classic layout: report 1 (`tx,ty,tz`), report 2 (`rx,ry,rz`), report 3 with 8 buttons `1`..`8` in the first payload byte.
- `spacetraveler.json` declares the source block; profile `spacetraveler-to-spacemouse-pro-wireless` maps the axes and buttons to `spacemouse-pro-wireless` (`1..4`, `fit`, `top`, `right`, `front`).

### SpaceMouse Pro Wireless (`256f:c631`, receiver `c632`, BT `c638`)

![SpaceMouse Pro](images/spacemousepro.jpg)

- Cabled identity: VID `256F`, PID `C631`, `3Dconnexion` / `SpaceMouse Pro Wireless (cabled)`. Single 12-byte input report 1 with six axes `tx,ty,tz, rx,ry,rz` (`int16le` at offsets 0..10, logical ±350); report 3: 32-bit SMP button mask; output report 4 (1 byte).
- Emulated as target `spacemouse-pro-wireless`: descriptor 155 bytes, `display` feature (id 16). Profile `spacepilot-to-spacemouse-pro-wireless` uses `mode: "remap"` and maps SpacePilot's separate translation and rotation variables into the target's single six-axis report 1 (`reportIntervalMs: 8`) and 15 buttons; SpacePilot keys 5, 6, Panel, +, -, Dom have no counterpart here.
- Not reproduced: battery report `0x17` of wireless variants and the vendor-defined collection; the cabled identity is used.

15 physical buttons (SMP bit):

| Bit | Button | Bit | Button |
| --- | --- | --- | --- |
| 0 | Menu | 12 | 1 |
| 1 | Fit | 13 | 2 |
| 2 | Top | 14 | 3 |
| 4 | Right | 15 | 4 |
| 5 | Front | 22 | Esc |
| 8 | Roll CW | 23 | Alt |
| | | 24 | Shift |
| | | 25 | Ctrl |
| | | 26 | Rotation lock |

Gaps (no physical key): Left, Bottom, Back, Roll CCW, ISO1/ISO2, 5-10, PanZoom, Dominant, Plus, Minus.

### SpaceMouse Enterprise (`256f:c633`)

![SpaceMouse Enterprise](images/spacemouseenterprise.jpg)

- Single 12-byte input report 1 (six axes ±350), report 3 = 32-bit V3DK mask, reports `0x1C` (short key IDs) and `0x1D` (long key IDs), output 4.
- Emulated as target `spacemouse-enterprise`: VID `256F`, PID `C633`, `3Dconnexion` / `SpaceMouse Enterprise`, descriptor 211 bytes, `keyIds: { short: 28, long: 29, count: 6, codeOffset: 1 }`, `keyCodes: { v1: 103, v2: 104, v3: 105 }`, features `display` (id 16) and `brightness` (id 17, `value` 0..100, default 50 - as 3DxWare sends it). Profile `spacepilot-to-spacemouse-enterprise` uses `mode: "remap"` and maps all 21 SpacePilot buttons; Top, Front, Right, Panel, Left, keys 1..6, Minus (→V1), Plus (→V2) and Dominant (→V3) use `longPress: { "keyId": true }`.
- Buttons: the V3DK table above (bits 0..30); key-id-only keys are:

| Key | Key id code | Key | Key id code |
| --- | --- | --- | --- |
| Enter | 36 | V1 | 103 |
| Delete | 37 | V2 | 104 |
| 11 | 77 | V3 | 105 |
| 12 | 78 | Tab | 175 |
| | | Space | 176 |

`Enter`, `Delete`, `11`, `12`, `Tab`, `Space` are known from adapter research but not declared in `spacemouse-enterprise.json`; add them to `buttons`/`keyCodes` if needed.

## HidShaper profiles

Example button rules (`spacepilot-to-spacemouse-enterprise`): `config` acts as Menu, and `top` uses the long key-id report when held:

```json
"buttons": {
  "top": { "to": "top", "longPress": { "keyId": true } },
  "config": "menu"
}
```

Built-in profiles for the SpacePilot family:

| Profile | Target | Mode | Notes |
| --- | --- | --- | --- |
| `spacepilot-identity` | SpacePilot (as is) | `passthrough` | raw pass-through; Settings and LCD modules |
| `spacepilot-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | 15 buttons, same-axis 1:1 mapping; no long-press |
| `spacepilot-to-spacemouse-enterprise` | SpaceMouse Enterprise | `remap` | key-ID long-press; brightness forwarding; button mapping for all 21 keys |
| `spacepilot-to-spacepilot-pro` | SpacePilot Pro | `remap` | alternate-bit long-press; separate translation/rotation target reports |
| `spacepilot-to-mouse-keyboard` | Mouse + keyboard | `remap` | 6DoF to pointer/keys example (buttons 1-5 mouse, 6 Space, navigation keys; `tx/ty/rz` velocity axes with settings) |
| `spacepilot-pro-to-spacemouse-enterprise` | SpaceMouse Enterprise | `remap` | SpacePilot Pro -> `spacemouse-enterprise`; display forwarding, LED ring, key-ID long-press |
| `spaceexplorer-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceExplorer 15-button layout -> `spacemouse-pro-wireless` |
| `spacenavigator-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceNavigator 2 buttons -> `spacemouse-pro-wireless` |
| `spacenavigator-notebooks-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceNavigator for Notebooks -> `spacemouse-pro-wireless` |
| `spaceball-5000-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceBall 5000 `c621`; ±500 -> ±350 scaling, 12 buttons |
| `spaceball-5000-c622-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceBall 5000 `c622` alternative id |
| `spacetraveler-to-spacemouse-pro-wireless` | SpaceMouse Pro Wireless | `remap` | SpaceTraveler 8 buttons -> `spacemouse-pro-wireless` |

In all SpaceMouse targets buttons map by name (e.g. SpacePilot `left` → `roll_cw`, `config` → `menu`, `3dlock` → `rotate`); see the profile JSON files and [settings.md](settings.md) for the schema.

## References

SpacePilot-related protocol and device knowledge came from these open projects and repositories (sources only; no code was copied):

- [FreeSpacenav/spacenavd](https://github.com/FreeSpacenav/spacenavd) - USB device table (`src/dev.c`), button numbering/hacks (`src/buttons.h`), SpacePilot rc keys (`doc/spnavrc_spilot`).
- [dewi-ny-je/spacepilot-bridge](https://github.com/dewi-ny-je/spacepilot-bridge) - compatibility study between SpacePilot and SpaceMouse Pro Wireless; `README.md` device summary table and `docs/PROTOCOL.md`.
- [AndunHH/spacemouse](https://github.com/AndunHH/spacemouse) - SpaceMouse Pro Wireless and SpaceNavigator HID report descriptors, report cadence and zero-report behaviour.
- [jtsiomb/3dxdisp](https://github.com/jtsiomb/3dxdisp) - SpacePilot LCD feature report protocol.
- [MiguelDLM/3dxdisp-pro](https://github.com/MiguelDLM/3dxdisp-pro) - SpacePilot Pro LCD/interface and button research.
- [oresk/spacepilotctl](https://github.com/oresk/spacepilotctl) - SpacePilot LCD, backlight, ring light and clock control.
- [bpmcgill/OpenNDOF](https://github.com/bpmcgill/OpenNDOF) - SpacePilot-family device list, HID report parser and LCD support.
- [JakubAndrysek/PySpaceMouse](https://github.com/JakubAndrysek/PySpaceMouse) - device, axis and button tables (`pyspacemouse/devices.toml`).
- [consi/axial](https://github.com/consi/axial) - SpaceExplorer driver, common HID decoder, button catalog and real 4380-report SpaceExplorer hardware capture.
- [vrpn/vrpn](https://github.com/vrpn/vrpn) - `vrpn_3DConnexion.C`: classic 7-byte report family and button counts for SpaceNavigator, SpaceExplorer, SpaceTraveler and SpaceBall 5000.
- [nilvon9wo/Skroob5000](https://github.com/nilvon9wo/Skroob5000), [AndyFroese/SpaceBallFusion](https://github.com/AndyFroese/SpaceBallFusion), [LeonardoNardiko/TecnoSpace3D](https://github.com/LeonardoNardiko/TecnoSpace3D) - SpaceBall 5000 USB protocol (7-byte reports, ±500 axes, 12 buttons).
- [Muratxx5/spacepilot_New_Driver](https://github.com/Muratxx5/spacepilot_New_Driver) - legacy SpacePilot driver/button references.
- [hmnijp/spacepilot-adapter](https://github.com/hmnijp/spacepilot-adapter) - fork of spacepilot-bridge with extended features and GUI.
- [dewi-ny-je/spacepilot-windows](https://github.com/dewi-ny-je/spacepilot-windows) - modern SpaceMouse-compatible Windows driver, additional cross-checks for device catalog/button maps.
