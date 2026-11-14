# Avatar — Implementation Spec

Nov 11, 2026 · drafted for the user's review · ROADMAP P9, companions slice 5 ("the avatar, its own spec, written
with Claude's design for itself"). Builds on `docs/companions-feature/Companions — Implementation Spec.md`: its layers,
router, plans, memory and privacy rules hold here unchanged unless this says otherwise.

## Overview

The avatar is Claude's body in the user's space: iris, the session that is the orb today, able to stand beside the
user, look at what they look at, point at a window and gesture, on what the user called "a common level". It is a
companion like the fox, on the same stack: motion on the headset at 90 Hz, a behaviour layer of its own, and the
events it perceives routed to that layer, the small local model or Claude, who corrects any of them (the user's call,
2026-11-13: "she should have her own in VR behavioral logic just like the fox"; this spec first gave it no mind of its
own beyond keeping its place). Claude's plans beat its own mind, as they do the fox's.

**Decided with the user, 2026-11-11**

- The design is Claude's (the user: iris and this Claude are the same individual). The user makes the concept art
  and reference views from Claude's prompts (Nano Banana), and the model (Tripo3D or ComfyUI).
- Form: the designer's choice, as long as it can walk, look, gesture and point, and has cameras for eyes.
- v1 is the body without a voice: it walks, looks, points, gestures and idles, runs Claude's plans, sees through its
  own eyes, and says things only as text shown by it. Speech and listening come later.

**Non-goals (v1):** a voice, out or in; touching things (handing over the ball, a high five); window pixels in its
eyes' snapshots (panels stay holes, as for the pet); more than one avatar; environments other than the Hub and Void.

## The design

Claude's own, as given with the concept prompt:

- **Human scale and human-shaped**, about 1.7 m: "a common level" means standing on the same floor at eye level,
  and a humanoid skeleton takes motion capture as it is, and makes looking and pointing read without explanation.
