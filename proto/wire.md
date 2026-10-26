# zr wire protocol v2

One TCP connection per headset. The host listens on `127.0.0.1:7600`; over USB the headset reaches it through
`adb reverse tcp:7600 tcp:7600`.

Every message is

```
u32 length   bytes that follow (type + payload)
u8  type
... payload
```

All integers are little-endian. Timestamps are `CLOCK_MONOTONIC` nanoseconds; `host_ns` means the host's clock,
`hs_ns` the headset's (`System.nanoTime()`).

| Type | Name | Direction | Payload |
|---|---|---|---|
| 1 | HELLO | host → headset | `u16 version` (2), `u16 width`, `u16 height` of the stream in buffer px, `u16 logical_width`, `u16 logical_height` of the window; sent again on resize |
| 2 | VIDEO | host → headset | `u32 frame_id`, `u64 presented host_ns`, then one access unit of Annex-B HEVC |
| 3 | PING | headset → host | `u64 t0 hs_ns` |
| 4 | PONG | host → headset | `u64 t0 hs_ns` (echoed), `u64 t1 host_ns` (received), `u64 t2 host_ns` (sent) |
| 5 | READY | headset → host | none: decoder and surface are set up; the host starts capturing |
| 6 | REPORT | headset → host | `u32 frame_id`, `u64 received host_ns`, `u64 decoded host_ns` |
| 7 | POINTER | headset → host | `u32 frame_id` shown under the ray, `f32 u`, `f32 v` in that frame's picture (0..1, top-left origin), `u8 buttons` held (1 left, 2 right, 4 middle) |
| 8 | SCROLL | headset → host | `i16 vertical`, `i16 horizontal` in 1/120 wheel notches; positive is up / right |

## Flow

1. Headset connects. Host opens the capture session and sends HELLO with the window size.
2. Headset creates its panel surface at that size, configures the decoder, and sends READY.
3. Host starts a fresh encoder (so the first frame is an IDR with VPS/SPS/PPS) and streams VIDEO.
4. Headset sends PING about once a second (a burst at start) and a REPORT for every decoded frame,
   converted to the host clock with its current offset estimate.
5. When the window changes size, the host sends a new HELLO on the same connection and waits for READY
   again. The headset releases its decoder *before* exposing the new size (Unity destroys the old surface
   once it sees it), rebuilds the panel surface and decoder, and replies READY; the host then starts a fresh
   encoder at the new size. `frame_id` keeps counting across sizes. REPORTs for old frames may still arrive
   in between.

## Input

The headset sends where its ray hits the panel as a point in the picture of the frame it is showing, not in
window pixels: it doesn't need the window's size, and the host maps the point with the logical size of the
run (frames since one HELLO) that frame belongs to, so a click during a resize still lands where the user saw
it. The window's position is read from Hyprland when the input arrives. Buttons are sent as the full held set
so a lost transition can't leave a button stuck; the host injects press/release for whatever changed.

The host paints the cursor into captured frames, so the user sees where the ray points in the window
itself. Hyprland draws it where the injected pointer put it.

## Clock sync

With `t3` the headset's receive time of a PONG: `rtt = (t3 - t0) - (t2 - t1)` and
`offset = ((t1 - t0) + (t2 - t3)) / 2`, so `host_ns = hs_ns + offset`. The headset keeps the offset from the
lowest-rtt sample of the last 16.

## Geometry

HELLO carries all the geometry the headset needs: buffer size for the surface and decoder, and logical
size (Hyprland layout px, before monitor scale) for the panel's physical size. Every logical size or scale
change also changes the buffer, which triggers a new HELLO, so geometry never needs its own message. The
window's position on the desktop stays on the host, which is where input gets mapped to global
coordinates (P3).

The host computes the logical size as buffer size ÷ the window's monitor scale (from Hyprland IPC), so it
always describes the frames that follow. Hyprland's own window size is the layout target, which runs ahead
of what the app has drawn during a resize. If Hyprland can't report the scale, the host assumes 1.

v2 added POINTER and SCROLL; v1 added the logical size; v0 was HELLO with buffer size only.

## Why not protobuf yet

Everything here is fixed-size and on the hot path, and the only consumers are Rust and Kotlin. Protobuf comes in
when structured control messages reach C# (window list, input, scene state).
