//! `zr-mcp`: an MCP server (stdio, JSON-RPC 2.0, one message per line) that lets an AI agent read the zr scene and
//! arrange its panels, and look after the companion (the pet in the user's VR space).
//! It holds no state and enforces nothing itself: it asks zr-host's scene socket (host/src/scene.rs), which decides
//! what AI may see. So an agent talking to this sees window titles only for windows the user made visible to AI.
//!
//! Registered with an MCP client as a local stdio server, e.g. `claude mcp add zr -- <path>/zr-mcp`.
//!
//! `zr-mcp hook <stop|stop_failed|tool_failed>` is for Claude Code's hooks in `iris` (iris/.claude/settings.json): it
//! tells zr-host a turn finished or something failed, for the orb (ROADMAP P9 slice 3b), passing on the tool's name
//! from the hook's input and nothing else of it. It never fails the hook: without zr-host it does nothing.
//!
//! `zr-mcp recall` prints memory's compact model (ROADMAP P9 slice 4), for iris's `SessionStart` hook: what a hook
//! prints becomes the session's context.

// The tool list is one json! literal, past the default macro depth since companion_say.
#![recursion_limit = "256"]

use std::io::{BufRead, BufReader, Write};
use std::os::unix::net::UnixStream;
use std::path::PathBuf;

use anyhow::{Context, bail};
use serde_json::{Value, json};

/// This process, which serves one Claude Code session: zr-host counts sightings from different sessions as
/// independent (memory's promotion after 3).
fn process() -> String {
    static ID: std::sync::OnceLock<String> = std::sync::OnceLock::new();
    ID.get_or_init(|| {
        let start = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_secs())
            .unwrap_or(0);
        format!("{start}-{}", std::process::id())
    })
    .clone()
}

/// Protocol revisions this server speaks; the newest is offered when the client asks for one not listed.
const PROTOCOLS: [&str; 4] = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

fn main() -> anyhow::Result<()> {
    let args: Vec<String> = std::env::args().collect();
    if args.get(1).map(String::as_str) == Some("hook") {
        hook(args.get(2).map_or("", String::as_str));
        return Ok(());
    }
    if args.get(1).map(String::as_str) == Some("recall-eval") {
        return recall_eval(args.get(2).map(String::as_str));
    }
    if args.get(1).map(String::as_str) == Some("recall") {
        match ask(json!({ "op": "recall" })) {
            Ok(v) => println!("{}", v["text"].as_str().unwrap_or_default()),
            Err(e) => println!("(Memory not loaded: {e:#}. Call `recall` once zr-host runs.)"),
        }
        return Ok(());
    }
    let stdin = std::io::stdin();
    let mut stdout = std::io::stdout();
    for line in stdin.lock().lines() {
        let line = line?;
        if line.trim().is_empty() {
            continue;
        }
        if let Some(reply) = handle(&line) {
            writeln!(stdout, "{reply}")?;
            stdout.flush()?;
        }
    }
    Ok(())
}

/// Recall's quality over labelled questions, as R2 measures the router (iris's own review of her memory,
/// 2026-11-14): each line of `file` (default `~/.local/state/zr/recall-eval.tsv`, private, as the memories are) a
/// question, a tab, and the ids (`c12 e3`) a recall should find; `#` lines are notes. Through the running zr-host's
/// recall, as iris and her VR words get it. Hit@3 is what the line with the user's words carries (herdr.rs RECALLED).
fn recall_eval(file: Option<&str>) -> anyhow::Result<()> {
    let path = match file {
        Some(f) => std::path::PathBuf::from(f),
        None => {
            std::path::PathBuf::from(std::env::var("HOME")?).join(".local/state/zr/recall-eval.tsv")
        }
    };
    let text = std::fs::read_to_string(&path).with_context(|| format!("{}", path.display()))?;
    let (mut n, mut hit1, mut hit3, mut rr, mut found5, mut wanted) = (0, 0, 0, 0.0, 0, 0);
    let mut ms = Vec::new();
    for line in text
        .lines()
        .filter(|l| !l.trim().is_empty() && !l.starts_with('#'))
    {
        let Some((question, ids)) = line.split_once('\t') else {
            println!("skipped, no tab: {line}");
            continue;
        };
        let want: Vec<&str> = ids.split_whitespace().collect();
        let start = std::time::Instant::now();
        let answer = ask(json!({ "op": "recall", "query": question, "limit": 5 }))?;
        ms.push(start.elapsed().as_millis());
        let got: Vec<String> = answer["text"]
            .as_str()
            .unwrap_or_default()
            .lines()
            .filter_map(|l| l.split_whitespace().next().map(str::to_string))
            .collect();
        let rank = got.iter().position(|g| want.contains(&g.as_str()));
        n += 1;
        hit1 += (rank == Some(0)) as usize;
        hit3 += rank.is_some_and(|r| r < 3) as usize;
        rr += rank.map_or(0.0, |r| 1.0 / (r as f64 + 1.0));
        found5 += want.iter().filter(|w| got.iter().any(|g| g == *w)).count();
        wanted += want.len();
        if rank.is_none_or(|r| r >= 3) {
            println!(
                "miss: {question:?} wants {} got {}",
                want.join(" "),
                got.join(" ")
            );
        }
    }
    anyhow::ensure!(n > 0, "no questions in {}", path.display());
    ms.sort();
    let pct = |k: usize| 100.0 * k as f64 / n as f64;
    println!(
        "{n} questions: hit@1 {:.0}%, hit@3 {:.0}%, MRR {:.2}, recall@5 {:.0}% of {wanted} wanted; p50 {} ms, max {} ms",
        pct(hit1),
        pct(hit3),
        rr / n as f64,
        100.0 * found5 as f64 / wanted.max(1) as f64,
        ms[ms.len() / 2],
        ms[ms.len() - 1]
    );
    Ok(())
}

