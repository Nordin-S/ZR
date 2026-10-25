#!/usr/bin/env bash
# Start a nested Hyprland in a window for plugin testing. The real session is untouched.
# Then load the plugin into it with: hypr/dev/load-plugin.sh
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
# The outer session's DRM device list must not leak into the nested (Wayland-backend) instance.
exec env -u AQ_DRM_DEVICES Hyprland -c "$here/nested.lua"
