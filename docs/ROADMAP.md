# zr — Roadmap

See [ARCHITECTURE.md](ARCHITECTURE.md) for the decisions behind this. Phases are sequential unless noted.
Every phase ends with measured exit criteria. P3 is the deliverable from the original spec: a desktop
window updating live in 3D that accepts clicks injected from VR.

---

## P0 — Foundations & safety rails
Goal: remove the biggest unknowns (Unity on this Linux box, building for Quest) before writing pipeline code.

- [x] Snapper snapshot; confirm it's listed in the Limine menu
- [x] `git init` (component directories are created when their phase starts)
- [x] `/dev/uinput` writable without sudo (already granted via `uaccess` by `steam-devices`; no custom rule needed)
- [x] Unity Hub (AUR) + Unity 6.3 LTS (6000.3.27f1) + Android Build Support (SDK/NDK/OpenJDK) + Meta XR Core SDK 207.0.1
- [x] Quest 2: adb authorized over USB (Android 14, build 52322490017100150)
- [x] Unity project `quest/`: Android/OpenXR/Meta Quest settings, `Hello.unity`, APK builds and launches
      (OpenXR session created on the Quest 2)
- [x] Nested Hyprland dev session runs; build an empty `zr-hypr` plugin skeleton and load it **there**
- [x] Add `hyprland` to `IgnorePkg` (only once plugin work starts)
      (2026-10-28, Hyprland 0.56.2, after snapshot 2026-10-28 20:36:27)

**Exit (met 2026-10-25):** a Unity "hello cube" APK built on this laptop runs on the Quest 2. The nested Hyprland loads the
empty plugin. No changes to the live session.

## P1 — Host capture & encode
Goal: prove the host half of the pipeline with numbers.

- [x] `zr-host` (Rust): enumerate toplevels (`ext-foreign-toplevel-list`), capture one window via
      `ext-image-copy-capture-v1` into GBM dmabufs, damage-driven
- [x] dmabuf → NVENC HEVC (P1 + ultra-low-latency, CBR, no B-frames, BT.709 VUI). Path: EGL dmabuf import →
      GL blit into a GL-owned texture (NVENC rejects EGLImage textures) → NVENC OpenGL input. Intra refresh: not yet
- [x] Headless output `zr-0`: move a test window there; confirm Chromium/Electron keep rendering
      (Chromium keeps rendering while on zr-0 only. It caps at 60 fps unless started with
      `--disable-frame-rate-limit`. hyprmoncfgd disables zr-0, so the test ran with it paused: see ARCHITECTURE.md)
- [x] Instrumentation: capture_ts, encode-done ts, per-frame sizes; dump stream to file for checking
      (906x1002 @ 87 fps: presented→encoded p50 1.87 ms, p95 2.88 ms; 6% of one CPU core at 60 fps)

**Exit (met 2026-10-25):** Chromium 1920x1080 on zr-0 at 120 Hz: 119.2 fps, presented→encoded p50 2.66 ms,
p95 3.26 ms; ~15% of one CPU core at 120 fps. Criteria: 1080p window at ≥ 90 fps, capture + encode p95 < 8 ms, no CPU pixel copies (verified),
and windows on the headless output update continuously.

## P2 — Stream to headset
Goal: a live window in the Quest.

- [x] `proto/` v0: control messages (hello, geometry, clock sync) + video framing
      (`proto/wire.md`, now v2 with P3's input messages. HELLO is resent on resize and carries buffer + logical size; position stays
      host-side by design. The window list moved to P4, where there is more than one window to list)
- [x] Transport over USB: `adb reverse` TCP
- [x] Android native plugin: socket reader, MediaCodec low-latency HEVC decode into a Surface
- [x] Unity: OVROverlay external-surface quad fed by the decoder (follows window resizes, crops the
      decoder's alignment padding. The in-scene texture fallback moved to P8, next to the underlay mode,
      since nothing before the effects work needs it)
- [ ] Clock sync + timestamp overlay test window → end-to-end latency measurement
      (clock sync done; `zr-host stream` prints presented→sent/received/decoded p50/p95. Not yet measured
      against the exit criteria, and resize renegotiation time during a drag not yet measured)

**Exit:** a window shows live in the headset at native refresh with no judder on head motion.
Window-content latency (capture → photon) p95 < 40 ms over USB. Text readable at a normal viewing distance.

## P3 — Input back (spec prototype ✔)
Goal: interact with the window from VR.

- [x] Ray/panel intersection → UV → window px → global coords (using frame geometry)
      (host side done: POINTER carries frame id + UV, mapped with that frame's run geometry and the window's
      current position into the layout box. `zr-host point` checks the mapping without the headset:
      cursor within 0.5 px of the target on a 4920x1920 layout, which is the rounding of `cursorpos` itself.
      Scaled monitors not yet checked. Headset: right-controller ray → UV → POINTER (trigger left, A right,
      stick click middle), stick → SCROLL; works on the Quest 2. The streamed cursor is the aiming feedback)