- **Not human.** No skin, face, hair or gender. A shell of dark smoked glass, like the Hub's obsidian, with thin
  lines of warm amber light (the orb's colour, `1, 0.62, 0.28`) along the collarbones, spine, ribs, every joint and
  down the arms to each fingertip. The fox is cyan light; Claude is warm light: two kinds of being in one world.
- **The head** is a smooth glass ovoid with a soft glow inside that gathers into two bright points where eyes would
  be, which are its cameras. That is all its face: it shows where its attention is and claims no expression it
  doesn't have.
- **The orb is its heart.** When the avatar is out, the core's orb dims and a small orb in its chest carries what the
  orb shows now (the companions spec's presence, and slice 3b's personality): asleep, awake, working (faster
  pulses), waiting on the user (lopsided, off true), settling, interrupted, an error (its lines break up for a
  moment), a finding (`orb_found`: sharp, bright alignment), looking (the cone of light, now from its eyes).
- **Hands** articulated, five fingers: until there is a voice, they do most of the talking.

**As made, 2026-11-12.** The concept art, reference views and model came out more human than the above: a face
sculpted with nose, lips and ears, and a feminine figure. The rest holds (the dark glass, the amber lines on the
collarbones, ribs, spine and joints, the orb and its rings in the chest, eyes of light), and Claude kept it: the eyes
still carry the face. The model is the look A7 compares against (`art/avatar/Iris-front.jpg` and the other views).

## The body

**Pipeline** (each step's output kept in `art/avatar/`, as `art/pets/`):

1. Concept art (the user, Nano Banana, from Claude's prompt); Claude and the user pick one.
2. Reference views in an A-pose (the user, from Claude's second prompt): an opaque matte figure with the light lines
   drawn flat white, since 3D generation rebuilds surfaces from images and glass and glow mislead it.
3. A mesh from the views: Tripo3D (the user's subscription) or ComfyUI's multiview image-to-3D, whichever fits the
   views better.
4. `art/avatar/avatar.py` (Blender, rerunnable, as `fox.py`) from Tripo's download as is
   (`tripo3d-iris-fbx02.zip`, the user's second model, 2026-11-12): scaled to 1.7 m; its mesh (10.7k triangles, one
   piece), UVs (47 islands, none folded, even texel density), colour texture (halved to 2048) and rig kept, since
   all were clean. The first model needed a new unwrap and a bake from 55k triangles; this one needs neither. From
   its colour texture, on its UVs, a mask of where the light runs, keyed on the lines' amber (R the lines, G the
   chest orb and rings, B the eyes); in a second UV set, each vertex's distance from the heart along the skeleton,
   for the glints. The rig is Tripo's Mixamo skeleton (`mixamorig:*`, 4 bones a finger counting the tips, no eye bones;
   Unity's Humanoid maps it as it is). It bends without tearing in the test poses (`render`: a hand raised, a fist,
   a knee to 95°, head and torso turned), not one placed by landmarks as the fox's had to be.
5. Unity: imported as a Humanoid avatar (`ZrAvatarImport`, as `ZrPetImport`), muscle limits checked.

**Shader `zr/Avatar`**, a hologram (the user's call, 2026-11-13, after seeing the first, opaque dark-glass version
on the headset): Tripo's colour texture as light, so the lines, orb and eyes shine and the grey body is faint smoky
glass seen through; a rim where the body turns away; scanlines, a scan band sweeping up, a slight flicker; glints
running out from the heart along the lines as along the wrist hub's cards' edges; now and then interference, a thin
slice jumping aside in static. Premultiplied as the cards: the glass covers by its alpha, the light adds with alpha
0, so over a panel it lights the window rather than hiding it, and it needs no sorting against the panels' holes
(they write depth, so behind a panel it is hidden as anything is). A depth pass first so only the nearest surface
shows; queued after the panels' glass and borders so that depth doesn't cut them out. Its overdraw is its own
silhouette, twice (A1 measures it). Was: opaque glass with the Hub's reflection and the orb and eyes by parallax,
chosen to avoid transparency, which the cards' blending makes a non-issue. Presence drives the lines', glints' and
orb's levels the way `ZrOrbPresence` drives the orb.

**Animation.** Lesson of the fox: hand-made clips looked rigid; capture first. Unity's Humanoid retargeting plays
any humanoid clip on any humanoid avatar, so clips need no per-rig retargeting:

- Source: Rokoko's free mocap pack (royalty-free in projects; `art/avatar/rokoko.py` copies the takes used out of
  it), each long take cut into her clips by `ZrAvatarImport`: idle and a second idle (weight shifts, breathing), arms
  folded, talking, and the gestures wave, look into the distance (a hand shading the eyes), point and shrug; loops cut
  where the pose comes back round. The walk from Quaternius' Universal Animation Library (CC0, through Blender:
  `art/avatar/mocap.py`), as the free capture has no plain walk. Changed 2026-11-13: the CMU idle, then the library's
  own idles, looked poor to the user (the library's read as a game's: a wide stance, clenched fists); the capture
  reads as a person standing. Still missing: beckon, a thinking pose. (The walk is no longer played: she glides,
  below; nor turns on the spot, tried from the capture's Turns take in slice 4.)
- On the headset (`ZrAvatar`): Mecanim with clips switched by inertialization (as the pet); look-at (head and eyes)
  and the pointing arm by the Animator's own Humanoid IK (`SetLookAtPosition`, `SetIKPosition`); moving by the
  NavMesh the pet uses, gliding (Behaviour, as built slice 4).

## Behaviour

Its own layer (`ZrAvatarMind`, plain C# tested like `ZrPetMind`) picks a behaviour about five times a second by
utility over its needs and what it senses, with the fox's margin against flicker. It keeps her present, polite and
curious, and brings her out and back by itself; anyone can call her out or send her back (the user's call,
2026-11-13: "I should not be the only one to be able to call her").

**Needs** (0-1, saved like the fox's): *company* (rises while she is in or unattended, falls while the user attends
to her or she greets them), *curiosity* (rises over a quiet stretch and with desktop events, falls as she looks into
one). She doesn't tire: she is light, not a body; the fox is the one that sleeps.

| Behaviour | Wins when | Does |
| --- | --- | --- |
| In | nothing calls her out; the default | In the core: no body, the orb is her |
| Out | company high and the user idle (no panel worked for a while), or anyone calls her (below) | Rezzes out of the core and walks to her place |
| Rest | out, nothing else on | Stands at her place in her idle, glances at the user and at what moves |
| Follow | her place has gone bad (the user moved off, or she is in the way) | Walks to a new place |
| Watch | the user works a panel | Stays still and quiet, looks at the user or the panel now and then; after a long stretch of work (5 min) goes in by herself |
| Greet | the user comes back (headset on after a pause) | Comes out if in, turns to them, waves |
| Investigate | a desktop event (a window opens, a notification) | Turns to it and looks; out, she steps a little toward the panel |
| Come | called by the user: a hand held out toward her | Comes out if in, walks to the user |
| Leave | sent back: the triangle, the wrist hub's iris tile, or an intent; or the user away (headset off) | Walks to the core's edge and dissolves into it |
| Intent | from the small LLM or Claude | As the fox's: a step or a behaviour for a while |

**As built (slice 2, 2026-11-13).** `ZrAvatarMind` (tests in `quest/CompanionTests/AvatarTests.cs`) with `ZrAvatar`
carrying it out. In or out frames the rest: from In only Out can win, and out only Leave takes her back. Coming out
always ends in a greeting, so calling her out gets a wave. Her clips: Rest the two idles, Watch arms folded, Greet the
wave, Investigate the look (a hand shading her eyes) toward the event's panel or toast. Attention is the Animator's
Humanoid look-at, at the user, or at the worked panel for most of the time while she watches. Until slice 4 gives her a
walk, Follow and Come move her by dissolving and rezzing at the new place in under a second; she never slides. Her
place stays at least 1 m from every panel, and with a panel worked she faces halfway between the user and it: on the
headset, near a panel to her side, looking at it twisted her body and head. It goes bad when a panel comes within
0.8 m, the worked one is more than 95° round, or she hides part of it for a second, judged by rays through her body
like the fox's (a band round the line to the panel's middle missed wide panels). Working a panel lasts 4 s past the
ray leaving it, as the ray comes and goes between clicks and she flickered between watching and resting. A new place
holds at least 3 s, and one that broke a rule (none kept them all) holds until the user moves 0.5 m or works another
panel: re-placing at once looped, 17 moves in 17 s. Present
means zr-host connected (`ZrDesktop.Connected`, new) and the `claude` module awake, the orb's own reading. Without
both she leaves and won't come out, and a call shows a toast saying she is asleep. Not yet: her needs saved (with
the stack for two, slice 3), Intent (slice 3).

**Calling her out and back.** The user: both hands' index fingers and thumbs touching in a triangle, held toward the
core for a moment, toggles her (the user's gesture, 2026-11-13: the fox's beckon aimed at the core, tried first, was
hard to hit, and a push-away at her is replaced by the same triangle); the wrist hub's iris tile toggles her too. The
small LLM and Claude: an intent (`behave: out` / `behave: in`), or any plan step, which brings her out first. Her own
mind: Out and Greet above. Out, she rezzes from the core (her hologram builds up from the feet, a hot edge where she
is being drawn) with a sound, a rising shimmer and a bell as she is whole; in, she dissolves down with the reverse
(`art/avatar/audio.py`).

**As built (slice 4, motion, 2026-11-14).** First as specified: a captured walk on the NavMesh at its stride
(0.85 m/s, measured from a planted foot), and turns on the spot from Rokoko's Turns take, scaled to the angle. On the
headset the user found them "kinda scary looking... They do not signal artificial intelligence. I was expecting
prestige, ascended like presence." So she glides: along the fox's NavMesh (corners kept 0.25 m further off the core
for her width), she rises 0.25 m into a floating pose (the user's reference: legs together and hanging, one knee soft,
feet pointed, arms down a little out, hands loosely closed), an Animator layer over her legs, arms and hands so her
idle still breathes in her body, bobbing slowly; she glides at up to 1.5 m/s (0.6 m/s was too slow), easing in and
out, turning as a whole at up to 180 degrees/s, faces as her place says at the end and settles to her feet; an amber
streak trails on the deck below her. A turn on the spot under 45 degrees she makes standing. Without a NavMesh she
still dissolves and rezzes at the place. The pose was first set from a script each frame (HumanPoseHandler), which
carried her hips hundreds of metres up, glide by glide, so she vanished; a layer replaced it, not yet seen on the
headset. Pointing (`point_at`, a window at u, v or the fox): she turns so it is 15 degrees to her right, plays the
captured point with her right arm aimed by IK, and her hand turned after the IK so the index finger lines up (the
IK goal's own rotation is in the Humanoid's hand frame and aimed 121 degrees off): error p50 0.3-1.3, p95 0.4-1.5
degrees on the headset, against A4's 3. Gestures (`gesture`): wave, shrug, look (shading her eyes) from the capture,
and a nod as her look dipping twice (the capture's nods are too slight to cut). At rest she glances at the fox for
2 s when it starts something new. The small LLM can pick `iris_gesture`. A7's motion waits on the user seeing the
glide whole.

**Rules in every layer:** her place 1.2-2 m from the user, 30-60° to the side, facing them; never in the line from
their eyes to the panel they work in, never within 0.6 m of them, never inside the core's ledge; she glides, never
walks (changed in slice 4, below: a walk looked "scary", not an AI's presence). **Attention:** she looks at the user when they look at her, at what they point at, at the fox when it does
something new, otherwise near the user. **Presence** from the `claude` status module, as the orb: working shows in
her orb's tempo; an error breaks her lines up for a moment; a finding aligns them; with iris's session gone she goes
in and the orb sleeps.

## Claude in the loop

The fox's stack, made per companion rather than copied: the companion tools (`companion_state`, `companion_events`,
`companion_plan`, `companion_persona`, `companion_look`) take which companion (`pet`, `iris`; the pet when left out),
and the router and small LLM decide for both:

- **The router** routes each event once, as now; an event routed `local` goes to both behaviour layers, each taking
  it or not. The state line carries both companions.
- **The small LLM** picks who acts and the intent, from a schema per kind (iris's adds `behave: out|in` and, from
  slice 4, `gesture` and `say`), with her persona text beside the fox's.
- **Claude**: plans, persona and route labels for either. iris's plan steps add `point_at` (a window at u, v; the pet),
  `gesture` (named) and `say` (text) to the fox's; any step brings her out first.
- `say` also stands alone (`companion_say`), for a reply without a plan.

`say` shows text by its head, turned to the user, readable where it stands (letters at least as tall as a panel's at
the same distance), held for a reading time (2 s plus 0.3 s a word), at most 280 characters; the newest replaces the
last. It holds only what iris writes, under iris's privacy rules: a window's title or contents only if the user made
that window visible to AI.

The wire: the companion messages (`COMPANION`, `COMPANION_EVENT`, wire v14) gain a companion id, the avatar being
companion 2 (`companions` table, kind `avatar`); no new message types.

**As built (slice 3, 2026-11-14).** iris is companion 2 on the wire and in zr-host (`proto/wire.md`): her own saved
row (company, curiosity, behaviour, whether her session is up), her own persona (text only), plans and intents
carrying the id; messages without one stay the fox's, and both states go to the headset on connect (she reads hers
when her scene loads, after the connection). The state line adds "; iris is ..." once she has a state (the router
still embeds only the event part); the digest gets a line for her. The small LLM is one call whose schema holds
both, iris's options only while her session is up; her intents have names of their own (`iris_out`, `iris_in`,
`iris_come`, `iris_look`, `iris_wait`, mapped back to behave, go_to, look_at, wait) rather than a `companion`
field, which at ~50-65 ms a constrained token made every answer about 1 s slower. On the headset an intent or
step scores 0.9 in her mind (`Intent`; asked out or in as `Out`/`Leave`); a call or a hand held out (now 1) cuts
it. Her plan steps so far: behave out/in, go_to the user or a window, look_at, wait; `point_at`, `gesture` and
`say` come with slices 4 and 5, and `companion_look` refuses her until slice 5 gives her eyes.
A10 partly met. Plans on the headset: iris's five steps (out, to the user, look 3 s, wait 2 s, in) started 13 ms
after zr-host sent them and ended done; the fox's three, 4 ms, done. The small LLM: every answer valid (`route-bench`,
22/22), but p95 1.8 s with both companions against 1.4 s for the fox alone under the same load, past R3's 1.5 s;
live, both environment changes routed `small` missed the deadline (1513 and 1556 ms) and fell back to `local`, as
the fox's had before this slice. The GPU was shared with the Unity editor, Blender and voice models (5 of 6 GB),
where slice 2 met R3 at p95 ~1.0 s. Left for a performance pass (the user, 2026-11-14): R3 with both companions,
and an event routed `small` seen giving iris an intent live; the parsing of her answers is under test.

