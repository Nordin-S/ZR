# VR Grouped-Letter Keyboard — Implementation Spec

Nov 4, 2026 · @Nordin Suleimani

## Overview

Build a VR text-entry keyboard with 8 letter pads, 4 per hand. The user reaches a controller into a pad and pulls the trigger to add that pad's letter group to the current word; a predictive engine turns the group sequence into words and shows candidates above the keyboard.

The default grouping was optimized on the 30,000 most common English words. Frequency-weighted, the intended word is the top candidate 96.8% of the time and in the top 3 99.7% of the time; 68% of consecutive letters alternate hands. Picking from the suggestion bar averages about 3.6 actions per word versus 5.4 for full spelling.

**Goals**

- Fast, low-fatigue text entry with two tracked controllers.
- Live preview: the word being typed updates as each group is added, showing the most probable word.
- User-adjustable placement and spacing through an in-world Edit mode, with a one-step reset to the recommended defaults.
- Engine-agnostic design: this spec does not assume Unity, Unreal, Godot or WebXR. Use the project's existing XR input and UI systems.

**Non-goals (v1)**

- Languages other than English. The architecture must still treat letters, groups and lexicon as a swappable *language pack* (see Future work).
- Changing which letters belong to which pad. Letter-to-pad assignment is fixed and not editable by users.
- Swipe/gesture typing and voice input.

**Glossary**

| Term | Meaning |
| --- | --- |
| Pad | One letter-group target in 3D space, e.g. pad `R1` holds the letters I and T |
| Cluster | The 4 pads belonging to one hand |
| Group sequence | The ordered list of pad IDs pressed for the current word, e.g. `R1 L1 R2` |
| Code | A group sequence encoded as a string key used for lookup, e.g. `"R1L1R2"` |
| Candidate | A lexicon word whose code matches (exactly or as a prefix) the current group sequence |
| Composing word | The not-yet-committed word shown in the text field while typing |
| Commit | Finalizing a word into the text field (via suggestion pick, Space, Enter or punctuation) |
| Layout profile | The saved positions, spacing and scale of all keyboard elements for one user |

## Default layout

The keyboard has 8 letter pads in two 2×2 clusters, a function-key column outside each cluster, and a suggestion bar above. Positions are in keyboard-local meters: origin = keyboard anchor, +x right, +y up, +z away from the user; all elements lie in the z = 0 plane.

&#91;embedded content: default layout · front view, to scale\]

The right hand carries the two busiest pads (IT and BEGJQ), and consecutive letters switch hands 68% of the time. Pad IDs are shown here for reference; users see them only in Edit mode.

**Letter pads**

| Pad | Hand | Slot | Letters | Share of letters typed | Default position (x, y, z) m |
| --- | --- | --- | --- | --- | --- |
| L1 | Left | Outer top | H S V | 12% | (−0.32, 0.07, 0) |
| L2 | Left | Inner top | C F L U X | 12% | (−0.16, 0.07, 0) |
| L3 | Left | Outer bottom | M R Z | 9% | (−0.32, −0.07, 0) |
| L4 | Left | Inner bottom | N P W | 11% | (−0.16, −0.07, 0) |
| R1 | Right | Inner top | I T | 17% | (0.16, 0.07, 0) |
| R2 | Right | Outer top | B E G J Q | 16% | (0.32, 0.07, 0) |
| R3 | Right | Inner bottom | D O | 12% | (0.16, −0.07, 0) |
| R4 | Right | Outer bottom | A K Y | 11% | (0.32, −0.07, 0) |

**Parametric positions** (parameter names match the layout profile; defaults in parentheses)

- Inner pad column x = ±`clusterGap`/2 (±0.16); outer column x = ±(`clusterGap`/2 + `padSpacingX`) (±0.32). Left side is negative x.
- Top row y = +`padSpacingY`/2 (0.07); bottom row y = −`padSpacingY`/2 (−0.07).
- Pads are discs facing the user, visual radius 0.8 × `padCaptureRadius` (0.048), capture radius `padCaptureRadius` (0.06).
- Function columns x = ±(`clusterGap`/2 + `padSpacingX` + `functionColumnOffset`) (±0.46). Keys are 0.07 × 0.05 rounded rectangles stacked 0.06 apart, centered on y = 0.
- Suggestion bar center y = `suggestionBarHeight` (0.21); 5 slots of 0.12 × 0.05, 0.01 apart, centered on x = 0.