- [x] uinput absolute tablet + buttons + wheel; uinput keyboard
      (absolute pointer + 3 buttons + hi-res wheel done; pointer and click run on the laptop. The wheel on the
      laptop 2026-11-10 (`zr-host scroll`, in the headset's stick-sized steps of 13 units a frame): into a test kitty
      3 notches scrolled 13 lines, 1 notch 5, half notches 2-3. It found a bug: whole-notch events went out only
      when one step held a notch, so from the stick never; the notches are now counted across steps (-600 units in
      47 steps: 5 notches).
      Keys 2026-11-04 (`input::send_keys`, `keymap.rs`): per window through Hyprland's `send_shortcut`, no focus
      change; the uinput keyboard is the fallback. Text through the user's keymap, characters outside its first
      group by the user's Compose sequences; `zr-host type` / `zr-host keys` check it on the laptop. Into an
      unfocused key-logging kitty: 543 presses (Swedish, symbols, €, é) in 56-70 ms, byte for byte in three
      runs, focus and cursor unmoved. The uinput path, focused: "Hej då! Smörgåsbord, ÅÄÖ: 5€ é ñ ü 😄" and
      combos arrived the same, 47 characters in 1.2 s)
- [x] Input-mode state machine v1: Scene / Pointer, headset-local release gesture
      (`InputModes.cs`: ray onto the panel → Pointer, B → Scene until the ray leaves the panel, grip on the
      panel grabs and moves it. Works on the Quest 2)
- [x] Hyprland focus sync on panel click (the injected click focuses the window; no dispatch needed)
- [ ] Laptop keyboard types into the VR-focused window

**Exit:** click, drag, scroll and type in a browser and a terminal from VR. Pointer error < 2 px.
Input-to-visible-response p95 < 60 ms. Recorded demo.

## P4 — Multi-window spatial window manager
Goal: a usable desktop.

- [ ] Window lifecycle sync (open/close/title/app icon) from Hyprland IPC events, and the window list
      message in `proto/`
      (wire v3: LIST/WINDOW from ext-foreign-toplevel events, which already carry open/close/title. Windows
      named on `zr-host stream` are offered, including ones opened later; the headset opens and closes a panel
      per window. Works on the Quest 2: panels open and close with their windows, two side by side. App icons
      not yet)
- [ ] Per-window streams; session budget (focused/gazed windows dedicated, rest atlased at low rate)
      (one connection, capture and NVENC session per window. Measured with `./dev.sh multi 6 120` (3 ffplay
      testsrc2 at 60 fps, 3 busy terminals): every window ~58 fps on 60 Hz zr-0, overlapping windows included;
      p95 presented→sent median 8.5 ms (worst 12.6), presented→decoded median 15 ms (worst 21.8), against
      3.3 / 6.6 ms for one window; NVENC 23% avg (28% max), GPU 42%, zr-host 35% of a core avg (70% max).
      NVENC isn't the limit, so the extra host time is contention elsewhere, not yet located. Budget/atlas
      deferred until more than the ~8 NVENC sessions this GPU allows are needed.
      The Quest's decoder has a shared limit too: with other panels decoding, one resized to 2278x1603 or
      2660x1774 failed at start with OMX_ErrorInsufficientResources, while alone it decoded fine. A panel whose
      decoder can't start now shrinks its window by 10% per side until it fits; the plugin logs the decoder's
      claimed capabilities and the load each decoder starts into. The decoder claims 3840x2160 at 240 fps, and a
      2875x1875 plus a 1600x900 panel decode side by side under every setting tried (default, 60 fps declared,
      non-realtime; p95 decode 15-19 ms, no setting clearly better), so steady load isn't the limit. Resizes now
      go out once per gesture, previewed on the frame meanwhile, so a drag costs one decoder.
      Cause found 2026-10-28 (it wasn't churn): the headset used frame ids as decoder timestamps, 1 µs apart, and
      the driver's admission control counts each decoder's macroblocks times the frame rate it estimates from
      them, so with one large panel no second decoder started at any size (OMX `HW_OVERLOAD`; that's also why a
      declared 60 fps didn't help). Timestamps are now spaced at the 90 fps encode rate. Scripted resize sequence
      (3 rounds: one 3750x2050 panel, then two grown to 1600x900): 31 refusals in 99 decoder starts before, 0 in
      40 after; by hand, three near-4K panels plus a 2508x1733 one decoded together. Decode latency, three
      1250x750 panels, rounds alternated: presented→decoded p50 8.5/8.6 → 9.7/9.6 ms, p95 11.7/12.3 → 12.4/13.8 ms)
- [x] 360° placement, depth (z) control, grab/move/rotate/scale, optional curved panels
      (Slice 1: carrying keeps the panel upright facing the head, the left stick pushes and pulls it, and a
      chamfered frame shows the panel's state: Inactive cyan, Active (Pointer) amber with a flash and corner
      flares, Edit (grabbed) marching dashes. Values in `Resources/ZrPanelTheme`. Checked on the Quest; the frame
      then got a wider gap, deeper chamfers and open top/bottom edges.
      Slice 2: Edit mode of its own (tap grip): diamond handles on corners and edge middles grow and burn white
      under the ray; trigger-dragging one resizes the window with the opposite side fixed, dragging the window
      moves the panel. Works on the Quest 2. Physical panel scale stays out: resizing the window plus depth
      covers it with text at one physical size. Rotation is facing the user; free rotation and curved panels
      (optional) not done)
- [x] Streamed windows live on `zr-0`, so hidden ones keep updating
      (`zr-host stream` creates zr-0, moves offered windows there floating, restores them on exit. Needs
      hyprmoncfg's "disable displays outside the profile" off and a profile that gives zr-0 its mode. Checked on
      the laptop: a hidden Brave keeps updating, and on exit both windows return and zr-0 is removed)
- [x] Panel resize ⇒ host window resize on `zr-0`; scale > 1 for supersampled text
      (wire v4 RESIZE: grip on a panel + right stick sizes the window, the panel follows the next HELLO. Works on
      the Quest 2 with Brave. zr-0 runs 3840x2160 at scale 1.25 (3072x1698 usable), and windows are kept inside
      its usable area so the pointer reaches every edge. Needs the monitor profile to give zr-0 that mode
      (ARCHITECTURE.md). Renegotiation time per resize step not yet measured; whether a higher scale reads
      better on the headset not yet compared)
- [ ] Layout persistence (per workspace / per app rules)
      (Per app: wire v5 PLACE/PLACED, `~/.local/state/zr/layout.json` with pose and window size per slot; the
      Nth open window of an app gets its Nth saved layout. Works on the Quest 2: panels come back where they
      were left, across host and app restarts. Per workspace not yet)
- [ ] Captured mode (input mode v2) for games/drawing apps
- [ ] Send a window back to a physical monitor and pull it in again

**Exit (met 2026-10-28):** 6 windows streaming, headset at 72/72 fps throughout (min 72), 11 stale
frames in 130 s, app GPU time p50 1.6 ms. Daily use: a 15-minute session of Brave (incl. YouTube) and kitty
on zr-0 with nothing in the way except lag on video: headset 72 fps avg (one 1 s dip to 51), 27 stale frames
in 20 min, 37.5 °C max, no decoder failures; light use decoded p50 13.3 / p95 16.8 ms at ~60 fps. Video in a
fullscreen (3840x2160) Brave window streamed at only 8-15 fps (60 fps at 2336x1374). Not zr's pipeline: a
GPU-rendered 60 fps test video (mpv) fullscreen on zr-0 streams at 59.5 fps (presented→decoded p50 18.8 ms, p95
20.3 ms, vs 11.2/13.4 ms at 2336x1374), so Brave draws few frames there. Suspected: software decode of a 4K/1440p
YouTube stream (no hardware video decode in Brave here); not checked.
Criteria: 6+ windows open simultaneously at stable headset frame rate. Daily-drivable for a 15-minute session
of browsing, terminal and editor use (an hour until 2026-10-28: a short session finds the blockers, and the
user judged it enough to move on).

## P5 — Hyprland plugin `zr-hypr`
Goal: maximum control and minimum overhead. Developed in nested Hyprland, then loaded at runtime.

- [x] Per-surface input injection: no cursor movement or focus stealing on the physical desktop
      (`zr pointer` / `zr scroll` on Hyprland's IPC socket; the headset draws its own pointer dot. Tested
      2026-10-28 on zr-0 with the headset, two GTK test windows logging what they get (`logs/p5-input/`):
      55 clicks, drags, 347 scroll events in all four directions and hover enter/leave all arrived, ~2700
      events in all. The real cursor stayed put, except for one unexplained 15 px jump while no VR event moved
      anything near it. A request takes p50 0.021 / p95 0.028 ms, against p50 0.156 / p95 0.189 ms for the
      position lookup P3 made per event, so input needs no channel of its own. Unloading the plugin mid-session
      switched both windows to uinput on their next event, with zr-host running on)
- [x] Frame pacing (design: ARCHITECTURE.md, Frame pacing). A window's frame waits p50 14.9 ms in Hyprland
      between its commit and the copy (zr-0's frame timer), before any latency zr-host reports. Stage 1 done;
      stage 2 moved to the polish pass
  - [x] Stage 1: copy on commit in zr-hypr; commit → copy under 0.5 ms
        (2026-10-28, live on zr-0, `logs/p5-copy-on-commit/`. Chromium, 60 fps canvas animation: commit request →
        copy p50 16.32 / p95 16.56 ms with Hyprland's copy, p50 0.05 / p95 0.15 ms with the plugin's, 296 of 298
        commits copied as they applied, 59–60 fps either way. mpv gains nothing: it uses `wp_fifo_v1`, so Hyprland
        applies its commits only at zr-0's next refresh. A static window next to a moving one gets
        ~10 stale frames a second instead of one per zr-0 frame. Menus (popups) checked on the headset: open and
        follow the ray without lag)
  - Stage 2 (frame callbacks paced to the headset's refresh and latch): moved to the polish pass 2026-10-28.
    Headset wait measured (`logs/p5-wait/`, one 60 fps mpv window, headset at 72 Hz, 13.91 ms): decoded → next
    display refresh p50 6.8, p95 13.2 ms, spread evenly over the period. That is the most pacing could win, but
    where in the period the Quest's compositor takes a panel's frame is unknown, and pacing to a wrong guess
    costs a whole refresh per frame. The codec's rendered report doesn't show it (`logs/p5-deadline/`):
    decoded → rendered was ~15 ms in every 1 ms bucket of time-to-refresh (230–270 frames each), with no
    jump of a period, so it is about when the next frame arrived, not the latch. (The P5 wait note first read
    it as the consumer taking the frame; that was wrong.)
- [x] Version handshake with `zr-host`; automatic fallback to P1/P3 paths
      (handshake done: `zr version` on Hyprland's IPC socket, checked at `zr-host stream` and `probe` start.
      Tested in nested Hyprland 0.56.2: no plugin, plugin loaded, plugin unloaded, and a plugin speaking
      protocol 2 each give the right answer. Input falls back to uinput when the plugin goes away mid-session
      (tested live))

P1 baseline (2026-10-28, `logs/p5-baseline/`): GPU-rendered 60 fps test windows (mpv testsrc2) streamed to the
headset at ~59.5 fps; `zr-host capture` of one of them alongside for the host stages; GPU load from nvidia-smi.

| | 3 windows, 1250x750 each | 1 window fullscreen, 3840x2160 |
|---|---|---|
| presented → ready (Hyprland's copy; what direct buffer access removes) | p50 1.26, p95 2.15 ms | p50 1.03, p95 1.17 ms |
| encode | p50 5.45, p95 6.20 ms | p50 11.06, p95 12.42 ms |
| stream presented → sent | p50 5.31, p95 6.84 ms | p50 10.02, p95 13.62 ms |
| stream presented → decoded (headset) | p50 9.99, p95 12.73 ms | p50 18.80, p95 22.92 ms |
| GPU util / NVENC util (avg) | 32% / 20% | 26% / 57% |

The compositor copy is ~1 ms of the ~10-19 ms to the headset, so direct buffer access can win at most that much
latency; encode is the larger share.

GPU time of the copy (2026-10-28, `logs/p5-copy/`, same runs as above with `hyprctl zr copy-times`: GL timestamps
around Hyprland's `CScreenshareFrame::copyDmabuf`, which for a window re-renders it into the capture buffer):

| | 1250x750 (n=14482) | 3840x2160 (n=7215) |
|---|---|---|
| GPU per copy | p50 0.145, p95 0.165 ms | p50 0.245, p95 2.3 ms |
| CPU per copy (Hyprland's main thread) | p50 0.103, p95 0.126 ms | p50 0.090, p95 0.133 ms |
| GPU share at 60 fps | ~0.9% per window | ~1.5% |

The 4K p95 includes time the GPU spent on other contexts between the two stamps (mpv drawing 4K at 60 fps):
13% of 4K copies read over 1 ms, against 1.5% at 1250x750. So the copy's own GPU work is ~0.15-0.25 ms, and most
of the ~1 ms presented → ready is waiting (GPU queue, fence callback through Hyprland's event loop), not
copying. Direct buffer access would save that GPU time and some of the wait, while taking on explicit sync with
each client and losing what the re-render composes (subsurfaces, popups, the cursor overlay).

Open: zr-host crashed once (SIGSEGV in a thread of NVIDIA's `libnvcuvid`, no zr-host thread in an NVENC call)
right after a panel was resized twice within a second (1047x651 → 1730x997 → 1730x998), each resize
recreating the encoder. First crash on record; not reproduced yet. Core dump of 2026-10-28 21:02.

Direct client-buffer access (skip Hyprland's copy) was a P5 item until 2026-10-28; moved to the polish pass, since
the copy measured above leaves it little to win (see ARCHITECTURE.md, Window capture).

Offscreen/unmapped window control was a P5 item until 2026-10-28; moved to the polish pass with stage 2. Windows
on zr-0 render and are captured without it, and nothing so far has needed more.

**Exit (met 2026-10-28):** measured latency improvement over P1. Physical cursor unaffected by VR input.
A plugin failure leaves the session usable (falls back automatically).
Chromium's frames reach capture ~16 ms sooner (commit request → copy p50 16.32 → 0.05 ms, stage 1; "from frame
pacing" was the plan, and stage 1 is where the measured gain came from). The physical cursor stayed put under VR
input, with one unexplained 15 px jump in ~2700 events. Fallbacks: unloading the plugin mid-session switched
input to uinput with zr-host running on, and swapping plugin builds mid-stream kept the stream going. A plugin
whose hooks fail to install was not tested; it keeps Hyprland's copies and says so in a notification.

## P6 — VR shell & policy
Goal: replace Quickshell's role inside VR, under user control.

- [ ] Shell bridge in `zr-host` (Hyprland IPC, .desktop, notifications, tray, MPRIS, PipeWire,
      UPower, NetworkManager, Omarchy theme)
- [ ] VR UI: launcher, workspace/window switcher, notifications, media, volume, tray, status
  - [x] Window switcher in the hand menu: every offered window, shown ones marked; trigger shows a listed window
        on a panel or takes a shown one off (wire v7 SHOW). Workspaces not grouped yet
  - [x] Launcher in the hand menu (Apps page, right stick scrolls): desktop entries as menus show them, minus apps
        the policy denies by app_id; launched with `uwsm-app`, and the window opens on a panel (wire v8 APPS /
        LAUNCH). Verified on the headset 2026-10-28 with a native app and an Omarchy web app. No icons yet
  - [x] Status line (clock, battery, Wi-Fi, volume, now playing) and Wi-Fi, Bluetooth, Sound pages: zr-host polls
        UPower, NetworkManager, BlueZ, MPRIS (D-Bus) and wpctl once a second, sends changes (wire v9 STATUS) and
        acts on ACTION; `hide_modules` in the policy keeps a module off the headset. One poll of all five ≈ 28 ms
        of a 1 s period (`zr-host probe`, whole run). Verified on the headset 2026-10-29: volume, mute, media
        keys, Bluetooth disconnect. Not yet exercised there: Wi-Fi toggle/connect, Bluetooth connect/power.
        Joining an unsaved network waits for text input in VR
  - [x] Notifications: zr-host monitors the session bus (omarchy-shell stays the daemon) and sends the last 20 as
        the `notifications` status module; the policy's app_id rules drop denied apps' notifications. A toast low
        in view for 6 s per new one, and a Notifications page in the hand menu (dismiss one, clear all). Verified
        against the live bus 2026-10-29 (notify-send arrived with its id and markup stripped; dismiss closed it); toast, list and dismiss verified on the headset the same day
  - [x] Tray: zr-host reads the StatusNotifierItems and their dbusmenu menus once a second (p50 2.0 / p95 3.7 ms
        for two items) as the `tray` status module; a Tray page in the hand menu, one page per item with Open
        (the icon's click) and its menu, submenus indented. Policy app_id rules match the item's Id and its
        process name. Text only; icons with the VR UI polish. Verified on the headset 2026-10-29 (Claude's
        Show App and Open)
  - [x] ~~Bar mirror~~, dropped 2026-10-29: stream zr-0's own Omarchy bar, and the panels it opens, so every bar
        plugin would work in VR unchanged. It did work (omarchy-shell runs a full bar on zr-0; `zr pointer-at`
        opened its panels by layer hit-testing without the cursor; the bar strip streamed at p50 0.9 / p95 2.9 ms
        encode per frame), but a bar laid out for a 3072 px monitor and a mouse can't adapt to VR: scaling the
        strip only shrinks it, its groups stay a monitor apart, and Omarchy draws its panels inside one transparent
        full-monitor layer found only by reading pixels back (17 ms per query). Every bar item gets a native module
        on its backend instead (see ARCHITECTURE, Shell), each one only when needed. The plugin's `zr layers` /
        `zr pointer-at` were removed again; the spike is commit 5f8c452 if it's ever wanted. Kept from it: the host
        pads streams under 128 px to the Quest decoder's minimum (a 38 px bar showed the limit; small windows hit
        it too)
- [ ] Hand menu on the left controller, operated with the right ray (later hands), replacing the console's own
      toggle: View (debug console on/off), Theme (switch and edit panel themes, from `ZrPanelTheme` assets). Theme
      switching ties in with "Omarchy theme → VR UI theme sync" below and P8's environments
  - [x] The menu itself (tap left menu button; an overlay layer that takes the ray from panels behind it) with
        Console on/off and the window switcher, verified on the headset 2026-10-28. Theme still to come
  - Since P6 hands slice 3 (2026-11-06) the wrist hub is this menu, with hands and controllers alike, and the
    overlay menu is gone. Theme there (Settings) only switches between the desktop's theme and zr's own look.
    Still open: picking and editing panel themes from `ZrPanelTheme` assets (noted 2026-11-07)
- [x] `~/.config/zr/policy.toml`: deny rules by app_id/title regex, built-in rules without a file; every other
      window listed, only shown ones streamed (wire v6: WINDOW state closed / listed / shown). Shell-module
      exposure follows with the modules. Denied windows verified 2026-10-28 with a scripted headset against the
      live session: never listed, OPEN refused for listed ones, a title turning denied closed the window and ended
      its stream with no further frame, and the window went back to its workspace
- [x] Omarchy theme → VR UI theme sync: zr-host sends the current theme's palette (`omarchy-theme-color --all`,
      re-read only when the theme's name or colors.toml changes) as the `theme` status module; the hand menu,
      toast and panel frames take their colours from it, and the hand menu's Theme row switches between the
      desktop's theme and zr's own look (kept across runs). Verified on the headset 2026-10-29, including following a
      theme switch on the desktop

Order: policy file → hand menu + window switcher (show listed windows) → launcher → status (clock, battery,
Wi-Fi, Bluetooth), volume, media → (bar mirror test: dropped) → notifications → tray → theme sync. The exit
test moved to the final checks at the end of the roadmap (user's call, 2026-10-29).

Later, with the VR UI polish: the hand menu's main page as a dashboard the user arranges, a futuristic wrist hub.
Modules (status, media, windows, tray, notifications) as tiles dragged into place with the ray, layout kept by
zr-host like panel layouts. The wrist hub now exists (slice 3 below); the rest of this is in its spec's Future
work: tiles arranged by dragging, a laptop tile (CPU, memory, temperature; a new `system` status module), media
artwork, pinning the hub in the world, fingertip typing on the VR keyboard, icons on the Apps page and the tray.

Hands and the wrist hub (the user's call, 2026-11-05): spec in
`docs/wrist-menu-feature/Hands and Wrist Hub — Implementation Spec.md`, look in `wrist hub concept.png`.

- [x] Slice 1: hands in zr: pinch ray, click, drag, right click, scroll, fist grab and Edit on panels; automatic
      switching with controllers (spec H1-H5)
      (2026-11-05/06, on the headset: hand tracking on (Controllers And Hands, frequency LOW, the default), both
      hands drawn (`zr/Hand`), `ZrInput` as the right side's one source for panels and the hand menu, gestures in
      `Hands.cs` with 42 checks in `quest/HandsTests/run.sh`, through `InputModes` as a panel drives it. The hand
      menu opens with the left-palm pinch, takes the pinch ray, and is an underlay so the right hand covers it. H1
      (`./dev.sh targets <label> [px]`, a panel 1.84 m away, where the spec's 24 px at 1 m, 0.86 deg, is 45 px):
      hand 36/40 (90%), distance from the centre p50 16.6 px, p95 26 px; 35/40 (88%) at frequency HIGH, no better
      (back to LOW); one tired run 29/40 (72%); controller 36/40 (90%) at normal speed, 40/40 slow. Revised from
      95% to 85% (spec, the user's call, 2026-11-06): passes. Every run, controller too, lands ~2-15 px right and
      ~3-8 px down of the dot: not the mapping (capture matches Hyprland's geometry, the cursor lands within 1 px
      on zr-0, hairlines drawn where the window gets the pointer sit under the dot, in sync) nor the pinch
      (pressing at the ray from before it closed changed nothing; tried, dropped), so it is how people aim. H2
      (`./dev.sh textfield`, a GTK text view): 65 of 65 clicks left no selection; 2 deliberate drags did. H3: 20
      of 20 drags released, none stuck; 18 lost tracking while held, the release reaching the window 162-173 ms
      after tracking went (p50 166; the headset lets go at 155-157 ms). A first run lost 4 releases to GTK's
      drag-and-drop of selected text, which takes the pointer; the tool now clears the selection. H4: 11 pick-ups
      and 11 put-downs all switched the right side, within 0.5 s as the user saw it, no presses in the window. A
      hand coming off the controller still curled was a fist and grabbed the panel 0.3 s later; a returning fist
      now has to open first. H5 (`./dev.sh multi 6`, Hub, USB): app GPU p50/p95 hands off 6.14/10.21 ms, hands on
      with controllers 6.42/10.72, hands on and used 6.29/9.77; Unity main thread p95 5.51, 5.76, 5.60 ms: within
      0.5 and 1 ms. Two earlier runs read ~4 ms more GPU, hands or not, cause not found: single `multi` runs can
      be that far off. Readings in ARCHITECTURE decisions, Hands)
- [x] Slice 2: watch pose opens the menu above the left wrist, drawn in the scene, poked (W1-W4, H6)
      (2026-11-06, on the headset, decisions in ARCHITECTURE (Wrist menu): W1 every summon 256 ms after the pose began (about a frame on top), p50 = p95, n = 11.
      W2 (`logs/w2-*-20261106-*.log`): 6 min 38 s of laptop typing, hands driving, no summons; 6.5 min of panels
      with the pinch ray (44 grabs, 39 presses), 2 summons, both the user's on purpose: none false. The typing run
      made 10 pinch clicks wherever the ray pointed, outside W2 but a stray click; to look at. W3 (menu Settings ›
      Poke test, `logs/w3*-20261106-*.log`): first run 46/50 (92%), all misses one row off; a press then counted the
      row under the tip 8 mm in, so it now counts the row it touched at the surface; rerun 48/50 (96%), passes. No
      double presses (fastest press 379 ms after the last, a new row), the menu moved 0.0 mm under the finger on
      all 104. The rerun's two misses were the only presses that slid between rows, and the touched row was the
      wrong one in one: the old rule would have scored 49; neither rule shown better. W4: every action reached from
      the wrist; Theme and Console had been cut off the main page's 10 rows, now under Settings with Link and
      Environment. The menu stuck to the user while the right hand covered the left: logged in the rerun, the left
      hand lost twice for ~0.1 s, both while the menu was held for the tip anyway. The wrist device
      came forward from slice 3: art/wrist-device/device.py after the user's Tripo design, 3.8k triangles, four
      flat materials, `ZrWristDevice` on the tracked wrist, placed by the user's eye. No pointer dot on the menu
      with a hand. H6: the user read every row on every page; `logs/look-20261106-131730/` kept, the Hub's core
      effects and motes drawing over the menu judged no problem by the user.)
- [x] Slice 3: the hub look: band, icon ring, tiles; replaces the overlay hand menu (W5-W6)
      (2026-11-06, done at the user's call: "everything looks good". Built and tried on the headset, decisions in ARCHITECTURE (Wrist menu, Hub look):
      the palm pose for the watch pose, the device turned to the inside of the wrist, the hub placed where the user
      held a fingertip and set in VR (Settings › Hub), list, icon ring, clock, status and media tiles, toast, the
      card, funnel and dust shaders, the theme's colours; the orbits, motes and globe dropped. The user on the
      look: "it looks great now!" W5 (`./dev.sh hub-ab`: `multi 6` while the open hub is drawn and hidden by turns,
      5 s each, the user holding it still; `logs/multi-20261106-221814/`, all A/B seconds at 525 MHz): app GPU
      p50/p95 shown 6.05/6.17 ms, hidden 5.37/5.53, so +0.63 ms p95, passes; draws +27 (58-60 against 31-33),
      passes; triangles +3.9k (about 47-49k against 43-45k), within the spec's 20k, after the dust went from a
      world lattice of 12,000 specks (24k triangles) to 1,500 living in the funnel. Stale frames: 1.7 a second shown,
      0.8 hidden (max 4 in a second), so not none, and not none without the hub either: missed, baseline included.
      No stall on opening: the first opening had frozen 0.6 s (`logs/multi-20261106-220046/`, 56 stale frames), the
      hub is now drawn once at the start. The first run's open/closed split read +0.93 ms, but across views and
      GPU clocks (441-525 MHz), so not a measure. Seen in passing: looking straight down into the Hub's core the app
      runs 77 fps, 10.7 ms GPU, with nothing streamed (`logs/look-20261106-221539/`), for P8. W6: the user's call
      on the final look in the headset, "everything looks good"; the side by side kept is
      `logs/look-20261106-205626/`, from before the dust in the funnel and the dropped orbits, motes and globe, as
      no capture of the final look was taken. The stale frames go on as a known miss, the user's call, to be
      looked at with the baseline's. Hands tests 69 pass.)

**Exit (deferred to the final checks, below):** a full session works without taking the headset off to use the
desktop shell. Denied windows never leave the host (verified).

## P7 — Wireless
- [x] Link security: every connection paired (key pushed over USB, `dev.sh pair`) and AES-256-GCM encrypted;
      zr-host listens on all interfaces (proto/wire.md, Security). Streaming over Wi-Fi works, 2026-10-29
- [x] Measure TCP over Wi-Fi against USB (presented → decoded p50/p95, `logs/stream-*.log`) before building
      anything bigger; UDP/FEC only if TCP misses the +15 ms
      (2026-11-05, editor closed for the USB/Wi-Fi pairs, `logs/p7-*`. Video, p95 presented → decoded, median of
      5 s reports: one window USB 12.0 ms, Wi-Fi 14.9 ms; six windows USB 25.9-32.8 ms, Wi-Fi 24.4-28.6 ms. Input:
      new `typed -> decoded` in zr-host's reports (wire v13: TEXT/KEY carry their send time in host time; the
      first frame presented after the injection is the response, so an idle terminal as the target), the user
      typing ~80 presses each: USB p50 16.3 / p95 22.9 ms, Wi-Fi without a lock 35.2 / 70.0 ms, Wi-Fi with the
      headset's low-latency Wi-Fi lock 20.1 / 28.4 ms. The display's next refresh (up to 11 ms) comes on top of
      both. The lock was missing: the Quest's radio slept between packets (pings 51 ms avg, 328 max; 3.8 / 7.8 with
      it). Alternated six-window runs (`logs/p7-ab.txt`) show it costs no throughput; the Wi-Fi itself varies
      run to run (one unlocked run's worst report 188 ms). `./dev.sh wifilock on|off` switches it for tests)
- [ ] ~~UDP transport, FEC~~ not needed (TCP within +15 ms, above); adaptive bitrate per window, jitter buffer
      tuning only if the link monitor shows a need
- Findings 2026-10-29: the laptop's Intel card can't host an AP on 5 GHz ("No IR"), so no concurrent hotspot.
  The user's own Cloudflare WARP routes and firewalls the home network: `./dev.sh warp off` for Wi-Fi sessions,
  `on` after. Bare link laptop ↔ Quest via the router: ping p50 3.5 / p95 8.2 / p99 10.8 ms. ufw allows TCP 7600
  from the Quest (192.168.50.78) only
- [x] Wi-Fi setup guidance (dedicated 5 GHz / 6 GHz, laptop hotspot option), link monitor in VR
      (2026-11-05: `docs/WIFI.md`; no hotspot on this card, above. The hand menu's Link row and page (`ZrLink`,
      Stream.kt `Link`): transport, band, signal, rate, ping and windows' latency p50/p95 over 3 s, and what to try;
      a toast when windows p95 > 55 ms or ping p95 > 30 ms for 3 s, at most once a minute. Seen on the headset)
- [x] Regression, found 2026-10-30 over USB (`logs/multi-20261030-005045/`): 6 test windows (60 fps sources) send a
      flat ~38 fps each, presented → sent p95 ~20 ms, where P4 measured ~58 fps. Independent of the headset's load.
      Not located: candidates are the P7 encryption, or the Unity editor, Blender and Brave sharing the laptop GPU
      (58% util, NVENC 49%). Find it before the Wi-Fi vs USB measurement, which it would skew
      (2026-11-05: zr-host's reports now split presented → sent into captured, encode, lock and encrypt + write.
      Encryption + write is 0.1 ms p95: not it. The idle Unity editor takes ~37% of the GPU's SM; with it open,
      6 windows ran 46-52 fps, captured p95 9.2-9.8 ms; closed, 54-57 fps, captured 6.7-6.9 ms, sent p95 12-14 ms.
      The rest of the gap to P4 (~4 ms p95, also in capture and encode) is the desktop's own GPU load (Hyprland,
      quickshell 15-30% SM), not matched to P4's; profiling NVENC across six sessions goes to the polish pass.
      `./dev.sh multi` now warns when the editor or Blender shares the GPU)

**Exit (met 2026-11-05):** P2/P3 latency targets within +15 ms over Wi-Fi. No visible artifacts at normal motion.
Over Wi-Fi: video p95 +2.9 ms for one window, on par for six; typing → response p95 28.4 ms against 22.9 ms over
USB (with the headset's Wi-Fi lock, above). The user, on the headset over Wi-Fi: a 60 fps test pattern and a
terminal, head moving, panels moved and scrolled: no artifacts, smooth. P7 done 2026-11-05.

## P8 — Environments & content pipeline
- [x] Install Blender (repo) + blender-mcp; install a Unity MCP server (pick one at that time). Blender 5.2.1 with
      Blender Lab's MCP; Unity's `unity mcp` (ARCHITECTURE decisions, Content tools). Both answer, 2026-10-30
- [x] Quest 2 performance budget doc (draw calls, tris, baked lighting, texture memory): `docs/QUEST-BUDGET.md`,
      measured with `./dev.sh budget` at 90 Hz with 6 panels, 2026-10-30. App GPU ≤ 6.5 ms: ≤ 300 draws, ≤ 200k
      tris, baked into Unlit/Simple Lit (URP Lit +3.2 ms over the view). Texture memory not stress-tested yet
- [x] Environment/theme system (swappable scenes, skyboxes, passthrough mode), 2026-10-30. `ZrEnvironment` loads one
      additive scene at a time (its skybox, ambient and lightmaps with it) or shows passthrough as an underlay;
      picked on the hand menu, kept by zr-host (`environment` status module). First environment: Void, a gradient
      sky and fading floor grid in the VR UI theme's colours. The app now runs at 90 Hz. Quest 2 controller models
      (Meta's `OVRControllerPrefab`) are on the rig. Measured with 6 panels at 90 Hz, after the panels connected:
      Void 90 fps, ~1 stale frame per 10 s, app GPU p50 2.09 / p95 2.35 ms (`logs/multi-20261030-014942/`);
      Passthrough 90 fps, app GPU p50 1.29 / p95 1.63 ms, one 1 s gap where the app submitted no frames (system
      side, GPU at 37%; `logs/multi-20261030-015159/`)
- [ ] A second themed environment for the exit test, made in Blender (baked lighting, docs/QUEST-BUDGET.md): the Hub,
      a TRON-style command deck (`art/hub/`, Git LFS). First version 2026-10-30: deck, glass ring floor, inlays and
      tower modelled in Blender, lighting baked in Cycles with the strips' glow added to the textures (no bloom on
      the Quest), `zr/BakedGloss` for fresnel sky reflections; the user's reference panorama as the sky, its painted
      floor faded out. ~1.9k triangles, 5 meshes; 90 fps, app GPU 1.86 ms with one panel. Final version
      2026-10-30: our own sky, an 8K Cycles panorama from the summit (`Panorama` scene in `hub.blend`: city with
      glowing outlines, megastructures and beams, mountains, clouds, dusk sky; a 2048 cubemap on the Quest, also
      what `zr/BakedGloss` reflects); consoles with a sloped desk and glowing edge strips, re-baked; three
      holographic displays (`zr/Holo`, procedural bars and scan line, additive) and drifting motes (`zr/Spark`,
      ≤160 particles). With one panel: 90 fps, 0 stale, app GPU ~1.7 ms (`logs/multi-20261030-031006/`).
      Second version 2026-11-01, after the user's review: the user's "Neon Spire City" panorama as the sky
      (`HubSkyNeon`; since 2026-11-01 the user's 8K version, its edges' glow lines trimmed and the seam blended, 8192×4096, a 2048 cube on the Quest), and a new hexagonal command
      deck after `art/hub/reference/Neon Horizon Command Deck.png`, generated by `art/hub/platform.py` (build,
      bake, export; Unity side: zr → Import Hub Platform): bevelled obsidian tiles with circuit traces, a
      recessed holo-map centre (`zr/HoloMap`: sweep and pulse), glass rails, six chevron pillars and a panelled
      roof with a ring emblem; strips with soft halos and mirrored in the floor (`zr/Glow`, ARCHITECTURE
      decisions). ~7k triangles in 9 meshes, baked into 4K + 2K + 1K textures. Moving around the deck with the
      sticks (ARCHITECTURE decisions, Moving in environments). In the Hub, no panels: 90 fps, app GPU 2.8-3.0 ms
      (halos and reflections +0.7 ms). The first version's deck and consoles are switched off until new consoles
      are in. Still to do: pillar detail, consoles, the 6-panel measurement.
      Toward the reference's look, 2026-11-01: armour-plated pillars; a baked, parallax-corrected reflection probe
      of the whole deck under the mirrored strips; a world-projected detail tile (`art/hub/detail.py`) that
      bends and smudges reflections; the ceiling after the user's ceiling reference
      (`art/hub/reference/sealing.jpeg`): ribs with lit edges down the ridges and conduits along them, louvred
      light panels, hanging machines with cooling fins and monitors (`zr/HoloScreen`, line-art screens), pipes
      along each slope, steel cables sagging across the louvres into lit junction boxes, and the map recessed in a
      lit well, where the beam starts; rail-post feet with lights, eave vents; the bake at 384 samples into
      float, rolled off above 0.7 instead of clipping; a light beam from the ceiling's map to the floor's
      (`zr/Beam`); the sky graded toward blue dusk with horizon haze (`zr/SkyGrade`, so the 8K panorama gets the
      same grade). Then, at the user's call, no fake glows or fake reflections: halos, mirrored strips and bloom
      are gone; each strip's glow is baked into the textures round it, tight, and the floor reflects only the
      probe, subtle and blurred (ARCHITECTURE decisions). Consoles were built after the user's console
      reference, then dropped at the user's call: the windows are the environment's working surfaces, and
      consoles only took floor. The first version's deck and displays are deleted; the walk area is 6.9 m, just
      inside the rail plinth's step. ~17.7k triangles. Not yet measured
      Real materials, 2026-11-01 (ARCHITECTURE decisions, Surface materials): the user picked from BlenderKit and
      ambientCG candidates; `art/hub/materials.py` downloads the picks (keys in the gitignored `.env`, files in the
      gitignored `art/hub/cache/`), bakes each BlenderKit material in a background Blender and packs seven of them
      into a texture array (`HubSurfaces.png`, 4 x 2 tiles of 1K). The bake keeps each face's kind (floor,
      panels, trim) and UVs in metres; `zr/BakedGloss` repeats the kind's tile at its real size over the baked
      light. In use: Hexagon Floor Tile on the deck, Sci-Fi Panel 15 on pillars and roof, Brushed black metal on
      pipes and cables; the others stay in the array to try. The detail tile's smudges are now ambientCG's
      SurfaceImperfections003 and Fingerprints009. MEASURE
      Toward the reference with look capture, 2026-11-03: the sky turned so the spire is ahead and the sun to the
      right, and the bake lit by it turned the same way; glossy black metal on the floor and gloss panels above
      (ARCHITECTURE decisions, Surface materials); stronger floor reflections; a draft bake (`./dev.sh hub-bake
      draft`, a quarter size at 64 samples, ~3 min) and per-object sizes (a 4K deck matches 8K within 0.001 mean in
      the look views, 12 min against ~20 for the whole bake).
      The core, 2026-11-03 (ARCHITECTURE decisions, Hub centre), after three concept renders and the user's pick
      of a hybrid: the map, its chamfer, the outer light channel and the beam are gone; a round ledge into a well
      of seven machined rings with fourteen lines of light and three floating holograms, a glass orb of layered
      amber circuitry over them; tiles morphing from the ledge's circle to the hexagon; a glass parapet with a lit
      cap, the deck stepping down past it in four lit tiers, the pillars rising from the second; the ceiling's well
      capped with rings of light. The frame, the same day (ARCHITECTURE decisions, Hub frame): leaning monoliths
      that bend into the ceiling's ribs, lit from the deck to the centre, and a ceiling of plain panels in place of
      the armoured pillars, louvres, machines, screens, pipes and cables; the old Hub model, its consoles, holograms,
      beam and map assets deleted. The sky, the same day (ARCHITECTURE decisions, Hub sky): space with a planet
      below lit by a grid of cyan light, the user's pick of two (`art/hub/sky.py`), on the headset at 4K with a
      draft bake for the user to check before the 8K render. After the user's check, the same day: the parapet's
      glass and rail replaced by a honeycomb force field between the pillars (ARCHITECTURE decisions, Hub field);
      the ceiling's well opened onto a wormhole, framed in steps, with conduits and junction boxes lit amber (Hub
      ceiling); pillars and ceiling in the floor's polished black; the floor's relief turned down (its mirror
      waved); the planet a 3D sphere that turns under drifting clouds, meteors burning up in its air and shooting
      stars now and then (`ZrSpace`), and the sky's nebulae in blue and amber (Hub sky). Headset, Hub, no panels:
      90 fps, app GPU 6.8 ms, over the 6.5 ms budget before the panels' 1.8 ms. MISS: to cut before the exit test.
      Then, after the user's second check: the field's energy moved to its edges like the reference's (white-hot
      edges, solid cells there, arcs along them, the middle nearly clear), pillars and ceiling twice as bright,
      reflections fainter (2x specular, not 3x) and blurrier. App GPU 6.9-7.1 ms. The field's random cell flares
      and its edges' vibration on sliders (`_Flares` 0.2, `_Vibration` 0.5, the user's values). The core in motion
      (`ZrCoreMotion`): the rings turning slowly, neighbours opposite ways, and rising and falling 3 cm in a wave
      toward the orb; the holograms turning and floating; the orb drifting 4 cm, its shells and the chip's frames
      turning against each other.
      Full bake the same night (8K deck, 384 samples, 26 min on the GTX 1660 Ti). Render scale back to 0.8 (it
      had been changed to 1.0 by accident, so the 6.8-7.1 ms above were measured at 1.56x the pixels).
      The orb and its platform toward the reference, 2026-11-04 over the user's headset checks (ARCHITECTURE
      decisions, Hub centre): 36 one-piece rings of different widths, flush and stepping up toward the orb, in
      BlenderKit's Black Opaque Glass, unbaked (all reflection), fine turned grooves in their shading so they read as
      more; 16 dotted gold lights, white-hot inside, dots at random in place, size and brightness; the orb's glint on
      them as a gold streak (anisotropic, held under gold so it never clips white); each ring rising and falling as
      a whole with three waves running in toward the orb (per vertex, with small waves round the rings, it read as
      a fluid: the user had it taken out). The orb with a thin gold fresnel, a cool highlight on top, the room
      reflected, its underside lit by the glowing plate, and a flare where it meets the plate (`zr/Halo`).
      Core triangles: rings 39k, lights 12k. The orb's inside the same day: the shells and wire cubes replaced by one
      circuit board on the glass (`art/hub/orb.py`, `zr/Orb`) that faces the viewer and curves round the sphere, its
      far side showing through, pulses running out along it, a glare across the chip; the glass darker inside, its
      gold rim thinner. The bake left as committed (the user: the 8K bake only once the scene is done; the orb is
      unbaked and the baked meshes' UVs are unchanged).
      Parked 2026-11-04 at the user's call, to go on with the roadmap; taken up before the P8 exit test. Parked
      again 2026-11-08 after three core-ab runs (the user: features first, performance once a need shows):
  - [ ] GPU load at render scale 0.8 (the 6.8-7.1 ms MISS above was at 1.0; since then the core's rings draw live
        probe reflections and the orb's board and flares are new, so it needs measuring again). Seen 2026-11-06
        (P6 W5): looking straight down into the core the app runs 77 fps, 10.7 ms app GPU, with nothing streamed
        (`logs/look-20261106-221539/`), so the core is the view to cut for. Measured part by part 2026-11-08
        (`./dev.sh core-ab`, `logs/core-ab-20261108-025558/`, the user looking straight down into the core, nothing
        streamed, all at 525 MHz): all on p50 10.78 / p95 11.16 ms, 82.7 fps. Saved p50 with one part off: the
        rings 3.63 ms, of which their tiled-surface path 3.07 (the grooves 1.03, the glint 0.21, parallax none;
        the rest, ~1.8, is the surface array's two fetches, the derivative tangent frame and the BRDF fit); the
        ring lights 0.67; the orb 0.28; the flares 0.08. With the rings off the view is still 7.15 ms, over the
        6.5 ms budget before any panel. Second run (`logs/core-ab-20261108-031406/`, 525 MHz): all on p50 11.06 ms,
        81 fps. The grooves' profile as a texture saves 0.32 ms (kept, the per-pixel maths removed); the grooves
        still cost 0.84; the ring lights 0.74, all of it their pixels (collapsed to nothing, their triangles cost
        none); the rest of the view: the deck 1.64, the field 1.25, the underside 0.52, the orb 0.26, the sky
        0.25, the inlays 0.16, the motes 0.13, the holograms 0.06; ~2.2 ms left with everything off. The rings'
        tile as constants was NOT measured: the material had it switched off by a look test of mine, so "no plain
        tile" compared like with like (0.00). Third run, with it on (`logs/core-ab-20261108-033727/`): all on p50
        9.29 ms, 90 fps; the plain tile saves 1.17 ms; the rings now 2.09 (grooves 0.60), the deck 1.33, the field
        1.01, the ring lights 0.66, the underside 0.29, the orb 0.28, the rest ~0.2 together. Fixed foveated
        rendering was off (VrApi Fov=0); turned up (`logs/core-ab-20261108-033451/`, all on 9.38 ms) it saves,
        by Meta's `OVRManager.foveatedRenderingLevel`: low 1.16, medium 1.80, high 2.23 ms (Fov=1/2/3, so it
        reaches this app). Unity's XR display reaches the same levels (1/3 → Fov=2, 2/3 and 1 → 3). Its savings
        overlap the parts' (both are pixels), so they don't add. Even at high the view is 7.15 ms, over 6.5
  - [ ] Stale frames at 90 Hz with 6 panels: 0.8 a second with the wrist hub hidden, 1.7 shown, max 4 in a second
        (P6 W5, `logs/multi-20261106-221814/`). The exit's "stable 90 Hz" needs their cause found, the baseline's
        first
  - [x] The 8K render of the space sky (on the headset at 4K until then)
        (2026-11-10, `sky.py space`, 128 samples, a few minutes: the same sky as the 4K at a quarter the pixel
        size, mean difference 0.011 downscaled, only single stars near the zenith differing. Import settings
        unchanged, so the headset's cube stays 2048; it sharpens what that cube is made from, and the next bake's
        sky)
  - [ ] The 6-panel measurement in the Hub at 90 Hz (the P8 exit criterion), with `./dev.sh multi 6`
  - [ ] The fixed foveated rendering level, decided at the end of production (the user, 2026-11-08): off in the
        app until then. It saves 1.16/1.80/2.23 ms in the core view at Meta's low/medium/high (above), but softens
        window text towards the lens edges, so it is judged with windows streamed (`./dev.sh core-ab 120
        foveation` steps through the levels). Until then the GPU work is measured without it
  - [ ] The final full bake, last, once the scene is done (the orb is unbaked and the baked meshes' UVs are
        unchanged since the last bake, so nothing waits on it)
- [x] Look capture, 2026-11-03 (`./dev.sh look`): fixed viewpoints per environment (`Look.txt`) rendered in the editor
      at the Quest's quality level and 3x supersampled (the difference is a shimmer map), on the headset by `ZrLook`
      (the OS screenshot is black for the app; Vulkan needs the MSAA target resolved before readback), and
      path-traced in Blender (`art/hub/look.py`), then measured against the reference (`art/look_sheet.py`).
      First run: editor and headset agree within 0.01 luma on 4 of 5 views. On the floor view they differ by 0.06,
      because the map's sweep is animated and sat elsewhere. That animation also moves the shimmer score about
      ±0.006 between runs.
- [ ] Environment sound, the Hub first (2026-11-01, the user's call: Blade Runner-like, headphones on the Quest,
      generated rather than recorded). `art/hub/audio.py` makes the clips and `ZrHubSound` plays them; ducked while
      the desktop plays media (ARCHITECTURE decisions). In space, 2026-11-03 (the user's call): the city ambience
      became a deep-space hum (open fifths on D, a sub, a faint high shimmer, a long dark reverb), the wind at the
      rails went. 2026-11-04, the sounds placed to match the scene as it now is: the orb's glassy hum (in place of the
      beam's buzz) and a tick each time a pulse leaves its chip, on the pulse's own clock (`ZrCoreMotion`: `_ZrPulse`,
      in place of the map sweep's ping); the core rings' machinery, louder and higher as the waves lift them faster;
      the force field's electric hum, on the field where it is nearest you; the wormhole's rumble overhead. The ships
      went: none are seen, and in space no sound carries to the deck; meteors and shooting stars stay silent for the
      same reason. Heard on the headset by the user, 2026-11-04: all fine except the force field, too quiet, so it
      went from 0.35 at full level within 0.5 m, silent past 4 m, to 0.8 within 1.5 m (the nearest the walk area
      allows) out to 7 m. Its CPU cost not measured. Interaction sounds (hand menu, grabbing panels,
      teleport) wait for the menu's redesign (the user's call, 2026-11-04)
- Findings 2026-10-30: the Quest's floor sits ~4.4 cm above the real one here (both controllers resting ring down:
  model bottoms at -4.3/-4.5 cm); Meta Home shows the same, so it's the system's floor calibration, which zr uses
  as is (floor-level tracking origin, rig at the origin)
- [x] Underlay + hole-punch panel mode so 3D objects can appear in front of panels, 2026-11-04, now the panels'
      default (ARCHITECTURE decisions, Panel layers): the window an underlay, its panel punching a hole in the eye
      buffer (`zr/PanelHole`); additive shaders write no alpha, so glows light a window instead of blacking it out.
      Checked on the headset by the user: controllers in front of panels, text as sharp, no fringe at the edges.
      Cost, 6 panels in the Hub, worn and held still on the same view, steady stretch at 90 fps
      (`logs/multi-20261104-112956/`, `-113230/`): app GPU p50 5.25 / p95 5.30 ms as underlays against
      4.82 / 5.02 ms as overlays, so ~0.4 ms. Overlapping panels still stack by compositionDepth, not distance
- In-scene texture panel path for curvature/effects, also the fallback if overlay layers misbehave: deferred
  2026-11-04 (the user's call) until curved panels or a layer problem need it; nothing does yet, and the layers
  passed the underlay check. Moved to the polish pass. Found when starting it: the app renders with Vulkan only, so
  the planned SurfaceTexture → OES (GLES) path doesn't exist here

**Exit:** 2+ themed environments at stable 90 Hz with 6 panels open.

## P9 — AI layer
- [x] Scene graph API in `zr-host`; `zr-mcp` server (read scene/windows, arrange panels, operate apps)
      (Slice 1, 2026-11-04: zr-host serves the scene on `$XDG_RUNTIME_DIR/zr/scene.sock` (`scene.rs`, JSON lines);
      `zr-mcp` (`mcp/`, MCP over stdio, no SDK) has `list_windows`: id, app_id, on a panel, visible to AI, the
      title only when visible, and the panel's last saved pose. Checked against the live session with two test
      windows.
      Slice 2, 2026-11-04, wire v11: the headset sends VIEW once a second (the head and every panel, pose and size,
      in tracking space); the scene adds each panel's direction from the head (azimuth, negative left; elevation;
      distance). `move_panel` (direction and distance from the head, facing the user; sent as PLACE, answered with
      PLACED so the layout keeps it) and `show_window`. Checked live without the headset: show and hide moved a test
      window off zr-0 and back, and a move was refused while the headset wasn't reporting. On the headset, with
      the user in it: "what's on my left panel?" answered from VIEW (named, since visible to AI; the other panel
      stayed unnamed), panels put side by side and swapped, and each move saved to the layout and restored on the
      next run. `move_panel` also sizes (`width_m`/`height_m`, one keeps the aspect): zr-host resizes the window
      at the headset's 0.625 mm per px; two panels sized to a 32" TV came back as 0.708 x 0.398 m.
      Operating apps, 2026-11-04: `type_text`, `press_keys`, `click`, only in a window on a panel and visible to
      AI, enforced in `scene.rs`; super combos refused (the desktop's shortcuts). Keys per window through
      `input::send_keys`, clicks through zr-hypr or else the uinput pointer, the cursor put back after. Checked on
      the headset into a key-logging kitty the user made visible: "Hej från Claude! Smörgåsbord på Åland, 5€.",
      Return, ctrl+a, shift+Tab, Up and F5 arrived byte for byte with the user's focus and cursor unmoved; clicks at
      the centre and near the top left landed in cells 50,25 and 8,4 of its ~100x50; the same calls on the other,
      not visible, window and super+q were refused. Not yet: pixels.
      Seen once that afternoon: after the app had slept for over an hour while zr-host restarted, the user's first
      AI toggle never reached the host; restarting the app fixed it. Not reproduced over a plain restart (the app
      reset its list and the toggle got through). The app's sends to the host now say whether they went out, and an
      action that couldn't be sent shows on the VR console ("... not sent: no connection to the host"), checked
      with zr-host stopped)
- [x] Per-window AI visibility toggle (default off), enforced host-side, visible indicator in VR
      (2026-11-04, wire v10: WINDOW carries `ai`, the headset's AI message is the only way to change it. Each window
      has its own hand-menu page (On a panel, Visible to AI); a visible window's panel shows a breathing gold
      diamond in its top edge's gap. Checked on the headset by the user: turned on for one window, its title
      reached `zr-mcp` and no other window's did. Pixels will be held to the same flag when AI can see them)
- [ ] Voice input → agent → actions (input layer + `hyprctl` + AT-SPI)
      (2026-11-14: voice to iris is built, the avatar spec's Listening; acting on windows by voice goes through her
      tools, which ask the user first, and isn't tried yet)
- [ ] NPCs: pet and avatar driven by AI intents; local animation and navigation on the headset
      (The design agreed 2026-11-03 is in ARCHITECTURE, Scene graph & AI: Claude plans the next 5-15 s each turn,
      the NPC carries it out with its own autonomous logic in between, snapshots from its eyes and interrupts go
      back to Claude. The orb is Claude's presence until an avatar of its own. Spec, 2026-11-08:
      `docs/companions-feature/Companions — Implementation Spec.md`, with the router and memory; decisions and the
      router probe in ARCHITECTURE)
  - [ ] Slice 1: the pet (a fox, `art/fox-concept.png`; kinds swappable), local only: body, navigation, needs and behaviours, desktop events, state kept (N1-N6)
        (The body, 2026-11-08: the user's Tripo model (`art/pets/foxy.zip`) fixed by `art/pets/fox.py`, rerunnable:
        back legs straightened (splayed ~33° outward), the tail's chamfer strips welded into clean facets (8,116
        of its 9,236 triangles were strips), the small extra tail under the big one cut. 1,732 triangles. Tripo's
        auto-rig dropped: 40 bones, unnamed, legs ending under the feet. Renders by the concept: the user's OK.
        The rig the same day (`fox.py rig`): 25 bones (spine 5, ears 2, legs 3 each, tail 6) named for any kind,
        joints off the side view, the tail's recentred in its cross-sections; automatic weights reach all 868
        vertices; test poses (crouch, look, tail swing, stride) bend without tearing. The clips the same day
        (`fox.py clips`), the spec's twelve, as functions of time baked into fox.blend: idle, walk, trot, sit,
        lie, sleep, look_around, ears_perk, ears_flat, tail_wag, play_bow, stretch. Feet placed by IK and baked
        to plain keys, so they stay planted; locomotion in place, the walk 0.30 m/s and the trot 0.75 m/s at
        speed 1 for ZrPetKind. Bone rolls set so +X bends every bone in the side view, the same for each.
        On the headset the same day: `fox.py export` (uv0 the triangles' barycentrics, uv1 the place along the fox
        and which edges are creases over 20° and which triangles are eyes) and ZrPetImport (zr -> Import Pet
        Fox): zr/Fox draws it unlit and additive in two passes (an aura grown along the smooth normals, then the
        body: facets, crease lines and nodes, rim, eyes), no textures, no bloom. In the Hub on the deck by the
        `deck` viewpoint (Look.txt `fox`), showing its clips in turn (ZrPet, a playable graph with crossfades;
        ZrPetKind holds the clips by name). The look against the concept: the user's call on the headset; the user
        narrowed it to 0.81 and tuned the shader there (fox.py WIDTH, the shader's defaults). The import had no
        avatar until the next step, so that build showed the rest pose only, no clips.
        Behaviour, step 1 of 3, the same day: ZrPetMind (needs, utility scores with a margin; rest, follow, watch,
        greet, explore, play, sleep; `quest/CompanionTests/run.sh`, 26 checks) and ZrPet (a NavMesh built at
        runtime over the walk area's ring, the core's ledge left out; walk or trot matched to its speed; sit, lie,
        sleep; tail and ears on masked layers; look-at; the reflexes out of the line to the working panel and off
        the feet, each episode logged for N2). Seen running in the editor's play mode; on the headset next.
        Animation redone the same day, after the user found the hand-made clips rigid, the transitions worse and
        the moves left and right bad: the AI4Animation dog capture retargeted (`art/pets/mocap.py`, `fox.py mocap`;
        41 min of takes surveyed, eleven clips cut: idle, walk 0.41 m/s, trot 0.85 m/s, sit, lie and the six moves
        between them), and on the headset postures through those clips, inertialized switches, self-steering,
        curving and leaning into turns, spring tail and ears (ARCHITECTURE decisions, Pet animation). Seen in the
        editor's play mode (follow, settle facing the user, sit down, stand up before walking); the look on the
        headset is the user's call.
        On the headset the user saw jitter and snapping, and the pet erratic once at their feet. Measured: the
        capture is clean (held poses within 0.7 mm of their own smoothing); the snaps were the retarget's. The tail
        floor fix switched bone by bone (to 210,000 deg/s^2), now a continuous blend from carried to laid on the
        floor (~11,000), and the solved poses are smoothed over time (a 1-frame Gaussian), which halved the legs';
        the front paws now flick less sharply than the dog's own. Import keeps every key; switches ease without
        overshoot. Erratic by the user: its spot moved with their head's yaw and their leaning; now it stays put
        1.8 m from them and out of the front 35 degrees of their smoothed facing, the reflexes pick their target
        once, and every move is logged with its reason.
        Then the user found the fox still settling by where they looked (behind them, at times), and gliding round
        in turns. Its spot is now picked at random round the user, on its side of them, and kept until they move
        away from it; in the editor, 60 s of the user turning their head ±70 degrees and leaning in moved it not
        once. Turning: at the captured dog's rate (90-120 deg/s), easing in and out, the head leading; its paws
        planted (two-bone IK) and stepping when the body has turned or moved too far over them, in place of a walk
        cycle played on the spot. In an editor scenario of turns and walks, paws on the floor slid 16-23 cm/s at
        the front (52-53 without planting) and 9-10 at the back (14-15). The Animator now animates the fox unseen
        too: it skipped an unseen fox's bones, so the layers on top piled up and snapped back (or flew apart) when
        it came into view, likely some of the snapping seen before.
        The user then saw the sitting fox's front paws in the air and its body gliding back as it sat, its head
        looking back and forth walking away and up and down lying, its gaze 20 degrees to their left, and the outer
        hind leg snapping in turns. Measured in the clips: sitting, the front toes 5.5 cm up (lying 9 cm), and the
        sit 5.4 cm back from where sit_down ends (each clip was anchored where the dog's hind paws were at its start,
        and the dog shuffled them); the head was the dog's looking at its handler (walking, up to 119 degrees round;
        sitting 34 round and 48 up). Now each settling clip follows the hind paws, planted paws are put on the floor
        and pulled into reach along it (sitting 1-2 cm, lying 3-6 mm, sit_down ending 3 mm from sit), and the head is
        held ahead and nearly level, the look-at measured from the head's own gaze (on the user within 0.5 degrees
        round and 2 up or down). The snap: steps put a nearly straight leg past its reach, then back; legs now reach
        softly up to 98% (a turning follow's worst leg spike 45,000 deg/s^2, from 130,000; the clip alone 32,000).
        Paws are held in every posture, so differences between one clip's paws and the next's step instead of
        sliding (front paws sliding while the body is still: 9-11 cm/s, from 21-36).
        The user then saw the fox bend too little in turns (a dog's or cat's spine bends nearly 90 degrees), a front
        paw twitching while sitting with both front paws in the air and the rump under the floor, and paws less alive
        than the legs: the rig had no toe bone (nor has the capture), the paw one bone from wrist or hock to the toes'
        tip. Now 29 bones (the spec's limit raised from 25): a toe bone per paw, the toes lying flat while down and
        tilting with the dog's paw otherwise; the legs solved in the bake (Blender's IK put a sitting fox's knee in
        the floor), the knee forward and swinging out where it would go through the floor, eased over each clip, and
        a tightly folded leg leaning the way a folded leg goes; the body lowered up to 2 cm where a planted paw
        can't reach and the tail kept off the floor; on the headset the IK swings a leg about its hinge before the
        rest (from-to alone spun a thigh over the top sitting down from a walk) and keeps the clip's thigh folded
        tight. Measured: the bend in turns p50 44, p95 71, max 73 degrees (was capped at 25); the clips' lowest
        point sitting 2.8 mm under the floor (hind toes 45 mm, tail 114 mm before), lying 10, in transitions 12-29;
        biggest per-frame leg bone turn in the transitions 18-31 degrees (one, sit_to_lie's right hind knee
        arcing over the hip as the leg opens, 70), walk 26 and trot 23 as before. In an editor run of sits, walks
        and turns, the sitting toes at standing height (the right hind 6 mm lower) and still to 20-45 mm/s p95;
        the leg bones' worst acceleration 62,000 deg/s^2 (a sit_down from a walk flipped a thigh: 506,000).
        The user is not happy with the fox, model or animation, but parked it there (2026-11-08) to move on.
        Step 2 (2026-11-08): wire v14, COMPANION and COMPANION_EVENT on the window list, with PING there for host
        time; zr-host keeps the pet's state and the event log in `companions.db` (SQLite), turns window, notification,
        media, theme and environment changes into desktop events (app_id only, never a title or body), and logs each
        reaction with its latency; the headset keeps its own copy (`pet.json`), the newer winning, and saves every 5 s
        and on each behaviour change once it has heard the host's (or after 10 s without one). Investigate: toward a
        new window's panel or the toast's spot, a few steps or only turning; an ear when it can't. The sleep fix: a
        tired pet kept following (sleep 0.9 never beat follow 0.8 by the margin) and could settle at its spot still
        following (follow ended within 1.3 m, the spot up to 1.4); now tired sleep scores 0.92 and follow ends at
        1.6 m. Tests: 41 for the mind, 3 for the host's store and events. In the editor (no host): a notification to
        investigating in one think, 0.6 m toward the toast's spot, then back; after a restart needs and behaviour back
        as saved. `./dev.sh pet-react` measures N3 on the headset. Still to measure there: N3, N4 (app and host
        restart), N6 (host stopped 10 minutes).
        Step 3 (2026-11-08): gestures, sounds, the Void. A hand held out low toward it calls it over (Come: to 0.75 m
        from the user toward the hand, a sniff and a chirp, then it rests there); a fingertip stroking along its back
        holds it (Petted: it sits, looks up, ears back, purrs, affection up fast; the feet rule waits meanwhile, since
        the user leans over it); the right ray on it with a pinch is a poke (+0.25 play). Play gives way to a call and
        a stroke. Four soft generated cues (`art/pets/sounds.py`: chirp, query, content, sigh) from its head, one per
        3 s at most, none while a panel is worked or media plays (`ZrDesktop.MediaPlaying`, shared with the Hub's
        sound). The Void has the fox too, on a walk area of its own (3.5 m, `ZrWalkArea.user` off). Tests: 60 for the
        mind. In the editor's play mode, gestures faked: a call from 2.2 m to Come in one think, trotting to 0.83 m,
        then rest; a stroke to Petted, affection 0.50 to 0.85 in 5 s; a poke into Play; a call mid-play to Come, after
        a fix (it walked on along play's path, its old spot still near). On the headset, seated (eyes 1.0-1.1 m up),
        from a log of each hand's measures: poke and stroke worked as first guessed (the stroke allowed 5 cm under
        the back's line, a finger in the fur measuring 4); the call never did, the arm reaching 0.2-0.35 m out
        against 0.42, so it's now 0.5 m down and 0.2 out (a resting hand was up to 0.5 down), sent once per hold,
        and from any distance. Then 9 calls in 90 s, each not cut short by a greeting or a stroke coming over with
        its query and chirping on arriving. Standing calls still to try. N1 and N2 tooling: `./dev.sh pet-ab` (the pet drawn and hidden by turns: app GPU per
        GPU clock, main thread p95, draws, triangles) and `./dev.sh pet-way` (the pet's episodes over minutes of
        work: in the line, by the feet, inside the ledge). Still to measure on the headset: N1-N4, N6.)
  - [ ] Slice 2: router (local embeddings) and small LLM (qwen3.5 via Ollama) between Claude's turns (R1-R4)
        (Built 2026-11-08, not yet on the headset. zr-host routes every desktop event and what the headset perceives
        (a call, a stroke, a poke, a look of a second, the user back; COMPANION_EVENT `perceived`) through `router.rs`:
        `nomic-embed-text` on what happened, nearest labelled examples (mean of the best two per route), one route up
        under a margin fitted by leaving each example out; Ollama down or over 250 ms, the fixed table. Each event is
        logged with its route, scores and text (`companions.db` v2, which also holds the examples, each with who added
        it); one routed `ignore` doesn't reach the headset. The state line was dropped from what is matched: on the
        seeds, left out in turn, whole sentences routed 12/40 right, the event alone 25/42 (ARCHITECTURE decisions,
        Companion router); the 37 state-free seeds now 28/37 (7 misses up, 2 down), the misses app names it can't
        place until labelled. `small.rs`: qwen3.5:0.8b, think off, a per-event JSON schema of the five intents, one call
        at a time, coalesced, dropped after 1.5 s; its intent to the headset (COMPANION `intent`), which carries out
        that one step (ZrPetMind Intent: takes over from what scores below Come, any gesture cuts it; ZrPet `Act`) and
        reports done, cut, expired or refused. Events routed `claude` are logged only, until slice 3. Tests: 68 host
        (router, schema, store), 76 for the mind (11 new on intents). Checked on the laptop without streams: a test
        window like a game's routed `small` in 51 ms and the LLM answered `ears_perk` in 640 ms; its closing went
        `ignore`, notifications from `claude` and an unknown app `claude`. `route-bench 60`, no streams: router p50 12.5
        ms, p95 32.8; LLM 29/29 valid, p50 545 ms, p95 618. In the editor's play mode, intents injected: go to the user,
        a play bow and play for 4 s done, a look at the rail done at its time, an unknown one refused. The LLM's
        choices are valid but bland (mostly a look at the user; a play bow at music or a game). `./dev.sh router-ab` on the
        headset the same night (`logs/router-ab-20261108-233924`; the Unity editor open), the bench routing every 250 ms
        and asking the LLM every 2 s (busy 43% of the time, far above real events): R1 router p50 23.0 ms, p95 56.6
        (max 137), a pass; R3 55/55 valid, p50 869 ms, p95 1004, a pass; R4 the streams 58-59 fps off and 51-55 on,
        10.1% lost (worst window 11.2%), a miss against 5%; the headset 86-90 fps either way, its one drop (35 fps for 5
        s) in a load-off turn. The embeddings were then tried on the CPU (24 ms there with nothing else running; the LLM
        on the CPU took 2.2 s, so it stays on the GPU) and run again with the editor closed
        (`logs/router-ab-20261108-235327`): R1 p50 55.3 ms, p95 160 (max 277), a miss, so they went back to the GPU; R3
        55/55 valid, p95 1001 ms; R4 the streams 59.3-59.7 fps off and 53.9-55.5 on, 8.1% lost (worst 9.2%), still a
        miss and now nearly all the LLM's (the router's share of the first run's 10% was small, the editor's unknown);
        the headset 89.7-90 fps either way, again one hitch of a second (53 fps), this time in a load-on turn, nothing
        logged by it. At the bench's rate the LLM is busy 43% of the time, so each call costs the streams about a fifth
        of their frames while it runs (~0.9 s), roughly 60 to 49 fps. R4 accepted as it stands (the user's call,
        2026-11-09): real events reach the LLM a few times an hour, not every 2 s, so the average cost is well under
        1%, but each call is still a dip on every panel; left open in the polish pass.
        0.8b against 2b, 2026-11-10, laptop only, nothing streamed (`zr-host route-bench 120`): 0.8b R1 p95 35 ms, R3
        58/58 valid, p50 532 / p95 601 ms; 2b R1 p95 65 ms (max 1049: the router waits behind the bigger model on the
        GPU), R3 56/56 valid, p50 938 / p95 1028 ms. Their choices on the bench's texts (54 of 58 `ears_perk` from 0.8b)
        say little: the bench takes the logged texts, and none logged so far is one the router sends `small` (they're
        the gestures, routed `local`, and notifications). Asked instead the seed's eleven `small` events in three pet
        states each, the request zr-host sends: 0.8b `look_at user` 14 of 33 and the rest scattered, often unfitting (a
        game window opening: `look_at rail`; resting, a theme change: `behave sleep`); 2b coherent, a game window
        `look_at`/`go_to event` 9 of 9, music `play` whenever awake, `look_at user` 15 of 33, mostly when asleep. So 2b
        is the better pet, at about 1.7x the latency. With `multi 6` on the headset the same day (`./dev.sh
        router-ab 240`): 0.8b (`logs/router-ab-20261110-125240`) R1 p95 54.7 ms, R3 55/55, p95 948 ms, R4 13.5% lost
        (worst window 14.6%); 2b, twice, the second with the app restarted fresh (`logs/router-ab-20261110-131036`):
        no stream at all, every NVENC session refused (`nvEncOpenEncodeSessionEx` NVENCSTATUS 2, ~160 times per
        window, sessions max 0), GPU memory up to 5722 of 6144 MiB (multi logs it since). 2b with six test windows and
        six `zr-host capture` encoders fits (5.5 GB), so it's the stream path's extra memory on top that doesn't; with
        0.8b it streams. Its R3 there, the LLM alone on the GPU: 55/55, p95 1436 ms, 2 over 1.5 s. So 0.8b stays: 2b
        doesn't fit on this 6 GB GPU beside six streams. The headset ran 84-87 fps with many stale frames in all three
        runs, load on or off and even with nothing streamed (2b: 728 stale in 89 s; 106 on 2026-11-08), so something
        else costs frames since 2026-11-08; not found yet. Not the 8K sky (its cube 2048 a face where the 4K gave 1024):
        `./dev.sh core-ab 150 sky` (`logs/core-ab-20261110-132424`, the user looking at the horizon, nothing streamed,
        441 MHz) all on 5.65 ms app GPU at 90 fps, the cube one mip down (the 1024 faces' sampling) saves 0.00 ms, no
        sky 0.45. In the 2b runs the six windows reconnected every ~2.4 s, a new decoder each time, which may be their
        stale frames; the 0.8b run's 86.7 fps with six streams, against 90 on 2026-11-08, is unexplained. Still to
        measure: R2 after labelling 100+
        real events (`./dev.sh route-label`, then `route-eval`). R2's labels are Claude's since 2026-11-10 (the user's
        call; the spec had the user's): `zr-host route-label n --by claude`, each example logged with who added it, and
        `claude` given only to what Claude should hear of. Both tools now go by the event, not its text: the router
        reads what happened without the state line, so one event in many states was asked again and again and counted
        many times toward the 100 (and route-eval embedded unseen texts with their state line, unlike the live
        router). The first 24 events labelled that day (the 67 "texts" were these in their states); 100 distinct
        events wait on use. The router's live misses among them: an antigravity window and notifications from
        omarchy-action and zr-pet-test routed `claude` (margins 0.009-0.017), labelled `local`. route-eval on them the
        same day (it now lists its misses): 19/24 events right (79%, 93/112 occurrences), all 5 misses up, so a miss
        against 90% on far fewer than 100 events. The misses, all labelled `local`: an antigravity window on a panel and
        an omarchy-action notification to `claude` (margins 0.009, 0.011: nearer the claude/herdr seeds than the
        ordinary apps'), a zr-pet-test notification to `small` (escalated, margin 0.001), the desktop window
        zr-test-steam to `small` ("steam" by the game seeds; my label a close call), and "the user came back" to `small`:
        left out, its only example is its own seed, so nothing like it is left (live it routes `local`).
        2026-11-11, everything in the log labelled: 39 distinct events, route-eval 34/39 right (87%; 237/303
        occurrences), 4 of the 5 misses up (80%); a miss against 90% only on these few, the 100 wait on use.
        The intents on the headset, 2026-11-10, with the user in the Hub (`logs/intents-20261110-*`): each kind of
        `small` event but a theme change (that would change the user's desktop) went through to the pet. Music started
        (a silent mpv) `small` in 32 ms, `emote ears_perk` in 736 ms, done; music ended `ignore`; a game window
        (`steam_app_zrtest`) opened on a panel `small` in 52 ms, `emote play_bow` in 649 ms, done; moved to the Void
        `small`, `ears_perk`, done. Moved to the Hub, the intent expired: arriving puts the pet into a greeting, which
        an intent doesn't take over from, and the greeting never ended, the user on the core's platform (the Hub's
        centre, where the room's centre puts them) out of the pet's reach: it circled the ledge after a spot by the
        user's other side that swung with each turn of the head. Fixed three ways: the user arrives on the deck, 5.2 m
        from the centre facing out, when where they stand is inside the core (ZrLocomotion); with the user off the deck
        the pet goes to the deck's edge nearest them, fixed for the approach, for a greeting, a call and `go_to user`
        (ZrPet); and the wrist hub, loose in the world in hand mode, now lives in the rig's tracking space, since moving
        the user left it 5.2 m behind with the poke that chose the Hub never released, the tip behind its button,
        holding the hub there for a minute (ZrHandMenu). After them, on the headset: arriving on the deck, the greeting
        ends by the user and the Hub's intent is done; the hub stays on the wrist through the switch. The user: all
        as intended. The choices stay bland (all four emotes), as 0.8b's do)
  - [x] Slice 3: Claude in the loop through herdr: interrupts, digests, plans, the orb's presence (C1-C4)
    - [x] The bridge (2026-11-10, host/src/herdr.rs): the session `iris` (Claude's name for itself, the user's call)
      read every 2 s as the `claude` status module; claude-routed events interrupt it, one line each, at most one a
      minute and only while it is idle or done, otherwise left to the digest (overtaken, expired after 5 min,
      refused), noted on the event. Its home is `iris/`: CLAUDE.md (who it is, what reaches it, never acting on
      windows because of an interrupt). zr-mcp reaches it from the repo's local-scope server (Claude Code keys that by
      the git root, which iris is under); its own .mcp.json duplicated it, and went. C1 live, `notify-send -a claude` with zr-host
      streaming: routed in 67 ms, interrupt sent at 368 ms, iris working at 583 ms (≤2 s). Sent ~3 s into a 33 s
      turn, the interrupt waited until the turn ended. Blocked is held by the unit tests only (5 tests with a fake
      agent). One interrupt costs iris about $0.06-0.18 (Opus, high effort): interrupts stay rare by design
    - [x] zr-mcp `companion_state`, `companion_events`, `route_label` (2026-11-10, scene.rs). The pet's place from
      the head as panels', from its tracking-space position on the state message (`tracking`). Labels from AI are
      `added_by` claude. The router now compares the file's examples row by row, not by id: a relabel deletes the
      earlier example and SQLite gives the new row its id, which a router reading new ids missed until restart.
      Live through zr-mcp: the fox 1.1 m behind the user on the left; a relabel refits from the next event
    - [x] zr-mcp `companion_persona` (2026-11-10): `text`, the small LLM's character (≤ 800 chars; what it can do
      is appended, fixed, since the schema holds it to that), and `rates`, each need's slow drift scaled 0.5-2×
      (tiring, growing curious, getting lonely, growing playful); what the user does to the pet keeps its own rates.
      No behaviour weights, against the spec: the scores are ordered against each other (the margin, intents, what
      the user started), and a weight could break that. Saved on the pet's row, logged with who set it, sent on
      HELLO with the state and as `persona` on change. Live: set and refused out of bounds through zr-mcp; the
      headset applied it from the state on connect. The `persona` message on the headset is untested live (it had
      gone to sleep); the C# test covers the scales (80 pass)
    - [x] zr-mcp `companion_look` (2026-11-10): a 512x288 JPEG
      from the fox's head along its gaze (ZrPetEyes, on ZrLook's render), base64 in 3800-character parts on COMPANION_EVENT (the first try's 40k parts broke the host's 4096-byte limit
      on messages from the headset, which dropped the window list), at
      most 5 s; logged as a look, never the picture. Privacy by allowlist: the environment scene's renderers as it
      loaded, less the fox, and the panels' holes (black); never the layer canvases' layer. Window content is
      compositor layers no Unity camera draws. Without a headset: "no headset connected". On the headset: 23.6 KB
      in 102 ms, the Hub's pillar and the stars from the fox's head; no panel was in view, so the holes are still to
      be seen in one (C3's canary run). The `persona` message checked too: the scales reached the fox in under 2 s
    - [x] `companion_plan` carried out on the headset (C2). Built 2026-11-10 (plan.rs, ZrPet.Plan): up to 5 steps,
      the small LLM's intents plus a window's panel as a target, run in turn, over after 2-15 s; a step refused or not
      finished aborts the plan at that step, a gesture cuts it, a newer plan replaces it; the small LLM's intents are
      refused while one runs. On the headset: a 4-step plan (look at the user, play bow, to the rail, wait) done in
      order; starts p50 11.3 ms, p95 13.5 ms over 10 (C2: ≤ 1 s). Outcomes are noted on the plan's event; "in the
      next digest" seen 2026-11-10 (plan 4371, expired at step 0, in the digest two minutes on). Also seen: a cut (stroked mid-look, the plan cut 56 ms
      later and the fox petted), an abort (the window's panel taken off during a wait: aborted at step 1) and an
      expiry. Fixed on the way: a frame of the mind's own pick between two steps, and a step counted done while the
      fox was still greeting (an intent's time now runs only while it is at it)
    - [x] Digests every 10 min, `digest_minutes` in companions.toml (C4). Built 2026-11-10 (digest.rs, the herdr
      bridge): while something happened beyond the pet's own behaviour, the routes and escalations, what happened (by
      kind and app), what was meant for Claude and how it reached it, the small LLM's intents, Claude's plans, looks
      and persona changes with their outcomes, the pet's time per behaviour and its needs now, what failed; event ids
      throughout. One prompt a tick, an interrupt first; waits while iris works, never goes while it's blocked, a newer
      one replaces one waiting. Each sent is logged (`host`/`digest`), so the next starts where it ended and the
      interval holds across a restart (seen: 2 min 2 s apart with a restart between). Size: the first, 424
      characters as iris got it, about 185 tokens of its context, 2.3 characters a token; capped at 4000 characters
      (2k tokens at 2 a token), each list at 8. Blocked is unit-tested only. The user, 2026-11-11, after a day of them:
      "digests are fine"
    - [x] The orb shows iris's state. Built 2026-11-10: the `claude` module carries iris's state, or `looking` and
      at what (`user` for `list_windows`, `pet` for `companion_state` and `companion_look`) for 4 s after a read
      (companion.rs `looked_at`, published at once); ZrOrbPresence eases the orb from it: asleep (no session) as
      approved in P8, awake the board brighter, working its pulses four times as fast too (the Hub's tick with them),
      looking a soft gold cone toward the user's chest or the pet's head (`zr/OrbBeam`, light gathered along each
      view ray, inside faces only, drawn only while looking). Seen on the headset: every state in the log (a read to
      the headset's `looking` 1.2 s, the zr-mcp start included), and the cone toward the pet from the side. 2026-11-11:
      the cone head-on (the third shading; the first two showed nothing there) costs 0.74 ms of app GPU, 8.03 to 8.77
      ms at 525 MHz, the same over two 12 s turns at the same view; 90 fps held. The user saw it head-on, toward the
      fox and working on a cued rerun: "it looks good"
    - [x] Privacy canary (C3), 2026-11-11: a kitty (`zr-canary`, never visible to AI) whose title and contents
      carried a unique string, the title changed every 20 s for 50 min, on a panel for most of it, a notification
      from it with the string in its summary and body, the pet planned to look at it, a digest over it. The string
      reached no event, router input or small-LLM prompt (`companions.db` dumped), digest, interrupt (iris's
      transcripts), zr-mcp reply (`list_windows`, `companion_state`, `companion_events`), state or config file, or
      Ollama's log; `companion_look` with the panel in the pet's view drew it a plain black rectangle. It did reach
      zr-host's own log, 86 times: the stream logged every window's title as it changed, and the capture its window's,
      and these logs are where AI reads (`logs/`). Fixed (windows.rs, capture.rs): a title only for a window visible
      to AI; rerun, none in the new log over three title changes. `zr-host probe` still prints titles: it's the
      user's own listing. The older logs in `logs/` (gitignored) still hold the titles of the time
  - [x] Slice 3b: the orb's behavioural personality (the user's idea, 2026-11-11, after seeing slice 3's orb: "feels
    as if something is missing"). The orb reacts to the user and to Claude's work through how it moves and glows, not
    symbols (no red error mark: what isn't resolved looks unresolved). It must stay consistent and meaningful, not
    decorative, so each channel means one thing only, and every behaviour comes from a signal that is logged
    (`zr: orb <behaviour>`) and can be cued and checked on the headset; nothing animates without one beyond P8's idle
    drift.
    The channels and what each one means:
    - light intensity: how present Claude is (asleep, awake, attentive);
    - pulse rhythm: Claude's thinking tempo (resting beat, fast while working, uneven while unresolved);
    - rotation precision and symmetry: certainty (a true spin and a symmetric board when settled; drift and wobble
      when unresolved; a sharp snap into alignment on a finding);
    - orientation: what Claude attends to (the board turns toward it; the cone of slice 3 is its strong form);
    - form integrity: errors (a brief break into particles, then it reforms);
    - how it comes to rest: the end of a task (a damped settle, not a fade).

    The situations, their signals, and what the orb does:

    | Situation | Signal | The orb |
    |---|---|---|
    | The user approaches | the head steps in from mid-deck (5.2 m, where they arrive) toward the core's edge (3.6 m; the walk area keeps them 3.5 m out) | the board turns to them quicker, a little brighter, its chip's glow too |
    | The user leaves | the headset off: the app paused (Oculus sends its unmount only on resume, a moment before the mount), or a head stiller than any worn one for 15 s (within 1 cm and 1°; a headset on a table can run on for minutes with neither) | dimmer the longer they were gone (1 − e^(−s/10)): live while it still draws, else shown on their return; then wakes over 1.5 s. Still present, not the asleep look. Walking off in VR has no meaning while the walk area keeps them on the deck |
    | The user interrupts | Esc while iris works: herdr shows it as a finish (working → done 0.4 s after Esc, as a finished turn does; checked 2026-11-11), so it comes with step 2's hooks: done without Claude Code's `Stop` hook first, which doesn't fire on an interrupt | pulses and spin stop at once, without easing |
    | A task completes | iris working → done | pulses slow with one overshoot, the spin comes true, then rest |
    | Claude is uncertain | iris `blocked`, waiting on the user's answer or permission | the board goes asymmetric, the beat slower and uneven |
    | An error | a failed tool call in iris (a Claude Code hook), or zr-host's own (router fallback, an intent the headset refused) | fractures into particles and reforms in ~0.6 s; rate-limited, so it can't strobe |
    | Claude finds something | Claude says so through a zr-mcp tool; `iris/CLAUDE.md` keeps it for real findings; rate-limited | a sharp luminous alignment |
    | The user speaks | waits on voice input (P9 above); until then a typed prompt turns straight into working | attentive |

    Only Claude can report a discovery or an uncertainty of its own, so the orb shows what Claude chooses to report.
    `blocked` is the honest form of uncertainty, since something is waiting on the user; a Claude-reported "unsure"
    comes only if `blocked` proves not enough.
    - [x] Step 1, signals that exist (headset, plus herdr's states): approach, leave, uncertain, settle. Built
      2026-11-11 (ZrOrbPresence, zr/Orb): new levels `_ZrNear`, `_ZrUnsure`, `_ZrDim`, `_ZrRoll`. Unsure, the board's
      centre wanders off the eye, it is stretched on one side and pulled in on the other, its pulses run ahead on one
      side, it rolls up to 20° off true, wandering, and the beat wanders between 0.3 and 1.2 times its rate. Settling,
      work goes on a spring (ω 2.5, half damped: one ~16% overshoot), so the beat slows past its rest once, and the
      roll comes true the same way. The chip's flares (ChipFlare, CoreFlare) follow near (+35%) and dimmed (−70%):
      in editor renders the board alone moved the orb's brightness by 1-2%. Logged: `zr: orb settles`, `attends, the
      user near` / `the user back out` (with the distance), `wakes after N s away, dimmed d`; unsure is the state's
      own line, `zr: orb blocked`. Editor renders: unsure reads plainly. On the headset 2026-11-11, each cued: near
      at 3.6 m and back out at 5.9 m; blocked 20 s (an AskUserQuestion in iris, answered for the user); 8 s working,
      then settles. Away missed twice: paused 21 s but timed from the unmount, 1 s (now from the pause); then minutes
      off the head with the headset running on, no pause and no unmount (now stillness). Then: still 15 s (within
      1.2 mm, 0.00°), woke when picked up after 55 s, dimmed 1.00. Settling now only on a finish: working to blocked
      had logged it. The user: "looks good". Cost: unsure, the only one with more per-pixel work, against off at the
      core's edge facing the orb, the same view and 525 MHz: 9.77 ms app GPU both (20 s and 14 s); none measurable.
      That view is near the budget, though (GPU 97-98% busy, 9.8 of 11.1 ms), the orb large on screen.
    - [x] Step 2, errors and interrupts: hooks in iris (a failed tool call; `Stop`, whose absence before done marks
      an interrupt) and zr-host's failures as short events in the `claude` status module; the fracture in the
      shader; the interrupt's instant stop. Built 2026-11-11: `iris/.claude/settings.json` runs `zr-mcp hook` on
      `Stop`, `StopFailure` and `PostToolUseFailure` (the tool's name only, never its input or output; 500 ms at
      most, exit 0 always: 6 ms without the op), which tells zr-host's scene socket (`claude_hook`). zr-host counts
      errors (iris's failed tool calls, a turn ended by an API error, the router falling back, the small LLM failing,
      an intent the headset refused; none of zr-host's in three days of the log) and interrupts (working or blocked,
      then done or idle with no `Stop` in the 10 s before; never before a hook is heard from, so a session without
      them doesn't read as interrupted) on the module's second line. The orb: an error breaks its board into
      square shards carried out from the chip, the dark between them, some gone, the vias bright and the chip's
      light flickering, whole again within a second, at most once in 3 s; an interrupt cuts the work level, the
      roll, unsure and the running pulse at once and holds the beat a second, with no settle. On the headset: a
      `false` run by iris, its `Bash` failure to the host and the orb broken up 0.2 s later; Esc on iris 6 s into a
      turn, `iris interrupted (1)` and `stops at once` with the done, no settle. The running session took the new
      hooks without a restart. Cost: breaking up every 3 s against none, 5.08 against 5.12 and 5.09 ms app GPU at
      441 MHz; the view unchecked (lighter than step 1's at the core's edge, so the orb maybe smaller in it). Cued
      for the user: three break-ups; a finish's settle; Esc mid-answer (`[Request interrupted by user]` in the
      transcript, no `Stop`), stopped at once. (One run looked like a miss: the turn had ended by itself mid-sentence,
      `end_turn` and `Stop`, before the Esc reached an idle prompt.) The user: "both look right".
    - [x] Step 3, discovery: the zr-mcp tool, its wording in `iris/CLAUDE.md`, the alignment. Built 2026-11-11:
      zr-mcp `orb_found` (no arguments: the orb says that, not what; Claude says what in words), refused within a
      minute of the last (zr-host), counted as the module's third number. `iris/CLAUDE.md` gains "The orb is me":
      what the orb shows of it unasked, and `orb_found` only for a real finding, never for progress. The orb:
      unsure's opposite, any roll and wander cut at once; the far side's board, drawn turned 45° for depth, turns into
      line with the near one over 0.2 s; a sharp front of light runs out from the chip in 0.5 s; the board (+150%
      lines) and the chip's glow (+120%) flare; held to 0.7 s, then back over ~1.5 s. On the headset: `orb_found`,
      `aligns (found 1)`, a second refused 2 s later; again a minute on, `aligns (found 2)`. Cost: the second holding
      most of it read 8.46 ms against 8.0-8.7 before (525 MHz); a step to 9.5 ms a second later lasted 11 s, past
      the 2 s alignment, so the view, not it. One more exp a pixel while it shows. The user: "yes, good".

    **Exit:** each behaviour is seen on the headset when cued, its log line checked against its signal; the user can
    tell which situation it is from the orb alone; each effect's app GPU cost is measured at the same view and clock
    (the fracture is the one likely to cost); the user's OK on the look.
  - [x] Slice 3c: fetch (the user's idea, 2026-11-11: "a virtual hologram looking ball as big as a tennis ball we
    can throw and have the fox fetch. Fox can also on own accord at times play with the ball or also bring the ball
    to user to play fetch"). `ZrBall`: a hologram ball 6.6 cm across (`zr/Ball`: a grid on its own space that turns
    as it rolls, a rim, a glow round it and its light on the floor under it), its own few lines of physics (falls,
    bounces, skids, rolls to a stop; the Hub's parapet and the core's ledge as walls; off the Void's deck, back by the
    user); held in either hand (a controller's grip, a tracked hand closed round it or pinching), thrown with the
    hand's velocity over its last 0.1 s, called into the right hand from afar with the ray and the grip, taken from
    the fox's mouth. The fox: a throw is the user's game (`Fetch`, over all but a stroke or a greeting): after it to
    where it will be, in its mouth, back to the user, held up 1.5 s to take, dropped at their feet, a bow; it gives up
    25 s after the last throw. Playful (`Play`): with the user watching, it brings the ball over to throw; alone,
    with the ball loose, it bows, bats it off and runs after it, and after a few swipes brings it over anyway. A
    throw is an event (`threw_ball`, routed `local`, at most one a minute).
    After the first look on the headset (the user, 2026-11-11: "works as expected", but held in a hand the ball sat
    inside it, showing through the back, and thrown by hand it went badly; with a controller better):
    - Held in a tracked hand, the ball sits against the palm, out from its joint by 1.5 cm and the radius on the
      palm's side; thrown by hand, the fastest 0.06 s of the last 0.2 s (×1.2), as the hand lets go only once open,
      late and slowing. Unmeasured: the light was too dim to track hands.
    - No invisible walls (the user's pick of three): the ball meets what the eye sees, the Hub's own meshes as
      colliders (41, 54k triangles, on a layer of their own, cooked at build: `zr/Ball Solids`) and sphere casts. It
      drops over the ledge into the core's well and bounces down its rings, off the orb's glass, off the deck's edge
      down the tiers, off the force field, which ripples from where it is hit. In the editor: thrown at the core it
      settles on the centre plate; at the field, hit 1.55 m up at 8.2 m and back on the deck. Lying still a second
      where the fox can't reach it, it dissolves top down and is rebuilt bottom up on the nearest deck.
    - The fox runs (the user's ask): a canter cut from the same dog capture (`D1_010_KAN01_003`, straight, 0.45 s
      strides; planted paws at a canter creep at ~0.37 m/s, so `mocap.STILL` lets them), 2.78 m/s at speed 1, the
      third gait above ~1.8 m/s. It runs at 80% of that after the ball, and coming, greeting or bringing the ball
      back from over 4 m.
    - Moving by hand (the user's ask, after Meta's): see ARCHITECTURE, Moving in environments. 80 hand tests pass.
    - Calling it from afar by hand was hard to judge (the user's design, 2026-11-11): at rest it is dim, no glow;
      the right ray within 1 m of it, it glows and pulses, 0.6 to 4 times a second and brighter as the ray nears;
      within 10 cm (never under 3° of view; let go at 1.5 times that) the pointer's dot snaps onto it and it glows
      full and still, and the grip, a fist or a pinch calls it (a grab up to 0.3 s after the snap is lost counts).
      The user: "works quite well". Seen in the log: called by grip and by pinch from 0.7 m; two hand throws, the
      fastest stretch 5.4 and 4.9 m/s against 1.1 and 1.6 at the release, landing 6.4 and 8.5 m out; the second off
      the deck's edge onto the tiers (0.57 m down), rezzed back and fetched from 7.9 m.
    - Then (2026-11-11) the user: "moving by hand using right hand works well. Fox is running also good." In the log:
      8 hand teleports (up to 4.7 m), 6 turns at 41-46° of roll. Ticked on the user's word. A miss against the exit:
      its cost was never measured on against off; the main thread read 4.2 ms p50 (4.5-4.8 p95) with hands and the
      ball live, the app GPU not read.

    **Exit:** on the headset, cued: a throw fetched and brought back from the deck's far side and from by the core's
    ledge; the ball taken from its mouth; a catch; called from afar; the fox playing with it alone and bringing it
    over by itself; holding the ball never grabs a panel; the ball into the well and against the field, rezzed back
    and fetched; the fox running. By hand: a throw that goes where it was thrown, a teleport and a turn each way.
    Throw speeds and grab and move thresholds tuned from the log. Its app GPU and CPU cost (the casts) at the same
    view and clock. The user's OK on the look and the feel.
  - [x] Slice 4: memory: episodes, claims, the relationship, recall, the vault, forget (M1-M5)
    Memory lives in zr-host (`memory.rs`), in companions.db on a connection of its own, so a recall waiting on Ollama
    never holds up the pet or the router. Claude writes it through `zr-mcp` (`remember`, `forget`) and reads it
    (`recall`); scene.rs serves them, as the companion tools. Each Claude Code session runs its own `zr-mcp`, which
    names the session, so "independent episodes" (promotion after 3) means episodes from 3 sessions.
    - [x] Step 1: the store. Migration 3: episodes, claims, claim_evidence, commitments, appraisals, summaries (the
      rolling summary: now, this week, this month, milestones), FTS5 over episodes and claims. Reconcile in code:
      the same subject, predicate, object and scope reinforces; the opposite polarity (or a claim Claude names as
      contradicted) in another scope is a scope split, both kept; in the same scope a stronger source supersedes
      (stated > observed > inferred; a newer statement supersedes an older one), an equal one disputes both, a
      weaker one is kept disputed; observed and inferred claims start as hypotheses, active once their evidence
      spans 3 sessions; confidence decays from the last confirmation with a half-life per predicate class
      (identity years, values two years, preferences and tendencies half a year, goals a month), pinned claims
      don't. Sensitive claims only stated. Forget cascades: the claim and the versions it superseded, its evidence
      where nothing else uses it, claims left with no evidence. Exit: M2's and M3's tests (vault aside).
      (2026-11-11: 11 tests in `memory.rs`, all pass; FTS5 is in rusqlite's bundled SQLite.)
    - [x] Step 2: recall. With no query, the compact model (≤ 2k tokens, ~4 characters a token): identity, values
      and their tensions, preferences, tendencies, goals, boundaries, the relationship (`us`, `claude`, the pet),
      open commitments, the dispositions the appraisals map to, the rolling summary, open questions (hypotheses);
      claims under 0.2 and sensitive ones left out; each claim with its confidence and evidence. With a query,
      claims and episodes by `nomic-embed-text` (brute-force cosine over vectors kept in memory) and FTS5, merged by
      reciprocal rank. Exit: M4 measured over 10k claims and 5k episodes.
      (2026-11-11: M4 met, `memory_bench` in memory.rs, a file DB of 10k claims and 5k episodes with lexicon words
      and 768-d vectors, 200 queries of 2-4 words: recall p50 24.8 ms, p95 31.4 ms (the query's embedding p95
      12.4 ms, the search p95 20.8 ms), nothing streaming. The vectors load in 33 ms; the compact model takes 34 ms.)
    - [x] Step 3: the tools. `remember` (an episode, claims with it as evidence, commitments, kept or dropped ones,
      retractions, appraisals, the rolling summary; answers what each claim became and its nearest neighbours, for
      Claude to reconcile), `recall`, `forget`. iris loads the compact model at a session's start (a `SessionStart`
      hook) and its CLAUDE.md says when to write.
      (2026-11-11: through the live zr-host, a test episode with two near-identical claims: each answered with the
      other as similar at 0.98; recalled by topic; forgotten, the episode took both claims, their evidence and FTS
      rows with it, nothing left. The SessionStart hook's `zr-mcp recall` prints the compact model.)
    - [x] Step 4: the vault, `~/.local/state/zr/vault/`, rewritten after each change: a note per subject with its
      claims as lines and `[[links]]` to episodes and other subjects, one per episode, read-only. Exit: M3's vault
      test; M5 the user's.
      (2026-11-11: `memory/vault.rs`. Notes named for Obsidian (`pet:fox` is `pet-fox.md`); each claim line ends
      in a block id (`^c12`) so episodes and appraisals link to the line itself; an object naming another subject
      links to it; superseded and retracted claims struck through under History; `Memory.md` for the summary,
      subjects, commitments and appraisals. Notes 0444, written by rename, only changed ones; `.obsidian/` and
      non-notes left alone. The test: forgetting the episode removed its note, the subject note whose only claim
      it bore, and the name from `Memory.md`. M5 waits for real memories.)
    - [x] Step 5: drafts. A stretch of an hour or more while iris isn't running, at a digest's turn, goes to
      memory as a draft episode instead (its session names its events; logged as a digest, so iris's next one
      starts after it): the small LLM's two or three sentences from the digest, listed in the compact model for
      Claude to check against the log and accept (with its own summary) or forget. Never claims.
      (2026-11-11: on the longest real digest, qwen3.5:0.8b in ~1 s: "The user closed a desktop window and received
      notifications, while their pet fox slept for 94% of its time..."; one in three added a clause the digest
      doesn't hold, or went on to made-up metadata after the first line (cut). Not yet seen live: iris hasn't been
      away an hour since.) The event log past 30 days rolled into episodes is left until the log is that old (the
      first events turn 30 on 2026-12-08): it deletes the user's data, and there is none to try it on.
    - [x] Step 6: M1 with the user: three facts told to iris in one session, in the next session's compact model.
      (2026-11-11: M1 met. The user told iris who they are and what the companions and the space mean to them;
      iris wrote two episodes and four stated claims (a name, pinned; a value; a goal; one of `us`), each with its
      episode. After `/clear` the new session's `SessionStart:clear` hook put all four in its context, with
      confidence, source and evidence, before its first turn. M5 met the same evening: the user opened the
      vault in Obsidian, "reads right".)
    M1-M5 met: M2 and M3 by tests, M4 measured (p95 31.4 ms against 50), M1 and M5 with the user. Left open: drafts
    not yet seen live, and the event log's 30-day roll-up, waiting for a log that old.
    - [ ] After iris's own review of her memory (2026-11-14; the user: "do them all"). She found recall waited on her
      thinking to call it, the small LLM's drafts wrong (e10 and e12 put the fox's energy on the user), the log
      searchable only by paging, and Swedish garbled by base.en. All four checked against the code and the store.
      - [x] Recall with the user's words: the bridge recalls on what they said (3 best, each cut to 240 characters,
        1.5 s at most for the embedding) and adds it to the line she gets. Not yet seen live.
      - [x] No more small-LLM drafts: a stretch of an hour or more without her waits for her return, as one digest
        asking her to write it to memory herself. The 10 drafts already there (e3-e12) are hers to check or forget.
      - [x] `companion_events` narrowed by kinds, source, companion and words, and paged back by `before_id` (a test).
      - [x] Recall's quality measured, as R2 measures the router: `zr-mcp recall-eval`, labelled questions in
        `~/.local/state/zr/recall-eval.tsv` (private, as the memories). 2026-11-14, 16 questions by Claude over 7
        claims and 17 episodes: hit@1 56%, hit@3 75%, MRR 0.70, recall@5 85%; p50 11 ms. Misses are vague questions
        ("what's on at the cinema") ranking claims over the episode that answers them.
      - [x] Her ears hear Swedish: first whisper `base` finding the language (2.5 s against base.en's 1.5 s on an 11
        s line); live it took short Swedish for Japanese once and English twice. Now KBLab's `kb-whisper-base` told
        it's Swedish: 10% of words wrong over 21 Swedish lines (Piper voices) against base's 36%, the same 1.2 s.
        2026-11-16 on the headset it turned the user's English into Swedish and she answered in Swedish, so `tiny`
        now says which language it is first, and `base.en` writes English: 60 takes of 20 lines, English right 30/30,
        Swedish 26/30 (the misses "Status.", "Hej iris"), 1.74 s a line at p50 against 1.2 s. Live, one line each way, both heard right, 1.3 s each.
      - [x] Her voice speaks Swedish: af_bella gave Swedish an English accent (the user, live), so Swedish lines go to
        kokoro-sv's Klara (the user's pick of six), on the CPU: first sound 1.7 s, written back word for word by
        KB-whisper. Heard on the headset 2026-11-16 ("Bra, tack! Lugn dag.").
  - [ ] Slice 5: the avatar, its own spec
    (Spec, 2026-11-11: `docs/avatar-feature/Avatar — Implementation Spec.md`. The design is Claude's (the user:
    iris and the dev session are one individual): a human-scale figure of dark glass with amber light lines, a glass
    head whose only face is two points of light (its cameras), the orb as its heart. v1 without a voice. The user
    makes the concept art and reference views from the prompts in `art/avatar/prompts.md`, and the mesh. Its own
    slices: the body, motion, presence and place, iris drives it (A1-A8).)
    (2026-11-12, the body: the user's second Tripo model (`tripo3d-iris-fbx02.zip`) chosen, 10.7k triangles with a
    Mixamo rig; `avatar.py` builds `iris.blend`, `iris-mask.png` and `iris-normal.png` from it, keeping its UVs and
    normal map; test poses tear nowhere. `avatar.py export` and `ZrAvatarImport` (zr -> Import Avatar) bring it in
    as a valid Humanoid (52 bones mapped) with `zr/Avatar` (opaque, one pass: dark glass, the Hub's reflection,
    the mask's amber lines with their glow, the orb and eyes by parallax), standing on the Hub's deck; Look.txt
    `iris` and `iris-head`. Next: the look on the headset with the user, A1's cost, an idle, out and in.)
    (2026-11-13, her mind (the spec's slice 2): `ZrAvatarMind`, needs and utility scores like the fox's, 19 tests in
    `quest/CompanionTests/AvatarTests.cs`; she comes out on a call, the user's return, a hand held out or loneliness,
    greets, rests, watches work, looks into desktop events, keeps a place clear of the user's way and of panels, and
    goes in after 5 min of work, when sent back, or without zr-host and her session (A8). Headset: every behaviour
    logged with its reason; the user: "much better" after the watch flicker and the in-the-way check were fixed.
    Open: A1's cost, her needs saved and Intent (the stack for two), the walk.)
    (2026-11-14, the stack for two (the spec's slice 3): iris is companion 2 in zr-host, on the wire and in the
    MCP tools' `companion` argument; her needs saved by the host, the state line and digest name her, the small LLM
    picks who acts. A10: `companion_plan` runs on each, done on the headset; the small LLM's answers all valid but
    p95 1.8 s with both against R3's 1.5 s under a shared GPU, so live events routed `small` fell back to `local`.
    The user accepted the miss for a performance pass. Open: A1's cost, R3 for two, the walk.)
    (2026-11-14, motion (the spec's slice 4): the captured walk and stepped turns looked "scary" to the user, so she
    glides on the NavMesh in a floating pose (their reference) at up to 1.5 m/s, a streak on the deck below; pointing
    (`point_at`, error p95 under 1.5 degrees) and gestures (wave, nod, shrug, look) as plan steps, the small LLM's
    `iris_gesture`. Open: the glide seen whole after the vanishing fix (a pose layer), A7's motion, A1's cost.)
    (2026-11-16/17, motion reworked on the user's "doesn't feel 100%": the glide's parts overlap (off half risen,
    arcs round corners, facing and landing over the last stretch), springs for height and speed, a pendulum's lean and
    bank with a gather before and follow-through after; the streak dropped ("adds no value"). Her arms, all but still
    in the captured idles (Arm Down-Up under a degree over 19 s), swing from her shoulders as pendulums and breathe
    and drift (`ZrAvatarSway`). Seen on the headset: "much better", then "better". The glide held, no vanishing, so
    its diagnostic is gone. Her fingers, still in idle2 and a fist while floating, drift on an additive layer
    (ZrAvatarImport's fingers: joints and neighbours coupled, 4-12 s); "a bit better". Looking down at the fox, the
    look IK bent her chest with her arms fixed to it; her chest is now bent after the IK, her hanging arms kept
    hanging and her head its aim. Open: A7's verdict, A1's cost.)
    (2026-11-14, iris's own (the spec's slice 5): `say` as a plan step and `companion_say`, a card above her head (or
    the orb) for its reading time, refused if it names a window not visible to AI; `companion_look` from her eyes; the
    orb's presence on her body (heartbeat on the orb's pulse, waver, break-up, alignment, dimming) and the orb dimmed
    while she is out. On the headset 2026-11-14: the card in the hub's glass above her head, eye glows on her eyes
    when Claude looks while she is out, the error's break-up seen; the heartbeat not noticed. Measurements wait for one pass after all features (the user,
    2026-11-14): A1, A3-A6, R3 for two.)
    (2026-11-14, Play (the spec's Play, the user's pick): iris plays fetch with the fox, her light flick rather than a
    captured throw; three throws fetched back to her on the headset; aimed by simulating the ball, all on the deck, the user: "looks okey".)
    (2026-11-14, Voice (the spec's Voice, the user's pick): iris speaks what she says, Kokoro's af_bella with "the light"
    on the laptop, VOICE to the headset (wire v15), from her head or the orb, her heart lit by it; the first sentence
    110-140 ms after the card. Sound › Sound in VR: overall, environment, voice, companions and menu levels, − / + and
    on/off, the user's layout. A5's voice waits for the final pass.)
    (2026-11-14, Listening (the spec's Listening, the user's pick): hold left X or make the phone sign and talk to
    her; whisper base.en on the laptop's CPU (~1 s), the words to her session first, her answer aloud. The user:
    "works awesome". Swedish waits for a multilingual model and voice; A11 for the final pass.)
    (2026-11-14, while she thinks (the user's ask): once her session has their words, her card shows them over three
    dots a wave of light runs along, her eyes pulse; past ~1 s without her answer she says a short acknowledgement
    ("Mm-hm.", "One moment."), another at ~9 s, her answer cutting either off. With her voice heard, her answers are
    spoken only, not on the card (the user's call); the card shows them if her voice is off or doesn't come in 2 s.
    The user: "working", the bigger dots and voice-only answers not yet seen.)

**Exit:** the agent can answer "what's on my left panel?" (if allowed) and rearrange/operate windows.
That half is checked (2026-11-04). The NPC half's criteria come with its spec: far from met (the user, 2026-11-07).
A pet/avatar reacts to scene and desktop events.

## VR keyboard (next, the user's call 2026-11-04)
Typing from VR without the laptop: the grouped-letter keyboard specified in
`docs/keyboard-feature/VR Grouped-Letter Keyboard — Implementation Spec.md` (8 letter pads, 4 per hand, predictive
words from `en_lexicon.json` minus `lexicon_blocklist.txt`, now in the language pack
`quest/Assets/Resources/Keyboard/en-v1/`; look in `virtual keyboard concept.png`). Keys reach
the window through `input::send_keys` (per window, no focus change; ARCHITECTURE.md, Inbound pipeline), so the
host side exists; the work is mostly on the headset plus one wire message carrying text and keys to a window.

- [x] Read the spec and fit it to zr: which window it types into, the wire message, where prediction runs
      (2026-11-04, ARCHITECTURE.md "VR keyboard": the panel the ray last entered; TEXT/KEY on its window connection,
      wire v12; prediction on the headset. The user chose Y to open/close (hold: recenter), Esc sending Escape when
      nothing is composing, and no auto-capital/auto-space in terminals. Two readings of the spec: "best
      completion" is the best *longer* word (otherwise tests 1 and 5 fail), and the user's own words that fit get a
      slot before the frequency fill (otherwise test 13 can't pass). The spec's `contextScorer` hook isn't built
      until bigrams are)
- [x] Smallest slice first: pads in VR, a word typed into a streamed window
      (2026-11-05. Engine `quest/Assets/Scripts/Keyboard/`, tests `quest/KeyboardTests/run.sh` on Unity's own
      compiler and runtime: spec 1-12 and 14 pass. Laptop: lexicon + trie 156-164 ms, 29,686 words; press p50
      0.002 / p95 0.004 ms. `ZrKeyboard`: pads, function keys (Esc, Caps, Backspace with repeat, Space, Enter),
      suggestion bar, tip capture with hysteresis, trigger press, haptics, stick/A/X highlight. On the headset the
      user typed into a streamed kitty: "works as expected"; pads feel far apart at the spec's default spacing, and
      the groups take learning to be fast. Headset: prediction per press p50 0.07-0.12 ms, p95 0.12-0.80 ms, max
      1.0 ms (budget 2 ms); host injection 0.2-1.3 ms per TEXT/KEY via Hyprland. Lexicon + trie: 405 ms on the
      headset at first, a miss against the 300 ms budget; 186 ms after 2026-11-05 (the lexicon read straight into
      pairs, trie leaves sharing empty lists), off the render thread)
- [ ] The rest of the spec, to its acceptance criteria
      (Edit mode, 2026-11-05: the user tried it on the headset and saved a tighter layout. Layout model `Keyboard/Layout.cs` (parametric
      + manual offsets, clearance and reach, Mirror, Snap, 50-step Undo, Reset from `layout_defaults.json`,
      profile JSON in `persistentDataPath/keyboard/layout.json`, plus `suggestionsVertical`), 19 tests. Hold Edit 0.6 s; grip drags a pad, a
      key, the suggestion bar, a cluster by its ring, or the whole keyboard by the handle below; the panel has the
      spec's 9 sliders plus two the user asked for, Keyboard size (60-140%, everything, applied on release) and
      Letter size (60-160%, the keyboard's labels), Vertical words (also the user's: the suggestions as a column,
      best on top, sticks up/down, refused where the column would overlap; the user put it between the pad groups on the headset), Mirror/Snap/Test typing/Clear moves/Undo/Redo/Reset/Cancel/Save and the two questions. Readings:
      at the default pad size every 5 cm move of L1 breaks the spec's own 0.13 m clearance, so its "drag L1 5 cm"
      test runs with the smallest pads; function keys and the bar have no Mirror twin (the columns differ in
      length, the bar is centred); offsets stay in the keyboard's plane (z written as 0); the two-handed pitch grab
      isn't built, the Tilt slider does it; Test typing sends nothing to the window. Sym, Spell and the Punct popup
      built (popup up to 8 keys, not the spec's 6, since its own Punct list has 8; Sym and Spell turn each other
      off; Spell off commits what was spelled; 4 more tests), tried on the headset. Beyond the spec (the user's): their own keys, up to 6, symbols and
      commands from a palette, kept by Reset (6 more tests). Learned words saved to
      `persistentDataPath/keyboard/words.json` (at most every 10 s, on close and on pause, written off Unity's
      thread; an unreadable file is kept as `.bad`), Forget words on the panel rebuilds the trie without them (2 more
      tests, 55 pass; on the headset 8 words came back after an app restart). Typing into a browser (Chromium) tried
      on the headset, prose habits on. The settings file waits for a settings UI: nothing would write it. Still
      to do: audio, letter crossfade, strictHands, the hand-menu entry, frame drops while typing. The hand menu is
      the wrist hub since P6 hands slice 3, so the entry goes there (noted 2026-11-07))

**Exit:** the spec's acceptance criteria, typing into a streamed terminal and browser from VR.

## Polish pass (after the roadmap)
Once the phases are through, go back over every part and refine it. Collected as they come up:

- No drawn ray on the headset; the hit dot (P5) is the only aiming feedback
- Direct client-buffer access, moved out of P5: worth it only if ~0.15-0.25 ms GPU per frame or up to ~1 ms of
  latency comes to matter (many windows, the Wi-Fi budget). Needs explicit sync with each client, its own
  composition of subsurfaces and popups, and the capture fallback
- Frame pacing stage 2, moved out of P5: pace frame callbacks (and zr-0's refresh, for FIFO apps like mpv) to
  the headset. Needs the Quest compositor's latch point first. One way: a test window showing its frame number as
  a barcode, the headset's screen mirror recorded with timestamps, and which frame was on screen at each refresh.
  Worth up to ~6 ms p50 / ~12 ms p95 (decoded → next refresh, uniform over the period today)
- Offscreen/unmapped window control, moved out of P5: windows on zr-0 haven't needed it so far
- Ray uses the controller's grip pose, not a dedicated pointer pose
- Scroll speed and dead zone are fixed guesses (12 notches/s, 0.2)
- Input-mode logic is checked with an ad-hoc harness, not committed tests (same for `PanelResize`)
- Resize speed (600 px/s) is a guess; the headset's resize cap copies zr-0's size by hand
- In-scene texture panel path, moved out of P8 (2026-11-04), built only when curved panels or a compositor-layer
  problem need it. On Vulkan: the decoder into an `ImageReader` (AHardwareBuffer per frame), a C++ Unity plugin
  (IL2CPP-compiled, `IUnityGraphicsVulkan`) importing each buffer with a YCbCr sampler conversion and converting it
  into an RGBA texture on Unity's render thread, synced by the buffers' fences (Unity's shaders can't sample the
  decoder's format). Less sharp than a layer: the window is resampled into the eye buffer at render scale 0.8
- Hand menu and console look like a first draft (flat rows, legacy font, size and tilt guessed): take the VR UI
  to a high-end, AAA look once the P6 modules are in, together with theme sync. The hand menu got its look as the
  wrist hub (P6 hands slice 3); the console and the panel-side UI haven't
- Stray pinch clicks while typing on the laptop with hands tracked: the W2 typing run (P6 hands slice 2) made 10
  clicks wherever the ray happened to point. Not a false summon, so outside W2, but a click into a window
- Each small-LLM call (P9 companions slice 2) dips every stream from ~60 to ~49 fps for its ~0.9 s on the GPU
  (`dev.sh router-ab`, 2026-11-08: 8.1% lost at a call every 2 s; R4 accepted at real event rates, unmeasured
  there). Worth fixing if the dips show in use, or if Claude's turns (slice 3) make calls more frequent. To try: a
  shorter persona and fewer output tokens (schema decoding costs ~25 ms a token), a smaller context (`num_ctx`), the
  call held back while a panel is being worked; then `route-bench` at a realistic rate to measure R4 there
- No look capture of the wrist hub's final look: the one kept for W6 (`logs/look-20261106-205626/`) is from before
  the dust in the funnel and the dropped orbits, motes and globe

## Final checks (end of the roadmap)
Exit tests moved here to run once, together, on the finished system:

- [ ] P6: a full session in VR without taking the headset off to use the desktop shell: launcher, window switcher,
      Wi-Fi, Bluetooth, sound, media, notifications, tray, theme. Wi-Fi toggle/connect and Bluetooth
      connect/power haven't been exercised on the headset yet
- [ ] P6: denied windows never leave the host, scripted against the live session: a test window matching a deny
      rule is never listed, never captured, and OPEN for it is refused (as verified for the policy slice
      2026-10-28, again on the finished system)

---

## Top risks

| Risk | Phase | Mitigation |
|---|---|---|
| Unity editor unstable on Hyprland/XWayland | P0 | Found in P0 before any pipeline code exists. Fallback: Godot 4 |
| No Quest Link on Linux ⇒ slow iteration | P0+ | Desktop mock mode; keep headset-only code thin; incremental builds |
| CUDA import of Hyprland-allocated dmabufs (modifiers) | P1 | Allocate buffers ourselves with modifiers CUDA accepts; Vulkan interop fallback |
| OVROverlay external surface glitches (reconnect on shape change) | P2 | Done: overlay recreated on each HELLO (no reconnect) and cropped to the decoder's picture. In-scene texture fallback deferred to the polish pass (2026-11-04) |
| Hyprland updates break plugin ABI | P5 | `IgnorePkg` pin, nested testing, automatic fallback to protocol path |
| NVENC session cap with many windows | P4 | Atlas stream for background windows |
| Quest 2 GPU budget vs "high fidelity" goals | P8 | Mobile-first art budget; Unity project stays portable to Quest 3 |