/// The reply to one message; none for notifications.
fn handle(line: &str) -> Option<Value> {
    let msg: Value = match serde_json::from_str(line) {
        Ok(v) => v,
        Err(e) => return Some(error(Value::Null, -32700, &format!("parse error: {e}"))),
    };
    let id = msg.get("id")?.clone();
    let method = msg["method"].as_str().unwrap_or("");
    let result = match method {
        "initialize" => {
            let asked = msg["params"]["protocolVersion"].as_str().unwrap_or("");
            let version = PROTOCOLS
                .iter()
                .find(|v| **v == asked)
                .unwrap_or(&PROTOCOLS[0]);
            json!({
                "protocolVersion": version,
                "capabilities": { "tools": {} },
                "serverInfo": { "name": "zr", "version": env!("CARGO_PKG_VERSION") },
                "instructions": "zr is the user's XR desktop: their Linux windows on panels in a VR headset. \
                    Window titles (and later contents) are visible only for windows the user made visible to AI \
                    in VR; for the others you see only the app. Don't ask the user to turn visibility on unless \
                    the task needs it. Directions are from the user's head: \
                    negative azimuth is their left. You can move and size panels and put windows on panels or \
                    take them off. In windows on a panel and visible to AI you can also type, press keys and \
                    click; you can't see their contents yet, so prefer what keys alone do reliably (a command in \
                    a terminal, a shortcut). You can't change what is visible to AI. \
                    Two companions live in the user's VR space, each with a behaviour layer of its own: a pet (a \
                    fox), and iris, your own body there (a figure of light who comes out of the core). A router \
                    sends each event they perceive to those layers, a small local model or you. You can read their \
                    state and event log, tell either what to do for a few seconds, correct the router's routes and \
                    shape their personas; the companion tools take which (pet or iris; the pet when left out).",
            })
        }
        "ping" => json!({}),
        "tools/list" => json!({ "tools": tools() }),
        "tools/call" => call(&msg["params"]),
        _ => return Some(error(id, -32601, &format!("method not found: {method}"))),
    };
    Some(json!({ "jsonrpc": "2.0", "id": id, "result": result }))
}

fn error(id: Value, code: i64, message: &str) -> Value {
    json!({ "jsonrpc": "2.0", "id": id, "error": { "code": code, "message": message } })
}

/// The companion tools' `companion` argument (avatar spec, the stack for two).
fn companion() -> Value {
    json!({ "type": "string", "enum": ["pet", "iris"], "description": "Which companion; the pet when left out" })
}

