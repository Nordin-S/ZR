# Hands and Wrist Hub — Implementation Spec

Nov 5, 2026 · drafted for @Nordin Suleimani's review · ROADMAP P6 ("later hands", "a futuristic wrist hub")

Look reference: `wrist hub concept.png` (this folder).

## Overview

zr becomes usable with bare hands on the Quest 2, next to the controllers. A pinch ray works the panels the way the
right controller's ray does. Turning the left wrist toward you brings up a **wrist hub** above a band on that
wrist: a ring of icons and floating tiles you poke with your right index finger. The hub replaces today's flat hand
menu, for controllers too.

Unlike the keyboard spec, this one is written against zr from the start. It names zr's own classes, wire
messages and budgets.

**Goals**

- Panels operated with hands: point, click, drag, right-click, scroll, grab and Edit. These are the same
  `InputModes` steps the controller drives today.
- Hands and controllers switch automatically: pick up a controller and it takes over, put it down and hands return.
  Nothing else changes when that happens.
- A wrist hub with the hand menu's content (status, windows, apps, notifications, media and sound, connections,
  settings), poked directly, in the TRON look of the Hub (`hub-look-goal`, concept image).
- Fail soft. Losing tracking never leaves a window with a mouse button held down. A bad hand frame never moves a
  panel.

**Non-goals (v1)**

- Typing on the VR keyboard with hands. The keyboard's tip capture is tuned for controllers; the keyboard spec
  allows fingertip plus pinch later.
