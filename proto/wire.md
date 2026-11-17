# zr wire protocol v16

The host listens on `127.0.0.1:7600`; over USB the headset reaches it through `adb reverse tcp:7600 tcp:7600`.
The headset opens one connection for the window list and one per window it shows. Separate connections keep
one window's large frame from holding up another's, and each window keeps the single-window flow below.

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
| 1 | HELLO | host → headset | `u16 version` (9), `u16 width`, `u16 height` of the stream in buffer px, `u16 logical_width`, `u16 logical_height` of the window; sent again on resize |
| 2 | VIDEO | host → headset | `u32 frame_id`, `u64 presented host_ns`, then one access unit of Annex-B HEVC |
| 3 | PING | headset → host | `u64 t0 hs_ns`; on a window's connection and on the window list's |
| 4 | PONG | host → headset | `u64 t0 hs_ns` (echoed), `u64 t1 host_ns` (received), `u64 t2 host_ns` (sent) |
| 5 | READY | headset → host | none: decoder and surface are set up; the host starts capturing |
| 6 | REPORT | headset → host | `u32 frame_id`, `u64 received host_ns`, `u64 decoded host_ns` |
| 7 | POINTER | headset → host | `u32 frame_id` shown under the ray, `f32 u`, `f32 v` in that frame's picture (0..1, top-left origin), `u8 buttons` held (1 left, 2 right, 4 middle) |
| 8 | SCROLL | headset → host | `i16 vertical`, `i16 horizontal` in 1/120 wheel notches; positive is up / right |
| 9 | LIST | headset → host | `u16 version`: first message of the window-list connection |
| 10 | OPEN | headset → host | `u16 version`, `u32 window`: first message of a window's connection |
| 11 | WINDOW | host → headset | `u32 window`, `u8 state` (0 closed, 1 listed, 2 shown), `u8 ai` (1 while the user lets AI see the window), `str app_id`, `str title` |
| 12 | RESIZE | headset → host | `u16 logical_width`, `u16 logical_height`: the window size the user dragged the panel to |
| 13 | PLACE | host → headset | `u32 window`, `f32 x, y, z` position, `f32 x, y, z, w` rotation: where this window's panel goes, in the panels' space (the headset's tracking space as it was when the environment started; panels stay put in it unless the user has them follow, ARCHITECTURE Moving in environments): where it was left last time, or where AI moved it |
| 14 | PLACED | headset → host | same payload as PLACE: the panel's pose after the user moved or resized it, or after a PLACE |
| 15 | SHOW | headset → host | `u32 window`, `u8 shown` (1 show on a panel, 0 take off its panel): the user picked the window in the switcher |
| 16 | APPS | host → headset | `u16 count`, then per app `str id` (desktop entry id), `str name`: the launcher's apps, sorted by name; sent once on the window-list connection, after the initial windows |
| 17 | LAUNCH | headset → host | `str id`: start this app (one APPS offered); its window opens shown |
| 18 | STATUS | host → headset | `str module`, `str state`: a status module's state (below); on the window-list connection after APPS, then whenever it changes |
| 19 | ACTION | headset → host | `str module`, `str action`, `str arg`: act on a status module (below) |
| 20 | AI | headset → host | `u32 window`, `u8 visible` (1 let AI see the window, 0 stop): the user's choice on the window's page |
| 21 | VIEW | headset → host | `f32 x, y, z`, `f32 x, y, z, w`: the user's head; `u16 count`, then per panel `u32 window`, its position and rotation as in PLACE, `f32 width, height` in metres. All in the panels' space as in PLACE, about once a second on the window-list connection, so AI can ask where things are |
| 22 | TEXT | headset → host | `str text`: type this into the connection's window (VR keyboard), through the user's keymap; `u64 sent_ns`: when it was sent, in host time (Clock sync), 0 before the clock is synced |
| 23 | KEY | headset → host | `str combo`: press this key in the connection's window, a `keymap.rs` name with `+`-joined modifiers (`Return`, `BackSpace`, `ctrl+c`); super combos are refused; `u64 sent_ns` as in TEXT |
| 24 | COMPANION | host → headset | `str json` (cut only at the u16 length): the pet's saved state, then the desktop events it reacts to (below), on the window-list connection |
| 25 | COMPANION_EVENT | headset → host | `str json`: the pet's state, its behaviour changes and reactions (below), on the window-list connection |
| 26 | VOICE | host → headset | `u64 id`, `u16 step`, `u8 last`, then s16le mono PCM at 24 kHz to the message's end: a piece of iris's voice for a say (below), at most a second each, on the window-list connection |
| 27 | HEAR | headset → host | `u32 utterance`, `u8 last`, then s16le mono PCM at 16 kHz to the message's end (at most 3,200 bytes, a tenth of a second): what the user says to iris while they hold left X or the phone sign (below), on the window-list connection |

`str` is a `u16` byte length followed by UTF-8 (the host cuts titles at 512 bytes, never a STATUS state).
## Security

Every connection, over USB or Wi-Fi, is paired and encrypted below the messages. The host makes a 32-byte pairing
key once (`~/.local/state/zr/pair.key`, hex, mode 600); `dev.sh pair` pushes it over USB into the app's files
folder. A connection starts with 16 random bytes from the headset, answered by 16 from the host. Each side derives
two keys with HKDF-SHA256: salt the headset's nonce then the host's, input the pairing key, info `zr headset to
host` and `zr host to headset`. From then on every write is one record: `u32 length` (little-endian) of what
follows, then the AES-256-GCM ciphertext and its 16-byte tag; the nonce is 4 zero bytes and the direction's record
counter as a little-endian u64, from 0. The messages below are the plaintext of those records, one message per
record. A record that doesn't decrypt ends the connection, so a peer without the key never gets past its first
message; fresh nonces per connection mean no recorded record can be replayed into another.

## Flow

Window list: the headset connects and sends LIST. The host answers with a WINDOW for each window it offers, then
one for every window that opens, closes, changes title or is shown or hidden, until the headset hangs up. Window
ids are the host's, start at 1 and are never reused while the host runs; after a reconnect the headset rebuilds its
panels from the fresh list. The host offers every window its policy allows (`~/.config/zr/policy.toml`); a denied
window is never sent, and one denied after a title change is sent as closed. A shown window has a panel and can be
opened (OPEN); a listed one only has its app_id and title on the headset, and OPEN for it is refused. Windows
named on the host's command line start shown; the headset shows and hides windows with SHOW on the window-list
connection, which the host confirms with a WINDOW in the new state. A stream ends when its window is no longer
shown. AI visibility works the same way: off for every window, turned on or off only by the headset's AI message and
confirmed by WINDOW; the host shows AI (`zr-mcp`, through its scene socket) a window's title only while it's on.

Launcher: after the initial windows the host sends APPS: the desktop entries a launcher would show, minus apps
whose windows the policy denies by app_id. LAUNCH starts one (`uwsm-app`, as the desktop does). The next new window
whose app_id the entry names (StartupWMClass, entry id, Exec program) is shown; failing that, the first new window
within 15 s of the launch, since web and terminal apps get app_ids no entry names.

Status modules: the host polls them once a second (and right after an ACTION) and sends a module's state when it
changes; notifications are sent as they arrive. A state is lines of tab-separated fields: a summary line, then list items. Empty means unavailable, or
hidden by the policy's `hide_modules`.

| Module | State | Actions (`action arg`) |
|---|---|---|
| battery | `percent, charging\|discharging\|full\|empty\|unknown, minutes left` (empty if unknown) | none |
| wifi | `enabled 0\|1, ssid connected to, signal %`; per saved network in range, strongest first: `connection, ssid, signal %` | `enable 0\|1`, `connect <connection>` |
| bluetooth | `powered 0\|1`; per paired device, connected first: `device, connected 0\|1, name` | `power 0\|1`, `connect <device>`, `disconnect <device>` |
| volume | `percent, muted 0\|1` (default output) | `set <percent>`, `mute` (toggles) |
| media | `player, Playing\|Paused\|Stopped, title, artist` (the playing player, else the first) | `play-pause`, `next`, `previous` |
| tray | `count`; per tray item `item, key, name` (key: its watcher entry, D-Bus name and path), each followed by its menu's entries `entry, menu id, depth, enabled 0\|1, label` in menu order, submenus beneath their parent one deeper, separators left out | `activate <key>` (the icon's click), `menu <key> <menu id>` |
| theme | `name, dark\|light` (the current Omarchy theme); per palette key `key, #rrggbb`, as `omarchy-theme-color --all` resolves them | none |
| notifications | `count`; per notification, newest first (at most 20): `id, app, summary, body, unix seconds` (body as plain text). A notification that expires on the desktop stays; one closed there goes | `dismiss <id>`, `clear` |
| claude | the companions' Claude session (herdr.rs, `iris`): `absent\|idle\|working\|blocked\|done\|unknown`, or `looking, user\|pet` for a few seconds after Claude read the scene or the pet; then a second line, `events, <errors>, <interrupts>`, counted since zr-host started (an increase is one happening, so a poll misses none); the orb shows it (ZrOrbPresence) | none |
| environment | `name` of the environment the user picked on the headset (the headset owns the list; empty: none picked yet, the headset shows its default). Kept in `~/.local/state/zr/environment` | `set <name>` |

