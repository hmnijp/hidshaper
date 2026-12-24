# JSON schemas and settings

Everything in HidShaper is driven by JSON files. Usually you do not need to edit them by hand: ready-made profiles are included, and `hidshaper profiles validate` checks your files. This page is a reference for custom devices, profiles and settings:

- [device files](#device-json) - `mappings/devices/<id>.json` (how to read a device and how to emulate it over USB/IP);
- [profile files](#profile-json) - `mappings/profiles/<id>.json` (what to translate and how);
- [settings and data files](#settings-and-data-files) - `settings.json`, `known-devices.json`, storage layout.

Machine-readable schemas for the editable configuration files are shipped in `mappings/`: [device.schema.json](../mappings/device.schema.json) and [profile.schema.json](../mappings/profile.schema.json). Files matching `*.schema.json` are ignored by the loader/validator. Semantic checks (device, button and feature references, mode constraints) remain in `hidshaper profiles validate`.

All JSON files use strict camelCase: **unknown properties are rejected in device files and profiles**, except module-specific options under `modules.<id>` (they are kept as raw JSON and validated by the module). Comments and trailing commas are tolerated. `schemaVersion` must be `1`. `appVersion` is the minimum application version required by the file (`major.minor[.patch[.revision]]`, must not be newer than the running version, currently `1.0.0`). `id` must match `^[a-z0-9][a-z0-9-]*$` and equal the file name stem (`input-device.json` -> `input-device`). Hex values are 16-bit strings like `"046D"` (`0x` optional). Hex byte sequences (descriptors, payloads) may be one string or an array of strings; separators are spaces/commas, tokens may start with `0x`.

## Device JSON

File: `mappings/devices/<id>.json`. JSON Schema: [device.schema.json](../mappings/device.schema.json). Numbers (bits, offsets, codes) live only here; profiles refer to them by name.

A device file has two independent blocks:

- **`source`** - how to find and open the physical HID device when it is used as a source (`from` in a profile): transport and matching criteria;
- **`target`** - how to present the virtual USB device when it is used as a target (`to` in a profile): USB identity and HID report descriptor.

A device can declare only `source` (source-only), only `target` (target-only), or both. The `reports` block describes the HID report layout and is shared by both sides; when both blocks are present, the same device id can be used as both `from` and `to` in a profile.

### Schema

```
DeviceDocument {
  schemaVersion: 1
  appVersion: "x.y[.z]"
  id: "kebab-case"                  // equals file stem
  label?: string
  source?: SourceBlock
  target?: TargetBlock
  reports?: Report[]
  keys?:    { [name]: usage }       // custom keyboard usages (1..255) for a "keys" report
  keyCodes?:{ [name]: code }        // named key-id codes (1..65535), requires keyIds
  keyIds?:  { short, long, count?=6, codeOffset?=1 }
  features?: { set: { [name]: FeatureReport } }
  lcd?: LcdBlock
}

SourceBlock {
  transport?: "hid" | "rawinput" | "hidhide" | "interception" | "usbip" = "hid"
  vid?, pid?, usagePage?, usage?: hex16
  interface?: 0..255
  any?: bool                        // wildcard, only for "hid"
  suppressOriginal?: bool           // only for "interception"
  host?: string                     // required for "usbip"
  port?: 1..65535                   // only for "usbip" (default 3240)
  busId?: string                    // required for "usbip", e.g. "1-1"
}

TargetBlock {
  transport: "usbip"
  vid, pid, bcdDevice?: hex16       // bcdDevice default "0100"
  manufacturer, product: string     // required, non-empty
  serial?: string
  hidReportDescriptor: HexBytes     // 1..4096 bytes, must start with 05 or 06
}

Report {
  id: 0..255                        // 0 = no report id byte
  kind?: "variables" | "buttons" | "keys" | "output" = "variables"
  group?: "translation" | "rotation" // optional metadata for axes reports
  length?: 1..64                    // total incl. report id; computed if omitted
  offset?: int                      // payload offset (buttons/keys/output)
  type?: FieldType                  // buttons: unsigned; keys: "uint8"
  count?: 1..32 = 6                 // keys slots
  variables?: Variable[]            // variables/output reports (non-empty)
  buttons?: { [name]: bit }         // buttons report (non-empty)
  bits?: { name, offset, bit }[]    // optional metadata for output fields
  keepAlive?: { offset, bit, periodMs?=1500 } // output report padding bit
}

Variable {
  name: ^[a-z0-9][a-z0-9_]*$
  offset: int >= 0
  // byte-aligned:
  type: "uint8"|"int8"|"uint16le"|"uint16be"|"int16le"|"int16be"|
        "uint24le"|"uint32le"|"uint32be"|"int32le"|"int32be"|"uint64le"|"uint64be"
  // or bit-packed (no type):
  bitOffset?: 0..7, bits: 1..32, signed?: bool
  relative?: bool                   // signed/relative delta
}

FeatureReport { id: 1..255, length?: 2..64, fields: FeatureField[] }
FeatureField {
  name, offset: int >= 0
  bit?: 0..7                        // one-bit flag (no type)
  type?: uint type, mask?: 1..255, range?: [min,max] 0..255, default?: int
}

LcdBlock {
  kind?: "bitmap" = "bitmap",
  width: 1..4096, height: 1..4096,
  pixelFormat?: "mono1" | "gray8" | "rgb565" | "rgb888" = "mono1",
  layout?: { pageHeight?: 1..64, bitOrder?: "lsb-top" | "msb-top" },
  timing?: { keepAlivePeriodMs?: 0..600000 = 5000 }
}
```

Notes:

- **`source`** criteria are all optional; omitted fields are not compared. `hid` needs at least one criterion or `any: true`. `rawinput` and `interception` require `usagePage`+`usage` `0001/0006` (keyboard) or `0001/0002` (mouse) and reject `any`; `rawinput` synthesises boot reports (8-byte keyboard with 6KRO, 4-byte mouse, large deltas split into ±127). `hidhide` needs an explicit criterion (no `any`) and allow-listed `hidshaper.exe`. `usbip` needs `host`, `busId`, at least one local HID criterion; `any`/`suppressOriginal` are rejected. See the [manual](manual.md#requirements-and-dependencies) for the HidHide/reconnect and Interception details.
- **`target`** must be declared to use the device as a target; `hidReportDescriptor` is the emulated device's HID report descriptor. Serial strings in examples use `HIDSHAPER...`.
- **`reports`**: `variables` reports decode input values, `output` reports describe host-to-device data (LED/ring etc.), `buttons` is a bitmask, `keys` is an array of HID keyboard usages (unique, `type: "uint8"`, `count` slots). A report with `id: 0` has no report id byte on the wire. `group` (`translation`/`rotation`) is optional descriptive metadata with no effect on translation; any number of report layouts is supported. Variable/button names match `^[a-z0-9][a-z0-9_]*$` and are unique across the device. Standard HID keyboard usage names (`a`..`z`, `0`..`9`, `enter`, `esc`, `backspace`, `tab`, `space`, arrows, `f1`..`f12`, `kp_0`..`kp_dot`, ...) are built in; `keys` adds custom names, addressed in profiles as `key:<name>`.
- **Types**: `uint8`/`int8` 1 byte; `uint16le/be`/`int16le/be` 2; `uint24le` 3; `uint32le/be`/`int32le/be` 4; `uint64le/be` 8. Bit fields are LSB-first inside `offset`, use `bitOffset`+`bits` (1..32), no `type`; `signed` is two's-complement. `relative` requires a signed type/bit field. Computed report length = last field end + 1 for report id (0 for id 0), max 64 bytes; declared `length` must be >= computed.
- **`buttons`**: `type` unsigned up to 8 bytes (`uint8`, `uint16le/be`, `uint24le`, `uint32le/be`, `uint64le/be`); bit must be in `0..(size*8-1)` and unique; multiple buttons reports (different `id`) each need their own map.
- **`keyIds` / `keyCodes`**: for key-id targets (devices that declare `keyIds`): `short`/`long` are report ids (1..255, different, not listed in `reports`), `codeOffset` default 1 means key id of bit N = `N + codeOffset`. `keyCodes` names codes for keys without a bit (e.g. `v1`=103) and requires `keyIds`.
- **`features.set`**: named HID feature reports; `id` 1..255 unique within the set, report length incl. id 2..64; fields are either a bit (`bit` 0..7, no `type`) or an unsigned numeric field (`type`, optional `mask`, `range` `[min,max]` 0..255, `default` within mask/range). Host feature reports are logged (`feature: set ...` / `feature: unknown id ...`), forwarded to the source per profile `features`, and answered by target GET_REPORT with the last state or defaults.
- **`lcd`**: optional display description. `kind` is currently `bitmap`; `pixelFormat` is `mono1`, `gray8`, `rgb565` or `rgb888`; `layout` carries display-memory metadata (`pageHeight` 1..64, `bitOrder` lsb-top/msb-top); `timing.keepAlivePeriodMs` is the generic periodic maintenance interval. Protocol details (report ids, commands, encoding) belong to the GUI module that drives the display, for example `spacepilot-lcd` ([details](3dconnexion.md#lcd-tab-module-spacepilot-lcd)).

### Example

```json
{
  "schemaVersion": 1,
  "appVersion": "1.0.0",
  "id": "generic-keyboard",
  "label": "Generic HID keyboard (usage 0001/0006)",
  "source": { "transport": "rawinput", "usagePage": "0001", "usage": "0006" },
  "target": {
    "transport": "usbip",
    "vid": "046D",
    "pid": "C31C",
    "bcdDevice": "0100",
    "manufacturer": "Logitech",
    "product": "Keyboard Example",
    "serial": "HIDSHAPERKBD",
    "hidReportDescriptor": [
      "05 01 09 06 a1 01 05 07 19 e0 29 e7 15 00 25 01",
      "75 01 95 08 81 02 95 01 75 08 81 01 95 05 75 01",
      "05 08 19 01 29 05 91 02 95 01 75 03 91 01 95 06",
      "75 08 15 00 25 65 05 07 19 00 29 65 81 00 c0"
    ]
  },
  "reports": [
    { "id": 0, "kind": "buttons", "offset": 0, "type": "uint8", "length": 8,
      "buttons": { "ctrl": 0, "shift": 1, "alt": 2, "gui": 3,
                   "rctrl": 4, "rshift": 5, "ralt": 6, "rgui": 7 } },
    { "id": 0, "kind": "keys", "offset": 2, "count": 6, "type": "uint8", "length": 8 }
  ]
}
```

## Profile JSON

File: `mappings/profiles/<id>.json`. JSON Schema: [profile.schema.json](../mappings/profile.schema.json). Links a source device (or a role map of devices) to a target device and declares translation rules, timing, GUI settings and modules.

### Schema

```
ProfileDocument {
  schemaVersion: 1
  appVersion: "x.y[.z]"
  id: "kebab-case", label?: string
  bind?: ipAddress = "127.0.0.1", port?: 0..65535 = 3241
  from: deviceId | { [role]: deviceId }        // role: ^[a-z0-9][a-z0-9_]*$
  to?: deviceId                                 // required unless mode "monitor"
  mode?: "auto"|"passthrough"|"remap"|"monitor" = "auto"
  features?: { sourceFeature: targetFeature }
  outputs?: { sourceOutputVar: OutputRule }
  pins?: { [name]: Pin }
  variables?: "same" | { [targetVariable]: sourceName | AxisRule }
  buttons?: { [sourceOrRuleName]: targetName | ButtonRule }
  timing?: Timing
  settings?: Setting[]
  modules?: { [moduleId]: bool | { label?: string, source?: string, ...moduleOptions } }
}

AxisRule {
  from: string | string[], @-prefix optional, role-qualified in multi-source
  scale? > 0 | inputRange? [min,max] + outputRange? [min,max]  // mutually exclusive
  invert?, offset?, mode? = "absolute", op? = "sum", type? = "auto"
  deadzone? 0..0.95, exponent? (0,8], rampMs? 0..10000, releaseTimeoutMs? 0..60000
  maxRate? >=0, smoothingMs? 0..10000, decayMs? / returnMs? 0..60000
  step? >0, repeatMs? 0..60000, holdMs? 0..60000, map?: { int: number }, default?: number
}

Pin {
  from: sourceControl (no @/role qualifier rules change)
  type?: "float"|"int"|"uint"|"bool" = default (float, or bool for conditions)
  scale? | inputRange? + outputRange?, offset?, invert?, deadzone?, exponent?
  map? + default?   |   in?: number[], min?, max?      // conditions vs numeric are exclusive
}

ButtonRule {
  from?: sourceControl
  to: targetButton | targetKey | targetKeyCode (with target 'keyIds')
  mode?: "level"|"switch"|"toggle"|"pulse"|"repeat" = "level"
  in?: number[], min?, max?, on?, off?                 // on/off: switch only, off < on
  holdMs?, intervalMs?, initialDelayMs?
  longPress?: target | { to?: target, keyId?: bool, ms?: 1..60000 }
}

OutputRule { from: targetOutputVar, scale? | inputRange? + outputRange?,
             invert?, offset?, map?: { int: number }, default?: number }

Timing { reportIntervalMs?=8, longPressMs?=500, shortPulseMs?=50,
         relativeDecayMs?=0 }
```

### Source references and roles

- Single source `"from": "input-device"`: names are unqualified (`x`, `button1`, `key:space`).
- Role map `"from": { "mouse": "generic-mouse", "keyboard": "generic-keyboard" }`: source names in rules are prefixed with `role:` (`mouse:x`, `mouse:left`, `keyboard:key:space`); targets never have a role prefix. A leading `@` on a source name is ignored. Role-map profiles require `to`, only use `remap` (or `auto`), and cannot use `features`, `outputs` or setting bindings.
- A source reference may name a raw variable, a source button, a source key (`key:<name>`) or a pin. Names in a role namespace must be unique; pins may not reference other pins or relative variables.
- In multi-source profiles, rules using `from` must be rule objects with the source role prefix (plain string variable rules are not allowed).

### Modes

| `mode` | Behaviour |
| --- | --- |
| `auto` | Order: no `to` -> monitor; mapping rules present -> remap; compatible raw framing -> passthrough; otherwise error |
| `monitor` | No target; only reads the source and writes a JSONL dump. No buttons/pins/variables/features/outputs |
| `passthrough` | Copies raw input reports byte-for-byte; requires identical input report ids and wire lengths in source and target (both must declare input reports); no buttons/variables/pins rules; `outputs` and `features` still work |
| `remap` | Generic rule engine (variables, pins, buttons, keys, long-press); any report layout, including one six-axis target report or separate translation/rotation reports |

### Variables (`variables`)

Keys are **target** variable names; value is a source control name string (single-source only) or an `AxisRule`. `"same"` (default) maps every target variable from the same-named source control. Unlisted target variables stay zero.

- Scale: either `scale` (out = raw * scale) or `inputRange`+`outputRange` (linear map, clamped to `outputRange`), never both. `outputRange` requires `inputRange`. `deadzone`/`exponent` require `inputRange`. `invert` negates or reflects. `map`/`default` look up integer raw values first; transform order: `map`/`default` -> `offset` -> `invert` -> `scale`/ranges -> dead-zone/exponent.
- `mode`:
  - `absolute` (default) - state value; relative sources accumulate into an absolute state (decay optional via `decayMs`/`relativeDecayMs`);
  - `delta` - delta; for an absolute source driving a relative target emits the change between frames;
  - `velocity` - requires a **relative target** and absolute source variables plus `scale` or `inputRange`+`outputRange` (speed range, units/s); integrates over time with fractional remainder, `rampMs` ramp, `releaseTimeoutMs`;
  - `accumulate` - relative sources accumulated into an absolute target;
  - `follow`/`slew` - absolute target chases input with optional `smoothingMs` and `maxRate` (units/s);
  - `spring`/`self-centering` - absolute target follows input and returns to 0 with `decayMs` when released;
  - `step` - quantize to multiples of `step` (requires `step > 0`);
  - `jog` - absolute target; nonzero source steps by `step` on change and repeats every `repeatMs` while held (requires `step > 0`);
  - `combine` - 2+ sources with `op` (`sum` default, `difference`/`diff`/ `subtract`, `average`/`avg`, `min`, `max`); arrays/multiple sources are allowed only here;
  - `off` - rule dropped, target not driven.
- `type`: `auto` (default) or explicit `float`/`double`, `int`/`s32`, `uint`/`u32`, `bool`/`bit`.
- `from` may also reference a source button/key (0/1) as a constant/level value and pins.

### Pins (`pins`)

Named intermediate controls computed from raw source variables/buttons/keys, then usable in `variables` and `buttons` `from`:

```json
"pins": {
  "stick_x": { "from": "@x", "inputRange": [0, 65535], "outputRange": [-1, 1], "type": "float" },
  "pad_up": { "from": "@hat", "in": [1, 2, 8], "type": "bool" }
}
```

Rules: `from` must be a raw source variable/button/key (no relative variable); `type` may be `float` (default numeric), `int`/`s32`, `uint`/`u32`, `bool`/`bit` (default for conditions). Numeric modifiers: `scale` or `inputRange`+`outputRange`, `offset`, `invert`, `deadzone`/`exponent` (require `inputRange`), `map`+`default` (`default` requires `map`). Condition modifiers: `in` (raw is one of), `min`, `max` - cannot combine with numeric modifiers. Condition pins default to bool and are truthy in buttons. Pin names match `^[a-z0-9][a-z0-9_]*$`, cannot collide with source variables/buttons; in role-map profiles names and `from` carry the role prefix (`pad:stick_x`).

### Buttons (`buttons`)

Key = source button/key name (e.g. `left`, `key:caps`, `keyboard:key:space`) without `from`, or an arbitrary rule name with `from`. Value = target name string or rule object.

- Targets: target button name from `to.reports[].buttons`; a target keyboard key name (standard/custom usages); or a target `keyCodes` name when the target has `keyIds`. Every target (including long-press alternates) may be mapped only once.
- Without `from`: source is a button or key (truthy); `in`/`min`/`max`/`on`/ `off` are not allowed; `switch` mode is not allowed.
- With `from`: source may be a source variable, pin, button or key. Conditions `in`, `min`, `max` test the raw value; `switch` needs `on` and `off` with `off < on`.
- Modes: `level` (active while condition true), `switch` (hysteresis), `toggle` (flip on press edge), `pulse` (active for `holdMs`, default 50 ms on press edge), `repeat` (while held, pulses of `holdMs` every `intervalMs`, first after `initialDelayMs`).
- `longPress` (level mode only): a target string or `{ "to": target, "ms": ms }` sends an alternate target after `ms` (default `timing.longPressMs`) instead of the primary. The alternate may be a target button or key; it must differ from the primary and can't collide. `{ "keyId": true }` requires a target that has `keyIds`: the primary stays in the short key-id report, and after the threshold its key id (`bit + codeOffset` or a `keyCodes` entry) is sent in the long report. `longPress.ms` range 1..60000.

### Outputs (`outputs`)

`{ "<source output variable>": { "from": "<target output variable>", "scale"? | "inputRange"?+"outputRange"?, "invert"?, "offset"?, "map"?, "default"? } }`. Rules use the same transform as variables. On every host output report the target output variables are transformed to source output variables and written to the source device's `output` report. Manual output variables (`binding: "output:<var>"`) override the result. `keepAlive` on a source output report resends it every `periodMs` while manual output is active, toggling the padding bit `bit` (used for the SpacePilot LED ring). Not available in multi-source or monitor profiles.

### Features (`features`)

`{ "<source feature name>": "<target feature name>" }`, both declared in the corresponding device `features.set`; target features unique; not available for multi-source profiles. Forwarding: bit fields copy by name; numeric fields are read from the target, masked, scaled from target `range` to source `range` (clamped) and masked by source `mask`; fields absent in the target remain zero. Manually overridden feature fields replace computed values; if every source field of a feature is manual, the profile does not forward that feature.

### Timing (`timing`)

| Field | Default | Range | Meaning |
| --- | --- | --- | --- |
| `reportIntervalMs` | 8 | 0..1000 | minimum spacing between emitted reports |
| `longPressMs` | 500 | 1..10000 | default long-press threshold |
| `shortPulseMs` | 50 | 0..1000 | short-press pulse before long-press threshold |
| `relativeDecayMs` | 0 | 0..10000 | decay time constant for absolute targets from relative sources |

### Settings (`settings`) and modules (`modules`)

`settings` is an array of GUI Settings-tab declarations; `modules` enables GUI tabs. The `settings` fields are described in the table below, `modules` after it.

| `Setting` field | Notes |
| --- | --- |
| `id` | `^[a-z0-9][a-z0-9-]*$`, unique |
| `label` | required display label |
| `section` | optional group heading |
| `type` | `range`, `number` or `checkbox` |
| `targets` | array of JSON paths (`targets` or `binding` required); scopes: bare/`mapping:path` = profile file, `from:path` = primary source device, `from.<role>:path` = role source device, `to:path` = target device. Path syntax: dots, array `[index]`, `[name=value]`, or implicit `name` lookup (`fields.value`) |
| `binding` | `"output:<source output variable>"` runtime binding (single-source only); checkbox uses `onValue`/`offValue` (defaults 1/0), numeric uses `uiValue * scale` |
| `min`, `max` | required for `range` (`min < max`), optional for `number` |
| `step` | positive, default 1 |
| `scale` | positive, default 1; numeric raw = `uiValue * scale` |
| `unit` | display suffix |
| `inverted` | checkbox only: UI checked = raw on XOR inverted |
| `symmetric` | numeric targeting a two-number array: writes `[-value, +value]` |
| `override` | shows an Override switch column; unchecked = JSON default applies; without it the setting always applies |
| `overrideLabel` | custom Override label |

- Target values must be numeric/bool-like (or a two-number array for `symmetric`). Settings with id valid are validated at load.
- Settings targeting `from:features.set.<feature>.fields.<field>.default` are applied as direct feature reports and lock those fields; settings targeting other device/profile JSON paths update the resolved profile and hot-swap the running bridge.
- `modules`: map module id -> `true`, `false` or `{ "label": "...", "source": "<role>", ...moduleOptions }`. Module ids and their extra options are defined by the host/module registry; built-in modules are `settings` (requires non-empty `settings`, no `source`, no extra options) and `spacepilot-lcd` (selected source role device must have `lcd`; `source` defaults to primary role; details in [3dconnexion.md](3dconnexion.md#lcd-tab-module-spacepilot-lcd)). Default labels `Settings` and `LCD`; module tabs are added in the order their entries are declared in `modules` (after `Profile`). Module-specific options are kept as raw JSON and validated by the module.

### Example

```json
{
  "schemaVersion": 1,
  "appVersion": "1.0.0",
  "id": "input-to-output",
  "label": "Input device -> Output device",
  "bind": "127.0.0.1", "port": 3241,
  "from": "input-device", "to": "output-device", "mode": "remap",
  "modules": { "settings": true },
  "features": { "display": "display", "brightness": "brightness" },
  "outputs": { "mask": { "from": "mask" } },
  "variables": {
    "x": { "from": "@x", "inputRange": [-1, 1], "outputRange": [-100, 100] }
  },
  "buttons": {
    "button1": { "to": "button1", "longPress": "button3" },
    "button2": "button2"
  },
  "settings": [
    {
      "id": "gain", "label": "Gain", "section": "Output", "type": "range",
      "targets": ["variables.x.outputRange"], "symmetric": true,
      "min": 10, "max": 500, "step": 10, "unit": "px/s"
    },
    {
      "id": "led-ring", "label": "LED ring", "section": "LED", "type": "checkbox",
      "binding": "output:mask", "onValue": 15, "override": true
    }
  ]
}
```

## Settings and data files

### Storage and files

HidShaper uses a portable-like layout:

- **App root**: directory of `hidshaper.exe`; **system root**: `%LOCALAPPDATA%\HidShaper`.
- **Write root**: `<Program Files>\HidShaper` always uses `%LOCALAPPDATA%\HidShaper` as the write root (even when running elevated); any other folder is portable and writes next to the exe when it is writable, otherwise to `%LOCALAPPDATA%\HidShaper` (with runtime fallback on write failures for small text/settings files).
- **Profile roots**: `mappings` under both roots are merged, always in order `<app root>\mappings` first, `%LOCALAPPDATA%\HidShaper\mappings` second. Files next to the exe win over appdata on duplicate ids (also if copied manually into `C:\Program Files\HidShaper\mappings`). Duplicates are resolved by the earlier root with a warning.
- **Data files** (`settings.json`, `status.log`, `trace.log`, `dump.jsonl` and module-specific settings) follow the same priority: if the file exists next to the exe it is used (read and written/appended there); otherwise an existing file in `%LOCALAPPDATA%\HidShaper` is used; otherwise a new file is created in the write root.
- `HIDSHAPER_PROFILES` overrides the default mappings root (directory or its `mappings` subdirectory); CLI `--profiles <dir>` uses exactly one root. If no root exists, embedded default mappings are extracted into the write root's `mappings` directory (and as a last fallback `mappings` next to the exe or in a parent directory is used).

| File (in write root unless noted) | Purpose |
| --- | --- |
| `mappings/devices/*.json`, `mappings/profiles/*.json` | Built-in examples (next to exe) and user/generated files (write root) |
| `mappings/device.schema.json`, `mappings/profile.schema.json` | JSON schemas for the editable device/profile configs (ignored by the loader) |
| `mappings/known-devices.json` | Optional names for commercial VID/PID pairs (any profile root) |
| `settings.json` | GUI Settings-tab user values, Override switches and last selected source/profile |
| `status.log` | GUI log (errors/warnings always logged) |
| `trace.log` | GUI raw trace (`HH:mm:ss.fff SRC[role] <hex>` / `TGT <hex>`), new per Start with Write Trace |
| `dump.jsonl` | GUI monitor dump (CLI `--dump` default is `dump.jsonl` in the current directory) |

### `settings.json`

```
settings.json {
  schemaVersion: 1
  selectedProfile?: string              // last GUI-selected profile
  selectedSource?: string               // last GUI-selected source device path
  profiles: {
    [profileId]: {
      values:    { [settingId]: rawJsonValue },
      overrides: { [settingId]: bool }
    }
  }
}
```

Values are stored in **raw JSON target units** (before UI `scale`/`inverted`). For settings with `override: true`, `overrides[id] = true` applies the user value; unchecked uses the JSON default. Settings without `override` always apply (falling back to the JSON default if no value is stored). `binding` (output) settings are applied at runtime and not JSON overrides. `Reset to defaults` removes the profile entry and clears live manual overrides. The file is sorted, indented UTF-8; corrupt JSON resets the in-memory store with a warning.

```json
{
  "schemaVersion": 1,
  "selectedProfile": "input-to-output",
  "profiles": {
    "input-to-output": {
      "values": { "gain": 200.0, "led-ring": true },
      "overrides": { "led-ring": true }
    }
  }
}
```

### `known-devices.json`

```
known-devices.json {
  schemaVersion: 1,
  devices: [ { vid: hex16, pid: hex16, vendor?, product?, family?, note?: string } ]
}
```

Optional; loaded from every profile root (earlier root wins). Used by `devices detect` and GUI source descriptions. Malformed entries and duplicate `vid:pid` pairs are warnings; missing file is ignored. The built-in file lists Logitech receivers, 3Dconnexion devices, Logitech/Saitek/Thrustmaster/CH Products/Microsoft joysticks, gamepads, wheels and HOTAS controllers.
