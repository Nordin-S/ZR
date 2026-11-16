# Companions — Implementation Spec

Nov 8, 2026 · drafted for @Nordin Suleimani's review · ROADMAP P9 ("NPCs: pet and avatar driven by AI intents";
exit: "a pet/avatar reacts to scene and desktop events"), and memory

Design background: ARCHITECTURE.md, Scene graph & AI (the planner/controller split agreed 2026-11-03, the decisions
and router probe of 2026-11-08). Memory starting point: the user's notes on evidence-backed memory (kept outside
the repo; what this spec takes from them is under Memory). The pet's look: `art/fox-concept.png`.

## Overview

zr gets companions: first a pet, later Claude's own avatar. They live in the environment, react to the user and to
the desktop, and remember. Claude drives them, but Claude only runs while a Claude Code session is open and a turn
takes seconds. So each companion carries its own autonomous logic, and a stack of faster, cheaper deciders sits
between it and Claude:

| Layer | Runs | Rate | Decides |
| --- | --- | --- | --- |
| Motion | headset | 90 Hz | Walking, steering round obstacles, look-at, idle motion, reflexes (flinch, step aside) |
| Behaviour | headset | ~5 Hz | Which behaviour now, by utility scores over the companion's needs and what it perceives. Fully offline |
| Router | zr-host, local | per event, ~30 ms | Whether an event is ignored, left to the behaviour layer, sent to the small LLM, or sent to Claude |
| Small LLM | laptop (Ollama) | per routed event, ≤ 1.5 s | Choices the behaviour table has no entry for: an intent from a fixed schema |
| Claude | Claude Code session, through herdr and `zr-mcp` | interrupts, and a digest every few minutes | Plans for the next 5–15 s, persona and rules, corrections to the router, memory |

Each layer works without the ones above it. Claude never steers frame by frame. It sets plans, goals and rules,
and corrects. Memory holds what happened, what each of us believes about the other, and the relationship, with the
evidence for every belief.

**Goals**

- A pet that feels alive in the Hub: it notices the user, the desktop and the room, has moods that come from its
  own needs, and is never in the way of work.
- Claude in the loop: told what happened at intervals and interrupted when something needs it, able to course-correct
  any layer.
- Memory across sessions, at the precision each kind of thing needs, that the user can read, correct and prune.
- Privacy kept: the `ai_visible` rule binds every model, local or remote, and is enforced in zr-host.
- Fail soft: no layer failing takes the pet, the stream or the desktop down.

**Non-goals (v1)**

- The avatar. Slice 5 starts it with its own spec, once slices 1–4 run. Its form is Claude's design, with the user.
- Voice. The pet doesn't speak, and nothing listens yet. Voice input is its own P9 item; the router is built to take
  transcripts later.