- Captured mode with hands (games and drawing need controllers' precision and buttons).
- Custom gestures, two-handed panel scaling, hand-tracked locomotion.
- The Interaction SDK. Meta's core SDK (`com.meta.xr.sdk.core` 207.0.1, `OVRHand`/`OVRSkeleton`) has what this needs,
  and another package is another thing to keep compatible.
- Arranging tiles by dragging, and the laptop's CPU, memory and temperature tile. Both are under Future work.

**Glossary**

| Term | Meaning |
| --- | --- |
| Pinch | Thumb and a fingertip together; `OVRHand.GetFingerPinchStrength` 0–1 per finger |
| Pinch ray | `OVRHand.PointerPose`: Meta's filtered aim ray from the shoulder through the hand |
| Poke | A fingertip (or the controller's tip) pushed through a button's surface |
| Wrist band | The device drawn on the left wrist; the hub's emitter |
| Hub | Everything the band projects: icon ring, list panel, tiles |
| Watch pose | Back of the left hand turned toward the eyes, forearm raised; summons the hub |
| Hand source | Whichever drives input this frame for one side: its controller or its tracked hand |

## Fit to zr

What exists, and what changes.

- **Input modes** (`InputModes.cs`, ARCHITECTURE "Input modes") take `raw` buttons, `grip` and `release` per frame
  and don't care where they come from. Hands feed the same `Update`. The table's "Ray / hands" column was written
  for this.
- **Panels** are underlays seen through a hole in the eye buffer (P8, 2026-11-04), so anything in the scene that is
  nearer covers them. Hands drawn in the scene therefore show in front of windows with no extra work.
- **The hand menu** (`ZrHandMenu`) is an overlay compositor layer (`ZrLayerCanvas`). That was the only way to get
  it in front of the panels before underlays existed. An overlay is drawn over everything, though, including the
  finger that pokes it. So **the hub is drawn in the scene** (world-space canvas and meshes, like `ZrKeyboard`),
  which lets fingers cover it, glow add light over it, and parts of it be see-through. The price is text
  resolution: the eye buffer renders at 0.8 scale. That is checked in slice 2 (acceptance H6). If text fails, rows
  go back to a layer, an underlay with its own hole, and only the decoration stays in the scene.
- **Page content.** The hand menu builds rows per page, every frame, from `ZrDesktop` status modules. The hub
  reuses that content and only draws it differently: slice 2 splits row-building from drawing.
- **The wire** needs nothing new for v1. POINTER (uv plus buttons) and SCROLL carry what hands do, and ACTION
  carries what the hub's buttons do.
- **ARCHITECTURE.md** says "Not used from the spec: hand tracking". Slice 1 changes that, and the decisions table
  gets a row for hands and one for the hub drawn in the scene.

## Hands

**Setup**

- `OculusProjectConfig.handTrackingSupport` = Controllers And Hands. That adds `oculus.software.handtracking`
  (required = false) and the `com.oculus.permission.HAND_TRACKING` permission to the manifest.
- Hand tracking must be on in the headset's own settings (Movement tracking → Hand tracking). The user turns it
  on; zr never changes device settings.
- Tracking frequency: the default first. A higher frequency costs GPU and CPU that are measured before turning it on.

**Rendering**

- `OVRSkeleton` + `OVRMesh` hand meshes with a zr material: dark, with a cyan rim (fresnel) glow, unlit. This
  follows the Hub's lit-edge look and costs about what an Unlit material does (QUEST-BUDGET).
- A hand fades out when its confidence drops (`HandConfidence` Low), so a lost or jittering hand doesn't flicker.
- A hand holding a controller isn't tracked. The controller model shows as today.

**Pinch ray** (right hand. The left hand is the hub's.)

- The ray is `PointerPose`, shown only while `IsPointerPoseValid` and confidence is High. It is drawn like the
  controller's ray; `ZrPointer` shows the dot.
- Index pinch is the trigger (`InputModes.Left`). Press at strength ≥ 0.8, release at ≤ 0.5. The gap stops a
  half-pinch from chattering.
- **Pinch drift.** Closing a pinch moves the hand, which moves the ray. When the pinch strength first passes 0.3,
  the point on the panel freezes and the click lands there. After the press, the cursor follows again only once
  the ray has moved 1.5° from the frozen point. Below that, a click stays a click instead of becoming a tiny drag.
- Middle-finger pinch is the second button. A tap (shorter than 0.3 s with under 2 cm of hand travel) sends a right
  click (`InputModes.Right`). Held and moved, it scrolls: vertical hand travel scrolls 1 notch (120) per 1.5 cm,
  sent as SCROLL, like the stick.
- **Grab** is a fist: middle, ring and little finger curled (their bone curl over a threshold, from `OVRSkeleton`)
  while the ray is on the panel. It maps to `grip`, so a quick fist toggles Edit and a held fist carries the panel,
  exactly like the grip button. Edit handles are dragged with an index pinch, the same as the trigger.
- **Release** (B on the controller) needs no gesture. A hand that drops or relaxes loses its pointer pose, and a
  lost pointer pose is a release: Pointer → Scene, the ray kept out of the window until it leaves the panel, as
  B does today.
- **Tracking lost while a button is down:** after 0.15 s without a valid pose, send buttons up at the last point.
  Pinching again doesn't resume the drag.
- **Feedback instead of haptics:** a ring around the dot closes as the pinch strength rises, the ray brightens on
  press, and a short tick plays on click.

**Switching**

- Per side, each frame: a connected, tracked controller wins over the hand on that side (`OVRInput.GetActiveController`).
  Switching sides mid-gesture first ends that side's gesture, with buttons up.
- Controller-only features stay controller-only and simply don't run with hands: the VR keyboard, sticks for
  locomotion and panel push/pull, Captured mode.

## Wrist hub

**Summon and dismiss**

- Summon: the watch pose with the left hand, held 0.25 s. All of these must hold:
  - The back of the hand faces the eyes within 40°.
  - The wrist is within 40° of where the head looks.
  - The wrist is 0.2–0.5 m from the head and no lower than 35° below the head's horizon. That excludes hands
    resting at the laptop's keyboard, where the back of the hand also faces the eyes.
  - Tracking confidence is High.
- Dismiss: the pose broken for 0.4 s, except while the right fingertip is within 10 cm of the hub. Poking it often
  turns the wrist, and the hub must not vanish under the finger.
- **The menu button still works.** With hands, Meta's left-palm pinch gesture sends Start, which toggles the hub,
  as the menu button does with a controller. The watch pose is the back of the hand, and Meta's gesture is the
  palm, so the two don't collide.
- With a controller in the left hand, the hub opens with the menu button as today. It anchors above the controller
  and is operated by the right ray or the right controller's tip (a poke, like the keyboard's tips).

**Placement**

- The band sits on the left wrist bone (`Hand_WristRoot`), on the back of the wrist.
- The hub's centre floats 0.12 m above the band, facing the head (yaw and pitch toward the eyes, kept upright). It
  follows the wrist through a smoothing filter, so tracking jitter doesn't shake the text.
- **Hold still while poked:** while the right fingertip is within 6 cm of the hub's surface, the hub stops
  following the wrist. A target that moves away from the finger can't be hit.

**Layout** (hub-local metres, origin at the hub centre, +x right, +y up, all facing the user. From the concept,
scaled for poking.)

| Element | Where | Size | Content |
| --- | --- | --- | --- |
| Icon ring | y = −0.03, an arc ±50° in front of the centre, radius 0.10 | 6 buttons, 0.032 m discs | Windows, Apps, Notifications (count badge), Media & sound, Connections (Wi-Fi, Bluetooth, Link), Settings (Environment, Theme, Console) |
| Centre | (0, 0.04) | 0.07 m | Clock and date over a small model of the Hub's core (`ZrCoreMotion`'s look), turning slowly. The concept's globe, made zr's own |
| List panel | left, x = −0.17, tilted 20° toward the centre | 0.12 × 0.16 m, rows 0.024 m | The page chosen in the ring: the hand menu's rows for it, scrolled by flicking a finger up/down over it |
| Status tile | right, x = 0.16, y = 0.06 | 0.12 × 0.07 m | Rings for battery, volume and link quality (ZrLink); Wi-Fi name |
| Media tile | right, x = 0.17, y = −0.03 | 0.12 × 0.07 m | Now playing (text), previous / play-pause / next |
| Toast slot | above the centre, y = 0.11 | 0.14 × 0.03 m | The newest notification while the hub is open |

- Poke targets are at least 0.024 m. That is Meta's smallest recommended touch target, so rows are 0.024 m and
  icons 0.032 m.
- Text: cap height at least 6 mm at the hub's ~0.4 m from the eyes (about 0.9°, ~14 px of the eye buffer), checked
  on the headset.

**Poke**

- The right index fingertip (`Hand_IndexTip`), or the right controller's tip, presses a button when it crosses the
  button's front surface from in front, moving toward it, and gets 8 mm deep. It releases when it comes back out
  to 4 mm. One fingertip, one button: the nearest under the tip.
- Hover within 3 cm highlights the button. A pressed button sinks with the finger, up to its depth, and ticks.
  The sight of it sinking is the feedback, since a hand has no haptics.
- The right pinch ray also works on the hub. Pointing at it takes the ray from panels behind it, as
  `ZrHandMenu.Covers` does now.

**Visual style**

- The concept's language in zr's colours (Omarchy theme or zr's own, `ZrTheme`):
  - Glass tiles with a lit edge.
  - Additive glow lines.
  - A light cone from the band to the ring.
  - Particles kept to a few slow sprites.
- **Budget:**
  - The open hub adds at most **0.8 ms app GPU p95**, with 6 panels streaming (`./dev.sh budget` baseline 1.8 ms).
  - At most **60 draw calls** and **20k triangles**.
  - No full-screen effects: glow is drawn into the meshes and textures, not with bloom.
  - The hub covers a small part of the view, so its see-through layers are cheap. That stops being true if it
    grows.
- The band: a Blender model in the P8 pipeline (`art/`), on the order of 2k triangles, emissive edges.
- Checked with `./dev.sh look` against the concept image (editor and `eye`), headset as the final word.

## Data model

- Constants in code for every threshold above, in one place (`Hands.cs`), so tuning on the headset is one file.
  They aren't user settings until a user needs one.
- The hub remembers its last page per session only. Nothing is saved to disk in v1, since tile arrangement is
  Future work. When that work comes, the layout belongs on the headset in `persistentDataPath/hub/layout.json`,
  next to the keyboard's layout. It doesn't belong with zr-host's window layouts, because it has nothing to do
  with host windows. The roadmap's "layout kept by zr-host" line is changed then, with the reason.

## Slices

Each one is tried on the headset before the next begins.

1. **Hands in zr.** Tracking on, hands drawn, pinch ray, click, drag, right click, scroll, fist grab and Edit on
   panels; automatic switching; tracking-loss release. The flat hand menu stays as it is, still working with the
   ray. Exit: H1–H5.
2. **Wrist summon and poke on the existing menu.** The watch pose opens the menu above the left wrist, drawn in
   the scene, and the right index finger pokes its rows. With controllers it stays above the left controller.
   Row-building is split from drawing. Exit: W1–W4, H6.
3. **The hub look.** Band model, light cone, icon ring, centre, list panel, status and media tiles, toast slot;
   `look` against the concept; budget. The overlay hand menu is removed. Exit: W5–W6, and the user's own call on
   the look.

## Acceptance criteria

Measured on the headset with 6 panels streaming over USB, reported as p50/p95 where it says so.

| # | Criterion |
| --- | --- |
| H1 | Click accuracy: a test window of 40 targets of 0.86° each (24 px on a panel at 1 m, ~1.5 cm; 45 px at 1.84 m; `./dev.sh targets <label> <px>`), clicked at normal speed. At least 85% hit on the first pinch, and the miss distance is reported. Same test with the controller for comparison. Revised 2026-11-06 from 95%, the user's call: measured on Quest 2 the hand hit 88-90% (one run 72%), the controller 90-100%; the misses are the hand's tracking jitter held still (spread 10-14 px at 1.84 m against the controller's 6-7), with the pixel path checked to 1 px and higher tracking frequency no better. The controller stays the precise option |
| H2 | Pinch drift: 50 clicks on a text field produce no drag, so no selection appears |
| H3 | Tracking loss mid-drag (hand behind the back): button up reaches the host within 250 ms in 20 of 20 tries; no stuck button |
| H4 | Switching: picking up a controller and putting it down 10 times, the right source drives input each time within 0.5 s; no stray clicks |
| H5 | Cost: hands on and drawn add at most 0.5 ms app GPU p95 and 1 ms Unity main thread p95 against hands off. The higher tracking frequency is measured separately |
| H6 | Hub text legible at the specified size: the user reads every row on the headset; `look eye` capture kept |
| W1 | Summon: watch pose → hub visible p50 ≤ 350 ms, p95 ≤ 500 ms (logged from pose start to first frame shown) |
| W2 | False summons: none in 5 min of typing on the laptop keyboard with hands tracked, and none in 5 min of working panels with the pinch ray |
| W3 | Poke: 50 presses on 0.024 m rows; at least 95% press the intended row; no double presses; the hub doesn't move under the finger |
| W4 | Every hand menu action reachable from the wrist (window show/hide, launch, notifications, media, volume, Wi-Fi, Bluetooth, Link, Environment, Theme, Console) |
| W5 | The open hub adds at most 0.8 ms app GPU p95, at most 60 draw calls, and no stale frames at 90 Hz in a 30 s `budget` run |
| W6 | `./dev.sh look` against `wrist hub concept.png`: the side-by-side kept in `logs/`; the user's call on the look |

## Open questions

Each has a recommendation, which this spec already assumes.

1. **Grab with hands: fist, or pinch on the panel's frame?** Recommended: fist, because the frame is thin and a
   pinch on it is easy to miss into the window.
2. **Scroll with hands: middle pinch and drag?** Recommended, since index pinch and drag must stay a mouse drag
   for selecting text. Alternative: scrolling only by poking a panel's edge strip.
3. **The hub's centre: a clock over a small Hub core?** Recommended as zr's own stand-in for the concept's globe.
4. **Should the hub replace the controller hand menu too (slice 3)?** Recommended: one menu, so it is built and
   kept up once.

## Future work

- Tiles arranged by dragging them, kept on the headset (ROADMAP P6 "dashboard the user arranges").
- A laptop tile: CPU, memory, temperature, as the concept's "System Status". It needs a new `system` status module
  in zr-host (a /proc and hwmon poll, timed like the others).
- Media artwork on the media tile (MPRIS `artUrl`, sent as a small image).
- Pinning the hub in the world, by tapping the band.
- Typing on the VR keyboard with fingertips and pinches (keyboard spec, Tip point).
- Icons on the Apps page and the tray (ROADMAP P6, VR UI polish).
