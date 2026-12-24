#!/usr/bin/env bash
# Parse raw Linux evdev input_event records (24-byte, x86_64) from a capture file.
set -euo pipefail

file="${1:?usage: parse-input-events.sh <capture.bin>}"

od -An -v -tu1 -w24 "$file" | awk '
function keyname(c) {
  if (c == 1) return "ESC";
  if (c == 14) return "BACKSPACE";
  if (c == 15) return "TAB";
  if (c == 16) return "Q"; if (c == 17) return "W"; if (c == 18) return "E"; if (c == 19) return "R";
  if (c == 20) return "T"; if (c == 21) return "Y"; if (c == 22) return "U"; if (c == 23) return "I";
  if (c == 24) return "O"; if (c == 25) return "P";
  if (c == 28) return "ENTER";
  if (c == 29) return "LEFTCTRL";
  if (c == 30) return "A"; if (c == 31) return "S"; if (c == 32) return "D"; if (c == 33) return "F";
  if (c == 34) return "G"; if (c == 35) return "H"; if (c == 36) return "J"; if (c == 37) return "K";
  if (c == 38) return "L";
  if (c == 42) return "LEFTSHIFT";
  if (c == 44) return "Z"; if (c == 45) return "X"; if (c == 46) return "C"; if (c == 47) return "V";
  if (c == 48) return "B"; if (c == 49) return "N"; if (c == 50) return "M";
  if (c == 54) return "RIGHTSHIFT";
  if (c == 56) return "LEFTALT";
  if (c == 57) return "SPACE";
  if (c == 58) return "CAPSLOCK";
  if (c == 97) return "RIGHTCTRL";
  if (c == 100) return "RIGHTALT";
  if (c == 105) return "LEFT"; if (c == 106) return "RIGHT"; if (c == 103) return "UP"; if (c == 108) return "DOWN";
  if (c == 125) return "LEFTMETA"; if (c == 126) return "RIGHTMETA";
  if (c == 272) return "BTN_LEFT"; if (c == 273) return "BTN_RIGHT"; if (c == 274) return "BTN_MIDDLE";
  if (c == 275) return "BTN_SIDE"; if (c == 276) return "BTN_EXTRA";
  return "KEY_" c;
}
function relname(c) {
  if (c == 0) return "REL_X";
  if (c == 1) return "REL_Y";
  if (c == 6) return "REL_HWHEEL";
  if (c == 8) return "REL_WHEEL";
  if (c == 11) return "REL_WHEEL_HI_RES";
  if (c == 12) return "REL_HWHEEL_HI_RES";
  return "REL_" c;
}
{
  if (NF != 24) next;
  type = $17 + $18 * 256;
  code = $19 + $20 * 256;
  raw = $21 + $22 * 256 + $23 * 65536 + $24 * 16777216;
  value = raw >= 2147483648 ? raw - 4294967296 : raw;
  if (type == 1) {
    printf "EV_KEY %s (%d) value=%d\n", keyname(code), code, value;
    count++;
  } else if (type == 2) {
    printf "EV_REL %s (%d) value=%d\n", relname(code), code, value;
    count++;
  } else if (type == 3) {
    printf "EV_ABS code=%d value=%d\n", code, value;
    count++;
  }
}
END { printf "events: %d\n", count + 0; }
'
