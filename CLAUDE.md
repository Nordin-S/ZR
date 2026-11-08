# zr

XR desktop: Hyprland windows streamed one by one to a Meta Quest 2 app that renders the 3D scene on the
headset. VR input is injected back into the windows.

- Design and the reasons behind it: `docs/ARCHITECTURE.md`
- What to build, in order: `docs/ROADMAP.md`

Read both before starting any non-trivial task.

## Hard rules: never brick the host

This is the user's daily-driver laptop (Omarchy + Hyprland + NVIDIA).

- No kernel modules, no driver/firmware changes, and no edits to `AQ_DRM_DEVICES` or other GPU env settings.
- Never modify Omarchy-owned files (`/usr/share/omarchy/**`) or the live Hyprland config without asking.
- Before any system package install or change under `/etc`, ask the user to take a snapshot first
  (`omarchy-snapshot create`; it's bootable from the Limine menu).
  Commands that need sudo: give them to the user to run as `! <command>`. Don't try to escalate yourself.
- Run Hyprland plugin code in a **nested Hyprland** first. Load it into the live session only with
  `hyprctl plugin load` and only after the user agrees. Never add it to autoload.
- Never restart or kill the user's Hyprland session, Quickshell, or other desktop processes.
- Quest: sideloaded APKs only. Ask before uninstalling anything or changing device settings via adb.

## Principles

- **YAGNI.** Build only what the current roadmap phase needs. No abstractions, config options or
  extension points "for later phases". The one exception is fallback paths the architecture calls for:
  the protocol-capture/uinput path must keep working once the plugin path exists.
- **Measure, don't guess.** Latency and performance claims need numbers from instrumentation (p50/p95).
  Every phase has measurable exit criteria in the roadmap. Check against them before calling a phase done.
- **Smallest working vertical slice first**, then widen.
- **Fail soft.** If an optional backend (plugin, NVENC session, Wi-Fi link) fails, `zr-host` falls back or
  degrades. It never takes the desktop down with it.
- **Privacy by default.** Window content goes to the headset only if policy allows, and to AI only if that
  window's `ai_visible` is on. Enforce this in `zr-host`.

## Workflow

- Work phase by phase. Tick roadmap checkboxes as tasks land.
- If a decision in `ARCHITECTURE.md` changes, update the doc in the same change and state why in the
  decisions table.
- Report measured results honestly, including misses against exit criteria.

## Environment facts

- Hyprland renders on the GTX 1660 Ti (`/dev/dri/card1`, render node `renderD128`). The Intel iGPU is card2.
  Encode with NVENC on the NVIDIA GPU: HEVC only. No AV1, since the Quest 2 can't decode it.
- Quest 2 connected over USB. Use `adb reverse` for transport until the Wi-Fi phase.
- `/dev/uinput` is writable by the logged-in user via `uaccess` (from `steam-devices`). No custom rule needed.
- Unity 6000.3.27f1 is at `~/Unity/Hub/Editor/6000.3.27f1`, with its own Android SDK/NDK/JDK. The Unity CLI
  is `unity` (`~/.local/bin`).
- OpenXR runtime on the host is SteamVR. It's irrelevant to zr, since the scene renders on the headset.

## Commands

- Dev loop: `./dev.sh <command>` (`./dev.sh help`): `host`, `apk`, `install`, `launch`, `deploy`, `all`,
  `stream <win>...`, `point <win> <u> <v> [click]`, `logs`, `multi [n] [secs] [win...]` (P4 exit test: n test
  windows streamed, summary of headset fps, per-window fps/latency, NVENC and CPU; logs in `logs/`),
  `multi-report <dir>` (that summary again), `budget [secs]` (P8 performance budget: the app steps through draw
  call, triangle and shading loads at 90 Hz; run `multi 6` alongside; see `docs/QUEST-BUDGET.md`),
  `budget-report <dir>`, `hub-ab [secs]` (P6 W5: `multi 6` while the open wrist hub is drawn and hidden by turns,
  5 s each, the user holding it still; its cost per GPU clock), `hub-ab-report <dir>`, `core-ab [secs]` (P8:
  nothing streamed, the Hub's core loses one part at a time, 5 s each with all on between, while the user looks
  straight down into it; each part's app GPU cost per GPU clock), `core-ab-report <dir>`,
  `look [all|editor|quest|blender|eye] [env]` (an environment's viewpoints from `Assets/Environments/<env>/Look.txt`
  rendered in the editor at Quest quality, on the headset by `ZrLook`, and path-traced in Blender; side by side with
  the reference plus numbers and a shimmer map, in `logs/look-<time>/`; `eye` is the headset's current view). Use it
  to check any visual change against the reference before calling it done. Prefer it over retyping the commands
  below.

- Build plugin: `make -C hypr` → `hypr/build/zr-hypr.so` (headers come from hyprpm's cache and must
  match the running Hyprland. Run `hyprpm update` after a Hyprland upgrade.)
- Nested dev Hyprland: `hypr/dev/run-nested.sh`. It uses `hypr/dev/nested.lua`, never Omarchy's config.
- Load plugin into the nested instance only: `hypr/dev/load-plugin.sh`
- Exit nested: `hyprctl -i <nested-instance> dispatch 'hl.dsp.exit()'`. Never run this without `-i`.
- Hyprland 0.56 config and dispatchers are **Lua** (`hl.*`). API stubs: `/usr/share/hypr/stubs/hl.meta.lua`
- Host: `cargo build --release` in `host/`. `zr-host probe` lists windows. `zr-host capture <identifier|app_id>
  [frames] [out.hevc]` captures, encodes and prints timings. Check the output with
  `ffmpeg -i out.hevc -vf "select=eq(n\,N),format=rgb24" -frames:v 1 f.png`.
- `zr-host stream` moves the streamed windows to the headless output `zr-0` and back on exit. If it died
  without restoring them: `hyprctl output remove zr-0` (Hyprland moves its workspaces to another monitor).
- Test windows: start them with a unique class and stop **only that PID** (`$!` or `hyprctl clients` → pid).
  Never `pkill` by program name (`kitty`, `ffplay`): that kills the user's own windows.
- Unity editor control (needs the editor open on `quest/`; run from `quest/`):
  - `unity status`: wait for state `ready`. While it imports or compiles, commands return 503 "Server Busy", so retry.
  - Grouped commands use **dotted** names: `unity command console.get`, `build.status`, `build.target.switch`.
    `unity list --format json` shows names and groups.
  - `unity command eval_file x.cs` runs C# inside the editor. The code becomes a method body, so **no
    `using` lines**: use fully qualified names and `return` a string. The default timeout is 30 s, and a
    timeout doesn't mean the change failed, so re-check the state.
  - Build: `build.run --target Android --outputPath Builds/zr.apk --confirm true`, then poll `build.status`.
  - `build.target.switch` does **not** update `EditorUserBuildSettings.selectedBuildTargetGroup`. Meta's
    build hooks read that value, and if it's still Standalone they skip removing the duplicate
    `libopenxr_loader.so`, so Gradle fails. After switching, set it to Android via `eval`.
  - Meta's Project Setup Tool (`OVRProjectSetup`, internal) is reachable via reflection from `eval_file`.

## Code conventions

- `host/`, `ctl/`, `mcp/`: Rust (stable). `cargo fmt` + `cargo clippy -D warnings` must pass.
- `hypr/`: C++ matching Hyprland's plugin API and style for the pinned Hyprland version.
- `quest/`: Unity 6 LTS C#. `quest/native/`: Kotlin + C++ (NDK). Keep headset-only code thin so most logic
  can be tested in the desktop mock mode.
- `proto/`: one schema shared by Rust and C#. Change it there, never by hand-editing the generated code.
- Comments explain *why*, not *what*.