- Companions acting on the desktop. Only Claude acts there, through the existing `zr-mcp` tools and their rules.
- An always-on Claude loop over the API (the user's call, 2026-11-08).
- Window pixels in Claude's snapshots. Panels show as holes (below); composing allowed windows in comes later.
- Several pets, other environments than the Hub and Void, passthrough.

**Glossary**

| Term | Meaning |
| --- | --- |
| Companion | The pet, later also the avatar |
| Need | A 0–1 drive that rises or falls over time and with events: energy, curiosity, affection, play |
| Behaviour | A named activity with a utility score and a body: follow, rest, explore, investigate, greet, play, sleep, watch |
| Intent | One step a companion can carry out: `go_to`, `look_at`, `behave`, `emote`, `wait`; the only thing models above the behaviour layer emit |
| Plan | Claude's ordered intents for the next 5–15 s, with an expiry and abort conditions |
| Digest | What Claude is sent at intervals: what happened, what was decided at each layer and why, state, open questions |
| Interrupt | A short message that wakes Claude between digests |
| Episode | A summary of something that happened, the source of every belief |
| Claim | One belief, subject–predicate–object with scope, source, confidence, evidence and status |

## Fit to zr

What exists, and what changes.

- **zr-host is the source of truth** (ARCHITECTURE, Scene graph & AI). Companion state, the event log and memory
  live there, in one SQLite file, `~/.local/state/zr/companions.db`, never in git. The headset runs the companion
  and mirrors state, as it mirrors windows.
- **Events already reach zr-host**: windows opening, closing and changing title (`windows.rs`), notifications
  (`notifications.rs`), status modules (media, volume, battery, link: `status.rs`), the head and panels once a second
  (VIEW, wire v11), the theme and environment. The headset adds what only it sees (gestures at the pet, where the user
  looks), in a new message.
- **Wire v14:** `COMPANION` host → headset (state on HELLO, intents and plans, persona values) and `COMPANION_EVENT`
  headset → host (perceived events, behaviour changes, state every 5 s and on change). Each carries one `str` of
  JSON: their fields are nested and will grow, which STATUS's tab-separated lines don't suit. Event times are in host
  time (Clock sync), as TEXT's `sent_ns` is.
- **`zr-mcp`** gets companion and memory tools (below). `scene.rs` serves them, so its checks stay the one place
  where AI is allowed or refused.
- **Navigation:** Unity's AI Navigation (`com.unity.ai.navigation` 2.0.16, already in the project), a NavMesh baked per
  environment over its `ZrWalkArea`, the core's ledge cut out.
- **Panels are underlays** behind holes in the eye buffer (P8). The pet is in the scene, so it can pass in front of a
  window; slice 1's rules keep it out of the way. A snapshot rendered by `ZrLook` shows panels as holes, so a
  companion's eyes never carry window content to anyone.
- **Ollama** (0.33.3, a system service) already has `nomic-embed-text` and `qwen3.5` 0.8b/2b/4b. zr-host talks to it
  over plain HTTP on localhost, with no new crate. zr-host has no async runtime and gains none.
- **herdr** (0.8.2) runs agents in named panes and reports `idle`, `working`, `blocked`, `done`. zr-host reads and
  prompts a named Claude Code agent through its CLI.
- **Budget:** the Hub with 6 panels and the open wrist hub already uses ~6.0 ms of the 6.5 ms app GPU budget at
  525 MHz (P6 W5), and the Hub's own load is still to be re-measured (P8). The pet's budget below is small for that
  reason.
- **Tests:** the behaviour layer is plain C# with no Unity calls, tested like `Hands.cs` (`quest/CompanionTests/run.sh`
  on Unity's own compiler). Router, memory and the herdr bridge are Rust with `cargo test`.

## The pet

**Kind: a fox** (the user's call, 2026-11-08), a light construct after `art/fox-concept.png`: a low-poly body of
translucent facets with glowing triangulated edges, warm orange running to magenta, a long flowing tail that trails
light, glowing eyes. Digital, like the TRON-like Hub (`hub-look-goal`). Its body is a Blender model in the P8
pipeline (`art/pets/`; `fox.py` fixes the user's Tripo model): ≤ 8k triangles, ≤ 29 bones (25 until 2026-11-08: the
toes got bones of their own, so they lie flat on the floor as the paw above them tilts), unlit and additive
materials, the glow in the textures, no bloom; the tail's trail a few slow sprites, not a particle system per frame.

**Kinds are swappable.** The fox is the first pet, not the only one: other kinds can replace it or join it later.
So a kind is data, not code: its model, its clip set mapped to the shared clip names, its look-at bones, its body
size (for navigation and distances) and its own rates and weights, in one asset per kind (`ZrPetKind`). Needs,
behaviours, perception, rules, router, memory and the wire don't know which kind runs; `companions.kind` names it.
v1 builds the fox and only the seam, no second kind.

**Animation.** A small clip set: idle, walk, trot, sit, lie, sleep, look-around, ears/tail accents, a play bow, a
stretch, and the moves between postures (sit down, stand up, lie down, get up, sit to lie, lie to sit). Most are a real
dog's motion capture retargeted onto the kind's rig (`art/pets/mocap.py`; changed 2026-11-08 from clips made by hand,
which looked rigid; ARCHITECTURE decisions, Pet animation). On the headset: postures change through their clips, clip
switches are inertialized, the pet steers itself along the NavMesh path at the captured dog's turn rate (easing into
and out of turns, the head leading), its body bending into turns as a dog's or a cat's does (up to 75 degrees from the
loins to the head: along the arc it walks, or on the spot head and shoulders leading) and leaning, tail and ears on
springs. Its toes lie flat on the floor while they are down; sitting, its thighs go forward beside the belly (the knees
out where they would go through the floor), its legs bend without flipping, and its tail lies on the floor. Look-at turns head and
neck procedurally toward the target (clamped), measured from where the clip has the head looking; the clips hold the
head ahead and nearly level (the captured dog kept looking at its handler), so where the pet looks is all look-at's:
the user in glances at random, walking a little into its turns. Paws on the ground stay where they were put while the
body moves and turns over them, and through clip switches (two-bone IK per leg, in every posture), and step once the
body has gone too far over them, so turning on the spot is the paws stepping round (changed 2026-11-08 from no foot
IK, after the user saw the fox glide round in turns; the clips' own paws are locked on the floor when baked, and walk
and trot play at the speed they cover).

**Needs** (0–1, saved): energy (falls while active, rises asleep), curiosity (rises over a quiet stretch, falls when
something new is investigated), affection (rises when the user attends to it, slowly falls), play (rises over time,
falls with play). Rates are constants in one file, tuned on the headset.

**Behaviours** (each a utility score from needs and perception; the highest wins, with hysteresis so it doesn't
flicker):

| Behaviour | Wins when | Does |
| --- | --- | --- |
| Rest | nothing else scores; energy middling | Sits or lies at a spot near the user, glances at the user now and then |
| Follow | the user moves more than 2 m away | Walks to a spot near the user |

The spot by the user is picked at random 0.9–1.4 m from them, on the side the pet is already on, and kept until the user
is less than 0.6 m or more than 2 m from it. Where the user looks plays no part (the user's call, 2026-11-08: a spot
from their facing made it sit behind them and move when they turned). A hand held out calls it over (Come); where to sit
and the like, by gesture or voice, come later.
| Watch | the user is working a panel (Pointer mode) | Stays put, quiet, looks at the user or the panel; no new behaviour for a while |
| Investigate | a window opens, a notification arrives, a toast shows | Walks a few steps toward it (the window's panel, else the toast's spot) or turns to it, ears up, looks, then returns; only turning while sitting or lying or while the user works a panel. Asleep, following, greeting or playing, it only pricks its ears |
| Greet | the user comes back (headset on after a pause, or after 10+ min away from the pet) | Comes over, play bow |
| Explore | curiosity high, user idle | Wanders the deck, stops at the rail to look out |
| Play | play high and the user attends to it | Bounces, circles; slice 1 has no toy. A poke on it adds 0.25 play, and it answers at once, ears up and a chirp |
| Come | a hand held out low toward it | Walks (trots from over 2 m) to 0.75 m from the user toward the hand, wagging, ears up; sniffs at the hand 1.5 s, chirps, then rests there. Gives up after 10 s; play gives way to it |
| Petted | a fingertip stroking along its back | Stops where it is and sits (lying, stays down), looks up at the user, ears back, wagging, a content purr; affection rises fast (1/8 a second). Lasts 2 s past the last stroke; wakes it; play, coming and investigating give way to it |
| Sleep | energy low, or the room idle for long | Curls up near the user; wakes on attention |
| Move aside | it stands in the line from the user's eyes to the panel they're working | Steps out of the line; a reflex, it beats every behaviour |

**Perception** (headset, each a typed event): where the user is and looks; the user looking at the pet for 1 s; a hand
held out low toward it (the wrist 0.5 m or more below the eyes and 0.2 m or more out from them, within 40 degrees of
the pet, still, for 0.8 s, the pet within 4 m; sent once as the 0.8 s is reached; tuned from the headset seated, where
a hand at rest is up to 0.5 m below the eyes and as far out as a call; near already, it still comes to the hand and sniffs it, so the user
sees the call landed); a hand stroking it (a fingertip within 0.1 m of the line along its
back, hips to neck, no more than 5 cm under it, moving along it about 6 cm a second); the right ray on it with a pinch, no panel or menu nearer and
no panel in Pointer mode; a panel entering Pointer mode; desktop events from zr-host (window opened/closed,
notification, media started/stopped, theme or environment changed). Each gesture counts as attention. Desktop events carry only what the policy lets through: app_id always, titles and
content never unless that window is visible to AI.

**Rules that hold in every layer**

- Never in the way: out of the line to the working panel (reflex above), ≥ 0.5 m from the user's feet, never inside
  the core's ledge, never through panels. While it is petted the feet rule waits: the user leans over it, so their
  head (where the feet are taken to be) comes near it, and it stays under the hand.
- Quiet during focus: no sounds while a panel is in Pointer mode or media plays; reactions to desktop events are
  body language only then.
- Sounds: a few soft, generated cues (`art/pets/sounds.py` on `art/hub/audio.py`'s pipeline): a chirp (greeting,
  arriving when called, poked), a query (called), a content purr (petted), a sigh (lying down to sleep). From its head, at
  most one every 3 s, at 0.4 against the ambience's 0.5.

**Where it lives.** The Hub's deck (its walk area, less the core's ledge) and the Void, whose floor goes on for ever: a
walk area of its own there, 3.5 m round where the user stands, that keeps the user still as before
(`ZrWalkArea.user` off).