Companion (docs/companions-feature): right after the status modules the host sends COMPANION with the pet's saved
state, `{"type":"state","kind","name","state":{...},"persona":{...},"updated":unix ms}`, or `{"type":"state","updated":0}`
when it has none (`persona`: what Claude set with `companion_persona`, `{"text","rates":{"energy","curiosity",
"affection","play"}}`, each part left out when unset; a change comes as `{"type":"persona","persona":{...}}`), then a
`{"type":"plan","id","seconds","steps":[{"intent","target","window","behaviour","emote","seconds"},...]}` (Claude's
plan: steps as intents run in turn, `target` user, rail or window, over after `seconds`),
`{"type":"look","id"}` asking for a snapshot from the pet's eyes (`companion_look`), and a
COMPANION per desktop event the router doesn't ignore: `{"type":"event","id","kind","sent_ns",...}` with `kind`
`window_opened` (`app_id`, `window`, `shown`), `window_closed` (`app_id`, `window`), `notification` (`app_id`), `media_started`
and `media_stopped` (`app_id`: the player), `theme_changed` and `environment_changed` (`name`). An event carries no
title, summary or body, and nothing of a window or app the policy denies. `sent_ns` is host time. The headset sends
COMPANION_EVENT with its state (`{"type":"state",...}` as above without `persona` and with `tracking`, the pet's
`[x,y,z]` in the panels' space as VIEW's poses are; every 5 s and on each behaviour change, once it has the host's), each behaviour change `{"type":"behaviour","from","to","at","event"}` and a reaction
that isn't one `{"type":"reaction","from","to","at","event"}`, a plan's `{"type":"plan","id","outcome","step","at"}` (`started`, then `done`, `cut`, `aborted`,
`expired` or `refused`, at step `step`), a look in order as
`{"type":"look","id","part","parts","jpg"}` (base64 JPEG, in parts of 3800 characters: the host takes no message over 4096 bytes) or `{"type":"look","id","error"}` (an ear for an event while busy or asleep). `at` is host
time from the clock sync on this connection (0 before it), `event` the id of the desktop event answered (0 for none).
The host keeps the state when its `updated` is at least that of the one it has, and logs everything else in
`companions.db`; an answered event gets its outcome and reaction time there. The headset keeps its own copy and
takes the host's only when it is newer.

Since slice 2 (same version: new `type`s inside the same JSON, which each side ignores until it knows them): the
headset also sends what it perceives, `{"type":"perceived","kind","at"}` with `kind` `beckoned`, `stroked`, `poked`,
`attended` (looked at a second or more), `returned` or `threw_ball` (the fetch game, slice 3c), each kind at most once
per 5 s (`threw_ball` once a minute), which the host routes and
logs like a desktop event. For an event routed to the small LLM the host may send an intent,
`{"type":"intent","id","event","on","intent",...}`: `event` the event it answers, `on` its kind, `window` its window
if it has one, and `intent` one of `go_to` (`target`: `user`, `event` or `rail`), `look_at` (`target`, `seconds`),
`behave` (`behaviour`: `rest`, `explore`, `play` or `sleep`; `seconds`), `emote` (`emote`: `chirp`, `query`,
`content`, `sigh`, `ears_perk`, `ears_flat`, `tail_wag`, `play_bow`, `stretch` or `look_around`), `wait`
(`seconds`); seconds 1-15. The headset answers with how it ended, `{"type":"intent","id","outcome","at"}`,
`outcome` `done`, `cut` (a gesture at the pet, or a newer intent), `expired` or `refused`, kept as that intent's
outcome in `companions.db`.

Since the avatar's slice 3 (the stack for two, same version): two companions, each a row of `companions`: the pet
(id 1, kind `fox`) and iris (id 2, kind `avatar`). `state`, `persona`, `plan`, `look` and `intent` carry `companion`,
its id, either way; a message without it is the pet's, as before. The host sends both states on connect, the pet's
first. Desktop events carry none: both companions get them. iris's state is `{"type":"state","companion":2,"kind":
"avatar","name":"iris","state":{"company","curiosity","behaviour","environment","present"},"tracking","updated"}`
(`present`: her session up), sent every 5 s and on each behaviour change; her behaviour changes, intent and plan
outcomes are the pet's messages with `"companion":2`. Her intents: `behave` (`behaviour` `out` or `in`, no seconds),
`go_to` (`target` `user`), `look_at` (`user` or `event`, `seconds`), `gesture` (`gesture` `wave`, `nod`, `shrug` or
`look`; slice 4), `wait`; her plan steps the same, with targets `user`, `rail` (look only), `window` and `pet` (look
and point only), plus `point_at` (`target` `window` with `window`, `u`, `v` 0-1 from the panel's top left, or `pet`),
and no `emote`. The small LLM offers her only while her last state
says `present`. Since her slice 5 (same version): a `look` for her (`"companion":2`) is from her eyes, answered with
`{"type":"look","id","error"}` while she is in the core; a plan step `say` (`text`, at most 280 characters, shown
for its reading time); and `{"type":"say","companion":2,"id","text"}` (`companion_say`: shown by her, or above the
orb while she is in), answered by `{"type":"said","companion":2,"id","at"}` once it shows.

Her voice (v15): `said` asks for it, for a say on its own (`step` 0 or left out) and for a plan's say step (the plan's
`id` and `step`, the step's index from 1, sent as the step begins). The host speaks only text it accepted itself (a
`companion_say` or a plan's say step, checked when they came), each once, and sends it as VOICE with the same `id` and
`step`, sentence by sentence; `last` on the final piece, which may be empty (nothing could be spoken). Without a voice
on the host no VOICE comes, and the card is all there is.

Listening (v16): HEAR carries the user's words to iris as they are recorded, `last` on the final piece; utterance
numbers are the headset's. The host keeps the audio only until it is transcribed, then sends
`{"type":"heard","companion":2,"id","text","error"}` (`id` the event it was logged as, 0 and `""` for none):
`text` what it heard, or `error` why nothing will come of it (nothing caught, no whisper, her session down). Once
her session is given the words, `{"type":"heard","companion":2,"id","given":true}`; her answer comes as a `say`.

Layout: when a pose was saved for a window, PLACE follows the first WINDOW that shows it (not later ones, which only
carry a new title). The headset sends PLACED on the window-list connection whenever the user finishes moving or
resizing a panel, and when a resize from a handle shifts it. The host keeps the pose per app, with the window's size
then, in `~/.local/state/zr/layout.json`; the next window of that app is sized to it on zr-0 and placed there.
Several windows of one app take the app's saved layouts in the order they're open.

Per window:

1. Headset connects and sends OPEN. Host opens the capture session and sends HELLO with the window size.
2. Headset creates its panel surface at that size, configures the decoder, and sends READY.
3. Host starts a fresh encoder (so the first frame is an IDR with VPS/SPS/PPS) and streams VIDEO.
4. Headset sends PING about once a second (a burst at start) and a REPORT for every decoded frame,
   converted to the host clock with its current offset estimate.
5. When the window changes size, the host sends a new HELLO on the same connection and waits for READY
   again. The headset releases its decoder *before* exposing the new size (Unity destroys the old surface
   once it sees it), rebuilds the panel surface and decoder, and replies READY; the host then starts a fresh
   encoder at the new size. `frame_id` keeps counting across sizes. REPORTs for old frames may still arrive
   in between.
6. When the user resizes the panel, the headset sends RESIZE once, when the gesture ends (its frame previews the
   size meanwhile). The host resizes the window in Hyprland, the app draws at the new size,
   and step 5 follows. The panel keeps its old size until that HELLO, so it always shows what the app drew,
   including when the app refuses or rounds the size. The host resizes only windows it moved to zr-0; others
   stay as the user's layout has them.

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

The Quest 2's HEVC decoder takes no picture side under 128 px, so the host pads a smaller window with black on the
right and below. HELLO's buffer size is the window's own; the headset configures its decoder for the padded size and
shows only the top-left.

The host computes the logical size as buffer size ÷ the window's monitor scale (from Hyprland IPC), so it
always describes the frames that follow. Hyprland's own window size is the layout target, which runs ahead
of what the app has drawn during a resize. If Hyprland can't report the scale, the host assumes 1.

v16 added HEAR (talking to iris) and `heard`; v15 added VOICE (iris's voice) and `said`'s `step`; v14 added COMPANION and COMPANION_EVENT, and PING on the window list (the pet's reaction times); v13 added TEXT's and KEY's `sent_ns` (input → response latency, P7); v12 added TEXT and KEY; v11 added VIEW and PLACE from AI; v10 added AI and WINDOW's `ai`; v9 added STATUS and ACTION; v8 added APPS and LAUNCH; v7 added SHOW; v6 made WINDOW's flag a state (listed or shown); v5 added PLACE and PLACED; v4 added RESIZE; v3 added LIST, OPEN and WINDOW (multiple windows); v2 added POINTER and SCROLL; v1 added the logical size; v0 was HELLO with buffer size only.

## Why not protobuf yet

Everything here is fixed-size and on the hot path, and the only consumers are Rust and Kotlin. Protobuf comes in
when structured control messages reach C# (window list, input, scene state).
