# zr — Architecture

XR desktop for Hyprland on Meta Quest 2. Linux windows become live, interactive panels in a
headset-rendered 3D space.

## Decisions (2026-10-25)

| Area | Decision | Notes |
|---|---|---|
| Rendering topology | **Headset renders the scene (Option B)**; host streams individual windows | Head tracking is native/local; only window *content* crosses the network |
| Headset app | **Unity 6 LTS + Meta XR SDK** + native Android plugin for video | See "Engine choice" |
| Window capture | `ext-image-copy-capture-v1` (foreign-toplevel source) → dmabuf | Changed 2026-10-28: the target was direct client-buffer access through `zr-hypr`. Measured, Hyprland's copy costs p50 0.15 ms GPU per 1250x750 frame and 0.25 ms at 4K (~1-1.5% GPU per window at 60 fps), and most of its ~1 ms latency is waiting, not copying. That doesn't pay for explicit sync with every client and redoing what the copy composes (subsurfaces, popups, cursor). Parked in the roadmap's polish pass |
| Encode | NVENC **HEVC** low-latency, per window | Turing: no AV1 encode; Quest 2: no AV1 decode |
| Input | **Start:** uinput (absolute tablet + keyboard). **Target:** plugin injects per-surface (no cursor/focus stealing) | P5 per-surface pointer done 2026-10-28; uinput stays as the fallback (see Inbound pipeline) |
| Pointer feedback | **Headset draws the pointer** (a dot overlay layer at the ray hit, in front of the panels) | Changed 2026-10-28: was "no separate pointer on the headset; the captured cursor is the feedback". With P5 input the desktop cursor doesn't move, so frames carry none. The dot also tracks the current ray instead of lagging by a stream round trip |
| Hidden-window throttling | Dedicated **headless output** hosts VR windows | Clients keep receiving frame callbacks; arbitrary resolution |
| Transport | **TCP over USB (`adb reverse`) or Wi-Fi**, the headset holding a low-latency Wi-Fi lock while it streams; UDP/FEC not built | One TCP connection per window plus one for the window list (2026-10-26), instead of multiplexing windows on one: no head-of-line blocking between windows, and each window keeps the single-window flow. 2026-11-05 (P7): TCP over Wi-Fi measured within +15 ms of USB (video +3 ms p95 for one window, on par for six; typing → response +5.5 ms p95), so UDP/FEC, which the roadmap built only if TCP missed, isn't needed. Without the lock the Quest's radio sleeps between packets: typing → response p95 was 70 ms against 23 over USB, pings up to 328 ms; with `WIFI_MODE_FULL_LOW_LATENCY` 28 ms, and no throughput cost in alternated six-window runs. Network setup and the link monitor in VR: `docs/WIFI.md` |
| Link security | **Every connection paired and encrypted** (AES-256-GCM records, keys from a pairing key pushed over USB; `proto/wire.md`, Security); zr-host listens on all interfaces | 2026-10-29 (P7): beyond USB, window contents and input injection would otherwise be open to the whole network. USB is encrypted too, so both paths behave the same and Wi-Fi vs USB latency compares like for like. The firewall still decides who may connect at all |
| Windows offered | **Every window unless a policy deny rule matches** (`~/.config/zr/policy.toml`; built-in rules for password managers and auth prompts when there is no file). Offered windows are *listed* (app_id and title to the headset, nothing captured); only *shown* ones (named on `zr-host stream`, later picked in VR) move to zr-0 and stream | Changed 2026-10-28 (P6): was "only those named on `zr-host stream`". The user chose offered-unless-denied so the VR switcher and launcher can reach any window without editing a file first. Privacy by default now rests on listed ≠ shown (no pixels leave the host until the user shows a window) and on deny rules, which drop a window before its title is kept or sent |
| Frame geometry | Sent in HELLO per size change, not per frame; window position stays on the host | Changed 2026-10-25: was "each frame carries geometry". Size changes always come with a new buffer, hence a HELLO, and only the host uses position |
| Shell | VR-native shell fed by a host **shell bridge**: a native module per shell feature, on that feature's own backend; Omarchy's Quickshell left untouched | Policy file controls what is exposed. A mirror of Omarchy's own bar on zr-0 was tried and dropped 2026-10-29 (P6, roadmap): it worked, but a bar laid out for a monitor and a mouse can't adapt to VR. The cost of native modules: a bar plugin added later reaches VR only once zr has a module for it |
| Panel frame | Chamfered frame + smoked glass drawn in the scene **around** each overlay panel; hand-written URP unlit shaders; glow is geometry (additive strip with a soft falloff, whitening core), no bloom | 2026-10-28. The Quest pipeline has no HDR and full-screen bloom costs VR fill rate. The overlay covers anything drawn behind or over the window, so the frame can't shape the window itself. Values in one ScriptableObject (`ZrPanelTheme`) that frames read every frame; a runtime theme system waits for P6/P8 |
| Layout persistence | zr-host keeps panel poses per app (with the window's size) in `~/.local/state/zr/layout.json`; the headset reports a pose after each move/resize and gets it back with the window list | 2026-10-28. The host is the scene-state authority (see Scene graph), so layouts survive APK reinstalls and are there for P9's agent. Poses are in tracking space: stable while the Quest's floor origin is. Per app, slots in opening order; per-workspace layouts and title matching not yet |
| zr-host ↔ zr-hypr | A `zr` hyprctl command the plugin registers on Hyprland's own IPC socket; `zr version` answers `{"plugin": "zr-hypr", "protocol": N}`. zr-host uses the plugin only when N matches its own, and otherwise (no plugin: `unknown request`, other N, no answer) keeps the capture/uinput paths | 2026-10-28. No socket of our own to create, secure and clean up; zr-host already talks to that socket, and Hyprland drops the command when the plugin unloads, so a stale "present" can't happen. P5 input sends one request per event over it, as P3's position lookup already did; its own channel only if that measures too slow |
| Content tools (dev) | **Blender from the Arch repo + Blender Lab's MCP** (add-on `mcp` 1.0.3 from lab.blender.org, server `blender-mcp` as a uv tool); **Unity's own MCP** (`unity mcp`, from the Unity CLI). Both registered in Claude Code at local scope, not checked in | 2026-10-30 (P8). Blender Lab's is Blender's official one: no telemetry, no outside calls, add-on listens on localhost:9876 only. Chosen over ahujasid's `mcp-for-blender` (telemetry on by default, paid/cloud model generators, different add-on protocol). `unity mcp` drives the editor the `unity` CLI already uses, so no extra package in `quest/`. Both run arbitrary code (Python in Blender, C# in the editor): dev-only, never part of zr |
| Display rate | **90 Hz** (the app sets it; the Quest 2's default is 72) | 2026-10-30 (P8): the exit criterion's rate, and what the environment budget was measured at. P2-P5's latency numbers were taken at 72 Hz |
| Environments | **Additive scenes, one at a time, made the active scene** (their skybox, ambient and lightmaps come with them), plus passthrough as an underlay (started only while shown). The headset owns the list; zr-host keeps the user's pick (`environment` status module) | 2026-10-30 (P8). No protocol change: a status module with a `set` action, like the others. Environments take the VR UI theme's colours where they're themed (Void) |
| Environment shading | **Baked lighting into Unlit or Simple Lit; no URP Lit on large surfaces, no realtime shadows.** Budget: app GPU ≤ 6.5 ms at 90 Hz with 6 panels (`docs/QUEST-BUDGET.md`) | 2026-10-30 (P8), measured: covering the view once costs +0.7 ms Unlit, +0.8 Simple Lit, +3.2 URP Lit, and stale frames start at ~7.5 ms app GPU |
| Moving in environments | **Left stick glides toward where the right controller points; right stick forward aims a teleport arc, left/right snap-turns 45°.** Only inside the environment's walk area (`ZrWalkArea`, a disc) and only while no panel is pointed at or held (the sticks are the panels' then). It moves the camera rig. **Panels stay put in the world by default; Windows › "Panels: follow me" makes them travel with the user** (`ZrDesktop.PanelsFollow`, not kept across runs) | 2026-11-01 (P8). 2026-11-17, the user's call ("right now the panels are attached to me"): panels were children of the rig, so every glide, teleport and turn carried all of them along. Now they're children of a panels' space (`ZrDesktop.Space`), which is the rig's tracking space as it was when the environment started; it stays put in the world, or is held under tracking space while following. Every pose the host hears or sends (VIEW's head and panels, PLACE/PLACED, the companions' positions) is in that space, so `from_head` stays right after a teleport, AI's moves are relative to the same frame, and saved layouts mean what they did before (the space equals tracking space at each environment's start, `ZrDesktop.Anchor`). A new window without a saved place opens in front of where the user is now. Each environment starts at the origin; Void and passthrough have no walk area for the user. 2026-11-08 (P9): the Void has one for the pet alone, 3.5 m round the origin (`ZrWalkArea.user` off), since its floor goes on for ever. 2026-11-11 (P9, the user's ask: "right now there is no way for me to get around without a controller"): with hands, the right hand is the stick, after Meta's hand locomotion as the user described it: an upright fist, thumb on top and raised, held 0.2 s; the thumb pressed down onto the index finger aims the arc from the knuckles, raised again jumps; the fist rolled 40° so the thumb points left or right snap-turns (`HandLocomotion`, thresholds in `Hands`). No glide by hand |
| Floor reflections | **A baked reflection probe of the whole platform, parallax-corrected to a cylinder plus floor and ceiling** (`zr/BakedGloss`), **blurred down its mips and tinted dim and cool**, with the surface tiles' gloss at three times a black dielectric's (`SurfaceSpecular`) and roughness ×1.5 on the floor. No planar-reflection camera, no mirrored geometry | 2026-11-01 (P8), revised the same day at the user's call; revised 2026-11-03 (look capture): "subtle" left the black floor without the reference's lacquer. Five times the gloss washed the black out, and the floor at its authored roughness shimmered at the headset's 16 px per degree (0.11 against 0.03). A second render of the scene for a mirror doesn't fit the budget with 6 panels. Strips mirrored under the floor (`zr/Glow`, drawn where a stencil marked the floor) gave sharp cyan streaks for ~0.7 ms with the strips' halos, but read as fake; they are gone. The probe (one cube sample, no extra pass) reflects what is really there, the roof, the pillars, the strips, as soft shapes. Untinted it mirrored the sunset between the pillars and turned the floor brown. A 4 m detail tile (`art/hub/detail.py`), projected in world space, bends and smudges it, since a perfect mirror is what reads as rendered |
| Surface materials (Hub) | **Real materials as tiles repeated at their real size over the baked light**: a texture array of 1K tiles (RG normal, B brightness and A gloss relative to the material's average; no colour), picked per face by a kind kept from the bake (floor, panels, trim) and UVs in metres (`art/hub/materials.py`, `zr/BakedGloss`). Sources: BlenderKit's free assets and ambientCG/Poly Haven (CC0), fetched by script; downloads stay out of git | 2026-11-01 (P8), the user's call to use asset libraries. The baked textures hold light at a few centimetres per texel: a material's grooves and plates need millimetres, so they can't be baked in, and unique textures at that density don't fit. One extra sample per pixel keeps the shader unlit. Colour left out so the deck keeps its near-black palette and takes only the pattern, relief and shine. BlenderKit's free licence allows use in zr but not passing the files on, so only our tiles are committed. Picks since 2026-11-03 (look capture against the reference): glossy black metal on the floor, Black Opaque Glass on the core's rings (2026-11-04, the user's pick, in the unused Metal Grate's slot), gloss panels on pillars, roof and ceiling, brushed black on trim; the grey sci-fi tiles read grimy. Later that day the pillars and the ceiling took the floor's glossy black too, their baked light doubled (the user: the gloss panels read as concrete), and the beams, bases and conduits brushed black; no face takes the gloss panels now. A pure metal has no diffuse light to bake, so the panels bake at half their metallic (`KINDS`) |
| Light glow (Hub) | **Baked into the textures round each strip: tight, a few centimetres** (`art/hub/platform.py`: `bake_glow`). No halo geometry, no bloom, **except the core's chip**: one small additive glow shell inside the orb (`zr/Core`, `ChipBloom`) | 2026-11-01 (P8), the user's call: halos (additive soft bands, `zr/Glow`) and URP bloom read as fake glows laid over the scene. Baked glow costs nothing on the headset, and post-processing stays off for the eye cameras, as the Panel frame row assumes. It doesn't change with the view, which at a few centimetres doesn't show. The chip's glow, 2026-11-03: the user's core reference glows round its chip, and the user approved the orb with it; it sits inside the orb's glass, not over the scene. A larger shell round the whole orb hazed it milky and was dropped. The rule relaxed 2026-11-03, the user's call: halo geometry where the look needs it, since bloom-like glow is part of the reference |
| Hub centre | **The core** (`art/hub/platform.py`: `core`): a round ledge into a well holding a platform of 36 one-piece rings of black glass, flush and stepping up toward the centre, with dotted gold lights at the foot of the steps, and over it a glass orb round a glowing chip, after the user's reference (`art/hub/reference/core.png`). The deck's tiles morph from the ledge's circle to the hexagon; past its edge the deck steps down in lit tiers, under the force field (Hub field). The rings are unbaked: black glass is all reflection, which `zr/BakedGloss` draws from the probe through their tile (Black Opaque Glass, kept a little rough so it doesn't shimmer), with fine turned grooves in its shading and the orb's glint as an anisotropic gold streak. They are separate objects, their lights children, so Unity can move them; the orb is unbaked: smoked glass (`zr/Orb`) carrying one circuit board centred on the chip (`art/hub/orb.py`), wrapped round the sphere from the centre eye's side (an azimuthal projection, its radius the angle from there) so that it faces whoever looks and curves to the silhouette like the reference's, following the head slowly (`_ZrEye`), its far side showing through turned and fainter; flares where it meets the plate and across the chip (`zr/Halo`, the bloom the Quest can't draw). In motion (`ZrCoreMotion`): the rings turn slowly, neighbours opposite ways, each rising and falling as a whole with three waves running in toward the orb; the holograms turn and float; the orb drifts and turns, pulses running out along its traces. The walk area keeps the eyes 0.3 m back from the ledge (`ZrWalkArea.inner`) | 2026-11-03 (P8), the user's call, picked from concept renders (`art/hub/concepts.py`): it replaces the recessed holo-map, its glowing chamfer and the outer light channel (which read as a black void), the ceiling's map and the beam between them. 2026-11-04, the user's calls over headset checks: the rings many, of varied widths, in one piece and unbaked; the lights all gold and dotted; the wave per ring rather than per vertex, since bending the rings' surfaces (with small waves round them) read as a fluid, not a machine. The orb's board facing the eye, the same day: box-projected shells smeared into streaks wherever they turned away, and a board fixed to the glass could face only one side of the ledge; a board centred per eye would differ between the eyes, so it follows the centre eye. That it turns toward whoever looks suits the orb as Claude's presence. The orb is Claude's presence in the Hub; its awake and looking states (a soft cone of light where it looks, the user's pick over a thread to each window) come with P9 |
| Hub frame | **Faceted monoliths on the corners that lean in, bend at a knee under the eave and run on as the ceiling's ridge ribs**, two lines of light down each frame's inner face from the deck to the ceiling's centre; the ceiling's six slopes are big dark panels in two rows with light in the seam between them (`art/hub/platform.py`: `frame`, `ceiling`) | 2026-11-03 (P8), the user's call: the hybrid was picked with concept C's closed ceiling and pillars, but the build kept the armour-plated pillars and the ceiling of louvres, hanging machines with screens, pipes and cables after the first ceiling reference (`art/hub/reference/sealing.jpeg`), which read as industrial sci-fi rather than TRON. One frame traced by light from floor to centre is the reference's portal framing and TRON's light following the form. The machines' screens (`zr/HoloScreen`) and hums went with them |
| Hub field | **A honeycomb force field across each opening between the pillars**, from the slab's tiers up to the eave (`art/hub/platform.py`: `field`, drawn by `zr/ForceField`), its energy at its edges: a white-hot line where it meets the pillars and the eave in a violet glow, the cells there filled solid, arcs of electricity crawling along the edges; inward the honeycomb thins to faint anti-aliased lines, space showing through. The first version, lit evenly with arcs as blotches over it, didn't read as the reference (the user, 2026-11-03). Additive, unlit; in the bake it glows faintly, lighting the deck's edge and the pillars | 2026-11-03 (P8), the user's call after a hangar's hex shield (`art/hub/reference/shield.png`): the glass parapet and its rail made no sense on a platform in space. The walk area still stops short of the deck's edge |
| Hub ceiling | **An opening onto space at the ceiling's centre, framed in three steps up, a wormhole over it**: a funnel above the opening (`wormhole`), never seen itself, on which `zr/Wormhole` draws clouds swirling in and down its throat into black (premultiplied, so its dark covers the stars). The slopes carry a channel of three conduits each, through a junction box lit amber into a port on the flat ring | 2026-11-03 (P8), the user's call after a reference of a hexagonal window onto a wormhole (`art/hub/reference/wormhole.png`), replacing the closed well. The wormhole also lights the bake, which brightens the core and the deck in space |
| Hub sky | **Space, procedural** (`art/hub/sky.py`): stars drawn from points scattered on the sphere, denser along a Milky Way band, nebulae in blue and amber, the sun ahead to the right. **The planet is 3D** (`ZrSpace`): a sphere 600 m across below and ahead (`zr/Planet`) whose maps (`sky.py planet-maps`) turn as a shift of u, its night side a lattice of cyan light, clouds drifting at their own speed; a shell of air glowing along its limb (`zr/Atmosphere`); meteors burning up in that air every few seconds and rarer shooting stars across the sky (`zr/Streak`). The stars stay still. Shown ungraded (`zr/SkyGrade` neutral, no haze) and turned the same way in Unity (180°) and in the bake (`SKY_TURN`), so the baked light comes from the sky that is seen | 2026-11-03 (P8), the user's call (the planet over deep space without one), replacing their sunset city panorama: space suits the platform floating in the Grid's world. Procedural, so it is ours to change. The 3D planet, meteors and shooting stars the same day, the user's call: the painted sky read as dull and could never move (stars don't twinkle in space, so they stay still); the bake no longer sees the planet's light, which on its night side was little. Stars as a cell noise in the shader left rings of missing stars where the sphere runs along the noise's grid; drawn stars don't. The sky before (sunset city, spire ahead, sun to the right) was turned to the reference's framing the same day |
| Panel layers | **Windows as underlays seen through a hole the panel punches in the eye buffer**; the console and pointer stay overlays in front; the hand menu is drawn in the scene, opaque with depth (P6 slice 2, 2026-11-06; an underlay with its own hole before, and an overlay before that, which covered the hands) | 2026-11-04 (P8). As overlays, panels covered everything in the scene, the controllers included. Measured with 6 panels in the Hub, the same view held: app GPU p50 5.25 ms against 4.82 ms as overlays (~0.4 ms, the holes' fill). The overlay path stays a switch (`ZrStream.underlay`) |
| Environment sound | **Each environment brings its own sound, played on the headset with Unity's built-in audio: an ambience as plain stereo, other sounds placed at the machines they come from (built-in 3D panning, no spatializer plugin), nothing from outside: in space no sound carries to the deck. Clips generated by script** (`art/hub/audio.py`). **It ducks while the desktop plays media** (`media` status module) | 2026-11-01 (P8), the user's call: Blade Runner-like, for headphones on the Quest. Window audio stays on the laptop, so the headset only knows media is playing and makes room for it. Meta's XR Audio SDK (HRTF, ambisonics) only if built-in panning sounds flat: the ambience is diffuse, and stereo held to the head suits it. Generated clips loop without a seam by construction and need no licence |
| Pet animation | **A real dog's motion capture retargeted onto the pet's rig in Blender, then layered on the headset**: the AI4Animation dog capture (Zhang, Starke, Komura, Saito, SIGGRAPH 2018; not in the repo, non-commercial licence) cut into clips by `art/pets/mocap.py` (torso by rotation from a standing reference, each paw from its own shoulder or hip scaled by the leg, planted paws locked with their toes flat (a toe bone per paw), the legs bent the animal's way with the knees out where they would go through the floor, the tail kept off the floor); hand-made clips only where the capture has nothing (sleep, accents). On the headset (`ZrPet`): postures change through their own clips, clip switches are inertialized, the pet steers itself (turn-rate limits, no sideways sliding), its body bends into turns (up to 75 degrees, loins to head) and leans, tail and ears on springs, and its paws hold the floor: planted paws stay put under a turning or moving body (two-bone IK per leg) and step when it has gone too far over them | 2026-11-08 (P9 slice 1): the first clips were sine waves made by hand and the user found the fox rigid, its transitions worse and its moves left and right bad. The spec's Animation section is changed with it. Motion matching or a learned controller (MANN) only if this still falls short. Paw planting added the same day: turning, the fox glided round (a walk cycle played on the spot, the body spun over its paws). Toe bones the same day (29 bones, the spec's limit raised from 25): as one bone from wrist or hock to the toes' tip, a sitting fox's hind toes pointed 4.5 cm into the floor and the user found the paws stiff |
| Companion router | **Nearest labelled examples by `nomic-embed-text` on what happened, not on the state line**; the route of the best mean of two per route, one route up under a margin fitted by leaving each example out (of the margins at which misses go up at least as often as down, the one routing the most right). Opposites worded apart in the text (a window "opened" / "went away", music "started" / "ended"). The full text, state line included, is logged and given to the small LLM. Intents from above are instructions: they take over without the margin from what scores less than Come, and any gesture at the pet cuts them | 2026-11-08 (P9 slice 2). The spec had the event and the state line routed together. On the hand-written seeds, each left out in turn: whole sentences 12/40 right; with opposites worded apart 18/42, the event alone 25/42, the state line weighted in at 10-50% never better than the event alone; a structured match (event kind exact, the app embedded, behaviour and moods compared) 27/42, not worth its weight. Seeds that differed only in state (a notification asleep: ignore; awake: local) are what the behaviour layer already does (asleep, only an ear), so the seeds carry no state: 28/37 with escalation (7 misses up, 2 down). The misses are app names the embedding can't place (herdr, steam) until labelled. R2, on the user's labels of real events, decides |
| Companion's Claude | **A dedicated Claude Code session in herdr, named `iris`** (Claude's choice of name, the user's call that it be a session of its own and that Claude name it); interrupts for every event routed `claude`, at most one a minute, only while `iris` is idle or done, the rest into the next digest; a digest every 10 minutes while something happened, the interval in `~/.config/zr/companions.toml` | 2026-11-10 (P9 slice 3), the spec's open questions 2 and 3 settled as it recommended, the interrupts' rate limit added. Dedicated, so digests don't land in the middle of coding and it can carry the companion's context. The user asked for the interval to be configurable |
| Companion memory | **In zr-host (`memory.rs`), in companions.db on a connection of its own; reconciling is code (rules tested), extracting is Claude's.** A session for "independent" sightings is a day and a `zr-mcp` process (one per Claude Code session); the compact model reaches `iris` by a `SessionStart` hook (`zr-mcp recall`); vectors are kept in memory; ids are never reused; sensitive claims never in the compact model, only recalled by topic | 2026-11-11 (P9 slice 4). The spec loaded the compact model with the first digest, which comes only after something happened and may be 10 minutes late; a hook's output is in context from the first turn. `iris` runs for days, so counting sessions alone would never promote anything, and counting days alone would let one long evening confirm itself. Read from the file per recall, 15k vectors would miss M4's 50 ms by themselves (loading them all takes 33 ms) |
| Two companions | **One stack, made per companion** (2026-11-13, the avatar spec's slice 3): iris's avatar is companion 2 beside the pet, with its own row, persona and state; one router, and one small LLM call whose schema is both companions' intents, so one answer says who acts and what | A second router or model call per companion would double the cost of every event for a choice one call makes; iris is offered only while her session is up |
| iris's voice | **Kokoro (`af_bella`, with a chorus and echo the user calls "the light"; in Swedish kokoro-sv's `Klara` on the CPU, with the same light) in one Python process zr-host starts and keeps warm** (`host/voice/`, its own venv from `./dev.sh voice`); PCM at 24 kHz to the headset as VOICE on the window-list connection, sentence by sentence, **asked for by the headset when it shows the say** (`said`), the text always the host's own accepted copy; played from her head (or the orb) with built-in 3D panning; her loudness lights her heart and the orb (`_ZrVoice`) | 2026-11-14 (avatar spec, Voice), the user's picks from samples: Kokoro over Piper (clearer, and already on the laptop), Bella with the light. Warm on the GTX 1660 Ti the first sentence is ready ~0.12 s after the card shows, cold ~13 s at host start; the GPU's 6 GB are shared with Hyprland, NVENC and the small LLM, so without room it runs on the CPU (~1.2 s to the first sound), and without the venv she speaks on her card alone. Synthesis on the host, not the headset: the Quest has no good on-device voice and its CPU is the renderer's. Raw PCM, not Opus: under 50 KB/s, and no decoder on either side. Kokoro's own level (RMS 0.014) was lost under the Hub, so each sentence is brought to RMS 0.2 with a soft limiter, and the Hub's sound dips to 55% while she speaks. Swedish (2026-11-15): af_bella read it with an English accent, so a line that reads as Swedish (å, ä, ö, or Swedish words) is spoken by kokoro-sv (Kokoro retrained on CC0 Swedish speech, Apache-2.0), the user's pick of its voices, Klara; on the CPU, as on the GPU it wanted 1.6 GB that weren't there: first sound 1.7 s, a 7 s line made in 4.7 s, and KB-whisper writes it back word for word. The process starts in ~26 s with her loaded |
| Talking to iris | **Push to talk (left X, or the phone sign by the head with a hand), the headset's microphone to the host as HEAR; whisper.cpp's `whisper-server` on the CPU, kept warm: `tiny` says whether it's English or Swedish, then `base.en` or KBLab's Swedish `kb-whisper-base` (told it's Swedish) writes it down; the words given to her session like an interrupt but first and without the gap; she answers with `companion_say`** | 2026-11-14 (avatar spec, Listening), the user's calls: push to talk over always listening (nothing is recorded unless they mean it) and the phone sign for hands. whisper.cpp because it was on the laptop with its models; the CPU because ggml's CUDA backend aborted with the GPU full; `base.en` because on the CPU `small.en` took 4.4 s for a 7 s line against 1.2 s, for the same words. Then `base` finding the language (2026-11-14, iris's review of her memory): the user speaks Swedish to her too, and `base.en` garbled every Swedish word; 2.5 s against 1.5 s for an 11 s English line, the same words. Then, the same evening, KBLab's `kb-whisper-base` told it's Swedish: live, `base` took short Swedish for Japanese once and English twice; over 21 Swedish lines it got 10% of words wrong against `base`'s 36%, at the same 1.2 s a line. Then tiny first (2026-11-16): on the headset kb turned the user's English into Swedish ("Tack för att du") and she answered in Swedish, and left to find the language kb calls everything Swedish. tiny's first guess, English or not, on 10 English and 10 Swedish lines (60 takes): English 30/30, Swedish 26/30, the misses words the same in both; 1.74 s a line at p50 against kb's 1.2 s. Run beside kb it slowed both (English 3.4 s); asking it for every language's chance doubles its 0.5 s. Transcribed on the host, never kept: the audio is gone once it is text |
| Sound levels | **The headset's own levels, kept on it: overall (`AudioListener`), environment, iris's voice, companions, menu; each − / + in 10% steps and on/off** (Sound › Sound in VR) | 2026-11-14, the user's call once iris spoke: each kind wants its own level, and a press per step beats cycling round. The laptop's volume stays the host's (the Sound page's Volume row) |
| AI | Host owns a spatial scene graph exposed via MCP; per-window AI visibility toggle, default **off** | 2026-11-04 (P9, slice 1): the scene on a Unix socket in zr-host, which applies visibility; `zr-mcp` a stateless stdio bridge to it. Visibility changes only from the headset, and only the user's choice there turns it on (see Scene graph & AI) |
| VR keyboard | **The user's grouped-letter keyboard** (`docs/keyboard-feature/`), **prediction on the headset, committed words sent to one window as TEXT and KEY** on that window's own connection, then `input::send_keys` | 2026-11-04. The spec asks for prediction on-device in under 2 ms per press, and a host round trip per press would also stop typing whenever the link stutters. The composing word stays on the keyboard: a window can't be asked to replace text it was given, and erasing it with BackSpace misfires in terminals with completion. Fitted to zr in "VR keyboard" below. 2026-11-05: the user's own keys added beyond the spec (symbols and commands), since the spec has no Tab, arrows or ctrl keys, which a terminal needs |
| Hands | **Hand tracking with controllers (Controllers And Hands), Meta's core SDK only** (`OVRHand`, `OVRSkeleton` with the OpenXR hand skeleton, no Interaction SDK). The right hand's pinch ray (`PointerPose`) feeds the same `InputModes` steps as the right controller, through one per-frame source (`ZrInput`: a connected controller wins); the gestures are plain C# (`Hands.cs`, every threshold in one place, `quest/HandsTests/`) | 2026-11-05 (P6, spec `docs/wrist-menu-feature/`). Index pinch is the trigger, middle pinch a right click or scroll, a fist the grip; losing tracking for 0.15 s lets every button up at the last ray. Where the spec didn't fit zr: there is no drawn ray to brighten (the controller has none either, polish pass), so a ring round the dot closes as the pinch does; the ray freezes for a middle pinch too, so a right click or a scroll goes where the user pointed; hand-up scrolls like a touch screen (one sign constant); once tracking is lost the hand has no ray, so coming back onto a panel is a new entry rather than a ray kept out until it leaves; a closing fist blocks pinches, which the index makes on the way; a hand coming back to tracking still curled (off a controller) has to open before its fist grabs, as its pinches must before they press (H4: it grabbed a panel 0.3 s after the controller was put down); the ray freezes at the press, not as the pinch starts closing (measured: it turned 0.02 deg, p95 0.19, between 0.3 and the press, while 36 of 117 early freezes were half-pinches that stopped the dot mid-aim; H1 went from 50-70% to 90% at the spec's angular size), and stays frozen through the release frame, since a fast-opening pinch passes 0.5 and 0.3 in one frame (43 of 82 releases had landed at the live ray, a drag). Meta's `PointerPose` is the ray: a shoulder-through-knuckles ray with a One Euro filter was tried and scattered 1.5x more (62% against 90%). Tracking frequency LOW: HIGH (Fast Motion Mode) hit 88% against 90%, no better for aiming, at extra cost. H1 revised from 95% to 85% (the user's call, 2026-11-06): the hand's jitter held still, not zr, limits it on Quest 2. Hands are drawn in the scene (`zr/Hand`), so they cover the underlay panels |
| Wrist menu | **The hub over the open left palm, summoned by holding the left hand open, palm up, and poked with the right index fingertip** (slice 3; the hand menu above the wrist by a watch pose before), drawn in the scene so a hand in front covers it and a finger pushed through a row sinks into it; a device on the inside of the wrist (`ZrWristDevice`, the user's Tripo model readied by `art/wrist-device/tripo.py`), the hub's light rising from its face | 2026-11-06 (P6 slice 3, the user's calls): the device turned 180 deg round the arm, and the palm pose (`Hands.PalmPose`) for the watch pose: open (curl at most 60 deg) and palm up within 45 deg, the wrist 0.2-0.65 m from the head and at most 70 deg below the horizon, gaze within 75 deg to summon and 90 to keep, held 0.25 s; it closes 0.4 s after the pose breaks, unless the right fingertip is at the hub or the hub is being moved. Over the back of the wrist the right hand poking the menu covered the left from the headset's cameras and the menu shook. The keep limits were widened when it closed every 2-3 s, the reasons logged: the gaze off a menu held low, the wrist 56 cm away. The hub's place: from the wrist, in the level frame looking from the neck (8 cm behind and 7.5 cm below the eyes, which the head turns about) to the wrist, first where the user held a fingertip for it in a recording; in the head's own facing a head turn swung it round the wrist, 6 cm per 10 deg. Size (50-150%) and place are set in VR (Settings › Hub: Larger, Smaller, Move with the right pinch, Reset) and kept on the headset in PlayerPrefs, like the theme, where the spec's data model saved nothing in v1: back and forth with the laptop to tune them was the alternative. Layout after the spec's, adjusted on the headset: the list 0.15 m wide (labels were cut), the icon discs on an ellipse bowing toward the user (on the spec's circle the outer ones overlapped seen from the front); a Connections page (Wi-Fi, Bluetooth, Link) and a Hub page; volume steps on the Sound page. The look: Hub look. Slice 2 (P6 slice 2, spec `docs/wrist-menu-feature/`), where it departed from the spec (the user's calls): the pose needed a fist to summon and then held on the pose alone with any tracking confidence, since an open hand at the keyboard made the pose too; the arm could be lower (0.2-0.5 m from the head, down to 70 deg below the horizon, gaze within 50 deg, back of the hand within 40 deg), since the spec's height tired the arm. Following the wrist: a One Euro filter (min cutoff 0.8 Hz, beta 6), as the spec's fixed smoothing either jittered or trailed; holding still only while the tip is over the rows, as a right hand beside the menu held it in place. A poke counts the row the tip touched at the surface, not the one under it 8 mm in (W3 first run 92%, all misses one row off; rerun 96%, though neither rule shown better). No pointer dot on the menu with a hand: it is poked, and the dot distracted. Link, Environment, Theme and Console moved to a Settings page: with notifications and the tray up the main page had more than its 10 rows and cut the last. The device: first the user's Tripo design rebuilt in code (`device.py`, 3.8k triangles, four flat materials, no textures), since that Tripo mesh, thin triangles in overlapping shells, couldn't look sharp; then (same day) the user's newer Tripo model, which held up, fixed by hand in Blender (inner wall cut, the ends closed: 7.4k triangles) and re-textured by nearest point onto fresh UVs, one 1k texture with a glow mask in alpha (the user's call). Lit by its own `zr/Device` shader, both sides drawn since some of the mesh's faces face in (the environments are baked: probe reflection through fresnel, the ambient, a key light from above the eyes), shown with the drawn left hand, 1.5 cm behind and 2 mm above the wrist joint (placed by the user's eye). Measured: W1 summon 256 ms, W2 no false summons, W3 96%, W4 every action, H6 legible (ROADMAP P6) |
| Hub look | **Glass cards with a lit edge that varies along it and glints travelling round it** (`zr/HubCard`, premultiplied: the glass covers by its alpha, the light adds), **a funnel of light from the device's face round the whole hub** (`zr/HubGlow`: rays varying along them with dots travelling up them, faint rings rising, a faint fill, fading out above the cards), **and dust in the air that the funnel lights** (`zr/HubEmbers`); a beam and flare at the lens; the colours the theme's accent and second accent (`ZrTheme.Accent`, `Accent2`). No bloom, no textures: the patterns are the glow | 2026-11-06 (P6 slice 3, after the concept `docs/wrist-menu-feature/wrist hub concept.png`, the user's calls over headset checks). A uniform halo round each card stopped at its quad's edge and read as a square; the concept's edges vary instead, so each card's edge brightness follows a noise along it, and three glints per card, each its own by a seed, travel and fade in and out. The funnel is a straight cone from the device's face through an ellipse 0.3 x 0.12 m round the cards' lowest edge, so it takes in every card wherever the hub is from the wrist (with a top of fixed width a hub far to one side stood partly outside it), and fades out above them (ending under the ring it read as a round plane everything stood on). The dust: specks fixed in the air, drawn only inside the funnel, brighter near the lens, as dust in a spotlight (the user's call: embers flowing up the cone moved with it). Each of 1,500 lives 4 s, fading in and out, at a random place in the funnel as it was when it was born (the script keeps the funnel of each of the last eight half-seconds), and stays there as the funnel moves on; specks out of the light collapse in the vertex shader and draw no pixels. First a lattice fixed in the world, filling a level box round the funnel, gave the same density with 12,000 specks, 24k triangles, over the spec's 20k for the whole hub: a box that turned with the funnel would have moved the dust with it. Measured (W5, `dev.sh hub-ab`, 2026-11-06): the hub adds 27 draws, 3.9k triangles and 0.63 ms app GPU p95 at the same view and clock. Its first draw had stalled a frame 0.6 s (pipelines, glyphs), so it is drawn once, too small to see, at the start. Dropped at the user's call: the orbits round the hub, the motes in it, and the globe and its rings behind the clock (the spec's centre). The theme's second accent is Omarchy's magenta, else purple, else the accent: the accent alone turned the whole hub one red |

## Hardware facts this design relies on

- Hyprland renders on the GTX 1660 Ti (`AQ_DRM_DEVICES=/dev/dri/card1:/dev/dri/card2`, card1 = NVIDIA),
  so window buffers and NVENC share a GPU — no cross-GPU copy.
- NVIDIA proprietary driver 610.x (nvidia-open-dkms). Consumer NVENC session cap ≈ 8.
- Root FS is btrfs with snapper + limine-snapper-sync (bootable rollback).
- Quest 2: Adreno 650, H.264/HEVC hardware decode, 72/90 Hz (120 Hz experimental).

## Components

```
zr/
├─ host/        zr-host   Rust daemon: capture, encode, transport, input, scene-state authority, shell bridge
├─ hypr/        zr-hypr   Hyprland plugin (C++): per-surface input, offscreen control, frame pacing
├─ ctl/         zr-ctl    CLI for Hyprland keybinds / scripting (talks to zr-host over a unix socket)
├─ proto/                 Wire schema shared by Rust and C# (protobuf for control; raw NAL units for video)
├─ quest/       Unity project (zr-quest)
│  └─ native/   Android plugin (Kotlin + C++): sockets, MediaCodec → Surface, clock sync
└─ mcp/         zr-mcp    (later) MCP server exposing scene graph + desktop to AI agents
```

## Outbound pipeline (window → headset)

```
client wl_buffer ──(Hyprland re-renders the window into our buffer)──▶ dmabuf (NVIDIA, GBM)
   ──▶ CUDA external-memory import ──▶ NVENC HEVC (low-latency, intra-refresh, no B-frames)
   ──▶ framed NAL units + {frame_id, capture_ts} on the window's own connection (geometry per HELLO)
   ──▶ TCP: adb reverse (USB) | Wi-Fi
   ──▶ MediaCodec (low-latency mode) decoding straight into an Android Surface
   ──▶ OVROverlay external-surface compositor layer (sharpest text, zero-copy on headset)
```

- Capture is **damage-driven**: no damage ⇒ no frame ⇒ no bandwidth.
- Window geometry is tied to frames through HELLO. Each HELLO starts a run of frames with one buffer size
  and logical size, and any size or scale change starts a new one. That keeps input mapping correct during
  resizes: in P3 the host maps input with the geometry of the run its frame id belongs to. The headset sizes panels from the
  logical size (fixed m per logical px), so text keeps one physical size. The window's position never
  crosses the wire: only the host needs it, to map input to global coordinates.
- A resize shows up as a capture frame failing with `buffer_constraints`. The host reallocates its buffer
  and renegotiates on the same connection (new HELLO → headset rebuilds its decoder and overlay → READY →
  fresh encoder). The headset releases its decoder *before* it exposes the new size, because Unity destroys
  the old surface as soon as it sees that size. Reconnecting on each resize used to freeze the panel for
  ~1 s per size and leave it stuck at its first shape.
- The Quest decoder pads its output buffers to its block alignment and reports the picture as a crop rect.
  The OVROverlay external surface shows the whole buffer and ignores the crop, so the headset sets the
  overlay's source rect from the decoder's output format. Without that, black strips appear right and
  bottom, sized by how far the window size is from the alignment.
- The headset's decoder timestamps are frame id × 1/90 s (the host's encode rate), not the frame id itself.
  The Quest's video driver admits a new decoder only if every decoder's macroblocks times its frame rate,
  which it estimates from those timestamps, fit the hardware (3840x2160@240). With ids 1 µs apart each decoder
  counted as ~1M fps (capped at the hardware maximum), so while one panel was large a second decoder failed to
  start at any size (OMX_ErrorInsufficientResources) and its panel stayed empty. Found 2026-10-28: the same
  resize sequence gave 31 refusals with 1 µs spacing and none at real frame spacing. The cost is ~1.1 ms more
  decode time per frame (received→decoded p50 2.6 → 3.8 ms, three 1250x750 panels at 60 fps), presumably lower
  decoder clocks now that the driver sees the real load.
- Panel rendering modes:
  - **Underlay + hole-punch** (default since 2026-11-04): the window's layer sits behind the eye buffer, and the
    panel's quad writes transparent black with depth there (`zr/PanelHole`, after the opaques), so anything nearer
    (controllers, the core, later pets and avatars) covers the window. Text is as sharp as an overlay's: it is the
    same compositor layer. The eye buffer is premultiplied, and additive shaders write no alpha (`ColorMask RGB`),
    so a glow in front adds its light over the window. Overlapping panels still stack by `compositionDepth`, not by
    distance: changing it rebuilds the layer, its surface and decoder.
  - **Overlay layer** (`ZrStream.underlay` off): always drawn above scene geometry; how panels were drawn until P8.
  - **In-scene texture**: for effects/curvature; lowest clarity. Not built (deferred 2026-11-04, roadmap polish
    pass). The app renders with Vulkan, so the SurfaceTexture → OES path first planned is GLES-only; on Vulkan it is
    the decoder's AHardwareBuffers imported through a YCbCr conversion in a native plugin.
- **Hand menu, the hub** (headset, tap the left menu button, or with hands Meta's left-palm pinch or the left hand
  held open, palm up; P6): above the left controller, or with hands over the left palm (decisions, Wrist menu and
  Hub look), operated with the right ray and trigger, the right hand's pinch ray, or a poke with the right index
  fingertip or the right controller's tip. A list of the page chosen in a ring of icons (windows, shown and hidden
  with SHOW; apps and the tray; notifications; sound; connections: Wi-Fi, Bluetooth, Link; settings: the hub's
  size and place, Environment, Theme, Console), the clock, tiles for status and media, and the newest notification. While the ray is on the menu or a fingertip is near it, panels
  behind it get no input.
- **Debug console** (hand menu → Console): the right controller's live input, a status line per pointed-at or
  grabbed panel, and the latest Unity log lines. The console is a compositor layer (`ZrLayerCanvas`: a canvas
  rendered into a texture), for text as sharp as the panels', and an overlay. The hand menu is drawn in the scene
  (P6 slice 2): as a layer, a finger pushed through a row couldn't sink into it, and its text measured legible
  without one (H6). `compositionDepth`, front to back within each type: overlays console 0, pointer 1; underlays
  panels 3.
- More windows than NVENC sessions: pack inactive windows into a shared atlas stream at low rate;
  dedicated sessions for the focused / gazed-at windows.

## Inbound pipeline (headset → window)

```
ray/hand hit on panel ─▶ UV ─▶ window-local px (frame geometry) ─▶ + window pos on headless output
   ─▶ P3: uinput abs tablet event (global layout coords)  |  P5: zr-hypr sends wl_pointer to target surface
```

- P3's device is a uinput absolute pointer shaped like a VM's USB tablet (ABS_X/Y, three buttons, hi-res
  wheel), which libinput treats as a mouse reporting positions. Hyprland spreads its range over the bounding
  box of all enabled monitors, so the host converts the window's layout position into that box. The click goes
  to whatever is under the cursor, so the host focuses (and so raises) the window through Hyprland IPC before
  the first press of each click.
- The headset sends a UV in the frame it shows plus that frame's id. The host maps it with that frame's run
  geometry, so input during a resize lands where the user saw it.
- Focus sync in P3 comes from that focus-before-click.
- P5: with the zr-hypr plugin loaded, zr-host sends each event as a request on Hyprland's IPC socket instead:
  `zr pointer <stable id> <x> <y> <buttons>` (window-local logical px) and `zr scroll <stable id> <v> <h>`.
  The plugin hit-tests that window's surfaces (popups and subsurfaces included), gives the surface pointer
  focus directly and sends it motion, buttons and axis events. The cursor doesn't move, and a covered window
  gets the events too, so nothing is raised. While a button is held, events keep going to the surface the press
  landed on, as a real pointer's implicit grab does. A press also gives the window keyboard focus, so typing
  goes where the user clicked.
- Fallbacks: no plugin (or another protocol) ⇒ uinput, as in P3. A plugin that stops answering mid-session
  ⇒ uinput for the rest of that session. An event the plugin refuses (window gone) is dropped, like any other
  input error. The headset sends the ray's hit on the panel's plane, so it can point past the window: there the
  plugin ends the hover with a leave, unless a button is held.
- Keys (2026-11-04) go to one window through Hyprland's `send_shortcut` dispatcher, one request per key with
  its modifiers and keycode (`input::send_keys`). It hands the key to that window's surface: the user's focus,
  cursor and their own typing elsewhere are untouched, and the input method (fcitx5) is bypassed. Text becomes
  key presses through the user's own keymap, compiled with libxkbcommon from Hyprland's `input:kb_*`: each
  character's key and Shift in the first layout group, and characters outside it (å with `us,se`) as the user's
  Compose sequences (`compose:ralt`, their `~/.XCompose`). A character with neither is refused before anything
  is typed. Measured into an unfocused key-logging kitty: 543 presses (Swedish, symbols, Compose) in 56-70 ms,
  byte for byte in three runs, no repeats.
- Fallback when Hyprland refuses the dispatcher: a uinput keyboard into the focused window, after focusing it.
  There, events go out 5 ms apart: fcitx5 grabs every keyboard and re-sent a burst out of step (Shift stuck,
  keys and Compose sequences lost). Switching that device's layout group for å was tried and dropped: fcitx5
  types with its own layout, so the group was ignored.
- Known limit of sharing one seat: moving the real mouse gives pointer focus back to whatever is under the
  cursor until the next VR event. A VR drag in progress then gets a leave.
- The headset draws its own pointer, a dot where the ray hits the panel, as an overlay layer in front of the
  panels (`ZrPointer`). With per-surface input the desktop cursor stays where the user left it, so captured
  frames show no pointer. The dot also moves with the headset's current ray rather than with a frame that went
  through the host and the encoder. On the uinput path the captured cursor is still in the frames, under the
  dot.

### Input modes (headset-local state machine; mode switch never waits on the host)

| Mode | Ray / hands | Keyboard (VR + laptop) | Enter / leave |
|---|---|---|---|
| **Scene** | Move/scale/arrange panels (P3: grip on a panel grabs it; P4: while grabbed the panel stays upright facing the user, the right stick resizes its window and the left stick pushes and pulls it), shell UI | Scene shortcuts | Default; "release" gesture/button/keybind from any mode (P3: B) |
| **Pointer** | Hover = cursor motion on the hit window; click focuses + clicks | To Hyprland-focused window | Ray enters a panel (not again after a release until the ray has left it) |
| **Edit** | Handles out on the panel's frame: trigger drags a corner/edge handle (resizes the window, opposite side fixed) or the window (moves the panel) | To Hyprland-focused window | Tap grip on a panel; tap again, B, or trigger away from the panel to leave (P4). Holding grip still carries the panel |
| **Captured** | All controller input to the window (games, drawing, fullscreen apps) | To the window | Explicit action (e.g. double-click title / button); leave with release chord |

- Release chord is handled on the headset (and mirrored by a Hyprland keybind → `zr-ctl release`), so it
  always works even if the host or the app hangs.
- Hyprland focus is kept in sync with the VR-selected panel (`focuswindow`), so the physical laptop
  keyboard types where the user is looking/working.

## Headless VR output

- `hyprctl output create headless zr-0`, then a monitor rule (`eval hl.monitor(...)`: 3840x2160, scale 1.25,
  3072x1728 layout px) because a headless output starts at 1920x1080; VR-managed windows are moved there as floating.
  Apps such as Chromium never grow past their monitor's usable area: asked for more, they draw at that size and
  Hyprland's capture of the larger box is black beyond it, while the pointer can't leave the real window. So
  resize requests are cut to zr-0's usable area (less what bars reserve). Found on the first resize test, where
  zr-0 was 1536x864 layout px. The host also keeps each window inside that area (on adopt and after every
  resize), because Hyprland keeps the cursor on a monitor: a strip of window above zr-0's top edge was shown on
  the panel but the pointer stopped at the edge.
- Keeps windows rendering while invisible on physical monitors; lets panel size in VR drive real window
  size; scale factor > 1 for supersampled text.
- **Panel resize:** with grip held on a panel, the right stick grows or shrinks the window (right/up = wider/taller,
  in logical px, so text keeps its physical size and the window shows more or less of its content). The headset
  sends RESIZE; the host dispatches `hl.dsp.window.resize` with exact layout px; the app's new buffer brings a
  HELLO, and only then does the panel change size. So the headset never shows a size the app hasn't drawn, and
  min-size limits or rounding in the app are reflected without the headset knowing about them. The size goes out
  once, when the gesture ends, and the panel's frame previews it meanwhile (anchored like the panel will be).
  Changed 2026-10-28 from a send every 0.1 s: each size costs a window resize, a renegotiation (HELLO, READY, fresh
  encoder) and a new headset decoder. The decoder refusals (OMX_ErrorInsufficientResources) first blamed on fast
  drags came from the decoder timestamps (see the outbound pipeline); a panel whose decoder still can't start
  shrinks its window 10% and retries. Only windows on zr-0 are
  resized: resizing a tiled window on a physical monitor would rearrange the user's layout.
- Physical monitors remain usable; user can pull a window back to a physical monitor at any time.
- **hyprmoncfgd conflict:** the monitor-profile daemon (hyprmoncfg) re-applies the matching profile on every
  monitor change. A profile with `disable_unknown_outputs: true` ("disable displays outside the profile", U in
  the hyprmoncfg TUI) disables any output it doesn't list, zr-0 included, about 1 s after it appears. With it
  off (hyprmoncfg's default) unknown outputs are added to the right of the layout and stay enabled, so that's
  the setting zr needs; it's the user's to change. zr-host doesn't fight the daemon: re-enabling zr-0 would
  itself be a monitor change and could loop. If zr-0 doesn't stay up for 3 s, zr-host says why and streams
  the windows where they are.
- **zr-0's size doesn't survive a config reload.** zr-host's monitor rule is applied at runtime (`hyprctl eval`),
  and any config reload drops it. hyprmoncfgd reloads the config whenever the layout differs from its profile:
  it polls every 5 s, waits 1.2 s, rewrites `~/.config/hypr/hyprmoncfg-monitors.lua` and reloads. A profile saved
  while zr-0 existed lists zr-0, so the daemon puts it back to whatever was saved (on the laptop: 1920x1080 at
  4828,-1178, scale 1.25 from the catch-all in `monitors.lua`), 1.2–6.2 s after zr-host sized it. The fix is
  the user's: give zr-0's entry in the profile zr's mode (3840x2160@60, scale 1.25) so the daemon and zr-host
  agree. Without a zr-0 entry, a reload falls back to `monitors.lua`'s catch-all (`preferred`, 1920x1080).
  Found 2026-10-27 by polling `hyprctl monitors` against the daemon's journal.
- **Why windows must be on zr-0:** Hyprland copies a window capture only when the window's monitor commits a
  frame with the window on it. A window covered by a fullscreen one, or on a hidden workspace, of a physical
  monitor gets no frames until that changes.
- `zr-host stream` creates zr-0 if needed, floats each shown window and moves it there, and on exit
  (Ctrl+C, SIGTERM, SIGHUP) moves each back to its workspace (and position, or tiled state) and removes a zr-0
  it created. If zr-host dies without that, `hyprctl output remove zr-0` returns the windows.
- **Workspaces must not end up on zr-0** (found 2026-11-17, checked in a nested Hyprland). Hyprland drops a workspace
  once it is empty and not shown, and makes a missing workspace on the *focused* monitor, which is zr-0 after a
  click in VR. So a window taken off its panel went back to a workspace newly made on zr-0, out of sight. And
  Hyprland brings a workspace back to the monitor it was made on whenever that monitor is added again, so every
  later zr-0 pulled that workspace back, with the user's other windows on it. zr-host now moves a workspace that
  the put-back made on zr-0 to the window's own monitor (`hl.dsp.workspace.move`, which also makes Hyprland forget
  zr-0). When zr-host creates zr-0, it also sends back any occupied workspaces Hyprland brought there. Neither
  changes which workspace a monitor shows or which monitor has focus.
- A disabled headless output can't be removed (`output remove` says "not found"). Enable it, then remove it.
- **Not testable in nested Hyprland on this GPU:** without a DRM backend, aquamarine 0.15 offers headless
  outputs only LINEAR buffers, and NVIDIA can't render to linear GBM buffers (the swapchain allocation fails).
  Headless tests need the real session.

### Frame pacing (P5 design, 2026-10-28)

zr-0's frames decide both when apps draw and when we copy. A headless output renders only on damage, and at
most at `lastFrame + 1/refresh` (aquamarine's headless timer). Each render sends the frame callbacks of the
windows on it, and Hyprland copies a window capture only at its monitor's commit
(`CScreenshareManager::onOutputCommit`). An app that draws on its callback commits just after one zr-0 frame,
and the copy waits for the next one. Traced live (`hyprctl zr timeline`, one 60 fps mpv window, zr-0 at 60 Hz,
`logs/p5-commit/`):

| step | p50 | p95 |
|---|---|---|
| zr-0 render → app's commit request (it drew ahead and presents on the callback) | 0.11 ms | 0.37 ms |
| commit request → applied (Hyprland waits for the app's acquire fence) | 1.32 ms | 1.52 ms |
| commit applied → zr-0's next render, where the copy happens | 14.94 ms | 15.17 ms |

Every latency zr-host reports starts at the copy's "presented" time, so all of them leave out these ~15 ms.
Setting zr-0 to 240 Hz at runtime didn't shorten it (most likely the headless timer keeps the rate the output
was created with; not checked). And a faster zr-0 would give apps callbacks at that rate too. So the design
takes zr-0's timer out of both jobs, in two stages:

1. **Copy on commit.** zr-hypr listens to the commits of each window with a pending capture frame and copies
   it right away, the same work Hyprland does at the monitor commit (`CScreenshareFrame::copy`). Stops at
   the app's acquire fence like any commit, so the copy never reads a half-drawn buffer. Expected: commit →
   copy from ~15 ms to under 0.5 ms, for every window and with no headset involvement. Without the plugin,
   the monitor commit still copies, as now. To check first: subsurfaces that commit on their own (video
   players, browser video) need their own listeners; a window with nothing new must still get no frame.
2. **Callbacks paced to the headset.** The headset sends its display refresh times (Choreographer, in host
   time through the PING clock offset) about once a second. zr-host gives each window a callback time:
   the headset's latch minus that window's own callback → decoded time, kept on target by the per-frame
   decoded → next-refresh wait the headset already measures. zr-hypr sends paced windows their frame
   callbacks on its own timer (`zr pace <stableid> <next ns> <period ns>`, `zr pace <stableid> off`) and holds
   back the ones zr-0's renders would send them. Callbacks then come at the headset's rate (72/90 Hz)
   instead of zr-0's. Expected: decoded → next refresh from p50 6.8 / p95 13.2 ms to about the margin.
   First, find the compositor's real deadline: per frame, decoded → next refresh against decoded →
   rendered shows where frames start missing a refresh.

Stage 1 alone takes ~15 ms off every frame, so it goes first. Stage 2 needs a wire message (headset → host)
and a protocol bump on both channels. Fixed-rate video (a 60 fps player) keeps its own clock and only gains
from stage 1.

**Stage 1 as built (2026-10-28).** zr-hypr hooks `CScreenshareFrame::share` (zr-host hands over a buffer) and
`CScreenshareFrame::copy` (Hyprland's copy at the monitor commit), and listens to the commits of every surface
of each captured window on zr-0: its own, its subsurfaces, and its popups with theirs. A commit is copied at
once if a frame is pending, or as soon as zr-host hands over the next buffer. Hyprland's copy of such a window is
held back unless a surface committed since the last copy, or the last copy is 100 ms old (so changes that come
without a commit, like the border on a focus change, still arrive). Without the hooks, or off zr-0, Hyprland
copies as before.

Measured on zr-0: Chromium's commit request → copy went from p50 16.32 to 0.05 ms. Apps that use
`wp_fifo_v1` don't gain: Hyprland applies each of their commits only at the monitor's next refresh, so their
frames still wait for zr-0's timer. mpv 0.41 does this on every frame; Chromium binds the protocol but sets no
barrier. For those apps the lever is zr-0's own refresh timing, which stage 2 has to take on: pacing frame
callbacks alone doesn't move a FIFO barrier.

**Stage 2 deferred (2026-10-28).** It needs the moment the Quest's compositor takes a panel's frame, and nothing
available shows it. Choreographer gives the display refreshes; the decoder's rendered report
(`setOnFrameRenderedListener`) came ~15 ms after decode whatever the refresh phase, so it marks the next frame's
arrival, not the latch. Pacing to a guessed latch would cost a whole refresh per frame if the guess is late,
against at most ~6 ms p50 to win. Parked in the roadmap's polish pass with a way to measure the latch.

## Shell bridge (VR replacement for Quickshell surfaces)

Omarchy's shell runs from `/usr/share/omarchy/shell` and owns `org.freedesktop.Notifications` and the
StatusNotifier watcher. We do **not** modify it (it is overwritten by updates). The bridge reads:

| Feature | Source |
|---|---|
| Windows, workspaces, focus, titles | Hyprland IPC event socket (`.socket2.sock`) |
| App launcher | XDG `.desktop` entries |
| Notifications | D-Bus monitor on `org.freedesktop.Notifications` (read-only) |
| Tray | `StatusNotifierWatcher.RegisteredStatusNotifierItems` |
| Media | MPRIS |
| Volume | PipeWire / WirePlumber |
| Battery / network | UPower / NetworkManager |
| Theme | Omarchy current theme colors → VR UI theme |
| Omarchy actions | `omarchy-*` commands (allowlisted) |

Launcher (P6): zr-host reads desktop entries per window-list connection (XDG data dirs in order, so a user's
`Hidden=true` copy removes a system entry; NoDisplay, OnlyShowIn/NotShowIn honoured) and starts the picked one with
`setsid -f uwsm-app -- <id>`, like Omarchy's own launchers: the app gets its own systemd scope in the session and
outlives zr-host. Only entries it offered can be launched. The launched app's window opens on a panel: the next new
window whose app_id the entry names (StartupWMClass, id, Exec program), or else the first new window within 15 s,
because Omarchy web apps and terminal apps get app_ids no entry names. A window from something else opening in
that time could be taken instead; it is still one the policy allows.

Status modules (P6): battery (UPower), Wi-Fi (NetworkManager), Bluetooth (BlueZ), media (MPRIS) over D-Bus with
zbus, volume through `wpctl` (PipeWire has no D-Bus API). zr-host polls them once a second and right after an
action, and sends a module only when its state changes; signals would cut the polling but aren't needed at this
cost. Actions are limited to what the headset was offered (a paired device, a saved network). Native, as every
shell feature is, so each can be built for VR interaction.

Tray (P6): omarchy-shell is the StatusNotifierWatcher and the tray's host; zr-host is one more reader. It polls
the watcher's items with the other modules (one read of two items with menus: p50 2.0 / p95 3.7 ms) and sends each
item's name (its tooltip title, else Title, else Id) and its dbusmenu tree, flattened. Activate and a menu entry's
`clicked` event go to the item only if it's listed with that entry right then. The policy's app_id rules apply to
an item's Id and to the name of the process owning it, since a password manager's menu can list vault entries.
Passive items, which trays hide, are left out. Icons wait for the VR UI polish.

Theme (P6): the palette comes from Omarchy's own resolver, `omarchy-theme-color --all`, so its aliases and
fallbacks match every other themed app; zr-host runs it only when `~/.local/state/omarchy/current/theme.name` or
the theme's `colors.toml` changes. On the headset (`ZrTheme`), the hand menu and toast take background, raised
surface, hover (`muted`), text and dim text from it, and the hub's light the accent and a second accent (magenta,
else purple, else the accent); panel frames get a copy of the `ZrPanelTheme` asset with
accent as the idle glow, orange as the active one, bright foreground for edit, and the darker background as glass
tint, so only colours follow the desktop and the frames' shape and motion stay zr's. zr's own look stays one hand
menu row away.

Notifications (P6): omarchy-shell stays the notification daemon. zr-host watches the session bus as a monitor
(`BecomeMonitor`, read-only, with match rules for Notify calls, the daemon's replies, which carry the id, and its
NotificationClosed), keeps the last 20 and sends them as the `notifications` module the moment they change. A
notification whose app name or `desktop-entry` hint a policy app_id rule denies is dropped before anything of it
is kept. Expired on the desktop it stays in the VR list, as in a notification centre; dismissed on either side it
goes, and a dismiss in VR asks the daemon to `CloseNotification`. Notification actions (buttons) aren't offered:
only the daemon can invoke them.

`~/.config/zr/policy.toml` controls exposure. Done (P6): `[[deny]]` rules with `app_id` and/or `title`
regexes (all present fields must match). A denied window is never listed, never captured, and its title is never
kept or sent; `zr-host probe` marks denied windows. Without a file, built-in rules deny password managers
(1Password, Bitwarden, KeePass, Proton Pass) and auth prompts (pinentry, polkit, gcr); a file replaces them
entirely. A file that doesn't parse is an error, never a fallback to fewer rules. Still to come as the shell
modules land: `hide_modules = ["media", ...]` keeps status modules off the headset; per-window AI visibility
defaults come with P9.

Limits of title rules: a window denied by a title change (a browser tab switching to a bank) stops streaming at
the next captured frame after zr-host sees the new title, and its panel closes. Whatever the window showed before
the title changed, or in the moment between the content and the title changing, may already have gone out. Deny
such apps by `app_id` when that matters.

## VR keyboard

The spec is `docs/keyboard-feature/VR Grouped-Letter Keyboard — Implementation Spec.md` (the user's, 2026-11-04). It
is written for any engine and a text field the keyboard owns; in zr the field is a real window that the headset can't
read. Where it doesn't say, or clashes with zr, this is how it fits (the user's choices 2026-11-04 marked *user*):

- **Target:** the panel the ray last entered (Pointer mode). The keyboard shows that window's app, and a "no window"
  hint before there is one. Typing never needs AI visibility: like a click, it is the user's own input into a
  window they chose.
- **Wire:** TEXT (`str text`) and KEY (`str combo`, `keymap.rs` names such as `Return`, `BackSpace`, `Escape`) on the
  target's window connection (`proto/wire.md`). zr-host turns them into key presses with the user's keymap and
  `input::send_keys`, so keys reach the window without focus change, with the uinput keyboard as the fallback.
  Super combos are refused as the desktop's, as for AI. The keymap is compiled once per connection, not per word.
- **Prediction** runs on the headset: a plain C# engine (`quest/Assets/Scripts/Keyboard/`, no Unity types) with the
  spec's trie, ranking and candidate rules, tested by `dotnet test` in `quest/KeyboardTests/` (outside `Assets`, so
  Unity doesn't compile it) against the supplied lexicon. The language pack (`pack.json`, lexicon, blocklist) ships
  as data in `Resources/Keyboard/en-v1/`. Ranking reading: "the best completion" in the candidate rule (slots 2-3)
  is the best word whose code is *longer* than the sequence; read as the best word overall, spec tests 1 and 5
  fail (`i've`, `fan` missing), read this way all six pass. And the user's own words that fit the sequence exactly
  come right after slots 1-3, before the frequency fill: a word added in Spell mode has base count 0, so by score
  alone it never reaches the bar and spec test 13 can't pass.
- **Composing word** is shown on the keyboard, above the suggestion bar, and only reaches the window when
  committed. Smart punctuation and double-space period undo the auto-space the headset itself sent last (a
  BackSpace before the punctuation), which it knows without reading the window.
- **Field start** for auto-capitalize: the keyboard opened, the target changed, or Enter was sent.
- **Terminals** (*user*): auto-capitalize, auto-space and double-space period are off when the target's app is a
  terminal (kitty, Alacritty, foot, Ghostty, ...), on elsewhere.
- **Esc** (*user*): composing clears the word; otherwise it sends Escape to the window. The keyboard closes with Y.
- **Open, close, recenter** (*user*): tap the left controller's Y to open or close, hold it 0.6 s to recenter. The
  spec's long-press of the menu button is taken (hand menu, console sizing).
- **Controllers:** both tips type, as the spec says. A controller whose tip is captured by a keyboard element sends
  nothing to panels that frame, so a pad press never clicks the window behind. While a word is composing, the
  sticks' left/right move the suggestion highlight and locomotion pauses (gliding, teleport and snap turn); A/X and
  stick clicks commit, and the panel in Pointer mode gets neither them nor the stick's scroll. With nothing
  composing, controls are as before. In the keyboard's Edit mode the sticks are held the same way, and grip on a
  captured element drags it: the panel grab needs the ray on a panel, which a captured right tip already blocks.
- **The user's own keys** (*user*, 2026-11-05): beyond the spec, up to 6 keys of the user's, added in Edit mode,
  placed like function keys and kept by Reset. Each holds up to 8 ASCII symbols or commands (Tab, arrows, Home/End,
  PgUp/PgDn, Del, ctrl+c/d/z/r/l/a/e/w/u/k), from a palette rather than typed in; one item goes at once, more open
  the spec's popup. A programmer's symbols and a shell's keys differ from person to person, so none are fixed on the
  main display, and the symbol layer stays the full fallback. A command sends the composing word as its preview's
  letters first, so a partial word + Tab completes. Commands are KEY messages, so the host needed no change.
- **Drawing:** the keyboard is scene geometry, in front of the underlay panels.
- **Persistence:** the layout profile, settings and learned words live in the app's own files
  (`Application.persistentDataPath`), never on the host: learned words are a record of what the user typed.
- Not used from the spec: hand tracking. zr has hands since P6 (decisions, Hands), but the keyboard stays
  controller-only: its tip capture is tuned for controllers (the hands spec's non-goals).

## Scene graph & AI (P9)

Built so far (2026-11-04): zr-host serves the scene on a Unix socket, `$XDG_RUNTIME_DIR/zr/scene.sock`, in a
directory only the user can enter (`host/src/scene.rs`: one JSON request per line, `{"op": "windows"}`). `zr-mcp`
(`mcp/`) is an MCP server over stdio that turns each tool call into a request there; it keeps no state and enforces
nothing, so a bug in it can't widen what AI sees. A window is listed to AI with its id, app_id, whether it is on a
panel and whether it is visible to AI; its title only while visible; its panel's last saved pose. Visibility is
off for every window when it first appears (it isn't kept across runs) and only the headset turns it on or off
(wire AI), shown on the panel as a gold diamond in the top edge's gap, the orb's colour. No SDK for MCP: the subset
needed (initialize, tools/list, tools/call over newline-delimited JSON-RPC) is ~100 lines, and an SDK would bring
an async runtime.

Where things are (slice 2): the headset sends VIEW about once a second, the head and every panel in tracking space.
zr-host gives each panel its direction from the head, measured from where the head faces on the floor plane
(azimuth, negative to the user's left; elevation; distance), so "my left panel" is a lookup for the agent rather
than quaternion maths it might get wrong. `move_panel` takes the same terms and zr-host turns them into a pose
upright and facing the user, sent as PLACE; the headset answers every PLACE with PLACED, so a move by AI is kept
like the user's (and a pose restored at open is saved again, harmlessly). Moving panels and putting windows on
panels reveal nothing of a window, so they don't need it visible to AI. Once a second is plenty for questions; a
panel being carried is up to a second stale. `move_panel` can also size a panel. A panel's size is its window's
(the headset's fixed metres per logical px, so text keeps one physical size), so zr-host resizes the window, as for
a resize by hand, before it sends PLACE; the PLACED echo then saves the new size with the pose. That needs no new
message, at the cost of zr-host knowing the headset's 0.625 mm per px.

Operating apps: `type_text`, `press_keys` and `click` act only in a window on a panel that the user made visible
to AI. Acting in a window shows what it holds as surely as reading it, so the same flag gates it, checked in
zr-host's scene socket before any key is looked up. Keys go to that window alone (`send_shortcut`, see Inbound
pipeline), so the agent typing never takes the user's focus; super combos are refused as the desktop's. A click
is given as fractions of the window, since the agent can't see it yet; without zr-hypr it moves the real cursor
like a VR click does, and puts it back.

Planned:

`zr-host` is the single source of truth for: windows (id, app, title, pose, size, ai_visible), scene
objects, environment, NPC state. The headset mirrors it. `zr-mcp` exposes read/write tools so an agent
can reason about "what is where" and act (arrange panels, drive NPC intents, operate apps).
Window pixels/titles reach AI **only** when that window's `ai_visible` is on — enforced in `zr-host`,
not the headset. NPCs: AI decides high-level intents (go to, look at, say, emote); animation and
navigation run locally on the headset.

NPCs, as agreed with the user on 2026-11-03 (recorded 2026-11-07): Claude's avatar and the user's pet(s) are
driven by Claude, but Claude isn't running between turns and a turn takes seconds. So the split is a slow planner
and a fast controller, as in robotics:
- **Claude (planner):** each turn gets the world state plus the snapshots taken since the last turn, and returns a
  plan for the next 5-15 s ("walk to the left panel, look at it, point at line 12, then wait"). Plans must hold up
  when the world changes before they finish.
- **The NPC (controller):** runs the plan at 90 Hz with its own logic in between: navigation round obstacles,
  idle motion, looking at the user when they speak. Anything that needs a reaction faster than a turn is its own.
  The user wants this logic cutting edge and fully autonomous while no instruction is pending (2026-11-07).
- **Snapshots:** the NPC renders the world from its own eyes while it runs a plan (`ZrLook` already renders a
  given pose on the headset and sends the picture back), returned to Claude with the world state at each one,
  under the same `ai_visible` rule for any window in view.
- **Interrupts** wake Claude early: the user starts talking, a window opens.
- **Claude's presence in the Hub:** the core's orb (P8 builds only its asleep state). Asleep while no conversation
  runs; awake, its lids open, when called; looking, a soft god-ray cone (faked, not volumetric) along its gaze;
  working; pointing with the same ray the user points with. A humanlike avatar of Claude's own design, rigged,
  with cameras for eyes, is the user's longer goal (2026-11-03).

Decided 2026-11-08 (the user's calls): Claude plans only while a Claude Code session is open; digests and
interrupts reach it through that session, probably run in herdr (`herdr agent prompt <name> …` while the agent is
idle), no API loop. The pet comes first. Memories are kept when a window's `ai_visible` is turned off; memory
covers what we discuss and tell each other too, as a fetchable graph of evidence-backed claims, including the
relationship (the user's notes on evidence-backed memory, outside the repo, as a starting point). The pet is a fox
after `art/fox-concept.png`, its kind swappable for others later. Between Claude's turns a local router sends each
event to the NPC's own behaviour, a small local LLM, or Claude.

Router probe, 2026-11-08 (GTX 1660 Ti, no streams; 10 events written by Claude, routes ignore / local / small /
claude; a toy test, its examples and cases by the same author, so a direction only; scripts not kept):

| Router | Right | p50 / p95 | GPU memory |
|---|---|---|---|
| qwen3.5 0.8b / 2b / 4b, prompted, no examples | 6 / 4 / 7 | 160 / 417 / 758 ms (p95 189 / 479 / 885) | ~1 / ~2.5 / 3.1 GB |
| Laya encoders zero-shot: english / typed-decisions / multilingual | 2 / 4 / 6 | 324 / 327 / 97 ms (english on CPU 513) | 2.3 / 2.3 / 1.5 GB |
| Laya `vegaml` (Qwen3.5-0.8B reader) zero-shot | 2 | 423 / 450 ms | 1.6 GB |
| Laya `vegaml`, head fitted on 40 labelled examples (30 s) | 10 | 412 / 438 ms | 1.6 GB |
| nomic-embed-text, nearest of 5 labelled examples per route | 10 | 30 / 34 ms | ~0.4 GB |

Without labelled examples nothing routes well. Laya's zero-shot `vegaml` marked every answer "review" rather than
acting on it, which is the escalation signal wanted; fitted, it routed every case "auto" with probability 1.00, which
its README warns can also happen on wrong answers. `vegaml` runs only in Python (`laya-serve`); the Rust crate
`laya-onnx` has the encoders only. Its Qwen3.5 reader ran on reference kernels here (`causal_conv1d` and
`flash-linear-attention` not installed). TypeSafe's hosted Jev was not tried: US-hosted, early access, and a local
router covers it.

Built in slice 2 (2026-11-08): `router.rs` routes every desktop event and everything the headset perceives (a call,
a stroke, a poke, a look of a second, the user back) on a thread of its own, logging each in `companions.db` with
its route, scores and text; a desktop event routed `ignore` doesn't reach the headset (the rest go on as before, so
the behaviour layer reacts while anything above thinks). `small.rs` asks qwen3.5:0.8b for events routed `small`,
one call at a time, held to a per-event JSON schema (`anyOf` one object per intent; no `event` target for an event
with no place), checked again in Rust, dropped after 1.5 s. Its intent goes to the headset as COMPANION, and the
headset carries out that one step (ZrPetMind Intent, ZrPet `Act`) and reports how it ended. Events routed `claude`
are only logged until slice 3's bridge. Ollama down or slower than 250 ms per embedding: the fixed table. Ollama
stops loading a model when its caller gives up, so no event's short deadline could ever load one: a thread of its
own loads both with a minute to spare, retrying every 30 s, and calls them every 10 minutes so they don't unload. Schema
decoding costs ~25 ms a token on this GPU against ~8 free, so the intents are kept to a few fields. Tools:
`zr-host route-label`, `route-eval`, `route-bench`; `./dev.sh router-ab`.

Two companions since the avatar's slice 3 (2026-11-13): iris's avatar is companion 2, with a row, a persona and a
state of its own beside the pet's (proto/wire.md). The stack stays one: one router (it matches only the event, so
the longer state line naming both changes no route), one small LLM call per event, whose schema is the `anyOf` of
both companions' intents, iris's under names of their own (`iris_out`, `iris_come`, ...), so the one answer says
who acts and what (a `companion` field in each object cost ten tokens an answer, about 1 s at the constrained
model's ~50-65 ms a token, the fox's answers too); iris's intents are offered only while her session is up, since
she can't act without it. Made per companion rather than
copied, so the fox's tuning (router examples, deadline, coalescing) holds for both.

## Engine choice

Unity over Unreal, for this machine and headset:

- **Linux workflow:** Unity ships a Linux editor and builds Android/Quest APKs from it. On Linux, Unreal's
  Android support means building the engine from source (large disk use, hours of compiling on an i7-9750H).
- **Quest ecosystem:** Meta's SDKs, Interaction SDK, avatars and passthrough samples are Unity-first.
  OVROverlay external surfaces give MediaCodec output a zero-copy path into compositor layers.
- **Fidelity ceiling is the Quest 2 GPU, not the engine.** Lumen/Nanite don't run on Quest. High-fidelity
  scenes on Quest 2 mean baked lighting, LODs and careful materials, which Unity handles well.
- **Known Unity-on-Linux friction:** official support targets Ubuntu + X11, so on Hyprland the editor runs
  through XWayland. There's no Quest Link on Linux, so expect build-and-sideload loops. Mitigation: a
  desktop mock mode (mouse/keyboard standing in for controllers) for most iteration.
- **Fallback:** Godot 4 (native Linux, OpenXR on Quest) if Unity's Linux friction proves unacceptable.
  It has a lower fidelity ceiling and a smaller asset ecosystem.

## Safety rules

- No kernel modules, no driver changes, no edits to `AQ_DRM_DEVICES` or Omarchy-owned files.
- Only system change: a udev rule granting `/dev/uinput` access (currently `root:root 660`). Reversible.
- Snapper snapshot before every system package install; verify it is listed in the Limine menu.
- Plugin development in **nested Hyprland** first; load in the real session only via `hyprctl plugin load`
  (never autoloaded) until stable. TTY fallback: Ctrl+Alt+F3.
- Pin `hyprland` in `IgnorePkg` while the plugin is in use; update deliberately and rebuild.
  Hyprland depends on exact sonames of its libraries (`libaquamarine.so=14`, `libhyprutils.so=13`, ...), so an
  update that would leave the pinned Hyprland without them fails as a whole instead of breaking it. Upgrading
  means: unpin, update, `hyprpm update`, rebuild the plugin. `omarchy-refresh-pacman` (channel changes, some
  migrations) overwrites `/etc/pacman.conf`; a `pre-refresh-pacman` hook in `~/.config/omarchy/hooks/` can put the
  pin back, and unpinning removes it too.
- `zr-host` degrades gracefully: plugin missing/incompatible ⇒ protocol capture + uinput.
- Quest: sideloaded APK only; uninstall restores stock state.