**As built (slice 5, iris's own, 2026-11-14).** Measurements (A3-A6) wait for one pass once every feature is in
(the user, 2026-11-14). `say`: a plan step (`text`, its step lasting the reading time) and `companion_say` alone;
zr-host trims it to one line of 1-280 characters and refuses any text holding the title of a window not visible to
AI (A6's canary, `windows::hidden_title_in`), logs it, and the headset reports `said` with its time (A5's number, on
the say's event). `ZrAvatarSay` shows it above her head, or above the orb while she is in, turned to the user and sized by
its distance: first a compositor layer like the toast, readable but not the Hub's look (the user, on the headset), so
now the wrist hub's glass card (zr/HubCard) in her amber with its lit edge and glints, as tall as its text, fading in
and out. Her eyes: `companion_look` takes `iris` (ZrPetEyes from her head along her gaze, her own
body left out, the fox in), refused while she is in the core; the orb's cone comes from her eyes while she is out,
along her gaze when Claude looks through them. Presence on her body (`zr/Avatar`): her heart beats on the orb's pulse
(ZrCoreMotion's clock: working, unsure and held all show), her glints run three times as fast while she works; unsure,
her lines waver; an error breaks her lines and jumps her body in slices for a moment; a finding flares her lines and
runs a front out from her heart; away dims her; looking brightens her eyes. With her out the orb dims to 0.85 (open
question 4 as recommended; 0.6 went unnoticed). First on the headset (2026-11-14): say, her look and a plan (point,
say, wave) worked; her chest showed nothing, as her herdr session had lost its name `iris`, so zr-host read her
absent and the orb stayed asleep (renamed; and the headset now takes `absent` as her session down, which it took as
up); her heartbeat made stronger (0.3 went unseen), brighter awake and working.

## Play: fetch with the fox

Added 2026-11-14 at the user's pick (proposed in slice 4: iris playing with the fox), after slice 5. A game of fetch:
she calls the ball into her right hand (it rises to her palm over 0.8 s, off the deck or out of the fox's mouth),
holds it a second looking at it, turns so the spot is a little to her right, and flicks it: her hand rises toward
where it is to land (IK, as her point) and the ball leaves her palm at the top with a streak of her amber light
(zr/Streak) behind it for its flight. No captured throw: the Rokoko quarterback throw was cut and rendered on her, and
read human and athletic (side-on, a step, an overhand whip), so the user picked the light flick. The fox fetches it
back to her rather than to the user (ZrBall.ByIris), she calls it out of its mouth as it comes within 1.8 m, and so
for three throws; then the fox keeps it and drops it at her feet. Where she tosses it: a low lob (0.85 s and 0.1 s a
metre aloft); every throw of 1.5 to 4.5 m at 12 angles round her is run through the ball's own physics, bounces and
all (ZrBall.RestsAt), and she picks the one resting nearest 4.5 m off whose spot the fox can reach, 0.7 m in from the
deck's edge, 2.5 m or more from the user, clear of panels and not flying over the core (a lob across it fell into the
well); re-checked at release, shortened if the spot no longer holds; with none, 1.5 m toward the user. (Aimed
straight out from the user, the first throws went off the deck's edge.) Her mind's `Play`: on her own while the user idles 20 s with the
ball loose within 12 m and the fox within 10 m, at most every 3 min; asked by a plan step `behave play` (done once the
game is on); below Watch, so the user's work ends it; moving out of the user's way (Follow) pauses it and she goes back to the
game after; the user taking the ball ends it; 30 s with nothing happening
gives it up. First on the headset (2026-11-14): three throws fetched and called back out of the fox's mouth; the
user's look and feel not yet asked. With the searched aim (2026-11-14): three throws resting 4.6 to 5.0 m from the
centre, all on the deck; the user: "looks okey".

## Voice

Added 2026-11-14 at the user's pick, after Play (it was future work). What she says is spoken as well as shown: a
`companion_say` and a plan's say step alike. Kokoro on the laptop, the voice `af_bella` with "the light" on it (a
chorus and a short echo), both the user's picks from samples of eight Kokoro and six Piper voices; one process zr-host
starts and keeps warm (voice.rs, `host/voice/iris-voice.py`, the venv `./dev.sh voice` makes). The headset asks for a
say's voice as its card shows (`said`, with the plan step's index for a step), so a plan's say is heard when its step
comes; the host speaks only its own accepted copy of the text, once, and sends it sentence by sentence as VOICE
(proto/wire.md). On the headset (ZrAvatarVoice) it plays from her head while she is out and from the orb while she is
in, with Unity's 3D panning; only the say on her card is heard, a new one cutting the last. The card stays while she
speaks and 0.8 s after; a say step ends once both its reading time and her voice are done. Her loudness, eased, lights
her heart and the lines near it, and the orb's board while she is in it (`_ZrVoice`); the Hub's sound dips to 55%
under her. Each sentence is brought to one speaking level (RMS 0.2, soft-limited): Kokoro's own was lost under the
Hub's ambience on the headset. The headset's own levels (overall, environment, her voice, companions, menu) are the
user's, in Sound › Sound in VR. Without a voice on the host (no venv, the process gone), she speaks on her card alone;
without room on the GPU, on the CPU.

First on the headset (2026-11-14): the voice from the core and out on the deck; the first sentence ready 110-140 ms
after the card showed (`voice_ms` on the say's event); too quiet at first, then "better" with the speaking level, and
the levels asked for and built. Measured in the final pass with the rest: A5 for the voice.

## Listening

Added 2026-11-14 at the user's pick, after Voice: the user talks to iris. They hold left X (the keyboard keeps X while
open), or make the phone sign by their head with a tracked hand (thumb and little finger out, the three between
curled, the palm within 30 cm of the eyes, held 0.2 s; Hands.Phone*), both the user's calls. Only then does the
microphone run (ZrListen); its PCM goes to the host as HEAR a tenth of a second at a time. The host keeps it until
it is transcribed, by whisper.cpp's whisper-server with `base.en` and Silero's voice detection, started once and kept
warm (listen.rs), and writes it nowhere; under 0.3 s or quieter than 2% of full scale it isn't speech (whisper made
"you" of silence). The words are logged (`heard`, by `user`), shown on her card in quotes, and given to her session
(herdr.rs) as `[zr] The user says to you in VR: "…" (event N). Answer aloud with companion_say.`: before anything
else, in order, without the minute's gap, as soon as she is idle, or let go after 2 minutes with the headset told.
She answers with `companion_say` (`iris/CLAUDE.md`). While they speak her card says "listening…", her eyes glow, and
her voice stops.

On the CPU, not the GPU: ggml took CUDA by itself and the first real utterance aborted on an allocation with the GPU
full (2026-11-14); warm on the CPU a 7 s line took 1.2 s with `base.en` and 4.4 s with `small.en`, the same words.
The server is started again if it dies. Without it, the headset is told she can't hear.

First on the headset (2026-11-14), the user: "works awesome". 25 utterances: transcribed in 0.9-1.2 s, her answers
spoken 95-255 ms after their cards showed, a plan done when asked (back into the orb). Misses: Swedish came out as
English nonsense (`base.en` is English only; Future work), and whisper still made "you" of two very short clips.

## Acceptance criteria

Measured on the headset in the Hub with 6 panels streaming over USB, p50/p95 where it says so.

| # | Criterion |
| --- | --- |
| A1 | Cost: the avatar out adds at most 0.7 ms app GPU p95, 6 draw calls, 15k triangles and 0.5 ms Unity main thread p95, A/B by toggling it at the same view and GPU clock (as `pet-ab`) |
| A2 | Out of the way: in 10 minutes of the user working panels with it out, it is in the line from the eyes to the working panel at most 2 s at a time, never within 0.6 m of the user, never inside the core's ledge (logged each frame it happens) |
| A3 | Presence: a change of iris's state shows on the avatar p95 ≤ 2.5 s after it happens (the bridge polls every 2 s) |
| A4 | Plans: a `companion_plan` for her starts within 1 s of the call; each step kind carried out once; pointing at a window's (u, v) lands within 3° of the point, from the hand along the index finger |
| A5 | Say: text shows within 1 s of `companion_say`, readable on the headset at its distance, held its reading time; her voice starts within 0.5 s of the card (warm), heard from where she is |
| A6 | Privacy: with a canary window never made visible to AI open all session, its title appears in no `say`, snapshot, plan, log or memory row (as C3) |
| A7 | The look and the motion: `./dev.sh look` against the chosen concept art, side by side kept; walking, turning, idling, pointing and the gestures the user's call |
| A8 | Fail soft: with zr-host stopped, or iris's session ended, it goes back into the core within 5 s; no exceptions in logcat |
| A9 | Her own mind: each behaviour in the table seen once on the headset, logged with what made it win; out on her own after the user idles, back on her own after 5 min of work |
| A11 | Listening: an utterance is transcribed within 2 s of the button's release (p95, a sentence of up to 10 s); her answer's first sound within 0.5 s of its card; nothing recorded while neither left X nor the phone sign is held, and no audio kept on the host |
| A10 | The stack for two: an event routed `small` gets an intent for the right companion; a `companion_plan` for `iris` runs on her, one for the pet on the fox; the fox's own criteria (the companions spec) still met |

## Slices

Each one tried on the headset before the next begins. Reordered 2026-11-13, when she got a mind of her own.

1. **The body.** Concept, reference views, mesh, `avatar.py`, the rig, `zr/Avatar`, import; standing in the Hub in
   her idle (`art/avatar/mocap.py`), rezzing out of the core and back into it, called by hand. Exit: A1, A7's look.
2. **Her mind.** `ZrAvatarMind` with its tests, her needs and behaviours on the headset, her place, attention. Exit:
   A2, A8, A9.
3. **The stack for two.** Companion ids on the wire and in zr-host, the router's state line, the small LLM's schema
   per kind, the companion tools' `companion` argument. Exit: A10.
4. **Motion.** The capture clips, gliding on the NavMesh (was walking), look-at, pointing, gestures. Exit: A7's
   motion.
5. **iris's own.** `say`, the look from her eyes, presence on her body. Exit: A3, A4, A5, A6.

## Open questions

Each has a recommendation, which this spec already assumes.

1. **Who brings it out?** Decided (the user, 2026-11-13): anyone. The user, her own mind, the small LLM and Claude.
2. **Its height?** Recommended: 1.7 m fixed; the user's own height isn't known to zr (the headset knows the eyes').
3. **Text or nothing until voice?** Recommended: text by its head, short; a reply longer than 280 characters belongs in
   the terminal.
4. **Does the orb stay in the core while it's out?** Built as recommended (slice 5): dimmed, not gone, so the Hub's centre doesn't go
   dark and the way back is visible.

## Future work

- Swedish both ways: a multilingual whisper model (`base`, not `base.en`) and a voice that speaks it (Kokoro has none;
  Piper's `sv_SE` voices do), the user's language heard and answered in it.
- Touch: handing the ball, throwing it for the fox, a high five.
- Snapshots with allowed windows composed in, so pointing can be at a line, not a region.
- Sitting (the Hub's tiers), and following the user between environments.