**Function keys** (top to bottom)

| Column | Keys | Default y of each key (m) |
| --- | --- | --- |
| Left | Esc, Caps, Sym, Spell, Edit | 0.12, 0.06, 0, −0.06, −0.12 |
| Right | Backspace, Punct, Space, Enter | 0.09, 0.03, −0.03, −0.09 |

**Visual style**

- Letters uppercase with no separators, cap height 2.5 cm, high-contrast text on a semi-transparent pad.
- Each hand's cluster has its own tint (left and right differ) so users learn which hand owns which pad.
- Function keys use a neutral style distinct from letter pads; Space and Enter may be slightly wider (up to 0.09 m) if the overlap rule allows.

## Interaction

A pad is pressed when a controller's *tip point* is captured by that pad and the same controller's trigger is pulled. Hover feedback must make the captured pad obvious before the press.

**Tip point**

- Each controller has a tip point 6 cm forward of the grip origin along the controller's pointing axis (configurable, `tipOffset`).
- If the project uses hand tracking instead of controllers, use the index fingertip and a pinch as the trigger; everything else stays the same.

**Capture (which pad is targeted)**

1. For each controller, find the nearest pad center within `captureRadius` (default 0.06 m) of the tip point.
2. Apply hysteresis: once a pad is captured, keep it until the tip is more than `captureRadius + 0.015 m` away or another pad is at least 0.02 m closer. This prevents flicker at pad borders.
3. Function keys and suggestion slots use the same capture logic with their own radius or box bounds.
4. Either controller may press any pad. The layout is optimized for left pads on the left hand and right pads on the right hand, but do not block cross-hand presses (setting `strictHands`, default `false`).

**Press**

- Trigger down while a pad is captured = one press. Fire on trigger-down crossing a threshold of 0.7 (normalized), re-arm when below 0.3.
- A press appends the pad ID to the group sequence and re-runs prediction (see Prediction engine).
- Trigger down with nothing captured does nothing (no error sound).
- Debounce: ignore a second press on the same controller within 80 ms.

**Feedback**

| Event | Visual | Haptic | Audio |
| --- | --- | --- | --- |
| Hover enter | Pad outline brightens, pad scales to 1.08x | Light tick (0.1 amplitude, 10 ms) | None |
| Press | Pad flashes accent color for 120 ms, scales to 0.92x then back | Strong pulse (0.6 amplitude, 25 ms) | Short click, panned to that hand |
| Suggestion commit | Chosen word flies from bar to text field | Medium pulse (0.4, 20 ms) | Soft confirm |
| Invalid action (e.g. backspace on empty) | None | Double light tick | None |

**Keyboard placement at open**

- On open, place the keyboard anchor 0.40 m in front of the headset (horizontal forward vector), 0.35 m below eye height, pitched 20° so the face tilts toward the user. Apply the saved layout profile's offsets relative to this anchor.
- The keyboard is world-locked after opening; it does not follow head movement. A Recenter action (function key, plus long-press of the menu button) re-runs the placement.

## Prediction engine

The engine maps the group sequence to ranked candidate words using a frequency lexicon and a trie keyed by pad ID. It must run fully on-device and answer each press in under 2 ms.

**Lexicon**

- Source file `en_lexicon.json` (supplied with this spec): an array of `[word, count]` pairs for the 30,000 most frequent English words, count = occurrences per billion words, sorted descending. Generated from the open-source `wordfreq` Python package.
- Words contain only a–z plus at most one apostrophe (524 such words, e.g. `don't`, `it's`, `you're`).
- Curation pass at build time:
  - Drop one-letter words except `a` and `i`.
  - Drop entries listed in `lexicon_blocklist.txt` (start it with obvious junk such as `ii`, `aol`, `adc`; profanity filtering is optional and off by default).
  - When two entries have the same letters (`don't` / `dont`), keep only the higher-count spelling.
- The lexicon is part of the language pack and must be loaded from data, never hard-coded.

**Encoding**