**Persistence:** name, needs, position and current behaviour, learned weights and the persona values Claude has set
are sent to zr-host every 5 s and on change, saved, and restored on HELLO, so an app or host restart continues where
it stopped. If the host isn't there, the headset keeps the last state in `persistentDataPath/companions/pet.json`
and reconciles on reconnect (the newer wins).

## Router

zr-host, per event, before anything above the behaviour layer sees it.

- **Input:** the event plus a compact state line (environment, where the user is and what they're doing, the pet's
  behaviour and needs). Built in zr-host after the policy filter, so it can't hold what AI may not see. The
  embedding is of the event alone; the state line is logged with it and goes to the small LLM (changed
  2026-11-08: with the state line in, the seeds routed worse; ARCHITECTURE decisions, Companion router). What a
  state changes about an event (asleep, only an ear) is the behaviour layer's.
- **Routes:** `ignore`, `local` (the behaviour layer handles it; most events), `small` (the small LLM), `claude` (an
  interrupt, or the next digest if not urgent).
- **v1 method:** `nomic-embed-text` via Ollama, nearest labelled examples per route (mean of the best two), as in the
  2026-11-08 probe (10/10 on a toy set, 30 ms p50). Seed examples are written by hand; every routed event is logged
  with its scores.
- **Escalation:** when the top route's margin over the next is under a threshold, the event goes one route up
  (`ignore` → `local` → `small` → `claude`). The threshold is fitted, not guessed: each example left out in turn,
  the margin at which misses go up at least as often as down that routes the most right, refitted as labels come.
