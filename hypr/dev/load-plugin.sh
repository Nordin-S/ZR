#!/usr/bin/env bash
# Load (or reload) build/zr-hypr.so into the newest *nested* Hyprland instance only.
set -euo pipefail

so="$(cd "$(dirname "$0")/.." && pwd)/build/zr-hypr.so"
[[ -f "$so" ]] || { echo "build first: make -C hypr" >&2; exit 1; }

live="${HYPRLAND_INSTANCE_SIGNATURE:-}"
nested="$(hyprctl instances -j | jq -r --arg live "$live" '[.[] | select(.instance != $live)] | max_by(.time) | .instance // empty')"
[[ -n "$nested" ]] || { echo "no nested Hyprland running (start hypr/dev/run-nested.sh)" >&2; exit 1; }

hyprctl -i "$nested" plugin unload "$so" >/dev/null 2>&1 || true
hyprctl -i "$nested" plugin load "$so"
hyprctl -i "$nested" plugin list