- Each letter maps to exactly one pad (table in Default layout). The apostrophe has no pad and is skipped when encoding, so `don't` encodes as `R3 R3 L4 R1`.
- A word's code = concatenation of its pad IDs, e.g. `the` → `R1L1R2`.

**Data structure**

- Build a trie at load time. Each edge is a pad ID (8-way branching). Each node stores:
  - `exact`: words whose full code ends at this node, sorted by score.
  - `topK`: the K = 8 highest-scoring words in this node's whole subtree (precomputed bottom-up).
- The current group sequence is a path from the root; keep a pointer to the current node so each press is one child lookup.
- If the path leaves the trie (no word has this code prefix), the state becomes **no match** (below).

**Ranking**

- `score(w) = log10(baseCount(w) + 1) + userWeight × log2(1 + userCount(w))`, with `userWeight` default 0.5.
- `userCount` increments each time the user commits that word. Words typed in Spell mode that are not in the lexicon are added to a personal lexicon with `baseCount = 0`.
- After a commit, update scores and the `topK` lists on the affected path (cheap: walk the word's path, re-sort).
- Optional v1.1: a bigram boost from the previous committed word. Leave a hook (`contextScorer(prevWord, candidate)`) returning 0 for now.

**Candidate list for the current sequence**

1. Slot 1 = the best `exact` word, if any.
2. Slots 2–3 = the next `exact` words, but only those whose score is at least the best completion's score minus 1.0 (i.e. at least 10% as frequent). This keeps true collisions visible (`some` / `home`) while hiding rare noise (`tv`, `iv` after `R1 L1`).
3. Fill the remaining slots (up to 5 total) from the remaining exact words and `topK`, merged by score, skipping duplicates.
4. If `exact` is empty, all slots come from `topK` (longer words the user is part-way through).

**Composing word preview (the letters that change)**

- The composing word shows one letter per press. Its letters are the first *n* letters of the slot-1 candidate, where *n* = number of presses.
- When a new press changes the leading candidate, earlier letters may change, e.g. after `R1 L1` the preview is `is`; after `R1 L1 R2` it becomes `the`. Crossfade changed letters over 150 ms so the change is visible but calm.
- Apostrophes from the candidate are shown in the preview but do not count as presses.
- **No match**: show the preview as dots (`••••`) in a warning tint, show an empty suggestion bar with the hint "No word matches — Backspace or Spell", and keep accepting presses.

**Case**

- Caps state (see Function keys) is applied at render and commit time; the engine always works in lowercase.
- Auto-capitalize the first letter after `.`, `?`, `!` + space and at the start of the field (setting `autoCapitalize`, default on). Always render the word `i` as `I`.

## Suggestion bar and function keys

The suggestion bar shows up to 5 candidates above the keyboard; the function keys sit in a column outside each cluster. Committing a suggestion must never require a long reach: thumbstick selection is mandatory.

**Suggestion bar**

- 5 slots in rank order left to right, centered above the clusters. Slot 1 is highlighted by default.
- Empty slots are hidden, not shown blank. When nothing is being composed, the bar is hidden (v1.1: show next-word predictions here).
- Three ways to commit a candidate:
  1. Touch a slot with either controller's tip and pull the trigger (same capture logic as pads).
  2. Push either thumbstick left/right to move the highlight; click the thumbstick or press the primary face button (A/X) to commit it.
  3. Press Space: commits the highlighted candidate.
- Committing inserts the word (with case applied) followed by one *auto-space*, clears the group sequence and resets the highlight to slot 1.

**Function keys**

| Key | Column | Behavior |
| --- | --- | --- |
| Esc | Left | Composing → clear the composing word. Not composing → close the keyboard and fire `onCancel`. |
| Caps | Left | Tap = Shift (capitalize the next committed word's first letter). Double-tap within 300 ms = Caps Lock (all caps). Tap again = off. The key shows three distinct states. |
| Sym | Left | Toggles the symbol layer on the 8 pads (table below). |
| Spell | Left | Toggles Spell mode for typing words that are not in the lexicon (below). |
| Edit (gear) | Left | Enters Edit mode. Requires a 600 ms hold to avoid accidental entry. |
| Backspace | Right | Composing → remove the last pad from the sequence and re-predict. Not composing → delete the previous character. Hold: repeat every 80 ms after 400 ms; after 1.2 s, delete whole words. |
| Space | Right | Composing → commit highlighted candidate + space. Not composing → insert a space. Double space → ` .  ` (setting `doubleSpacePeriod`, default on). |
| Enter | Right | Commit the composing word (if any), then send Enter / submit to the bound text field. |
| Punct | Right | Commit the composing word, then open a popup with `. , ? ! ' - : ;`. Punctuation replaces a preceding auto-space and is followed by a space (smart punctuation). |

**Popup picker** (used by Punct, Sym and Spell)

- A row of up to 6 small keys appears in an arc 0.05 m above the pressed element, 0.04 m apart.
- Pick an item with tip + trigger. Esc, a trigger press outside the popup, or 3 s of no input closes it.

**Symbol layer**

| Pad | Symbols |
| --- | --- |
| L1 | 1 2 3 |
| L2 | 4 5 6 |
| L3 | 7 8 9 |
| L4 | 0 . , : ; |
| R1 | ! ? ' " |
| R2 | @ # & % |
| R3 | ( ) \[ \] |
| R4 | - \_ / + = \* |

Pressing a pad in this layer opens its popup; a pad with a single symbol inserts it directly. Sym again returns to letters.

**Spell mode**

- Letter pads open a popup of their own letters; each pick appends that exact letter. No prediction runs.
- Entering Spell mode while composing converts the current preview letters into literal letters, so the user can fix the end of a word instead of restarting.
- Space commits the spelled word, adds it to the personal lexicon and exits Spell mode (setting `spellStaysOn`, default off).

## Edit mode

Edit mode lets users move any keyboard element and tune spacing, size and placement, then save the result to their layout profile or reset it to the recommended defaults. Letters and their pad assignment are locked and have no editing UI.

**Enter and exit**

- Enter: hold the Edit (gear) key for 600 ms.
- In Edit mode, pads become 60% opaque, show a small lock icon next to their letters, and get a grab outline. A faint 1 cm grid appears on the keyboard plane, and an Edit panel floats 0.25 m to the left of the left function column, facing the user.
- Typing is disabled while editing, except when the panel's **Test typing** toggle is on (lets the user try a change without leaving Edit mode).
- Exit with **Save** (persist and close) or **Cancel** (restore the state from entry and close). Esc with unsaved changes asks "Save layout changes?" \[Save\] \[Discard\] \[Keep editing\].

**Layout model**

Every element's position = *parametric position* (computed from the panel sliders, see Default layout) + *manual offset* (from direct dragging). Sliders change the parametric part; manual offsets survive slider changes. This lets a user widen spacing without losing a pad they nudged by hand.

**Direct manipulation**

- **Move one element**: capture it with the tip and hold the grip button; it follows the tip; release to drop. Applies to pads, function keys and the suggestion bar (moved as one piece).
- **Move a cluster**: grab the ring handle around a cluster to move its 4 pads and that side's function column together.
- **Move the whole keyboard**: grab the handle bar below the clusters. Moving it changes the anchor distance and height parameters; a two-handed grab also adjusts pitch.
- Element orientation is automatic (all elements face along the keyboard plane's normal); no free rotation in v1.

**Panel sliders** (all lengths in meters)

| Slider | Range | Default |
| --- | --- | --- |
| Pad spacing, horizontal | 0.10–0.30 | 0.16 |
| Pad spacing, vertical | 0.10–0.30 | 0.14 |
| Gap between hand clusters (inner pad centers) | 0.20–0.60 | 0.32 |
| Pad size (capture radius; visual radius = 0.8 × capture) | 0.04–0.10 | 0.06 |
| Function column distance from outer pads | 0.08–0.25 | 0.14 |
| Suggestion bar height above pad centers | 0.10–0.35 | 0.21 |
| Keyboard distance from headset | 0.25–0.70 | 0.40 |
| Keyboard height relative to eyes | −0.60 to 0.10 | −0.35 |
| Keyboard tilt toward user (degrees) | 0–60 | 20 |

**Panel buttons and toggles**

- **Mirror** (default on): moving an element or cluster applies the mirrored move to its counterpart (L1↔R2, L2↔R1, L3↔R4, L4↔R3, left column↔right column).
- **Snap** (default on): positions snap to the 1 cm grid, angles to 5°.
- **Undo / Redo**: 50 steps per edit session. Every drag, slider release and reset is one step.
- **Clear manual offsets**: keeps slider values, removes all hand-dragged offsets.
- **Reset to defaults**: confirmation dialog "Reset layout to the recommended defaults?" \[Reset\] \[Keep\]. Restores all slider values, removes all manual offsets, and turns Mirror and Snap on. It affects layout only, never learned words or settings. It is undoable until Save or Cancel.
- **Test typing**, **Save**, **Cancel** as described above.

**Constraints**

- No overlapping targets: the distance between any two element centers must be at least the sum of their capture radii + 0.01 m. While dragging into an overlap, the element turns red; on release it returns to its last valid position. Sliders clamp at the value where an overlap would begin.
- Reach bound: every element must stay within 0.75 m of the keyboard anchor.
- Every element always exists: elements can be moved but not deleted, hidden or duplicated.

**Locked (not editable)**

- Which letters a pad holds, the letter order on its label, and the symbol-layer assignments.
- The number of pads and keys.

## Data model and persistence

Three kinds of data: a read-only **language pack** shipped with the app, a per-user **layout profile** written by Edit mode, and per-user **settings and learned words**. Defaults live in the language pack and a defaults file, never in code, so Reset always reads them from data.

**Language pack** (`languagepacks/en-v1/pack.json`, read-only)

```json
{
  "id": "en-v1",
  "pads": [
    { "id": "L1", "hand": "left",  "slot": "outerTop",    "letters": "hsv" },
    { "id": "L2", "hand": "left",  "slot": "innerTop",    "letters": "cflux" },
    { "id": "L3", "hand": "left",  "slot": "outerBottom", "letters": "mrz" },
    { "id": "L4", "hand": "left",  "slot": "innerBottom", "letters": "npw" },
    { "id": "R1", "hand": "right", "slot": "innerTop",    "letters": "it" },
    { "id": "R2", "hand": "right", "slot": "outerTop",    "letters": "begjq" },
    { "id": "R3", "hand": "right", "slot": "innerBottom", "letters": "do" },
    { "id": "R4", "hand": "right", "slot": "outerBottom", "letters": "aky" }
  ],
  "symbolLayer": {
    "L1": "123", "L2": "456", "L3": "789", "L4": "0.,:;",
    "R1": "!?'\"", "R2": "@#&%", "R3": "()[]", "R4": "-_/+=*"
  },
  "punctuation": ".,?!'-:;",
  "lexicon": "en_lexicon.json",
  "blocklist": "lexicon_blocklist.txt"
}
```

On load, validate that every letter a–z appears in exactly one pad; refuse to load the pack otherwise.

**Layout defaults** (`layout_defaults.json`, read-only) and **layout profile** (per user)

The profile has the same shape as the defaults plus manual offsets. Reset = copy defaults into the profile and clear `manualOffsets`.

```json
{
  "schemaVersion": 1,
  "languagePack": "en-v1",
  "params": {
    "padSpacingX": 0.16,
    "padSpacingY": 0.14,
    "clusterGap": 0.32,
    "padCaptureRadius": 0.06,
    "functionColumnOffset": 0.14,
    "suggestionBarHeight": 0.21,
    "anchorDistance": 0.40,
    "anchorHeight": -0.35,
    "anchorPitchDeg": 20
  },
  "manualOffsets": {
    "L1": [0.0, 0.02, 0.0]
  },
  "mirror": true,
  "snap": true
}
```

`manualOffsets` keys are element IDs: pad IDs, function key IDs (`esc`, `caps`, `sym`, `spell`, `edit`, `backspace`, `space`, `enter`, `punct`) and `suggestionBar`. Values are `[x, y, z]` in keyboard-local meters. Missing keys mean zero offset.

**Settings** (per user)

```json
{
  "strictHands": false,
  "autoCapitalize": true,
  "doubleSpacePeriod": true,
  "spellStaysOn": false,
  "userWeight": 0.5,
  "tipOffset": 0.06,
  "haptics": true,
  "sound": true
}
```

**Learned words** (per user): `{ "words": { "<word>": <commitCount> } }`, including personal words added in Spell mode. Provide a "Clear learned words" action in general settings, separate from layout reset.

**Persistence rules**

- Store per user, using whatever save system the project already has (local file or cloud profile).
- Write layout only on Edit-mode Save; write learned words at most every 10 s and on keyboard close.
- If a stored profile's `schemaVersion` is unknown or the file fails to parse, fall back to defaults and show a one-time notice "Keyboard layout was reset to defaults."
- If a stored profile's `languagePack` differs from the active pack, keep `params` and drop `manualOffsets` for pad IDs the pack does not have.

## Acceptance criteria and test cases

The feature is done when all tests below pass and the performance budget holds on the target headset. Prediction tests 1–7 are deterministic given the supplied `en_lexicon.json` and a blocklist of `ii`, `aol`, `adc`, `aoc`; write them as automated unit tests against the engine with no VR runtime.

**Prediction engine (automated)**

| # | Input | Expected preview | Expected suggestion bar |
| --- | --- | --- | --- |
| 1 | `R1 L1 R2` | the | the, i've, they, their, there |
| 2 | `R1 L1` | is | is, the, that, this, they |
| 3 | `L1 R3 L3 R2` | some | some, home, something, someone, sometimes |
| 4 | `L3 R1 R2 L1 R1` | right | right, might, rights, mighty, righteous |
| 5 | `L2 R4 L4` | can | can, law, fan, can't, land |
| 6 | `R3 R3 L4 R1` | don't | don't, doping |
| 7 | `R1 L1 R2`, then Backspace | is | same as test 2 |
| 8 | Commit `law` 4 times, then `L2 R4 L4` | law | law first, then can |
| 9 | A sequence with no lexicon match | dots in warning tint | empty, with the no-match hint |

**Text output (automated or scripted)**

| # | Steps | Expected field text |
| --- | --- | --- |
| 10 | `R1 L1 R2`, Space | ` The  ` (auto-capitalized at field start) |
| 11 | Caps double-tap, `R1 L1 R2`, Space | ` THE  ` |
| 12 | `R1 L1 R2`, Punct → `.` | ` The.  ` (auto-space replaced) |
| 13 | Spell, pick z, y, x, Space; later press `L3 R4 L2` | ` Zyx  ` committed; then `zyx` appears in the bar |
| 14 | Sym, L1 → `2` | `2` inserted, no space |

**Edit mode (manual in headset)**

- [ ] Hold Edit 600 ms enters Edit mode; a short tap does not.
- [ ] Drag L1 5 cm right, Save, restart the app: L1 is at the same spot (±1 mm).
- [ ] With Mirror on, drag L2 3 cm left: R1 moves 3 cm right.
- [ ] Drag a pad onto its neighbor: it turns red and returns to its last valid spot on release.
- [ ] Change pad spacing after a manual drag: the dragged pad keeps its offset relative to its new parametric spot.
- [ ] Reset to defaults → confirm: every element matches `layout_defaults.json` (±1 mm); learned words and settings are unchanged; Undo restores the pre-reset layout.
- [ ] Cancel after several changes restores the layout from entry.
- [ ] No UI path exists to change a pad's letters.

**Robustness**

- [ ] A language pack missing a letter, or with a letter on two pads, fails to load with a clear error.
- [ ] A corrupt layout profile falls back to defaults with the one-time notice.
- [ ] Cross-hand presses work when `strictHands` is false and are ignored when true.

**Performance budget**

- Prediction per press: under 2 ms on the target headset.
- Lexicon load and trie build: under 300 ms, off the render thread where the engine allows.
- No dropped frames at the headset's native refresh rate while typing at 3 presses per second.

## Future work

These are out of scope for v1, but the v1 architecture must not block them.

- **Other languages (Swedish first)**: a new language pack with its own letter set (adding å, ä, ö), re-optimized groups and lexicon. Groups must be re-optimized per language, not just extended, using the same optimizer that produced the English layout. Layout profiles are per language pack.
- **Context-aware ranking**: implement `contextScorer(prevWord, candidate)` with a bigram table so collisions like can/law and some/home resolve from the previous word.
- **Next-word predictions**: show likely next words in the suggestion bar right after a commit.
- **Per-language profile switching**: a quick language toggle on the keyboard once more than one pack exists.
- **Typing analytics (local only)**: presses per word, correction rate and time per word, to tune spacing defaults from real use.