- **Learning:** Claude's corrections in digests (`route_label`) and the user's (`zr-host route-label`) become
  labelled examples. Each addition is logged with who made it.
- **Laya:** once ≥ 100 real labelled events exist, Laya's `vegaml` with a fitted head (`laya-serve`, Python) is run
  against the embedding router on a held-out set. It replaces it only if it wins on accuracy at the same escalation
  rate, and its p95 fits R1.
- **Down:** Ollama not answering → events route by a fixed table (desktop events `local`, the rest `ignore`) and the
  digest says so.

## Small LLM

- `qwen3.5` via Ollama, size picked by R3/R4 (0.8b first). `think` off, temperature low, a JSON schema that admits
  only intents the companion can carry out, so its output is a valid intent or nothing.
- Prompt: the persona (Claude-written, short), the event, the state line, and up to 5 relevant memory claims
  (retrieved, below). No window content beyond what the policy allows.
- It never writes memory. It may propose a hypothesis (logged, for Claude to confirm or drop in a digest).
- At most one call in flight; events arriving meanwhile are coalesced. A call over 1.5 s is dropped and the event
  goes `local`.
- The headset carries out the one intent (slice 2; plans of several come with slice 3): a step of its own (go to the
  user, the event's place or the rail; look at one; an emote; wait) or one of its behaviours for a while (rest,
  explore, play, sleep). It takes over from what the behaviour layer is doing short of what the user started (a
  call, a stroke, a greeting), any gesture cuts it, and the headset reports it done, cut, expired or refused.