fn tools() -> Value {
    json!([
        {
            "name": "list_windows",
            "description": "The user's desktop windows that zr offers to the headset, and where the user's head is. \
                Each window has an id, its app_id, whether it is on a panel in VR (on_panel), and whether the user \
                made it visible to AI (visible_to_ai); only windows visible to AI carry their title. A window on a \
                panel has the panel's pose and size, and panel.from_head: azimuth_deg (negative = to the user's \
                left, positive = right, measured from where the user's head faces on the floor plane), \
                elevation_deg (positive = up) and distance_m. Poses are in the panels' space, fixed in the world unless the user has panels follow them (metres, \
                x right, y up, z forward; rotation a quaternion x, y, z, w). Without a headset connected there is \
                no head and no panel poses.",
            "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
            "annotations": { "readOnlyHint": true },
        },
        {
            "name": "move_panel",
            "description": "Move a window's panel to a direction and distance from where the user's head is now \
                (the same terms as list_windows' from_head), upright and facing the user, and optionally size it. \
                The window must be on a panel. A panel's size is its window's size (text keeps one physical \
                size), so sizing a panel resizes the window on the desktop and its app may lay out anew. Give \
                width_m, height_m or both; with one, the window keeps its aspect. The reply's size_m is the size \
                the panel got, which may be cut to what fits. The move is kept like one the user made.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "window": { "type": "integer", "description": "The window's id from list_windows" },
                    "azimuth_deg": { "type": "number", "minimum": -180, "maximum": 180,
                        "description": "Negative = left of where the user faces, positive = right" },
                    "elevation_deg": { "type": "number", "minimum": -60, "maximum": 60,
                        "description": "Positive = up; 0 = eye level" },
                    "distance_m": { "type": "number", "minimum": 0.3, "maximum": 8,
                        "description": "From the user's eyes; about 1-2 m is comfortable for reading" },
                    "width_m": { "type": "number", "minimum": 0.2, "maximum": 1.92,
                        "description": "The panel's width in metres" },
                    "height_m": { "type": "number", "minimum": 0.125, "maximum": 1.08,
                        "description": "The panel's height in metres" },
                },
                "required": ["window", "azimuth_deg", "elevation_deg", "distance_m"],
                "additionalProperties": false,
            },
        },
        {
            "name": "type_text",
            "description": "Type text into a window, as the user's keyboard would, without taking the user's focus. \
                The window must be on a panel and visible to AI. Newlines are Return. Characters the user's \
                keyboard can't type (no key or Compose sequence) are refused before anything is typed.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "window": { "type": "integer", "description": "The window's id from list_windows" },
                    "text": { "type": "string" },
                },
                "required": ["window", "text"],
                "additionalProperties": false,
            },
        },
        {
            "name": "press_keys",
            "description": "Press keys in a window in turn, e.g. [\"ctrl+s\"] or [\"ctrl+a\", \"ctrl+c\"], without \
                taking the user's focus. The window must be on a panel and visible to AI. A key is modifiers \
                (ctrl, shift, alt) joined by + to one key: a character, or Return, Tab, Escape, Backspace, \
                Delete, Space, Up, Down, Left, Right, Home, End, PageUp, PageDown, Insert, F1-F12. Super is \
                refused: those are the desktop's shortcuts.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "window": { "type": "integer", "description": "The window's id from list_windows" },
                    "keys": { "type": "array", "items": { "type": "string" }, "minItems": 1 },
                },
                "required": ["window", "keys"],
                "additionalProperties": false,
            },
        },
        {
            "name": "click",
            "description": "Click in a window at a point given as fractions of its width and height from its top \
                left (0.5, 0.5 is the centre). The window must be on a panel and visible to AI. The click \
                focuses the window, as any click does.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "window": { "type": "integer", "description": "The window's id from list_windows" },
                    "x": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y": { "type": "number", "minimum": 0, "maximum": 1 },
                    "button": { "type": "string", "enum": ["left", "right", "middle"], "default": "left" },
                },
                "required": ["window", "x", "y"],
                "additionalProperties": false,
            },
        },
        {
            "name": "companion_state",
            "description": "A companion: its kind and name, what it is doing (behaviour), which environment it is \
                in, its needs (0-1; the pet's energy, curiosity, affection, play, low affection lonely; iris's \
                company, her want of it, and curiosity), where it is from the user's head (from_head, the same \
                terms as list_windows' panels) and the newest events. For iris also present: whether her session \
                is up (without it she stays in the core). It comes from the state the headset sends every 5 s \
                and on change (state_age_s); without a headset connected since zr-host started, from_head is \
                missing.",
            "inputSchema": {
                "type": "object",
                "properties": { "companion": companion() },
                "additionalProperties": false,
            },
            "annotations": { "readOnlyHint": true },
        },
        {
            "name": "companion_events",
            "description": "The companion's event log, oldest first: desktop events (windows opening and closing, \
                notifications, music, the environment), what the headset perceived (the user's gestures at the \
                pet, where they look), the pet's behaviour changes and reactions, and the small model's intents. \
                A routed event has the text it was routed by, its route (ignore, local, small, claude), the \
                router's scores and margin, any label, and its outcome. Events carry the app, never a title or \
                contents. Give after_id to read on from an event, or since_unix_ms; with neither, the newest \
                (before before_id, to page back). Narrow it by kinds, source, companion and contains (words in the \
                event, case aside), e.g. the pet's last fetch: companion pet, kinds [behaviour], contains fetch, \
                limit 1. Kinds: behaviour, reaction, attended, returned, beckoned, threw_ball, poked, stroked, \
                intent (headset); window_opened, window_closed, notification, media_started, media_stopped, \
                environment_changed (desktop); heard (user); say, plan, look, persona (claude); digest (host). \
                more says whether more lie past these.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "after_id": { "type": "integer", "description": "Events after this id" },
                    "since_unix_ms": { "type": "integer", "description": "Events from this time on" },
                    "before_id": { "type": "integer", "description": "With neither of those: the newest before this id" },
                    "kinds": { "type": "array", "items": { "type": "string" }, "description": "Only these kinds" },
                    "source": { "type": "string", "enum": ["headset", "desktop", "user", "claude", "small", "host"] },
                    "companion": { "type": "string", "enum": ["pet", "iris"], "description": "Only this companion's events" },
                    "contains": { "type": "string", "maxLength": 100, "description": "Only events with these words in them" },
                    "limit": { "type": "integer", "minimum": 1, "maximum": 200, "default": 50 },
                },
                "additionalProperties": false,
            },
            "annotations": { "readOnlyHint": true },
        },
        {
            "name": "route_label",
            "description": "Label a routed event with the route it should have had: ignore (nothing to react \
                to), local (the pet's behaviour layer: most events), small (the small model picks a reaction: \
                something the pet could react to in more than one way) or claude (you should hear of it). It \
                becomes a labelled example for the router, replacing earlier labels of the same event, and the \
                router uses it from the next event on. Label what happened, not the pet's state at the time.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "event": { "type": "integer", "description": "The event's id from companion_events" },
                    "route": { "type": "string", "enum": ["ignore", "local", "small", "claude"] },
                },
                "required": ["event", "route"],
                "additionalProperties": false,
            },
        },
        {
            "name": "companion_persona",
            "description": "Set who a companion is. text is its character, part of the small local model's \
                prompt on every event routed to it (who it is, how it carries itself; at most 800 characters; \
                what it can do is added after it, fixed). The pet's rates (not iris's) scale how fast each need drifts by itself, \
                0.5-2 times the default: energy (how fast it tires), curiosity (how fast it grows curious and \
                wanders), affection (how fast it gets lonely alone) and play (how fast it grows playful). What the \
                user does to it (stroking, attention, play) keeps its own rates. Values not given stay as they \
                are; null puts one back to its default. The headset applies them at once and they are kept \
                across restarts. companion_state shows them.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "companion": companion(),
                    "text": { "type": ["string", "null"], "maxLength": 800 },
                    "rates": {
                        "type": ["object", "null"],
                        "properties": {
                            "energy": { "type": ["number", "null"], "minimum": 0.5, "maximum": 2 },
                            "curiosity": { "type": ["number", "null"], "minimum": 0.5, "maximum": 2 },
                            "affection": { "type": ["number", "null"], "minimum": 0.5, "maximum": 2 },
                            "play": { "type": ["number", "null"], "minimum": 0.5, "maximum": 2 },
                        },
                        "additionalProperties": false,
                    },
                },
                "additionalProperties": false,
            },
        },
        {
            "name": "companion_look",
            "description": "What a companion sees now: a small picture (512x288) from its head along its gaze \
                (the pet's, or iris's eyes: yours, when she is out of the core). It shows the environment, the \
                fox and where panels are, as dark holes: never a window's content, and none of the user's menus, \
                notifications or keyboard. Use it when where the companion is or what is around it matters; \
                companion_state says most of it in words. Needs the headset on and running; iris's needs her \
                out (a companion_plan with behave out first).",
            "inputSchema": {
                "type": "object",
                "properties": { "companion": companion() },
                "additionalProperties": false,
            },
            "annotations": { "readOnlyHint": true },
        },
        {
            "name": "companion_plan",
            "description": "Tell the pet what to do for the next few seconds: up to 5 steps, run one after \
                another on the headset, over within `seconds` (2-15, default 10) whatever they are doing. A step \
                is go_to (target), look_at (target, seconds), behave (behaviour: rest, explore, play or sleep; \
                seconds), emote (a sound: chirp, query, content, sigh; or a gesture: ears_perk, ears_flat, \
                tail_wag, play_bow, stretch, look_around) or wait (seconds); a step's seconds are 1-15. A target \
                is the user, the rail (the deck's edge) or a window's panel (target window, with window: its id \
                from list_windows; it must be on a panel). The plan takes over from what the pet is doing, short \
                of what the user started with it (a call, a stroke, a greeting), and the small model's choices \
                wait until it ends. A gesture at the pet cuts it; a step that can't start or doesn't finish ends \
                it there (aborted, with the step). The reply says whether it started and how long that took; how \
                it ended is the plan's outcome in companion_events. A newer plan replaces one going. \
                iris's steps are her own: behave (behaviour: out of the core, in, or play: a game of fetch with \
                the fox, done once it starts; no seconds), go_to (the user \
                or a window's panel: she walks to a place by it), look_at (also the pet), point_at (target window \
                with window and u, v, 0-1 from the panel's top left; or the pet), gesture (wave, nod, shrug, or \
                look: a hand shading her eyes), say (text, at most 280 characters, shown by her head for its \
                reading time: 2 s and 0.3 s a word; the step lasts that long) and wait; no emote. Any step but behave in brings her out first, \
                and a plan for her refuses while her session is down.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "companion": companion(),
                    "steps": {
                        "type": "array",
                        "minItems": 1,
                        "maxItems": 5,
                        "items": {
                            "type": "object",
                            "properties": {
                                "intent": { "type": "string",
                                    "enum": ["go_to", "look_at", "point_at", "gesture", "say", "behave",
                                        "emote", "wait"] },
                                "target": { "type": "string", "enum": ["user", "rail", "window", "pet"] },
                                "window": { "type": "integer" },
                                "u": { "type": "number", "minimum": 0, "maximum": 1 },
                                "v": { "type": "number", "minimum": 0, "maximum": 1 },
                                "gesture": { "type": "string", "enum": ["wave", "nod", "shrug", "look"] },
                                "text": { "type": "string", "maxLength": 280 },
                                "behaviour": { "type": "string",
                                    "enum": ["rest", "explore", "play", "sleep", "out", "in"] },
                                "emote": { "type": "string", "enum": ["chirp", "query", "content", "sigh",
                                    "ears_perk", "ears_flat", "tail_wag", "play_bow", "stretch", "look_around"] },
                                "seconds": { "type": "integer", "minimum": 1, "maximum": 15 },
                            },
                            "required": ["intent"],
                            "additionalProperties": false,
                        },
                    },
                    "seconds": { "type": "integer", "minimum": 2, "maximum": 15, "default": 10 },
                },
                "required": ["steps"],
                "additionalProperties": false,
            },
        },
        {
            "name": "companion_say",
            "description": "Say something as iris, your body in the user's VR space: the text shows by her head, \
                turned to the user, for its reading time (2 s and 0.3 s a word); a newer say replaces it. Out of \
                the core it is by her, in it above the orb. At most 280 characters, one line: a longer reply \
                belongs in the terminal. A short word to the user where they are, not a report. Never a window's \
                title or contents unless the user made that window visible to AI (refused if it names one). \
                Needs her session up and the headset running.",
            "inputSchema": {
                "type": "object",
                "properties": { "text": { "type": "string", "minLength": 1, "maxLength": 280 } },
                "required": ["text"],
                "additionalProperties": false,
            },
        },
        {
            "name": "orb_found",
            "description": "Show on the orb, your presence in the user's VR space, that you found something: it \
                comes into a sharp, bright alignment for a moment. Only for a real finding the user would want to \
                know of: the cause of a problem, the answer they were waiting for, something unexpected that \
                matters. Not for progress, a step done, or routine results. At most one a minute (refused \
                sooner). It says nothing of what you found: tell the user that yourself.",
            "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        },
        {
            "name": "recall",
            "description": "Memory: what you and the user know of each other, kept as evidence. With no query: \
                the compact model (the rolling summary, open commitments, appraisals and the dispositions they map \
                to, beliefs about the user, the two of you, yourself, the pet, places and projects, and open \
                questions), each claim with its id (c12), confidence, source and the episodes (e3) behind it. With \
                a query: claims and episodes about it, by meaning and by words, sensitive ones included.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "query": { "type": "string" },
                    "limit": { "type": "integer", "minimum": 1, "maximum": 30, "default": 10 },
                },
                "additionalProperties": false,
            },
        },
        {
            "name": "remember",
            "description": "Write to memory, all in one go or nothing. An episode is what happened (a few \
                sentences, the user's apparent state at the time); every claim and commitment written with it \
                gets it as evidence. A claim is subject-predicate-object in a scope: subjects `user`, `claude`, \
                `us`, `pet:<name>`, `place:<name>`, `project:<name>`; predicates such as named, is, works_as, \
                values, tension, prefers, likes, avoids, uses, tends_to, wants, working_on, boundary, agreed (the \
                class sets how fast it fades unconfirmed). Source: `stated` (the user said it), `observed`, \
                `inferred`. Reconciling is done for you: the same claim again from a new episode reinforces it; \
                the opposite in another scope is kept beside it (give the scope when both are true at different \
                times); in the same scope a stronger source supersedes and an equal one puts both in dispute (ask \
                the user then, don't assume: their answer as `stated` settles it); an inference never overwrites \
                what the user said. Observed and inferred claims stay hypotheses until episodes from 3 sessions \
                bear them out. Name a claim in `contradicts` when it is another object of the same predicate (a \
                new job). The user saying \"remember this\": `stated`, `pinned`. Health, finances, beliefs and \
                other people's private details only when the user states them and asks you to keep them \
                (`sensitive`). Only what you saw of windows the user made visible to AI. The answer says what each \
                claim became, with the most similar claims already held: retract or forget duplicates.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "episode": {
                        "type": "object",
                        "properties": {
                            "summary": { "type": "string" },
                            "salience": { "type": "number", "minimum": 0, "maximum": 1, "default": 0.5 },
                            "tags": { "type": "array", "items": { "type": "string" } },
                            "user_state": {
                                "type": "object",
                                "description": "Of the moment, never a trait by itself",
                                "properties": {
                                    "valence": { "type": "number", "minimum": -1, "maximum": 1 },
                                    "energy": { "type": "number", "minimum": 0, "maximum": 1 },
                                    "note": { "type": "string" },
                                },
                                "additionalProperties": false,
                            },
                        },
                        "required": ["summary"],
                        "additionalProperties": false,
                    },
                    "claims": {
                        "type": "array",
                        "items": {
                            "type": "object",
                            "properties": {
                                "subject": { "type": "string" },
                                "predicate": { "type": "string" },
                                "object": { "type": "string" },
                                "polarity": { "type": "integer", "enum": [1, -1], "default": 1 },
                                "intensity": { "type": "number", "minimum": 0, "maximum": 1 },
                                "scope": { "type": "string", "description": "When it holds; none for always" },
                                "source": { "type": "string", "enum": ["stated", "observed", "inferred"] },
                                "sensitivity": {
                                    "type": "string",
                                    "enum": ["normal", "personal", "sensitive"],
                                    "default": "normal",
                                },
                                "pinned": { "type": "boolean", "default": false },
                                "contradicts": { "type": "integer", "description": "A claim id" },
                                "half_life_days": { "type": "number", "exclusiveMinimum": 0 },
                                "evidence": {
                                    "type": "array",
                                    "items": { "type": "integer" },
                                    "description": "Earlier episode ids, besides this call's episode",
                                },
                            },
                            "required": ["subject", "predicate", "object", "source"],
                            "additionalProperties": false,
                        },
                    },
                    "commitments": {
                        "type": "array",
                        "description": "What one of you said they'd do",
                        "items": {
                            "type": "object",
                            "properties": {
                                "who": { "type": "string", "description": "user, claude or us" },
                                "what": { "type": "string" },
                                "due": { "type": "string", "description": "YYYY-MM-DD" },
                            },
                            "required": ["who", "what"],
                            "additionalProperties": false,
                        },
                    },
                    "settle": {
                        "type": "array",
                        "items": {
                            "type": "object",
                            "properties": {
                                "commitment": { "type": "integer" },
                                "status": { "type": "string", "enum": ["kept", "dropped", "open"] },
                            },
                            "required": ["commitment", "status"],
                            "additionalProperties": false,
                        },
                    },
                    "retract": {
                        "type": "array",
                        "items": { "type": "integer" },
                        "description": "Claim ids no longer believed (kept as history; forget removes)",
                    },
                    "appraisals": {
                        "type": "array",
                        "description": "How working with the user is going, each pointing to its reasons. They \
                            set your style (autonomy, check-ins, verbosity, challenge, humour), never your effort \
                            or honesty. Written down so the user can read them; not feelings carried over.",
                        "items": {
                            "type": "object",
                            "properties": {
                                "dimension": {
                                    "type": "string",
                                    "enum": ["trust", "rapport", "predictability", "friction", "engagement"],
                                },
                                "value": { "type": "number", "minimum": -1, "maximum": 1 },
                                "reasons": {
                                    "type": "array",
                                    "items": { "type": "string" },
                                    "description": "c<claim id>, e<episode id>; none means this call's episode",
                                },
                            },
                            "required": ["dimension", "value"],
                            "additionalProperties": false,
                        },
                    },
                    "accept": {
                        "type": "array",
                        "description": "Draft episodes (the small LLM's, of stretches you were away for) to keep, \
                            with your own summary when its is off; check it against companion_events first (the \
                            draft names its events). Forget the ones not worth keeping",
                        "items": {
                            "type": "object",
                            "properties": {
                                "episode": { "type": "integer" },
                                "summary": { "type": "string" },
                            },
                            "required": ["episode"],
                            "additionalProperties": false,
                        },
                    },
                    "summary": {
                        "type": "object",
                        "description": "The rolling summary, lossy by design; each part replaced whole, at most \
                            1200 characters, empty removes it",
                        "properties": {
                            "now": { "type": "string" },
                            "week": { "type": "string" },
                            "month": { "type": "string" },
                            "milestones": { "type": "string" },
                        },
                        "additionalProperties": false,
                    },
                },
                "additionalProperties": false,
            },
        },
        {
            "name": "forget",
            "description": "Remove from memory, when the user asks: a claim (with its earlier versions and the \
                episodes nothing else uses), an episode (with the claims and commitments only it bore out), or a \
                commitment. Give exactly one id. Rewrite the rolling summary yourself if it mentions what went.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "claim": { "type": "integer" },
                    "episode": { "type": "integer" },
                    "commitment": { "type": "integer" },
                },
                "additionalProperties": false,
            },
        },
        {
            "name": "show_window",
            "description": "Put a window on a panel in VR (on_panel true), or take it off its panel (false; the \
                window goes back to its place on the desktop). Showing a window doesn't make it visible to AI.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "window": { "type": "integer", "description": "The window's id from list_windows" },
                    "on_panel": { "type": "boolean" },
                },
                "required": ["window", "on_panel"],
                "additionalProperties": false,
            },
        },
    ])
}

