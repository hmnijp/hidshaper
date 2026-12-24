#!/usr/bin/env bash
# Attach the Windows USB/IP virtual device inside WSL and capture /dev/input events.
# Linux usbip always connects to TCP 3240, which is often occupied by usbipd-win on the
# Windows host; socat listens on a Linux-only loopback alias 127.0.0.2:3240 and forwards
# to the Windows server on 127.0.0.1:3241 (WSL mirrored networking).
set -euo pipefail

seconds="${1:-25}"
event="${2:-/dev/input/event0}"
out="${3:-/tmp/usbip-events.bin}"
listener_ip="${USBIP_WSL_LISTENER:-127.0.0.2}"
forward_host="${USBIP_FORWARD_HOST:-127.0.0.1}"
forward_port="${USBIP_FORWARD_PORT:-3241}"
busid="${USBIP_BUSID:-1-1}"

sudo modprobe evdev
sudo modprobe mousedev 2>/dev/null || true
sudo modprobe hid-generic
sudo modprobe vhci-hcd
sudo modprobe usbhid

pkill -f 'socat TCP-LISTEN:3240' 2>/dev/null || true
sudo usbip detach -p 0 >/dev/null 2>&1 || true

socat "TCP-LISTEN:3240,bind=${listener_ip},fork,reuseaddr" "TCP:${forward_host}:${forward_port}" \
  >/tmp/socat-usbip.log 2>&1 &
socat_pid=$!
cleanup() {
  kill "$socat_pid" 2>/dev/null || true
  sudo usbip detach -p 0 >/dev/null 2>&1 || true
}
trap cleanup EXIT

sleep 1
sudo usbip attach -r "$listener_ip" -b "$busid"
sleep 1
ls -l /dev/input/event* || true
sudo timeout "$seconds" cat "$event" > "$out" || true
echo "captured $(wc -c < "$out") bytes from $event -> $out"