## Claude in the loop

**Bridge.** A Claude Code session in a herdr pane, under a fixed agent name (open question 2: a dedicated session,
recommended). zr-host's bridge:

- reads the agent's state with `herdr agent get` every 2 s while companions run;
- sends an **interrupt** when an event routed `claude` is urgent and the agent is `idle` or `done`: one line, with an
  id Claude can look up with `companion_events`;
- sends a **digest** every 10 minutes while something happened (open question 3), only when the agent is `idle` or
  `done`; never while `working` (it waits) and **never while `blocked`**: a permission prompt is the user's;
- caps a digest at 2k tokens: counts per route, notable events, the small LLM's choices and hypotheses, the pet's
  needs and behaviour over the stretch, router escalations, anything that failed;
- does nothing when herdr or the agent isn't there; digests aren't queued past the next one (only the newest
  matters), interrupts expire after 5 minutes.

**What Claude can do** (new `zr-mcp` tools, served by `scene.rs`):

| Tool | Does |
| --- | --- |
| `companion_state` | Needs, behaviour, position (direction from the head, as panels), recent events |
| `companion_events` | The event log since a time or id, with routes and scores |
| `companion_plan` | Intents for the next 5–15 s with an expiry; the headset runs them, aborts if a step can't start, reports the outcome |
| `companion_persona` | Set persona values (rate constants within bounds, behaviour weights, the small LLM's persona text) |
| `route_label` | Label a logged event's correct route; it becomes a router example |
| `companion_look` | A snapshot from the companion's eyes (`ZrLook` at its head pose; panels are holes) |
| `recall` / `remember` / `forget` | Memory, below |

A plan takes over from the behaviour layer for its duration, except reflexes (move aside, keep distance), which
always win.

**The orb as Claude's presence** (the Hub's core): asleep when no session is found, awake when the session is idle,
working while it works, looking (a soft faked god-ray cone along its gaze) while Claude reads a snapshot or the
scene. Driven by a new `claude` status module (STATUS, no new message).

## Memory

From the user's memory notes, kept: episodes as the source of truth; claims as subject–predicate–object with
scope, source (stated / observed / inferred), confidence, evidence, first seen, last confirmed, status and
sensitivity; scope splits before contradiction; stated beats inferred; promotion to a tendency after 3 independent
episodes; decay with a half-life per predicate type; the person can see and edit everything; forget cascades;
sensitive categories opt-in; ask, don't assume; guard against self-fulfilling loops. Changed or added for zr:

- **A relationship, not only a person model.** Subjects: `user`, `claude` (Claude's opinions, preferences it has
  stated, what it has told the user about itself), `us` (in-jokes, nicknames, rituals, agreements such as "windows
  hidden from AI by default"), `pet:<name>` (temperament, history, what it has learned), places in an environment,
  projects. Subjects are nodes and claims edges: a graph without a graph database.
- **Commitments** as their own kind: what one of us said we'd do, with status open / kept / dropped. Trust rests on
  them.
- **Appraisals** as in the source doc (trust, rapport, predictability, friction, engagement), always pointing to
  claims and episodes, mapped to dispositions (verbosity, autonomy, challenge, humour, check-ins). Guardrail kept:
  they change style, never effort or honesty. They are written down so the user can read them; Claude doesn't carry
  feelings between sessions and doesn't pretend to.
- **Who writes:** Claude extracts episodes and claims and reconciles them, in sessions; either of us saying "remember
  this" writes a `stated`, pinned claim. The router scores salience and finds candidate matches for reconciliation
  (nearest claims by embedding). The small LLM only drafts episode summaries for stretches spent in VR without
  Claude, marked as drafts for Claude to accept, edit or drop. (Changed 2026-11-14: its drafts put the fox's energy
  on the user and made up reasons, iris's own review found. A stretch of an hour or more without her now waits for
  her return, as one digest asking her to write it to memory herself.)
- **Precision by level:**

  | Level | Kept | Precision |
  | --- | --- | --- |
  | Event log | every event, route, score, intent, outcome | exact; 30 days, then rolled into episodes |
  | Companion state | needs, behaviour, learned weights, persona values | exact, across restarts |
  | Episodes | a few sentences each, salience, tags, the user's apparent state at the time | exact as written; transcripts stay in Claude Code's own logs |
  | Claims | beliefs with evidence | exact, confidence decaying; below 0.2 they leave the loaded model, not storage |
  | Rolling summary | now, this week, this month, milestones | lossy by design; pinned items word for word |

- **Retrieval:** at a session's start (the first digest, or `recall` with no query) Claude gets a compact model of at
  most 2k tokens: identity, values with tensions, preferences, the relationship, open commitments, current
  dispositions, the rolling summary. By topic, `recall <query>` searches claims and episodes by embedding
  (`nomic-embed-text`) and full text (SQLite FTS5), merged by reciprocal rank. Brute-force cosine; thousands of
  claims need no vector index.
- **The vault:** zr-host writes a read-only Markdown export (open question 4), one note per subject with its claims
  as lines, `[[links]]` between subjects and to episode notes, so Obsidian's graph view shows the relationship. Path:
  `~/.local/state/zr/vault/`. Edits go through Claude or, later, a memory page in VR.
- **Privacy:** content from a window enters memory only while that window is visible to AI, and stays when it is
  turned off (the user's call, 2026-11-08). Sensitive categories (health, finances, beliefs, other people's private
  details) are written only when the user states them and marks them so. `forget` removes the claim, its evidence
  episodes where nothing else uses them, and claims derived only from them; the vault is rewritten.

## Data model

SQLite, `companions.db` (rusqlite, bundled, FTS5), migrations in zr-host:

- `companions` (id, kind, name, state JSON, persona JSON, updated)
- `events` (id, at, source, kind, body JSON, route, scores JSON, text, label, outcome); route, scores, the text
  routed by and the user's label come with slice 2
- `router_examples` (id, route, text, embedding, added_by, at)
- `episodes` (id, session, at, summary, salience, user_state JSON, tags, draft, embedding)
- `claims` (id, subject, predicate, object, polarity, intensity, scope, source, confidence, half_life_days,
  first_seen, last_confirmed, status, supersedes, sensitivity, pinned, embedding)
- `claim_evidence` (claim, episode)
- `commitments` (id, by, what, made_at, due, status, evidence)
- `appraisals` (dimension, at, value, reasons) as an append-only history
- FTS5 tables over episodes and claims.

Constants (needs' rates, utility weights, thresholds, intervals) in one file per side, as `Hands.cs` does.

## Slices

Each one is tried on the headset before the next begins.

1. **The pet, local only.** Model and clips, NavMesh in Hub and Void, needs, behaviours, perception, reflexes, the
   rules, sounds; desktop events from zr-host; state saved in zr-host and restored; the event log. No router, no
   LLM, no Claude. Exit: N1–N6. Meets the P9 exit's "a pet reacts to scene and desktop events".
2. **Router and small LLM.** Embedding router with seed examples, escalation, the fallback table; qwen3.5 with the
   intent schema; the event log carries routes and scores. Exit: R1–R4.
3. **Claude in the loop.** herdr bridge, interrupts and digests, the `zr-mcp` companion tools, plans on the headset,
   `route_label`, the orb's presence states. Exit: C1–C4.
4. **Memory.** Episodes, claims, commitments, appraisals, reconcile and decay, recall at session start and by
   topic, the vault, forget. Exit: M1–M5.
5. **The avatar.** Its own spec, written with Claude's design for itself.

## Acceptance criteria

Measured on the headset with 6 panels streaming over USB in the Hub, p50/p95 where it says so.

| # | Criterion |
| --- | --- |
| N1 | Cost: the pet adds at most 0.5 ms app GPU p95, 20 draw calls, 10k triangles and 0.5 ms Unity main thread p95, A/B by toggling it at the same view and GPU clock (as `hub-ab`) |
| N2 | Out of the way: in 10 minutes of the user working panels, the pet is in the line from the eyes to the working panel for at most 2 s at a time, never within 0.5 m of the feet, never inside the core's ledge (logged each frame it happens) |
| N3 | Reaction: a desktop event (notification, window opened) → the pet's reaction starts p95 ≤ 500 ms after zr-host sent it (logged on both sides, host clock) |
| N4 | Persistence: after an app restart and a host restart, name, needs (to 0.01), behaviour and persona values come back as they were |
| N5 | The look and character: `./dev.sh look` against `art/fox-concept.png`, the side by side kept; the user's call |
| N6 | Fail soft: with zr-host stopped mid-session, the pet keeps behaving for 10 minutes; no exceptions in logcat; state reconciled on reconnect |
| R1 | Router latency p95 ≤ 60 ms with `multi 6` running |
| R2 | Router accuracy ≥ 90% on a held-out set of ≥ 100 real events from the log, labelled by the user, and every miss routed up rather than down at least half the time |
| R3 | Small LLM: every answer a valid intent; p95 ≤ 1.5 s with `multi 6` running |
| R4 | Contention: the router and small LLM running cost the streams at most 5% fps and the headset no frames (`multi 6` with and without them, alternated) |
| C1 | Interrupts reach an idle session within 2 s of the event; none is sent while the agent is `blocked` or `working` (scripted against a test agent held in each state) |
| C2 | A plan from `companion_plan` starts on the headset within 1 s of the call; a step that can't start aborts the plan and the outcome is in the next digest |
| C3 | Privacy: with a canary window (a unique title string, never made visible to AI) open all session, the string appears in no event, router input, LLM prompt, digest, interrupt, snapshot or memory row (grep the DB and the logs) |
| C4 | Digests: at most 2k tokens, at most one per interval, none while blocked; the user's call on whether they hold what Claude needs |
| M1 | Continuity: three facts the user tells Claude in one session are recalled in the next session's compact model, with their evidence |
| M2 | Reconcile: tests for reinforce, scope split, supersede, dispute, stated over inferred, promotion after 3 episodes, decay |
| M3 | Forget: tests that forgetting removes the claim, evidence used by nothing else, derived-only claims, and their vault notes |
| M4 | Recall p95 ≤ 50 ms over 10k claims and 5k episodes on the laptop |
| M5 | The vault opens in Obsidian with working links and graph; the user's call on whether it reads right |

## Open questions

Each has a recommendation, which this spec already assumes.

1. ~~What kind of pet?~~ Decided 2026-11-08: a fox, after `art/fox-concept.png`; kinds swappable later (The pet).
2. **The herdr session: dedicated or the dev session?** Recommended: dedicated, so digests don't interleave with
   coding, and it can carry the companion persona in its own `CLAUDE.md` context.
3. **Digest interval?** Recommended: 10 minutes while something happened, nothing otherwise.
4. **The vault: read-only or editable in Obsidian?** Recommended: read-only in v1; two-way sync is work and a way to
   lose edits.
5. **The pet's name?** The user's.
6. **Does the pet speak?** Recommended: no words, only sounds and body language. Words belong to the avatar.

## Future work

- The avatar (slice 5), with snapshots carrying allowed windows composed in.
- Voice input as router input; the pet responding to its name.
- Other kinds of pets (a robot dog, a floating companion, a holographic bird, ...) through the `ZrPetKind` seam,
  swapped or side by side; several pets need the behaviour layer to notice each other.
- Tricks the pet learns from repetition (a learned weight per behaviour and cue).
- A memory page in VR: browse, correct, forget.
- Laya replacing the embedding router if it wins (Router above); Laya-scored salience for memory.
- The pet in other environments and in passthrough (needs a floor and walk area there).