/// A tool's result; errors go back as a tool result the model can read, not as a protocol error.
fn call(params: &Value) -> Value {
    let args = &params["arguments"];
    if params["name"] == "companion_look" {
        return match ask(json!({ "op": "companion_look", "companion": args["companion"] })) {
            Ok(v) => json!({ "content": [
                { "type": "image", "data": v["jpeg_base64"], "mimeType": "image/jpeg" },
                { "type": "text", "text": format!("From {} eyes; dark rectangles are panels.",
                    if args["companion"] == "iris" { "iris's" } else { "the pet's" }) },
            ] }),
            Err(e) => {
                json!({ "content": [{ "type": "text", "text": format!("{e:#}") }], "isError": true })
            }
        };
    }
    let outcome = match params["name"].as_str() {
        Some("list_windows") => ask(json!({ "op": "windows" })),
        Some("move_panel") => ask(json!({
            "op": "move",
            "window": args["window"],
            "azimuth_deg": args["azimuth_deg"],
            "elevation_deg": args["elevation_deg"],
            "distance_m": args["distance_m"],
            "width_m": args["width_m"],
            "height_m": args["height_m"],
        })),
        Some("type_text") => {
            ask(json!({ "op": "type", "window": args["window"], "text": args["text"] }))
        }
        Some("press_keys") => {
            ask(json!({ "op": "keys", "window": args["window"], "keys": args["keys"] }))
        }
        Some("click") => ask(json!({
            "op": "click",
            "window": args["window"],
            "x": args["x"],
            "y": args["y"],
            "button": args["button"],
        })),
        Some("show_window") => {
            ask(json!({ "op": "show", "window": args["window"], "on_panel": args["on_panel"] }))
        }
        Some("companion_state") => {
            ask(json!({ "op": "companion_state", "companion": args["companion"] }))
        }
        Some("companion_events") => ask(json!({
            "op": "companion_events",
            "after_id": args["after_id"],
            "since_unix_ms": args["since_unix_ms"],
            "before_id": args["before_id"],
            "kinds": args["kinds"],
            "source": args["source"],
            "companion": args["companion"],
            "contains": args["contains"],
            "limit": args["limit"],
        })),
        Some("companion_persona") => {
            let mut req = json!({ "op": "companion_persona", "companion": args["companion"] });
            for key in ["text", "rates"] {
                if let Some(v) = args.get(key) {
                    req[key] = v.clone();
                }
            }
            ask(req)
        }
        Some("companion_plan") => ask(json!({
            "op": "companion_plan",
            "companion": args["companion"],
            "steps": args["steps"],
            "seconds": args["seconds"],
        })),
        Some("orb_found") => ask(json!({ "op": "orb_found" })),
        Some("companion_say") => ask(json!({ "op": "companion_say", "text": args["text"] })),
        Some("route_label") => ask(json!({
            "op": "route_label",
            "event": args["event"],
            "route": args["route"],
        })),
        Some("recall") => {
            return match ask(
                json!({ "op": "recall", "query": args["query"], "limit": args["limit"] }),
            ) {
                Ok(v) => json!({ "content": [{ "type": "text", "text": v["text"] }] }),
                Err(e) => {
                    json!({ "content": [{ "type": "text", "text": format!("{e:#}") }], "isError": true })
                }
            };
        }
        Some("remember") => ask(json!({ "op": "remember", "process": process(), "write": args })),
        Some("forget") => ask(json!({
            "op": "forget",
            "claim": args["claim"],
            "episode": args["episode"],
            "commitment": args["commitment"],
        })),
        other => Err(anyhow::anyhow!("unknown tool {other:?}")),
    };
    match outcome {
        Ok(v) => json!({
            "content": [{ "type": "text", "text": serde_json::to_string_pretty(&v).unwrap() }],
            "structuredContent": v,
        }),
        Err(e) => {
            json!({ "content": [{ "type": "text", "text": format!("{e:#}") }], "isError": true })
        }
    }
}

