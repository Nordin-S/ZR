# zr

An XR desktop for Hyprland on a Meta Quest 2. Linux windows are streamed one by one to the headset, which
renders them as live panels in a 3D scene. Pointer, clicks, scrolling and typing from VR are injected back into
those windows.

The headset renders the scene itself, so head tracking stays local. Only window content crosses the link: each
window is captured on the host, encoded with NVENC (HEVC) and decoded on the Quest straight onto a compositor layer.

- Design, and the reasons behind each decision: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)
- Phases, tasks and measured exit criteria: [`docs/ROADMAP.md`](docs/ROADMAP.md)
- Wire protocol: [`proto/wire.md`](proto/wire.md)
- Quest 2 GPU budget: [`docs/QUEST-BUDGET.md`](docs/QUEST-BUDGET.md)

## How it works

```
Hyprland window ──ext-image-copy-capture──▶ zr-host ──NVENC HEVC──▶ TCP :7600 ──▶ Quest app ──MediaCodec──▶ panel
       ▲                                       │        (adb reverse over USB, or Wi-Fi; paired and encrypted)
       └──── zr-hypr plugin (per-surface input) or uinput (fallback) ◀──── pointer / keys from VR
```

- Streamed windows move to a headless output, `zr-0`, so they keep rendering at their own size while out of
  sight, and move back when streaming stops.
- Input goes in per surface through the `zr-hypr` plugin, so the desktop cursor and focus don't move. Without the
  plugin, `zr-host` falls back to uinput.
- Policy lives in `zr-host`: a window's content reaches the headset only if policy allows it, and reaches AI only
  if that window is marked visible to AI.

## Repository layout

| Path | What |
|---|---|
| `host/` | `zr-host` (Rust): capture, encode, transport, input, scene state, shell bridge |
| `hypr/` | `zr-hypr` (C++): Hyprland plugin for per-surface input and frame pacing; `hypr/dev/` runs a nested Hyprland |
| `quest/` | Unity 6 project for the headset; native Android code in `quest/Assets/Plugins/Android/` |
| `mcp/` | `zr-mcp` (Rust): MCP server that lets an AI agent read the scene and arrange panels |
| `proto/` | Wire protocol shared by Rust and C# |
| `art/` | Source art for the environments |
| `docs/` | Architecture, roadmap and feature specs |
| `dev.sh` | Dev loop: build, deploy, stream and the measurement runs |

## Status

Built phase by phase; see the roadmap for what is ticked and the measured numbers.

- Exit criteria met: host capture and encode (P1), several windows as spatial panels (P4), the Hyprland plugin
  (P5).
- Working, with items still open: streaming to the headset (P2: capture-to-photon latency not yet measured
  against its target), input back from VR (P3), the VR shell and policy (P6), Wi-Fi (P7), environments (P8),
  the AI layer (P9).

## Requirements

zr is developed on one machine and its setup assumes it:

- Hyprland 0.56 (Lua config) on an NVIDIA GPU with NVENC. Window buffers and the encoder must share the GPU.
- Rust stable, plus Hyprland headers from `hyprpm` (they must match the running Hyprland).
- Unity 6000.3 LTS with Android Build Support and the Meta XR SDK.
- A Meta Quest 2 with developer mode on, connected over USB (`adb`).
- `/dev/uinput` writable by your user (for the input fallback).

## Getting started

```sh
./dev.sh help                 # every command
./dev.sh host                 # cargo build --release in host/
./dev.sh deploy               # build the APK (Unity editor open on quest/), install it and launch it
./dev.sh probe                # list windows
./dev.sh stream <window>...   # stream windows by identifier or app_id; each becomes a panel
```

`zr-host` subcommands, from `host/target/release/zr-host`:

```sh
zr-host probe                                   # list windows
zr-host capture <window> [frames] [out.hevc]    # capture and encode, print timings
zr-host stream <window>...                      # stream to the headset
zr-host point <window> <u> <v> [click]          # inject a pointer event
```

If `zr-host stream` died without restoring the windows, `hyprctl output remove zr-0` sends them back.

### The plugin

```sh
make -C hypr                  # builds hypr/build/zr-hypr.so
hypr/dev/run-nested.sh        # a nested Hyprland with its own config
hypr/dev/load-plugin.sh       # load the plugin into the nested instance
```

Try plugin changes in the nested Hyprland first. Load it into a live session with `hyprctl plugin load` only once
it works there, and don't add it to autoload.

### The MCP server

```sh
cargo build --release --manifest-path mcp/Cargo.toml
claude mcp add zr -- "$PWD/mcp/target/release/zr-mcp"
```

It holds no state: it asks `zr-host`'s scene socket, which decides what AI may see.

## Checks

There's no CI. Before a change lands:

- Rust (`host/`, `mcp/`): `cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test`
- Plugin: `make -C hypr`
- Quest C#: `./dev.sh apk` must build
- Visual changes: `./dev.sh look`, compared with the reference
- Performance: the phase's `./dev.sh` measurement (`multi`, `budget`, `hub-ab`, ...), p50/p95 against the
  roadmap's exit criteria