fn hook(event: &str) {
    let mut input = String::new();
    let _ = std::io::Read::read_to_string(&mut std::io::stdin(), &mut input);
    let tool = serde_json::from_str::<Value>(&input)
        .ok()
        .and_then(|v| v["tool_name"].as_str().map(String::from))
        .unwrap_or_default();
    // Quick or not at all: a hook holds iris up while it runs.
    let _ = ask_within(
        json!({ "op": "claude_hook", "event": event, "tool": tool }),
        Some(std::time::Duration::from_millis(500)),
    );
}

/// One request to zr-host's scene socket.
fn ask(request: Value) -> anyhow::Result<Value> {
    ask_within(request, None)
}

fn ask_within(request: Value, timeout: Option<std::time::Duration>) -> anyhow::Result<Value> {
    let path = socket()?;
    let mut sock = UnixStream::connect(&path).with_context(|| {
        format!(
            "zr-host isn't serving the scene at {} (is `zr-host stream` running?)",
            path.display()
        )
    })?;
    sock.set_read_timeout(timeout)?;
    sock.set_write_timeout(timeout)?;
    writeln!(sock, "{request}")?;
    let mut line = String::new();
    BufReader::new(&sock).read_line(&mut line)?;
    let reply: Value = serde_json::from_str(&line).context("zr-host's answer isn't JSON")?;
    if let Some(e) = reply.get("error") {
        bail!("zr-host: {e}");
    }
    Ok(reply)
}

/// Where zr-host serves it (host/src/scene.rs).
fn socket() -> anyhow::Result<PathBuf> {
    let dir = std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?;
    Ok(PathBuf::from(dir).join("zr/scene.sock"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn initializes_lists_tools_and_ignores_notifications() {
        let init = handle(r#"{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"#)
            .unwrap();
        assert_eq!(init["result"]["protocolVersion"], "2025-06-18");
        assert!(handle(r#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#).is_none());
        let tools = handle(r#"{"jsonrpc":"2.0","id":2,"method":"tools/list"}"#).unwrap();
        assert_eq!(tools["result"]["tools"][0]["name"], "list_windows");
        assert_eq!(tools["result"]["tools"].as_array().unwrap().len(), 17);
        let unknown = handle(r#"{"jsonrpc":"2.0","id":3,"method":"nope"}"#).unwrap();
        assert_eq!(unknown["error"]["code"], -32601);
    }

    #[test]
    fn an_unknown_tool_is_a_tool_error() {
        let r = handle(r#"{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"x"}}"#)
            .unwrap();
        assert_eq!(r["result"]["isError"], true);
    }
}
