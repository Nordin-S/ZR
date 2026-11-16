//! Companions (docs/companions-feature, slice 1): the pet's saved state and the event log in one SQLite file,
//! `~/.local/state/zr/companions.db` (never in git), and the desktop events the pet reacts to. The headset runs the
//! pet and sends its state every 5 s and on change (COMPANION_EVENT); the host keeps it and sends it back on the next
//! connection (COMPANION), so an app or a host restart continues where it stopped. The newer state wins: the headset
//! keeps its own copy for when the host is away.
//!
//! Desktop events carry the app_id and nothing else of a window or notification: no title, summary or body.
//! Windows and notifications the policy denies never get this far.
//!
//! Slice 2: every desktop event and everything the headset perceives (gestures at the pet, the user coming back)
//! goes through the router first (router.rs), logged with its route, scores and the text it was routed by; a
//! desktop event the router ignores doesn't reach the headset, and one routed `small` comes back from the small
//! LLM as an intent the headset carries out (small.rs).

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};

use anyhow::Context;
use rusqlite::{Connection, OptionalExtension, params};
use serde_json::{Value, json};

use crate::router::{self, Decision, Example, Pending, Route};
use crate::windows::{self, Change};
use crate::wl::monotonic_ns;
use crate::{environment, herdr, listen, notifications, status, theme, voice};

pub type Shared = Arc<Mutex<Companions>>;

/// The companions, each a row of its own (avatar spec, the stack for two): the pet, and iris's avatar. Messages
/// either way carry `companion` (its id); one without is the pet's, as before iris.
pub const PET: i64 = 1;
pub const IRIS: i64 = 2;
pub const COMPANIONS: [i64; 2] = [PET, IRIS];

/// A companion by the name the tools take (`pet`, `iris`; the pet when left out).
pub fn named(name: &Value) -> anyhow::Result<i64> {
    match name {
        Value::Null => Ok(PET),
        Value::String(n) if n == "pet" => Ok(PET),
        Value::String(n) if n == "iris" => Ok(IRIS),
        other => anyhow::bail!("companion {other}: pet or iris"),
    }
}

/// Which events `companion_events` returns, besides where they start: any of these kinds, from this source, the
/// pet's or iris's, with these words in them (case aside).
#[derive(Default)]
pub struct EventFilter {
    pub kinds: Vec<String>,
    pub source: Option<String>,
    pub companion: Option<i64>,
    pub contains: Option<String>,
}

/// The companion a message is for or from.
fn of(m: &Value) -> i64 {
    m["companion"].as_i64().unwrap_or(PET)
}

/// iris's persona: only her character (the small LLM's prompt); her needs' drift isn't Claude's to scale.
const IRIS_PERSONA: [&str; 1] = ["text"];

/// The needs whose drift the persona may scale (ZrPetMind.Drift), and by how much at most either way.
pub const RATES: [&str; 4] = ["energy", "curiosity", "affection", "play"];
const RATE_RANGE: std::ops::RangeInclusive<f64> = 0.5..=2.0;
/// The character text's longest: it is the small LLM's prompt on every call (spec: short).
const CHARACTER_MOST: usize = 800;
/// How long `companion_look` waits for the headset: a render and a few messages, well under a second when it runs.
const LOOK_WAIT: std::time::Duration = std::time::Duration::from_secs(5);
/// How long `companion_plan` waits to hear the plan began: twice C2's second.
const PLAN_WAIT: std::time::Duration = std::time::Duration::from_secs(2);
/// How long the orb looks after Claude reads the scene or the pet: a read takes milliseconds, too short to see.
pub const LOOK_HOLD: std::time::Duration = std::time::Duration::from_secs(4);

pub struct Companions {
    /// None when the file can't be opened: the pet still runs on the headset and keeps its own state there.
    db: Option<Connection>,
    /// Each window-list connection's queue of COMPANION messages (JSON).
    subscribers: Vec<Sender<String>>,
    /// When each desktop event went out (host ns), to time the pet's reaction to it (N3).
    sent: HashMap<i64, u64>,
    /// Where events go to be routed; None until `route` starts the router (and in tests), then the fixed table.
    router: Option<Sender<Pending>>,
    /// Each companion's state as last saved, for the router's state line and `companion_state`.
    last: HashMap<i64, Value>,
    /// Where events routed `claude` go to interrupt `iris` (herdr.rs); None until the bridge starts, and in tests.
    claude: Option<Sender<herdr::Interrupt>>,
    /// Looks asked of the headset (`companion_look`), by id: the parts come so far, and who waits for them.
    looks: HashMap<i64, (Vec<String>, Sender<anyhow::Result<String>>)>,
    next_look: i64,
    /// Plans sent (`companion_plan`), by their event id: when they went out (host ns), and who waits to hear they
    /// started.
    plans: HashMap<i64, (u64, Option<Sender<Value>>)>,
    /// The status modules, for the orb's presence (herdr.rs); None until the bridge starts, and in tests.
    status: Option<status::Shared>,
    /// Until when the orb looks, and at what (`user`, `pet`, or `iris`: where her eyes look): Claude read the scene or the pet just now.
    looking: Option<(std::time::Instant, &'static str)>,
    /// What the orb shows next to the session's state (ROADMAP P9 slice 3b, step 2), counted from this run's start so
    /// that a poll can't miss one: errors (a tool call failed in iris, a turn ended by an API error, zr-host's own
    /// failures) and interrupts (iris stopped short by the user).
    errors: u64,
    interrupts: u64,
    /// Findings Claude showed (`orb_found`), and when the last one was: at most one a minute, so it stays a finding.
    found: u64,
    found_at: Option<std::time::Instant>,
    /// The session's state at the last poll, and when iris last finished a turn (its `Stop` hook): herdr shows an
    /// interrupt as a finish, and Claude Code runs `Stop` on a finish but not on an interrupt. None until a hook is
    /// heard from, so a session without the hooks never reads as interrupted.
    session: herdr::State,
    finished: Option<std::time::Instant>,
    /// iris's voice (voice.rs); None until it starts, if it can't, and in tests.
    pub voice: Option<voice::Voice>,
    /// Each window-list connection's queue of VOICE payloads.
    voices: Vec<Sender<Vec<u8>>>,
    /// What iris may say aloud, by (say's id, 0) or (plan's id, step): what the host accepted, waiting for the
    /// headset to show it.
    spoken: HashMap<(i64, u16), String>,
    /// Utterances asked of the voice and not yet heard back from it: when they were asked (host ns).
    speaking: HashMap<(i64, u16), u64>,
    /// Whether whisper started (listen.rs); the headset is told she can't hear when not.
    pub can_hear: bool,
    /// What the user is saying to iris (HEAR), by the headset's utterance number: the PCM so far.
    hearing: HashMap<u32, Vec<u8>>,
    /// What the user said that went to iris's session, by event, until it is given to her or isn't.
    heard: std::collections::HashSet<i64>,
    /// The user's words she was given and hasn't answered yet: their event, when she got them, how many
    /// acknowledgements she has said for them.
    awaiting: Option<(i64, std::time::Instant, usize)>,
    /// The last acknowledgement said, so the next is another; their ids, in a space of their own.
    last_ack: usize,
    next_ack: i64,
}

/// What iris says while she thinks over what the user said (the user's call, 2026-11-14: not left wondering whether
/// it worked): fitting whatever was said or asked, so nothing in them answers it. The first if her answer hasn't begun
/// ACK_AFTER after she got the words; one more if she's still at work STILL_AFTER after.
const ACKS: [&str; 6] = [
    "Mm-hm.",
    "One moment.",
    "Let me think.",
    "Okay, give me a second.",
    "Hmm, let me see.",
    "Got it, one moment.",
];
const STILL: [&str; 4] = [
    "Still on it.",
    "Almost there.",
    "Bear with me a moment.",
    "Just a little longer.",
];
const ACK_AFTER: std::time::Duration = std::time::Duration::from_millis(1000);
const STILL_AFTER: std::time::Duration = std::time::Duration::from_secs(9);
/// Past this, or her turn over without a word, she isn't about to answer: the headset stops showing her thinking.
const THINK_MOST: std::time::Duration = std::time::Duration::from_secs(45);
/// Her turn may read as over for a poll before her answer lands; she's taken to be done only after this.
const THINK_DONE_AFTER: std::time::Duration = std::time::Duration::from_secs(3);
/// Acknowledgements' ids for her voice, apart from the events'.
const ACK_IDS: i64 = 1 << 40;

/// The most says kept for their voice: a plan's say steps the headset never reaches mustn't pile up.
const SPOKEN_MOST: usize = 64;

/// The least time between two findings on the orb.
const FOUND_EVERY: std::time::Duration = std::time::Duration::from_secs(60);

/// A finish's `Stop` comes before herdr sees the turn done (it reads the terminal; the bridge polls every 2 s).
const STOP_BEFORE_DONE: std::time::Duration = std::time::Duration::from_secs(10);

/// `$XDG_STATE_HOME/zr/companions.db`, or `~/.local/state/zr/companions.db`.
fn path() -> Option<PathBuf> {
    std::env::var_os("XDG_STATE_HOME")
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".local/state")))
        .map(|dir| dir.join("zr/companions.db"))
}

fn unix_ms() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

impl Companions {
    /// Opens (or makes) the file; failing that, runs without one (fail soft).
    pub fn open() -> Self {
        let db = path()
            .context("no HOME or XDG_STATE_HOME")
            .and_then(|p| Self::connect(&p))
            .inspect_err(|e| println!("companions: no database, state isn't kept: {e:#}"))
            .ok();
        Self::with(db)
    }

    fn with(db: Option<Connection>) -> Self {
        let mut c = Self {
            db,
            subscribers: Vec::new(),
            sent: HashMap::new(),
            router: None,
            last: HashMap::new(),
            claude: None,
            looks: HashMap::new(),
            next_look: 0,
            plans: HashMap::new(),
            status: None,
            looking: None,
            errors: 0,
            interrupts: 0,
            found: 0,
            found_at: None,
            session: herdr::State::Absent,
            finished: None,
            voice: None,
            voices: Vec::new(),
            spoken: HashMap::new(),
            speaking: HashMap::new(),
            can_hear: false,
            hearing: HashMap::new(),
            heard: std::collections::HashSet::new(),
            awaiting: None,
            last_ack: usize::MAX,
            next_ack: ACK_IDS,
        };
        for who in COMPANIONS {
            if let Some(m) = c
                .state_message(who)
                .and_then(|m| serde_json::from_str(&m).ok())
            {
                c.last.insert(who, m);
            }
        }
        c
    }

    /// The file itself, for the router's tools (`zr-host route-label` and the like).
    pub fn file() -> anyhow::Result<Connection> {
        Self::connect(&path().context("no HOME or XDG_STATE_HOME")?)
    }

    fn connect(path: &Path) -> anyhow::Result<Connection> {
        if let Some(dir) = path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let db = Connection::open(path).with_context(|| path.display().to_string())?;
        // zr-host and the router's tools write to it at once.
        db.pragma_update(None, "journal_mode", "WAL")?;
        db.busy_timeout(std::time::Duration::from_secs(2))?;
        migrate(&db)?;
        Ok(db)
    }

    /// Each saved companion as a COMPANION message, the pet's first (`updated` 0 when none is saved, so the
    /// headset knows it has heard from the host before it keeps its own), and every message after them.
    pub fn subscribe(&mut self) -> (Vec<String>, Receiver<String>) {
        let (tx, rx) = mpsc::channel();
        self.subscribers.push(tx);
        let states = COMPANIONS
            .iter()
            .map(|&who| {
                self.state_message(who).unwrap_or_else(|| {
                    json!({"type": "state", "companion": who, "updated": 0}).to_string()
                })
            })
            .collect();
        (states, rx)
    }

    fn state_message(&self, who: i64) -> Option<String> {
        let db = self.db.as_ref()?;
        let row = db
            .query_row(
                "SELECT kind, name, state, persona, updated FROM companions WHERE id = ?1",
                [who],
                |r| {
                    Ok((
                        r.get::<_, String>(0)?,
                        r.get::<_, String>(1)?,
                        r.get::<_, String>(2)?,
                        r.get::<_, String>(3)?,
                        r.get::<_, i64>(4)?,
                    ))
                },
            )
            .optional()
            .inspect_err(|e| println!("companions: can't read companion {who}: {e}"))
            .ok()??;
        let (kind, name, state, persona, updated) = row;
        Some(
            json!({
                "type": "state",
                "companion": who,
                "kind": kind,
                "name": name,
                "state": serde_json::from_str::<Value>(&state).unwrap_or(Value::Null),
                "persona": serde_json::from_str::<Value>(&persona).unwrap_or(json!({})),
                "updated": updated,
            })
            .to_string(),
        )
    }

    fn broadcast(&mut self, message: String) {
        self.subscribers.retain(|s| s.send(message.clone()).is_ok());
    }

    /// Each window-list connection's VOICE payloads.
    pub fn subscribe_voice(&mut self) -> Receiver<Vec<u8>> {
        let (tx, rx) = mpsc::channel();
        self.voices.push(tx);
        rx
    }

    /// Keeps `text` for its voice, as (id, step).
    fn may_speak(&mut self, id: i64, step: u16, text: &str) {
        while self.spoken.len() >= SPOKEN_MOST {
            let oldest = *self.spoken.keys().min().unwrap();
            self.spoken.remove(&oldest);
        }
        self.spoken.insert((id, step), text.to_string());
    }

    /// HEAR: a piece of what the user says to iris (proto/wire.md: `u32 utterance`, `u8 last`, s16le PCM at 16 kHz),
    /// kept until the last, then transcribed on a thread of its own.
    pub fn hear(shared: &Shared, payload: &[u8]) -> anyhow::Result<()> {
        let mut f = crate::wire::Fields::new(payload);
        let (utterance, last) = (f.u32()?, f.u8()? != 0);
        let pcm = &payload[5..];
        let mut c = shared.lock().unwrap();
        let held = c.hearing.entry(utterance).or_default();
        if held.len() + pcm.len() <= listen::MOST * 2 {
            held.extend_from_slice(pcm);
        }
        if !last {
            return Ok(());
        }
        let pcm = c.hearing.remove(&utterance).unwrap_or_default();
        if pcm.len() < listen::LEAST * 2 {
            return Ok(());
        }
        if !c.can_hear {
            c.tell_heard(
                None,
                None,
                Some("iris can't hear: whisper isn't running on the laptop"),
            );
            return Ok(());
        }
        drop(c);
        let shared = shared.clone();
        std::thread::spawn(move || {
            let start = std::time::Instant::now();
            let words = listen::transcribe(&pcm);
            let ms = start.elapsed().as_millis();
            let seconds = pcm.len() as f64 / 2.0 / listen::RATE as f64;
            shared.lock().unwrap().heard_words(words, ms, seconds);
        });
        Ok(())
    }

    /// What whisper made of an utterance: logged, shown on her card, and given to her session.
    fn heard_words(&mut self, words: anyhow::Result<Option<String>>, ms: u128, seconds: f64) {
        let text = match words {
            Ok(Some(t)) => t,
            Ok(None) => return self.tell_heard(None, None, Some("didn't catch that")),
            Err(e) => {
                println!("listen: not transcribed: {e:#}");
                self.error("whisper failed");
                return self.tell_heard(None, None, Some("couldn't make that out: whisper failed"));
            }
        };
        let seconds = (seconds * 10.0).round() / 10.0;
        let id = self
            .log(
                "user",
                "heard",
                &json!({"companion": IRIS, "text": text, "seconds": seconds, "heard_ms": ms}),
            )
            .unwrap_or(0);
        println!("listen: heard {seconds} s in {ms} ms ({id})");
        if self.session == herdr::State::Absent || self.claude.is_none() {
            return self.tell_heard(Some(id), Some(&text), Some("her session isn't running"));
        }
        self.tell_heard(Some(id), Some(&text), None);
        if let Some(tx) = &self.claude {
            self.heard.insert(id);
            let _ = tx.send(herdr::Interrupt {
                event: id,
                text,
                at: std::time::Instant::now(),
                heard: true,
                recalled: Vec::new(),
            });
        }
    }

    /// To the headset, for her card: what was heard, or why nothing will come of it.
    fn tell_heard(&mut self, id: Option<i64>, text: Option<&str>, error: Option<&str>) {
        // 0 and "" for none: the headset's JsonUtility has no nulls.
        self.broadcast(
            json!({"type": "heard", "companion": IRIS, "id": id.unwrap_or(0), "text": text.unwrap_or(""),
                   "error": error.unwrap_or("")})
            .to_string(),
        );
    }

    /// Every few tenths of a second (`acknowledge`): while iris thinks over what the user said and hasn't answered, an
    /// acknowledgement in her voice when one is due, and the end of her thinking once she's done without a word.
    pub fn ack_tick(&mut self, now: std::time::Instant) {
        let Some((event, since, said)) = self.awaiting else {
            return;
        };
        let after = now.duration_since(since);
        let done = after > THINK_MOST
            || after > THINK_DONE_AFTER && !matches!(self.session, herdr::State::Working);
        if done {
            self.awaiting = None;
            self.broadcast(json!({"type": "thought", "companion": IRIS, "id": event}).to_string());
            return;
        }
        let pick = match said {
            0 if after >= ACK_AFTER => &ACKS[..],
            1 if after >= STILL_AFTER => &STILL[..],
            _ => return,
        };
        // Another than last time; from the clock, as it needn't be more random than that.
        let mut i = (monotonic_ns() / 1_000_000) as usize % pick.len();
        if pick.len() > 1 && i == self.last_ack {
            i = (i + 1) % pick.len();
        }
        self.last_ack = i;
        let text = pick[i];
        self.awaiting = Some((event, since, said + 1));
        self.next_ack += 1;
        let id = self.next_ack;
        println!("listen: iris acknowledges {event}: {text}");
        self.broadcast(
            json!({"type": "ack", "companion": IRIS, "id": id, "text": text}).to_string(),
        );
        if let Some(v) = self.voice.as_mut().filter(|v| v.up()) {
            let _ = v.speak(id, 0, text);
        }
    }

    /// iris answered what the user said (a say or a plan): no acknowledgement after it, and how long it took and how
    /// many she said on the user's words' event.
    fn answered(&mut self) {
        if let Some((event, since, acks)) = self.awaiting.take() {
            let ms = since.elapsed().as_millis();
            self.note(event, json!({"answered_ms": ms, "acks": acks}));
        }
    }

    /// The acknowledgements' clock, on a thread of its own.
    pub fn acknowledge(shared: &Shared) {
        let shared = shared.clone();
        std::thread::spawn(move || {
            loop {
                std::thread::sleep(std::time::Duration::from_millis(200));
                shared.lock().unwrap().ack_tick(std::time::Instant::now());
            }
        });
    }

    /// What became of the user's words (herdr.rs): given to her, or not, which the headset hears.
    pub fn heard_fate(&mut self, event: i64, fate: &herdr::Fate) {
        if !self.heard.remove(&event) {
            return;
        }
        let m = match fate {
            herdr::Fate::Sent => {
                self.awaiting = Some((event, std::time::Instant::now(), 0));
                json!({"type": "heard", "companion": IRIS, "id": event, "given": true})
            }
            herdr::Fate::Digest(why) => json!({"type": "heard", "companion": IRIS, "id": event,
                                               "error": format!("she didn't get it ({why})")}),
        };
        self.broadcast(m.to_string());
    }

    /// The headset showed a say (its id and step): its voice, if she has one. Each is spoken once.
    fn speak(&mut self, id: i64, step: u16) {
        let Some(text) = self.spoken.remove(&(id, step)) else {
            return;
        };
        let Some(v) = self.voice.as_mut().filter(|v| v.up()) else {
            return;
        };
        match v.speak(id, step, &text) {
            Ok(()) => {
                self.speaking.insert((id, step), monotonic_ns());
            }
            Err(e) => println!("voice: couldn't ask for {id}: {e:#}"),
        }
    }

    /// A piece of a say's voice (voice.rs): to the headset; how long the first took to come, on the say's event.
    pub fn voiced(&mut self, id: i64, step: u16, payload: Vec<u8>) {
        if let Some(asked) = self.speaking.remove(&(id, step)) {
            let ms = monotonic_ns().saturating_sub(asked) as f64 / 1e6;
            let field = match step {
                0 => "voice_ms".to_string(),
                s => format!("voice_ms_{s}"),
            };
            self.note(id, json!({ field: (ms * 10.0).round() / 10.0 }));
        }
        self.voices.retain(|s| s.send(payload.clone()).is_ok());
    }

    /// Tells `iris` of events routed `claude` from now on (herdr.rs).
    pub fn bridge(
        shared: &Shared,
        status: crate::status::Shared,
        memory: Option<crate::memory::Shared>,
    ) {
        let tx = herdr::start(shared.clone(), status.clone(), memory);
        let mut c = shared.lock().unwrap();
        c.claude = Some(tx);
        c.status = Some(status);
    }

    /// Claude read the scene (`user`: the windows round the user's head), the pet (`pet`) or through iris's eyes
    /// (`iris`): the orb, or iris when out, looks there from now, for LOOK_HOLD (spec: the orb as Claude's presence;
    /// the avatar spec, her eyes).
    pub fn looked_at(&mut self, target: &'static str) {
        self.looking = Some((std::time::Instant::now() + LOOK_HOLD, target));
        self.publish();
    }

    /// Something failed: the orb breaks up for a moment (the headset limits how often).
    pub fn error(&mut self, what: &str) {
        self.errors += 1;
        println!("claude: orb error {}: {what}", self.errors);
        self.publish();
    }

    /// One of iris's hooks (`zr-mcp hook`): `stop` (a turn finished), `stop_failed` (ended by an API error) or
    /// `tool_failed`, with the tool's name and nothing of its input or output.
    pub fn hook(&mut self, event: &str, tool: &str) -> anyhow::Result<()> {
        match event {
            "stop" => self.finished = Some(std::time::Instant::now()),
            "stop_failed" => {
                self.finished = Some(std::time::Instant::now());
                self.error("iris's turn ended by an API error");
            }
            "tool_failed" => self.error(&format!("iris's {tool} call failed")),
            _ => anyhow::bail!("unknown hook event {event:?}"),
        }
        Ok(())
    }

    /// Claude found something (`orb_found`): the orb aligns, sharp and bright. Refused within FOUND_EVERY of the last.
    pub fn orb_found(&mut self) -> anyhow::Result<()> {
        let now = std::time::Instant::now();
        if let Some(at) = self
            .found_at
            .filter(|&at| now.duration_since(at) < FOUND_EVERY)
        {
            anyhow::bail!(
                "the orb showed a finding {} s ago; at most one a minute",
                now.duration_since(at).as_secs()
            );
        }
        self.found_at = Some(now);
        self.found += 1;
        println!("claude: orb found {}", self.found);
        self.publish();
        Ok(())
    }

    fn publish(&mut self) {
        let presence = self.presence(self.session);
        if let Some(s) = &self.status {
            s.lock().unwrap().set(herdr::MODULE, presence);
        }
    }

    /// The `claude` module's state: looking while a read is fresh, else the session's own state; then, on a second
    /// line, the errors, interrupts and findings so far. Each poll also tells a finish from an interrupt: working or waiting
    /// on the user, then done or idle with no `Stop` just before, is the user's Esc.
    pub fn presence(&mut self, session: herdr::State) -> String {
        use herdr::State::*;
        let now = std::time::Instant::now();
        if matches!(self.session, Working | Blocked)
            && matches!(session, Done | Idle)
            && self
                .finished
                .is_some_and(|at| now.duration_since(at) > STOP_BEFORE_DONE)
        {
            self.interrupts += 1;
            println!("claude: {} interrupted ({})", herdr::AGENT, self.interrupts);
        }
        self.session = session;
        let state = match self.looking {
            Some((until, target)) if now < until => format!("looking\t{target}"),
            _ => {
                self.looking = None;
                session.name().to_string()
            }
        };
        format!(
            "{state}\nevents\t{}\t{}\t{}",
            self.errors, self.interrupts, self.found
        )
    }

    /// An event routed `claude`, for the bridge to interrupt `iris` with.
    pub fn tell_claude(&mut self, event: i64, text: &str) {
        if let Some(tx) = &self.claude {
            let _ = tx.send(herdr::Interrupt {
                event,
                text: text.to_string(),
                at: std::time::Instant::now(),
                heard: false,
                recalled: Vec::new(),
            });
        }
    }

    /// Routes every event from now on (router.rs), on threads of the router's own.
    pub fn route(shared: &Shared) {
        let tx = router::start(shared.clone());
        shared.lock().unwrap().router = Some(tx);
    }

    /// A desktop event, to the router; without one, by the fixed table.
    pub fn desktop(&mut self, kind: &str, body: Value) {
        self.event("desktop", kind, body);
    }

    fn event(&mut self, source: &'static str, kind: &str, body: Value) {
        let pending = Pending {
            source,
            kind: kind.to_string(),
            body,
        };
        let pending = match &self.router {
            Some(r) => match r.send(pending) {
                Ok(()) => return,
                Err(mpsc::SendError(p)) => p,
            },
            None => pending,
        };
        let text = format!(
            "{}. {}",
            router::describe(kind, &pending.body),
            self.state_line()
        );
        let route = router::fallback(source);
        let d = Decision {
            route,
            nearest: route,
            scores: [0.0; 4],
            margin: 0.0,
            ms: 0.0,
            fallback: Some("no router".into()),
        };
        self.routed(source, kind, pending.body, &text, &d);
    }

    /// A routed event: logged with its route, and a desktop event not ignored sent on to the headset with when it
    /// went out. Its id in the log (0 if not logged).
    pub fn routed(
        &mut self,
        source: &str,
        kind: &str,
        mut body: Value,
        text: &str,
        d: &Decision,
    ) -> i64 {
        if let Some(why) = &d.fallback {
            self.error(&format!("the router fell back: {why}"));
        }
        let forward = source == "desktop" && d.route != Route::Ignore;
        let sent_ns = monotonic_ns();
        if forward {
            body["sent_ns"] = json!(sent_ns);
        }
        let id = self
            .log_routed(source, kind, &body, Some((text, d)))
            .unwrap_or(0);
        if !forward {
            return id;
        }
        if id > 0 {
            self.sent.insert(id, sent_ns);
        }
        let mut message = json!({"type": "event", "id": id, "kind": kind});
        if let (Value::Object(m), Value::Object(b)) = (&mut message, &body) {
            for (k, v) in b {
                m.insert(k.clone(), v.clone());
            }
        }
        self.broadcast(message.to_string());
        id
    }

    fn log(&self, source: &str, kind: &str, body: &Value) -> Option<i64> {
        self.log_routed(source, kind, body, None)
    }

    fn log_routed(
        &self,
        source: &str,
        kind: &str,
        body: &Value,
        routed: Option<(&str, &Decision)>,
    ) -> Option<i64> {
        let db = self.db.as_ref()?;
        db.execute(
            "INSERT INTO events (at, source, kind, body, route, scores, text) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
            params![
                unix_ms(),
                source,
                kind,
                body.to_string(),
                routed.map(|(_, d)| d.route.name()),
                routed.map(|(_, d)| d.json().to_string()),
                routed.map(|(t, _)| t),
            ],
        )
        .inspect_err(|e| println!("companions: event not logged: {e}"))
        .ok()?;
        Some(db.last_insert_rowid())
    }

    /// Merges `patch` into a logged event's outcome.
    pub fn note(&self, id: i64, patch: Value) {
        if let Some(db) = &self.db {
            let _ = db
                .execute(
                    "UPDATE events SET outcome = json_patch(coalesce(outcome, '{}'), ?1) WHERE id = ?2",
                    params![patch.to_string(), id],
                )
                .inspect_err(|e| println!("companions: outcome not logged: {e}"));
        }
    }

    /// The small LLM's intent for event `event`, for companion `who`: logged with the prompt it answered, then sent
    /// to the headset to carry out (with the event's window, for a target `event`).
    #[allow(clippy::too_many_arguments)]
    pub fn intend(
        &mut self,
        event: i64,
        kind: &str,
        body: &Value,
        who: i64,
        intent: Value,
        ms: f64,
        prompt: &str,
    ) {
        let mut logged = intent.clone();
        logged["event"] = json!(event);
        logged["companion"] = json!(who);
        logged["ms"] = json!(ms);
        logged["model"] = json!(crate::small::MODEL);
        logged["prompt"] = json!(prompt);
        let id = self.log("small", "intent", &logged).unwrap_or(0);
        self.note(
            event,
            json!({"small": "intent", "intent": id, "small_ms": ms}),
        );
        let mut message = intent;
        message["type"] = json!("intent");
        message["companion"] = json!(who);
        message["id"] = json!(id);
        message["event"] = json!(event);
        message["on"] = json!(kind);
        if let Some(w) = body["window"].as_u64() {
            message["window"] = json!(w);
        }
        self.broadcast(message.to_string());
    }

    /// The router's state line, from the states the headset last sent.
    pub fn state_line(&self) -> String {
        router::state_line(self.last(PET), self.last(IRIS))
    }

    /// The state the headset last sent for companion `who`, as it sent it (`Null` before any).
    pub fn last(&self, who: i64) -> &Value {
        self.last.get(&who).unwrap_or(&Value::Null)
    }

    /// Whether iris can act: her last state says her session is up. The small LLM offers her only then.
    pub fn iris_present(&self) -> bool {
        self.last(IRIS)["state"]["present"] == true
    }

    /// The persona values set so far for companion `who` (`companion_persona`): `text`, the small LLM's character,
    /// and the pet's `rates`, each need's drift scaled. What isn't set is the default.
    pub fn persona(&self, who: i64) -> Value {
        self.db
            .as_ref()
            .and_then(|db| {
                db.query_row("SELECT persona FROM companions WHERE id = ?1", [who], |r| {
                    r.get::<_, String>(0)
                })
                .optional()
                .ok()
                .flatten()
            })
            .and_then(|p| serde_json::from_str(&p).ok())
            .unwrap_or_else(|| json!({}))
    }

    /// Companion `who`'s character for the small LLM: the persona's, else the default.
    pub fn character(&self, who: i64) -> String {
        let default = if who == IRIS {
            crate::small::IRIS_CHARACTER
        } else {
            crate::small::CHARACTER
        };
        self.persona(who)["text"]
            .as_str()
            .unwrap_or(default)
            .to_string()
    }

    /// Sets companion `who`'s persona values (`companion_persona`), null putting one back to its default: saved,
    /// logged with who set it, and sent to the headset. The persona as it now is.
    pub fn set_persona(&mut self, who: i64, patch: &Value, by: &str) -> anyhow::Result<Value> {
        let patch = patch
            .as_object()
            .context("persona values must be an object")?;
        let mut persona = self.persona(who);
        for (key, v) in patch {
            if who == IRIS && !IRIS_PERSONA.contains(&key.as_str()) {
                anyhow::bail!("{key:?} isn't one of iris's persona values: text");
            }
            match key.as_str() {
                "text" => match v {
                    Value::Null => {}
                    Value::String(t)
                        if !t.trim().is_empty() && t.chars().count() <= CHARACTER_MOST => {}
                    _ => {
                        anyhow::bail!("text: the character, 1-{CHARACTER_MOST} characters, or null")
                    }
                },
                "rates" if v.is_null() => {}
                "rates" => {
                    let rates = v
                        .as_object()
                        .context("rates: an object of needs, or null")?;
                    for (need, r) in rates {
                        if !RATES.contains(&need.as_str()) {
                            anyhow::bail!("rates: {need:?} isn't a need: {}", RATES.join(", "));
                        }
                        if !r.is_null() && !r.as_f64().is_some_and(|r| RATE_RANGE.contains(&r)) {
                            anyhow::bail!(
                                "rates.{need}: {}-{} times the default, or null",
                                RATE_RANGE.start(),
                                RATE_RANGE.end()
                            );
                        }
                    }
                }
                other => anyhow::bail!("{other:?} isn't a persona value: text, rates"),
            }
        }
        json_merge(&mut persona, &Value::Object(patch.clone()));
        let db = self.db.as_ref().context("no companions database")?;
        let saved = db.execute(
            "UPDATE companions SET persona = ?1 WHERE id = ?2",
            params![persona.to_string(), who],
        )?;
        if saved == 0 {
            anyhow::bail!("the companion hasn't been saved yet: the headset sends it once it runs");
        }
        let mut logged = Value::Object(patch.clone());
        logged["by"] = json!(by);
        logged["companion"] = json!(who);
        self.log("claude", "persona", &logged);
        self.broadcast(
            json!({"type": "persona", "companion": who, "persona": persona}).to_string(),
        );
        Ok(persona)
    }

    /// A snapshot from a companion's eyes (`companion_look`), as base64 JPEG: asked of the headset, which sends it in
    /// parts (ZrPetEyes). Waits at most LOOK_WAIT, without holding the lock.
    pub fn look(shared: &Shared, who: i64) -> anyhow::Result<String> {
        let (tx, rx) = mpsc::channel();
        let id = {
            let mut c = shared.lock().unwrap();
            if c.subscribers.is_empty() {
                anyhow::bail!("no headset connected");
            }
            c.next_look += 1;
            let id = c.next_look;
            c.looks.insert(id, (Vec::new(), tx));
            c.broadcast(json!({"type": "look", "companion": who, "id": id}).to_string());
            id
        };
        let start = std::time::Instant::now();
        let got = rx.recv_timeout(LOOK_WAIT);
        let mut c = shared.lock().unwrap();
        c.looks.remove(&id);
        let jpg = match got {
            Ok(r) => r?,
            Err(_) => anyhow::bail!(
                "the headset didn't answer within {} s (asleep, or the companion isn't running)",
                LOOK_WAIT.as_secs()
            ),
        };
        let ms = start.elapsed().as_millis();
        // That Claude looked, and when: the digest's, and C3's to check. Not the picture.
        c.log(
            "claude",
            "look",
            &json!({"companion": who, "bytes": jpg.len() / 4 * 3, "ms": ms}),
        );
        Ok(jpg)
    }

    /// iris says `text` (`companion_say`, checked by plan.rs and scene.rs): logged, as what she said is on record for
    /// the digest and A6, and sent to the headset, which shows it by her head and says when (A5).
    pub fn say(&mut self, text: &str) -> anyhow::Result<i64> {
        self.answered();
        if self.subscribers.is_empty() {
            anyhow::bail!("no headset connected");
        }
        if !self.iris_present() {
            anyhow::bail!("iris is asleep: her session isn't up on the headset");
        }
        let id = self
            .log("claude", "say", &json!({"companion": IRIS, "text": text}))
            .context("what iris says couldn't be logged")?;
        self.sent.insert(id, monotonic_ns());
        self.may_speak(id, 0, text);
        self.broadcast(
            json!({"type": "say", "companion": IRIS, "id": id, "text": text}).to_string(),
        );
        Ok(id)
    }

    /// The headset showed what iris says (a say's id, or a plan's and its step's): her voice for it, and for a say on
    /// its own how long after it was sent, on the say's event.
    fn said(&mut self, m: &Value) -> anyhow::Result<()> {
        let id = m["id"].as_i64().context("said without an id")?;
        let step = m["step"].as_u64().unwrap_or(0).min(u16::MAX as u64) as u16;
        self.speak(id, step);
        if step > 0 {
            return Ok(());
        }
        let Some(sent) = self.sent.remove(&id) else {
            return Ok(()); // from a plan's step, or from before this host started
        };
        let at = m["at"]
            .as_u64()
            .filter(|&a| a > 0)
            .unwrap_or_else(monotonic_ns);
        let ms = at.saturating_sub(sent) as f64 / 1e6;
        self.note(id, json!({"shown_ms": (ms * 10.0).round() / 10.0}));
        Ok(())
    }

    /// Claude's plan (`companion_plan`, steps checked by plan.rs): logged, sent to the headset, and how it began
    /// once the headset says (started, or ended at once), waiting at most PLAN_WAIT. C2: started within 1 s.
    pub fn plan(
        shared: &Shared,
        who: i64,
        steps: Vec<Value>,
        seconds: i64,
    ) -> anyhow::Result<Value> {
        let (tx, rx) = mpsc::channel();
        let id = {
            let mut c = shared.lock().unwrap();
            if c.subscribers.is_empty() {
                anyhow::bail!("no headset connected");
            }
            let id = c
                .log(
                    "claude",
                    "plan",
                    &json!({"companion": who, "steps": steps, "seconds": seconds}),
                )
                .context("the plan couldn't be logged")?;
            let sent = monotonic_ns();
            c.plans.insert(id, (sent, Some(tx)));
            if who == IRIS {
                c.answered();
                for (i, s) in steps.iter().enumerate() {
                    if let (Some("say"), Some(text)) = (s["intent"].as_str(), s["text"].as_str()) {
                        c.may_speak(id, i as u16 + 1, text);
                    }
                }
            }
            c.broadcast(
                json!({"type": "plan", "companion": who, "id": id, "seconds": seconds, "steps": steps})
                    .to_string(),
            );
            id
        };
        let begun = rx.recv_timeout(PLAN_WAIT).unwrap_or_else(|_| {
            json!({"outcome": "unknown", "why": format!("the headset didn't say within {} s", PLAN_WAIT.as_secs())})
        });
        if let Some((_, waiting)) = shared.lock().unwrap().plans.get_mut(&id) {
            *waiting = None;
        }
        let mut reply = json!({"plan": id});
        if let (Value::Object(r), Value::Object(b)) = (&mut reply, begun) {
            r.extend(b);
        }
        Ok(reply)
    }

    /// The headset on a plan: started (with how long after it was sent), or how it ended (done, cut, aborted at a
    /// step, expired, refused), noted on the plan's event for the digest.
    fn planned(&mut self, m: &Value) -> anyhow::Result<()> {
        let id = m["id"].as_i64().context("plan report without an id")?;
        let outcome = m["outcome"]
            .as_str()
            .context("plan report without an outcome")?;
        let Some((sent, waiting)) = self.plans.get_mut(&id) else {
            return Ok(()); // a plan from before this host started
        };
        let mut note = json!({"outcome": outcome});
        if outcome == "started" {
            let at = m["at"].as_u64().filter(|&a| a > 0);
            let ms = at.unwrap_or_else(monotonic_ns).saturating_sub(*sent) as f64 / 1e6;
            note = json!({
                "started_ms": (ms * 10.0).round() / 10.0,
                "clock": if at.is_some() { "headset" } else { "arrival" },
            });
            println!("companions: plan {id} started after {ms:.0} ms");
        } else {
            if let Some(step) = m["step"].as_i64().filter(|&s| s >= 0) {
                note["step"] = json!(step);
            }
            println!("companions: plan {id} {outcome}");
        }
        // The caller waits only for the first word: started, or how it ended at once.
        if let Some(tx) = waiting.take() {
            let _ = tx.send(note.clone());
        }
        if outcome != "started" {
            self.plans.remove(&id);
        }
        self.note(id, note);
        Ok(())
    }

    /// A part of a look from the headset; the last one completes it.
    fn looked(&mut self, m: &Value) -> anyhow::Result<()> {
        let id = m["id"].as_i64().context("look without an id")?;
        let Some((parts, tx)) = self.looks.get_mut(&id) else {
            return Ok(()); // given up on
        };
        if let Some(e) = m["error"].as_str().filter(|e| !e.is_empty()) {
            let _ = tx.send(Err(anyhow::anyhow!("the headset: {e}")));
            return Ok(());
        }
        let jpg = m["jpg"].as_str().context("look part without jpg")?;
        // It goes on as an MCP image: base64 and nothing else.
        if !jpg
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'+' | b'/' | b'='))
        {
            anyhow::bail!("look {id}: not base64");
        }
        if m["part"].as_u64() != Some(parts.len() as u64) {
            let _ = tx.send(Err(anyhow::anyhow!("look {id}: a part was lost")));
            return Ok(());
        }
        parts.push(jpg.to_string());
        if Some(parts.len() as u64) == m["parts"].as_u64() {
            let _ = tx.send(Ok(parts.concat()));
        }
        Ok(())
    }

    /// Logged events for `companion_events`, oldest first, those `filter` lets through: those after id `after` or
    /// from unix ms `since`, the first `limit` of them; with neither, the newest `limit` (before id `before`, if
    /// given). Whether more lie past the ones returned.
    pub fn events(
        &self,
        after: Option<i64>,
        since: Option<i64>,
        before: Option<i64>,
        filter: &EventFilter,
        limit: usize,
    ) -> anyhow::Result<(Vec<Value>, bool)> {
        let db = self.db.as_ref().context("no companions database")?;
        let newest = after.is_none() && since.is_none();
        let mut sql = String::from(
            "SELECT id, at, source, kind, body, route, scores, text, label, outcome FROM events
             WHERE id > ?1 AND at >= ?2 AND id < ?3",
        );
        let mut args: Vec<rusqlite::types::Value> = vec![
            after.unwrap_or(0).into(),
            since.unwrap_or(0).into(),
            before.unwrap_or(i64::MAX).into(),
            (limit as i64 + 1).into(),
        ];
        if !filter.kinds.is_empty() {
            let at = args.len();
            sql += &format!(
                " AND kind IN ({})",
                (0..filter.kinds.len())
                    .map(|i| format!("?{}", at + i + 1))
                    .collect::<Vec<_>>()
                    .join(",")
            );
            args.extend(filter.kinds.iter().map(|k| k.clone().into()));
        }
        if let Some(source) = &filter.source {
            args.push(source.clone().into());
            sql += &format!(" AND source = ?{}", args.len());
        }
        // The pet's events carry no companion (it came first); the desktop's and the host's are no companion's.
        match filter.companion {
            Some(IRIS) => sql += &format!(" AND json_extract(body, '$.companion') = {IRIS}"),
            Some(_) => {
                sql += &format!(
                    " AND coalesce(json_extract(body, '$.companion'), {PET}) = {PET} \
                     AND source NOT IN ('desktop', 'host')"
                )
            }
            None => {}
        }
        if let Some(words) = &filter.contains {
            args.push(format!("%{}%", words.replace(['%', '_'], "")).into());
            let n = args.len();
            sql += &format!(" AND (body LIKE ?{n} OR coalesce(text, '') LIKE ?{n})");
        }
        sql += &format!(
            " ORDER BY id {} LIMIT ?4",
            if newest { "DESC" } else { "ASC" }
        );
        let json = |s: Option<String>| {
            s.and_then(|s| serde_json::from_str::<Value>(&s).ok())
                .unwrap_or(Value::Null)
        };
        let now = unix_ms();
        let mut rows: Vec<Value> = db
            .prepare(&sql)?
            .query_map(rusqlite::params_from_iter(args), |r| {
                let mut body = json(r.get(4)?);
                // Clock readings for N3's timing, not what happened.
                if let Value::Object(b) = &mut body {
                    b.remove("sent_ns");
                    b.remove("at");
                }
                let mut e = json!({
                    "id": r.get::<_, i64>(0)?,
                    "ago_s": (now - r.get::<_, i64>(1)?) / 1000,
                    "source": r.get::<_, String>(2)?,
                    "kind": r.get::<_, String>(3)?,
                    "body": body,
                });
                for (i, key) in [(5, "route"), (7, "text"), (8, "label")] {
                    if let Some(v) = r.get::<_, Option<String>>(i)? {
                        e[key] = json!(v);
                    }
                }
                for (i, key) in [(6, "scores"), (9, "outcome")] {
                    let v = json(r.get(i)?);
                    if !v.is_null() {
                        e[key] = v;
                    }
                }
                Ok(e)
            })?
            .collect::<rusqlite::Result<_>>()?;
        let more = rows.len() > limit;
        rows.truncate(limit);
        if newest {
            rows.reverse();
        }
        Ok((rows, more))
    }

    /// Where the last digest sent ended (an event id) and when it was built (unix ms); with none sent yet, the newest event
    /// and now, so the first digest starts with this run.
    pub fn digested(&self) -> (i64, i64) {
        let now = unix_ms();
        let Some(db) = &self.db else {
            return (0, now);
        };
        let last: Option<(i64, String)> = db
            .query_row(
                "SELECT at, body FROM events WHERE source = 'host' AND kind = 'digest' ORDER BY id DESC LIMIT 1",
                [],
                |r| Ok((r.get(0)?, r.get(1)?)),
            )
            .optional()
            .ok()
            .flatten();
        if let Some((at, body)) = last
            && let Ok(b) = serde_json::from_str::<Value>(&body)
            && let Some(upto) = b["upto"].as_i64()
        {
            return (upto, b["built"].as_i64().unwrap_or(at));
        }
        let newest = db
            .query_row("SELECT coalesce(max(id), 0) FROM events", [], |r| r.get(0))
            .unwrap_or(0);
        (newest, now)
    }

    /// The digest of the events after `after`, a stretch begun at unix ms `from_ms`, and the last event it covers;
    /// None if nothing happened in it (or there's no file to read).
    pub fn digest(&self, after: i64, from_ms: i64) -> Option<(String, i64)> {
        let db = self.db.as_ref()?;
        let json = |s: Option<String>| {
            s.and_then(|s| serde_json::from_str::<Value>(&s).ok())
                .unwrap_or(Value::Null)
        };
        // A bound, should the pet ever flood the log: the rest go in the next.
        let rows: Vec<crate::digest::Row> = db
            .prepare(
                "SELECT id, at, source, kind, body, route, scores, text, outcome FROM events
                 WHERE id > ?1 AND NOT (source = 'host' AND kind = 'digest') ORDER BY id LIMIT 20000",
            )
            .and_then(|mut q| {
                q.query_map([after], |r| {
                    Ok(crate::digest::Row {
                        id: r.get(0)?,
                        at: r.get(1)?,
                        source: r.get(2)?,
                        kind: r.get(3)?,
                        body: json(r.get(4)?),
                        route: r.get(5)?,
                        scores: json(r.get(6)?),
                        text: r.get(7)?,
                        outcome: json(r.get(8)?),
                    })
                })?
                .collect()
            })
            .inspect_err(|e| println!("companions: no digest: {e}"))
            .ok()?;
        let last = rows.last()?.id;
        crate::digest::build(&rows, self.last(PET), self.last(IRIS), from_ms, unix_ms())
            .map(|t| (t, last))
    }

    /// A digest sent to `iris`: logged, so the next starts where it ended across restarts, and what went is on record
    /// (C3 greps it, C4 measures it).
    pub fn digest_sent(&self, d: &herdr::Digest) {
        self.log(
            "host",
            "digest",
            &json!({"upto": d.upto, "built": d.built, "chars": d.text.len(), "text": d.text}),
        );
    }

    /// A logged event's right route, from AI (`route_label`): a router example like the user's, the router picking
    /// it up at its next refresh.
    pub fn label(&self, event: i64, route: Route, by: &str) -> anyhow::Result<()> {
        let db = self.db.as_ref().context("no companions database")?;
        label(db, event, route, by).map_err(|e| match e {
            rusqlite::Error::QueryReturnedNoRows => anyhow::anyhow!("no event {event}"),
            e => e.into(),
        })
    }

    /// Router examples with an id above `after`, embeddings as stored.
    pub fn examples_after(&self, after: i64) -> Vec<Example> {
        let Some(db) = &self.db else {
            // No file: the seed alone, for this run.
            if after > 0 {
                return Vec::new();
            }
            return router::seed()
                .into_iter()
                .enumerate()
                .map(|(i, (route, text))| Example {
                    id: i as i64 + 1,
                    route,
                    text,
                    embedding: None,
                })
                .collect();
        };
        let rows = db
            .prepare(
                "SELECT id, route, text, embedding FROM router_examples WHERE id > ?1 ORDER BY id",
            )
            .and_then(|mut q| {
                q.query_map([after], |r| {
                    Ok((
                        r.get::<_, i64>(0)?,
                        r.get::<_, String>(1)?,
                        r.get::<_, String>(2)?,
                        r.get::<_, Option<Vec<u8>>>(3)?,
                    ))
                })?
                .collect::<rusqlite::Result<Vec<_>>>()
            })
            .inspect_err(|e| println!("companions: can't read router examples: {e}"))
            .unwrap_or_default();
        rows.into_iter()
            .filter_map(|(id, route, text, emb)| {
                Some(Example {
                    id,
                    route: Route::parse(&route)?,
                    text,
                    embedding: emb.map(|b| {
                        b.chunks_exact(4)
                            .map(|c| f32::from_le_bytes([c[0], c[1], c[2], c[3]]))
                            .collect()
                    }),
                })
            })
            .collect()
    }

    /// Every router example in the file as id → (route, text), to tell whether the router's copy is current; None
    /// without a file.
    pub fn example_keys(&self) -> Option<HashMap<i64, (String, String)>> {
        let db = self.db.as_ref()?;
        db.prepare("SELECT id, route, text FROM router_examples")
            .and_then(|mut q| {
                q.query_map([], |r| Ok((r.get(0)?, (r.get(1)?, r.get(2)?))))?
                    .collect()
            })
            .inspect_err(|e| println!("companions: can't read router examples: {e}"))
            .ok()
            // Rows the router can't read don't count, or it would reload at every event.
            .map(|rows: HashMap<i64, (String, String)>| {
                rows.into_iter()
                    .filter(|(_, (r, _))| Route::parse(r).is_some())
                    .collect()
            })
    }

    pub fn set_embedding(&self, id: i64, v: &[f32]) {
        if let Some(db) = &self.db {
            let blob: Vec<u8> = v.iter().flat_map(|x| x.to_le_bytes()).collect();
            let _ = db
                .execute(
                    "UPDATE router_examples SET embedding = ?1 WHERE id = ?2",
                    params![blob, id],
                )
                .inspect_err(|e| println!("companions: embedding not kept: {e}"));
        }
    }

    /// COMPANION_EVENT from the headset: its state (kept when newer than ours), or a behaviour change, a reaction or
    /// something it perceived (logged; one that answers a desktop event is that event's outcome, with how long it
    /// took).
    pub fn headset(&mut self, json: &str) -> anyhow::Result<()> {
        let m: Value = serde_json::from_str(json).context("COMPANION_EVENT isn't JSON")?;
        let kind = m["type"]
            .as_str()
            .context("COMPANION_EVENT without a type")?;
        match kind {
            "state" => return self.save(&m),
            "look" => return self.looked(&m),
            "plan" => return self.planned(&m),
            "said" => return self.said(&m),
            "perceived" => {
                let what = m["kind"]
                    .as_str()
                    .context("perceived without a kind")?
                    .to_string();
                self.event("headset", &what, m);
                return Ok(());
            }
            _ => {}
        }
        self.log("headset", kind, &m);
        if kind == "intent" {
            // How the headset carried out an intent: done, cut short by the user, or refused.
            if let Some(id) = m["id"].as_i64().filter(|&i| i > 0) {
                self.note(id, json!({"outcome": m["outcome"], "at": m["at"]}));
            }
            if m["outcome"] == "refused" {
                self.error("the headset refused an intent");
            }
            return Ok(());
        }
        if let Some(event) = m["event"].as_i64().filter(|&e| e > 0) {
            self.react(event, &m);
        }
        Ok(())
    }

    fn save(&mut self, m: &Value) -> anyhow::Result<()> {
        let who = of(m);
        if !COMPANIONS.contains(&who) {
            anyhow::bail!("state of companion {who}, which isn't one");
        }
        let updated = m["updated"].as_i64().context("state without updated")?;
        if updated >= self.last(who)["updated"].as_i64().unwrap_or(0) {
            self.last.insert(who, m.clone());
        }
        let Some(db) = &self.db else {
            return Ok(());
        };
        let kind = m["kind"].as_str().context("state without kind")?;
        let name = m["name"].as_str().unwrap_or_default();
        // The persona is Claude's to set (slice 3), so the headset's state leaves it as it is.
        db.execute(
            "INSERT INTO companions (id, kind, name, state, persona, updated) VALUES (?1, ?2, ?3, ?4, '{}', ?5)
             ON CONFLICT(id) DO UPDATE SET kind = ?2, name = ?3, state = ?4, updated = ?5 WHERE ?5 >= updated",
            params![who, kind, name, m["state"].to_string(), updated],
        )?;
        Ok(())
    }

    /// The pet's reaction to desktop event `event`: when it started, in host time from the headset's clock sync
    /// (`at`, 0 if unsynced, then the time it arrived here: an upper bound).
    fn react(&mut self, event: i64, m: &Value) {
        let Some(sent) = self.sent.remove(&event) else {
            return;
        };
        let at = m["at"].as_u64().filter(|&a| a > 0);
        let started = at.unwrap_or_else(monotonic_ns);
        let ms = started.saturating_sub(sent) as f64 / 1e6;
        let outcome = json!({
            "behaviour": m["to"],
            "latency_ms": (ms * 10.0).round() / 10.0,
            "clock": if at.is_some() { "headset" } else { "arrival" },
        });
        println!(
            "companions: event {event} → {} after {ms:.0} ms",
            m["to"].as_str().unwrap_or("?")
        );
        if let Some(db) = &self.db {
            let _ = db
                .execute(
                    "UPDATE events SET outcome = ?1 WHERE id = ?2",
                    params![outcome.to_string(), event],
                )
                .inspect_err(|e| println!("companions: outcome not logged: {e}"));
        }
    }
}

/// RFC 7396 merge: objects merge key by key, null removes, anything else replaces.
fn json_merge(target: &mut Value, patch: &Value) {
    let Value::Object(p) = patch else {
        *target = patch.clone();
        return;
    };
    if !target.is_object() {
        *target = json!({});
    }
    let t = target.as_object_mut().unwrap();
    for (k, v) in p {
        if v.is_null() {
            t.remove(k);
        } else {
            json_merge(t.entry(k.clone()).or_insert(Value::Null), v);
        }
    }
}

pub fn migrate(db: &Connection) -> rusqlite::Result<()> {
    let version: i64 = db.query_row("PRAGMA user_version", [], |r| r.get(0))?;
    if version < 1 {
        db.execute_batch(
            "BEGIN;
             CREATE TABLE companions (
                 id INTEGER PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL,
                 state TEXT NOT NULL, persona TEXT NOT NULL, updated INTEGER NOT NULL);
             CREATE TABLE events (
                 id INTEGER PRIMARY KEY, at INTEGER NOT NULL, source TEXT NOT NULL, kind TEXT NOT NULL,
                 body TEXT NOT NULL, outcome TEXT);
             PRAGMA user_version = 1;
             COMMIT;",
        )?;
    }
    if version < 2 {
        // Slice 2: each event's route, the router's scores and the text it routed by; the user's label for it
        // (`zr-host route-label`); and the router's labelled examples, each with who added it.
        db.execute_batch(
            "BEGIN;
             ALTER TABLE events ADD COLUMN route TEXT;
             ALTER TABLE events ADD COLUMN scores TEXT;
             ALTER TABLE events ADD COLUMN text TEXT;
             ALTER TABLE events ADD COLUMN label TEXT;
             CREATE TABLE router_examples (
                 id INTEGER PRIMARY KEY, route TEXT NOT NULL, text TEXT NOT NULL UNIQUE, embedding BLOB,
                 added_by TEXT NOT NULL, at INTEGER NOT NULL);
             PRAGMA user_version = 2;
             COMMIT;",
        )?;
    }
    if version < 3 {
        // Slice 4: memory (memory.rs).
        db.execute_batch(&format!(
            "BEGIN; {} PRAGMA user_version = 3; COMMIT;",
            crate::memory::SCHEMA
        ))?;
    }
    // The seed is the code's: seeds since dropped from it leave, ones added reach the file, and a text the user
    // labelled keeps the user's route.
    let seed = router::seed();
    let texts: Vec<&str> = seed.iter().map(|(_, t)| t.as_str()).collect();
    db.execute(
        "DELETE FROM router_examples WHERE added_by = 'seed' AND text NOT IN (SELECT value FROM json_each(?1))",
        [serde_json::to_string(&texts).unwrap_or_default()],
    )?;
    for (route, text) in seed {
        db.execute(
            "INSERT OR IGNORE INTO router_examples (route, text, added_by, at) VALUES (?1, ?2, 'seed', ?3)",
            params![route.name(), text, unix_ms()],
        )?;
    }
    Ok(())
}

/// The user's label for a logged event: kept on the event and made a router example (the newest label for a text
/// wins), with who added it.
/// `event`'s text becomes the one labelled example of what happened in it, whatever its state line; `by` says who
/// labelled it (spec: each addition logged with who made it).
pub fn label(db: &Connection, event: i64, route: Route, by: &str) -> rusqlite::Result<()> {
    let text: String = db.query_row("SELECT text FROM events WHERE id = ?1", [event], |r| {
        r.get(0)
    })?;
    db.execute(
        "UPDATE events SET label = ?1 WHERE id = ?2",
        params![route.name(), event],
    )?;
    // Earlier labels of the same event go (seeds stay: they come back from the seed file at every start). A new row
    // rather than an update, so a running router (which reads rows by id) sees the change.
    let earlier: Vec<(i64, String)> = db
        .prepare("SELECT id, text FROM router_examples WHERE added_by != 'seed'")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<rusqlite::Result<_>>()?;
    for (id, t) in earlier {
        if crate::router::event_part(&t) == crate::router::event_part(&text) {
            db.execute("DELETE FROM router_examples WHERE id = ?1", [id])?;
        }
    }
    db.execute(
        "INSERT INTO router_examples (route, text, added_by, at) VALUES (?1, ?2, ?3, ?4)",
        params![route.name(), text, by, unix_ms()],
    )?;
    Ok(())
}

/// Turns window and status changes into desktop events, for as long as the host runs.
pub fn watch(companions: Shared, windows: &windows::Shared, status: &status::Shared) {
    let (current, changes) = windows.lock().unwrap().subscribe();
    let (modules, module_changes) = status.lock().unwrap().subscribe();
    let (tx, rx) = mpsc::channel();
    let tx2 = tx.clone();
    std::thread::spawn(move || {
        for c in changes {
            if tx.send(Source::Window(c)).is_err() {
                return;
            }
        }
    });
    std::thread::spawn(move || {
        for (m, s) in module_changes {
            if tx2.send(Source::Status(m, s)).is_err() {
                return;
            }
        }
    });
    std::thread::spawn(move || {
        let mut desk = Desktop::default();
        for w in current {
            desk.windows.insert(w.id, w.app_id);
        }
        for (m, s) in modules {
            desk.status(&m, &s);
        }
        for source in rx {
            let events = match source {
                Source::Window(c) => desk.window(&c),
                Source::Status(m, s) => desk.status(&m, &s),
            };
            for (kind, body) in events {
                companions.lock().unwrap().desktop(kind, body);
            }
        }
    });
}

enum Source {
    Window(Change),
    Status(String, String),
}

/// What the desktop was, so a change becomes an event once: a window's first WINDOW (not a title change), a
/// notification's id not seen before, media starting or stopping, a new theme or environment.
#[derive(Default)]
struct Desktop {
    /// Each window's app_id, so its closing can say whose it was.
    windows: HashMap<u32, String>,
    /// The newest notification id seen; None until the first state.
    notified: Option<i64>,
    playing: Option<String>,
    theme: Option<String>,
    environment: Option<String>,
}

impl Desktop {
    fn window(&mut self, c: &Change) -> Vec<(&'static str, Value)> {
        match c {
            Change::Open(w) if self.windows.insert(w.id, w.app_id.clone()).is_none() => {
                vec![(
                    "window_opened",
                    json!({"app_id": w.app_id, "window": w.id, "shown": w.shown}),
                )]
            }
            Change::Closed(id) => match self.windows.remove(id) {
                Some(app) => vec![("window_closed", json!({"app_id": app, "window": id}))],
                None => Vec::new(),
            },
            _ => Vec::new(),
        }
    }

    /// The first call per module only learns the state: what was there when the host started is no event.
    fn status(&mut self, module: &str, state: &str) -> Vec<(&'static str, Value)> {
        let first = state.lines().next().unwrap_or_default();
        let field = |n: usize| first.split('\t').nth(n).unwrap_or_default().to_string();
        match module {
            notifications::MODULE => {
                // Newest first: `id, app, summary, body, unix seconds`; only the app goes out.
                let notes: Vec<(i64, &str)> = state
                    .lines()
                    .skip(1)
                    .filter_map(|line| {
                        let mut f = line.split('\t');
                        Some((f.next()?.parse().ok()?, f.next()?))
                    })
                    .collect();
                let newest = notes.iter().map(|n| n.0).max().unwrap_or(0);
                let Some(seen) = self
                    .notified
                    .replace(newest.max(self.notified.unwrap_or(0)))
                else {
                    return Vec::new();
                };
                notes
                    .into_iter()
                    .filter(|n| n.0 > seen)
                    .map(|(_, app)| ("notification", json!({"app_id": app})))
                    .collect()
            }
            "media" => {
                let now = (field(1) == "Playing").then(|| field(0));
                let was = std::mem::replace(&mut self.playing, now.clone());
                match (was, now) {
                    (None, Some(p)) => vec![("media_started", json!({"app_id": p}))],
                    (Some(p), None) => vec![("media_stopped", json!({"app_id": p}))],
                    _ => Vec::new(),
                }
            }
            theme::MODULE => Self::changed(&mut self.theme, field(0), "theme_changed"),
            environment::MODULE => {
                Self::changed(&mut self.environment, field(0), "environment_changed")
            }
            _ => Vec::new(),
        }
    }

    fn changed(
        last: &mut Option<String>,
        now: String,
        kind: &'static str,
    ) -> Vec<(&'static str, Value)> {
        match last.replace(now.clone()) {
            Some(was) if was != now => vec![(kind, json!({"name": now}))],
            _ => Vec::new(),
        }
    }
}

/// No file: for tests of the connections around it.
#[cfg(test)]
pub fn none() -> Shared {
    Arc::new(Mutex::new(Companions::with(None)))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn memory() -> Companions {
        let db = Connection::open_in_memory().unwrap();
        migrate(&db).unwrap();
        Companions::with(Some(db))
    }

    fn state(updated: i64, energy: f64) -> String {
        json!({"type": "state", "kind": "fox", "name": "fox", "updated": updated,
               "state": {"energy": energy, "behaviour": "rest"}})
        .to_string()
    }

    #[test]
    fn the_newer_state_is_kept_and_sent_on_connect() {
        let mut c = memory();
        let none: Value = serde_json::from_str(&c.subscribe().0[0]).unwrap();
        assert_eq!(none["updated"], 0);
        c.headset(&state(200, 0.5)).unwrap();
        c.headset(&state(100, 0.9)).unwrap();
        let m: Value = serde_json::from_str(&c.subscribe().0[0]).unwrap();
        assert_eq!(m["state"]["energy"], 0.5);
        assert_eq!(m["updated"], 200);
        assert_eq!(m["persona"], json!({}));
        c.headset(&state(300, 0.25)).unwrap();
        let m: Value = serde_json::from_str(&c.subscribe().0[0]).unwrap();
        assert_eq!(m["state"]["energy"], 0.25);
    }

    #[test]
    fn iris_has_her_own_state_and_persona() {
        let mut c = memory();
        let iris = |updated: i64, company: f64| {
            json!({"type": "state", "companion": IRIS, "kind": "avatar", "name": "iris", "updated": updated,
                   "state": {"company": company, "curiosity": 0.2, "behaviour": "watch", "present": true}})
            .to_string()
        };
        c.headset(&state(100, 0.5)).unwrap();
        let (states, _) = c.subscribe();
        let none: Value = serde_json::from_str(&states[1]).unwrap();
        assert_eq!(
            (none["companion"].as_i64(), none["updated"].as_i64()),
            (Some(IRIS), Some(0))
        );
        assert!(!c.iris_present());
        c.headset(&iris(150, 0.8)).unwrap();
        let (states, _) = c.subscribe();
        let pet: Value = serde_json::from_str(&states[0]).unwrap();
        let her: Value = serde_json::from_str(&states[1]).unwrap();
        assert_eq!(pet["state"]["energy"], 0.5, "the pet's row is its own");
        assert_eq!(her["state"]["company"], 0.8);
        assert_eq!(her["kind"], "avatar");
        assert!(c.iris_present());
        assert!(
            c.state_line()
                .ends_with("; iris is out, watching the user work at a panel, lonely.")
        );
        assert!(
            c.set_persona(IRIS, &json!({"rates": {"energy": 1.0}}), "claude")
                .is_err()
        );
        c.set_persona(IRIS, &json!({"text": "iris, quiet"}), "claude")
            .unwrap();
        assert_eq!(c.character(IRIS), "iris, quiet");
        assert_eq!(c.character(PET), crate::small::CHARACTER);
        assert!(named(&json!("fox")).is_err());
        assert_eq!(named(&Value::Null).unwrap(), PET);
    }

    #[test]
    fn events_filter_by_kind_source_companion_and_words() {
        let mut c = memory();
        c.desktop("notification", json!({"app_id": "slack"}));
        c.desktop("window_opened", json!({"app_id": "kitty"}));
        c.log(
            "headset",
            "behaviour",
            &json!({"from": "rest", "to": "fetch"}),
        );
        c.log(
            "headset",
            "behaviour",
            &json!({"companion": IRIS, "from": "rest", "to": "follow"}),
        );
        c.log(
            "headset",
            "behaviour",
            &json!({"from": "fetch", "to": "sleep"}),
        );
        let ids = |f: EventFilter, before: Option<i64>| -> Vec<i64> {
            c.events(None, None, before, &f, 10)
                .unwrap()
                .0
                .iter()
                .map(|e| e["id"].as_i64().unwrap())
                .collect()
        };
        let kinds = |k: &[&str]| k.iter().map(|k| k.to_string()).collect();
        assert_eq!(
            ids(
                EventFilter {
                    kinds: kinds(&["notification", "window_opened"]),
                    ..Default::default()
                },
                None
            ),
            [1, 2]
        );
        assert_eq!(
            ids(
                EventFilter {
                    source: Some("headset".into()),
                    ..Default::default()
                },
                None
            ),
            [3, 4, 5]
        );
        assert_eq!(
            ids(
                EventFilter {
                    companion: Some(IRIS),
                    ..Default::default()
                },
                None
            ),
            [4]
        );
        assert_eq!(
            ids(
                EventFilter {
                    companion: Some(PET),
                    ..Default::default()
                },
                None
            ),
            [3, 5],
            "not the desktop's"
        );
        assert_eq!(
            ids(
                EventFilter {
                    contains: Some("FETCH".into()),
                    ..Default::default()
                },
                None
            ),
            [3, 5]
        );
        assert_eq!(
            ids(
                EventFilter {
                    contains: Some("fetch".into()),
                    ..Default::default()
                },
                Some(5)
            ),
            [3],
            "before 5"
        );
    }

    #[test]
    fn events_page_forward_from_an_id_or_end_with_the_newest() {
        let mut c = memory();
        for app in ["a", "b", "c"] {
            c.desktop("notification", json!({"app_id": app}));
        }
        let (newest, more) = c.events(None, None, None, &Default::default(), 2).unwrap();
        assert!(more);
        let ids: Vec<i64> = newest.iter().map(|e| e["id"].as_i64().unwrap()).collect();
        assert_eq!(ids, [2, 3]);
        assert_eq!(newest[1]["route"], "local");
        assert_eq!(
            newest[1]["body"],
            json!({"app_id": "c"}),
            "no clock readings"
        );
        let (after, more) = c
            .events(Some(1), None, None, &Default::default(), 5)
            .unwrap();
        assert!(!more);
        assert_eq!(after.len(), 2);
        assert_eq!(after[0]["id"], 2);

        c.label(2, Route::Ignore, "claude").unwrap();
        let (e, _) = c
            .events(Some(1), None, None, &Default::default(), 1)
            .unwrap();
        assert_eq!(e[0]["label"], "ignore");
        let by: String =
            c.db.as_ref()
                .unwrap()
                .query_row(
                    "SELECT added_by FROM router_examples ORDER BY id DESC LIMIT 1",
                    [],
                    |r| r.get(0),
                )
                .unwrap();
        assert_eq!(by, "claude");
        assert!(
            format!("{:#}", c.label(99, Route::Ignore, "claude").unwrap_err())
                .contains("no event 99")
        );
    }

    #[test]
    fn iris_says_only_while_her_session_is_up_and_the_headset_says_when() {
        let mut c = memory();
        assert!(format!("{:#}", c.say("hi").unwrap_err()).contains("no headset"));
        let (_, rx) = c.subscribe();
        assert!(format!("{:#}", c.say("hi").unwrap_err()).contains("asleep"));
        let her = json!({"type": "state", "companion": IRIS, "kind": "avatar", "name": "iris", "updated": 1,
                         "state": {"company": 0.5, "curiosity": 0.2, "behaviour": "watch", "present": true}});
        c.headset(&her.to_string()).unwrap();
        let id = c.say("that one").unwrap();
        let sent: Value = rx
            .try_iter()
            .map(|m| serde_json::from_str::<Value>(&m).unwrap())
            .find(|m| m["type"] == "say")
            .unwrap();
        assert_eq!(
            sent,
            json!({"type": "say", "companion": IRIS, "id": id, "text": "that one"})
        );
        c.headset(&json!({"type": "said", "companion": IRIS, "id": id, "at": 0}).to_string())
            .unwrap();
        let (log, _) = c.events(None, None, None, &Default::default(), 5).unwrap();
        let said = log.iter().find(|e| e["id"] == id).unwrap();
        assert_eq!(said["kind"], "say");
        assert!(said["outcome"]["shown_ms"].is_number(), "{said}");
    }

    #[test]
    fn while_she_thinks_she_acknowledges_once_then_once_more_and_stops_at_her_answer() {
        use std::time::Duration;
        let mut c = memory();
        let (_, rx) = c.subscribe();
        let heard_voice = voice::Heard::default();
        c.voice = Some(voice::Voice::to(Box::new(heard_voice.clone())));
        let her = json!({"type": "state", "companion": IRIS, "kind": "avatar", "name": "iris", "updated": 1,
                         "state": {"behaviour": "watch", "present": true}});
        c.headset(&her.to_string()).unwrap();
        let of = |rx: &Receiver<String>, kind: &str| -> Vec<Value> {
            rx.try_iter()
                .map(|m| serde_json::from_str::<Value>(&m).unwrap())
                .filter(|m| m["type"] == kind)
                .collect()
        };
        let event = c
            .log("user", "heard", &json!({"text": "what are you?"}))
            .unwrap();
        c.heard.insert(event);
        c.session = herdr::State::Working;
        c.heard_fate(event, &herdr::Fate::Sent);
        let t0 = c.awaiting.unwrap().1;
        c.ack_tick(t0 + Duration::from_millis(500));
        assert!(
            of(&rx, "ack").is_empty(),
            "not at once: her answer may be quick"
        );
        c.ack_tick(t0 + Duration::from_millis(1100));
        let first = of(&rx, "ack");
        assert_eq!(first.len(), 1);
        assert!(ACKS.contains(&first[0]["text"].as_str().unwrap()));
        assert!(first[0]["id"].as_i64().unwrap() > ACK_IDS);
        assert_eq!(
            String::from_utf8(heard_voice.0.lock().unwrap().clone())
                .unwrap()
                .lines()
                .count(),
            1,
            "spoken"
        );
        c.ack_tick(t0 + Duration::from_secs(5));
        assert!(of(&rx, "ack").is_empty());
        c.ack_tick(t0 + Duration::from_secs(10));
        assert!(STILL.contains(&of(&rx, "ack")[0]["text"].as_str().unwrap()));
        c.ack_tick(t0 + Duration::from_secs(20));
        assert!(of(&rx, "ack").is_empty(), "two at most");
        c.say("I'm iris.").unwrap();
        c.ack_tick(t0 + Duration::from_secs(21));
        assert!(of(&rx, "thought").is_empty() && c.awaiting.is_none());
        let (log, _) = c.events(None, None, None, &Default::default(), 10).unwrap();
        let e = log.iter().find(|e| e["id"] == event).unwrap();
        assert_eq!(e["outcome"]["acks"], 2, "{e}");

        // Done without a word: her thinking ends once her turn is over.
        c.heard.insert(event);
        c.heard_fate(event, &herdr::Fate::Sent);
        c.session = herdr::State::Done;
        let t1 = c.awaiting.unwrap().1;
        c.ack_tick(t1 + Duration::from_secs(2));
        assert!(of(&rx, "thought").is_empty(), "a poll late");
        c.ack_tick(t1 + Duration::from_secs(4));
        assert_eq!(of(&rx, "thought")[0]["id"], event);
    }

    #[test]
    fn her_voice_speaks_what_the_host_accepted_once_when_the_headset_shows_it() {
        let shared: Shared = Arc::new(Mutex::new(memory()));
        let heard = voice::Heard::default();
        let lines = || String::from_utf8(heard.0.lock().unwrap().clone()).unwrap();
        let (_, rx) = shared.lock().unwrap().subscribe();
        let voices = {
            let mut c = shared.lock().unwrap();
            c.voice = Some(voice::Voice::to(Box::new(heard.clone())));
            let her = json!({"type": "state", "companion": IRIS, "kind": "avatar", "name": "iris", "updated": 1,
                             "state": {"behaviour": "watch", "present": true}});
            c.headset(&her.to_string()).unwrap();
            c.subscribe_voice()
        };
        // A plan's say steps wait for their step; the plan's other steps have nothing to say.
        let headset = std::thread::spawn(move || {
            let plan = rx
                .iter()
                .map(|m| serde_json::from_str::<Value>(&m).unwrap())
                .find(|m| m["type"] == "plan")
                .unwrap();
            plan["id"].as_i64().unwrap()
        });
        let steps = vec![
            json!({"intent": "gesture", "gesture": "wave"}),
            json!({"intent": "say", "text": "over here"}),
        ];
        Companions::plan(&shared, IRIS, steps, 5).unwrap();
        let plan = headset.join().unwrap();
        let mut c = shared.lock().unwrap();
        let id = c.say("hello\tthere").unwrap();
        assert_eq!(lines(), "", "not before the headset shows it");
        let said = |c: &mut Companions, id: i64, step: u64| {
            c.headset(
                &json!({"type": "said", "companion": IRIS, "id": id, "step": step, "at": 0})
                    .to_string(),
            )
            .unwrap()
        };
        said(&mut c, id, 0);
        said(&mut c, id, 0);
        said(&mut c, plan, 1);
        said(&mut c, plan, 2);
        said(&mut c, 999, 0);
        let k = |id: i64, step: u64| ((id as u64) << 16) | step;
        assert_eq!(
            lines(),
            format!("{}\thello there\n{}\tover here\n", k(id, 0), k(plan, 2))
        );
        c.voiced(id, 0, vec![1, 2, 3]);
        c.voiced(id, 0, vec![4]);
        assert_eq!(
            voices.try_iter().collect::<Vec<_>>(),
            [vec![1, 2, 3], vec![4]]
        );
        let (log, _) = c.events(None, None, None, &Default::default(), 10).unwrap();
        let say = log.iter().find(|e| e["id"] == id).unwrap();
        assert!(say["outcome"]["voice_ms"].is_number(), "{say}");
        assert!(
            say["outcome"]["shown_ms"].is_number(),
            "the card's timing stays: {say}"
        );
    }

    #[test]
    fn what_the_user_says_is_shown_logged_and_given_to_her_session() {
        let shared: Shared = Arc::new(Mutex::new(memory()));
        let (_, rx) = shared.lock().unwrap().subscribe();
        let heard = |rx: &Receiver<String>| -> Vec<Value> {
            rx.try_iter()
                .map(|m| serde_json::from_str::<Value>(&m).unwrap())
                .filter(|m| m["type"] == "heard")
                .collect()
        };
        let piece = |utterance: u32, last: bool, samples: usize| {
            let mut p = utterance.to_le_bytes().to_vec();
            p.push(last as u8);
            p.extend(std::iter::repeat_n(0u8, samples * 2));
            p
        };
        // A tap isn't speech; without whisper she can't hear.
        Companions::hear(&shared, &piece(1, true, 100)).unwrap();
        assert!(heard(&rx).is_empty());
        Companions::hear(&shared, &piece(2, false, listen::LEAST)).unwrap();
        Companions::hear(&shared, &piece(2, true, 10)).unwrap();
        let h = heard(&rx);
        assert!(
            h[0]["error"].as_str().unwrap().contains("can't hear"),
            "{h:?}"
        );
        assert!(shared.lock().unwrap().hearing.is_empty(), "nothing kept");

        let (tx, interrupts) = mpsc::channel();
        let mut c = shared.lock().unwrap();
        c.heard_words(Ok(Some("come out".into())), 900, 2.04);
        assert!(heard(&rx)[0]["error"].as_str().unwrap().contains("session"));
        c.claude = Some(tx);
        c.session = herdr::State::Idle;
        c.heard_words(Ok(None), 300, 1.0);
        assert_eq!(heard(&rx)[0]["error"], "didn't catch that");
        c.heard_words(Ok(Some("come out".into())), 900, 2.04);
        let h = heard(&rx);
        assert_eq!(
            (h[0]["text"].as_str(), h[0]["error"].as_str()),
            (Some("come out"), Some(""))
        );
        let i = interrupts.try_recv().unwrap();
        assert!(i.heard && i.text == "come out");
        let (log, _) = c.events(None, None, None, &Default::default(), 10).unwrap();
        let e = log.iter().find(|e| e["id"] == i.event).unwrap();
        assert_eq!(
            (e["kind"].as_str(), e["body"]["seconds"].as_f64()),
            (Some("heard"), Some(2.0))
        );
        c.heard_fate(i.event, &herdr::Fate::Sent);
        assert_eq!(heard(&rx)[0]["given"], true);
        c.heard_fate(i.event, &herdr::Fate::Sent);
        assert!(heard(&rx).is_empty(), "once");
    }

    #[test]
    fn a_look_comes_back_whole_in_order_or_not_at_all() {
        let shared: Shared = Arc::new(Mutex::new(memory()));
        assert!(
            format!("{:#}", Companions::look(&shared, PET).unwrap_err()).contains("no headset")
        );
        let (_, rx) = shared.lock().unwrap().subscribe();
        let headset = {
            let shared = shared.clone();
            std::thread::spawn(move || {
                for m in rx {
                    let m: Value = serde_json::from_str(&m).unwrap();
                    if m["type"] != "look" {
                        continue;
                    }
                    let id = m["id"].as_i64().unwrap();
                    let mut c = shared.lock().unwrap();
                    if id == 1 {
                        for (i, part) in ["AAAA", "BB=="].iter().enumerate() {
                            let p = json!({"type": "look", "id": id, "part": i, "parts": 2, "jpg": part});
                            c.headset(&p.to_string()).unwrap();
                        }
                    } else {
                        let p =
                            json!({"type": "look", "id": id, "part": 1, "parts": 2, "jpg": "BB=="});
                        c.headset(&p.to_string()).unwrap();
                        return;
                    }
                }
            })
        };
        assert_eq!(Companions::look(&shared, PET).unwrap(), "AAAABB==");
        assert!(format!("{:#}", Companions::look(&shared, PET).unwrap_err()).contains("lost"));
        headset.join().unwrap();
        let c = shared.lock().unwrap();
        assert!(c.looks.is_empty());
        let (log, _) = c.events(None, None, None, &Default::default(), 5).unwrap();
        assert_eq!(
            log.iter().filter(|e| e["kind"] == "look").count(),
            1,
            "only the look that came"
        );
        assert!(
            !log.iter().any(|e| e.to_string().contains("AAAA")),
            "the picture isn't logged"
        );
    }

    fn local() -> Decision {
        Decision {
            route: Route::Local,
            nearest: Route::Local,
            scores: [0.0; 4],
            margin: 0.5,
            ms: 1.0,
            fallback: None,
        }
    }

    #[test]
    fn the_orb_looks_while_a_read_is_fresh_then_shows_the_session() {
        let mut c = memory();
        let status = crate::status::none();
        let (_, rx) = status.lock().unwrap().subscribe();
        c.status = Some(status);
        assert_eq!(c.presence(herdr::State::Idle), "idle\nevents\t0\t0\t0");
        c.looked_at("pet");
        assert_eq!(
            rx.try_recv().unwrap(),
            (
                "claude".to_string(),
                "looking\tpet\nevents\t0\t0\t0".to_string()
            ),
            "published at once, not at the bridge's next poll"
        );
        assert_eq!(
            c.presence(herdr::State::Working),
            "looking\tpet\nevents\t0\t0\t0"
        );
        c.looking = Some((std::time::Instant::now(), "pet"));
        assert_eq!(
            c.presence(herdr::State::Working),
            "working\nevents\t0\t0\t0"
        );
    }

    #[test]
    fn a_turn_done_without_its_stop_hook_was_interrupted() {
        use herdr::State::*;
        let mut c = memory();
        let ago = |s| std::time::Instant::now() - std::time::Duration::from_secs(s);
        // No hook heard from yet: iris may have none, so a finish is only a finish.
        c.presence(Working);
        assert!(c.presence(Done).ends_with("\t0\t0\t0"));
        // A finish: Stop, then herdr sees it done.
        c.presence(Working);
        c.hook("stop", "").unwrap();
        assert!(c.presence(Done).ends_with("\t0\t0\t0"));
        // An Esc: done with no Stop since; waiting on the user and then Esc too.
        c.finished = Some(ago(30));
        c.presence(Working);
        assert!(c.presence(Done).ends_with("\t0\t1\t0"));
        c.presence(Blocked);
        assert!(c.presence(Idle).ends_with("\t0\t2\t0"));
        // Not every change: done to idle, or working to blocked, is neither.
        c.presence(Done);
        c.presence(Working);
        c.presence(Blocked);
        c.presence(Working);
        c.hook("stop", "").unwrap();
        assert!(c.presence(Done).ends_with("\t0\t2\t0"));
    }

    #[test]
    fn failures_count_for_the_orb_and_an_api_error_is_a_finish() {
        use herdr::State::*;
        let mut c = memory();
        c.hook("tool_failed", "Bash").unwrap();
        c.presence(Working);
        c.hook("stop_failed", "").unwrap();
        assert_eq!(c.presence(Done), "done\nevents\t2\t0\t0");
        assert!(c.hook("nope", "").is_err());
    }

    #[test]
    fn a_finding_shows_at_most_once_a_minute() {
        let mut c = memory();
        c.orb_found().unwrap();
        assert!(c.orb_found().is_err(), "a second within the minute");
        c.found_at = Some(std::time::Instant::now() - FOUND_EVERY);
        c.orb_found().unwrap();
        assert!(c.presence(herdr::State::Working).ends_with("\t0\t0\t2"));
    }

    #[test]
    fn a_digest_starts_where_the_last_one_sent_ended() {
        let c = memory();
        // Nothing yet: the first starts with this run.
        let (upto, _) = c.digested();
        assert_eq!(upto, 0);
        c.log(
            "headset",
            "behaviour",
            &json!({"from": "rest", "to": "play"}),
        );
        assert!(c.digest(upto, unix_ms()).is_none(), "the pet alone");
        let poked = c.log_routed("headset", "poked", &json!({}), Some(("poked", &local())));
        let (text, last) = c.digest(upto, unix_ms() - 60_000).unwrap();
        assert_eq!(Some(last), poked);
        assert!(text.contains("perceived poked"), "{text}");
        c.digest_sent(&herdr::Digest {
            upto: last,
            built: 1234,
            text,
        });
        assert_eq!(c.digested(), (last, 1234));
        assert!(
            c.digest(last, 1234).is_none(),
            "its own log entry is no news"
        );
    }

    #[test]
    fn a_plan_says_it_started_and_its_end_is_noted() {
        let shared: Shared = Arc::new(Mutex::new(memory()));
        let steps = vec![json!({"intent": "emote", "emote": "chirp"})];
        assert!(
            Companions::plan(&shared, PET, steps.clone(), 5).is_err(),
            "no headset"
        );
        let (_, rx) = shared.lock().unwrap().subscribe();
        let headset = {
            let shared = shared.clone();
            std::thread::spawn(move || {
                let m: Value = serde_json::from_str(&rx.recv().unwrap()).unwrap();
                assert_eq!(m["type"], "plan");
                assert_eq!(m["steps"][0]["emote"], "chirp");
                let id = m["id"].as_i64().unwrap();
                let at = monotonic_ns() + 40_000_000;
                let report = |o: Value| shared.lock().unwrap().headset(&o.to_string()).unwrap();
                report(json!({"type": "plan", "id": id, "outcome": "started", "at": at}));
                report(
                    json!({"type": "plan", "id": id, "outcome": "aborted", "step": 1, "at": at}),
                );
                id
            })
        };
        let begun = Companions::plan(&shared, PET, steps, 5).unwrap();
        let id = headset.join().unwrap();
        assert_eq!(begun["plan"], id);
        assert!(begun["started_ms"].as_f64().unwrap() >= 40.0, "{begun}");
        let c = shared.lock().unwrap();
        assert!(c.plans.is_empty());
        let (log, _) = c
            .events(Some(id - 1), None, None, &Default::default(), 1)
            .unwrap();
        assert_eq!(log[0]["kind"], "plan");
        assert_eq!(log[0]["outcome"]["outcome"], "aborted");
        assert_eq!(log[0]["outcome"]["step"], 1);
        assert!(log[0]["outcome"]["started_ms"].is_number());
    }

    #[test]
    fn persona_values_are_bounded_saved_merged_and_sent() {
        let mut c = memory();
        assert!(
            format!(
                "{:#}",
                c.set_persona(PET, &json!({"text": "a shy fox"}), "claude")
                    .unwrap_err()
            )
            .contains("hasn't been saved")
        );
        c.headset(&state(100, 0.5)).unwrap();
        let (_, rx) = c.subscribe();
        for bad in [
            json!({"rates": {"energy": 3.0}}),
            json!({"rates": {"hunger": 1.0}}),
            json!({"text": ""}),
            json!({"text": "x".repeat(801)}),
            json!({"mood": 1}),
        ] {
            assert!(c.set_persona(PET, &bad, "claude").is_err(), "{bad}");
        }
        assert_eq!(c.character(PET), crate::small::CHARACTER);
        c.set_persona(
            PET,
            &json!({"text": "a shy fox", "rates": {"affection": 2.0}}),
            "claude",
        )
        .unwrap();
        let p = c
            .set_persona(
                PET,
                &json!({"rates": {"play": 0.5, "affection": null}}),
                "claude",
            )
            .unwrap();
        assert_eq!(p, json!({"text": "a shy fox", "rates": {"play": 0.5}}));
        assert_eq!(c.character(PET), "a shy fox");
        let sent: Value = serde_json::from_str(&rx.try_iter().last().unwrap()).unwrap();
        assert_eq!(
            sent,
            json!({"type": "persona", "companion": 1, "persona": p})
        );
        // On the next connection with the state, and kept when the headset saves its state.
        c.headset(&state(200, 0.4)).unwrap();
        let m: Value = serde_json::from_str(&c.subscribe().0[0]).unwrap();
        assert_eq!(m["persona"], p);
        let (log, _) = c.events(None, None, None, &Default::default(), 1).unwrap();
        assert_eq!(log[0]["kind"], "persona");
        assert_eq!(log[0]["body"]["by"], "claude");
        c.set_persona(PET, &json!({"text": null}), "claude")
            .unwrap();
        assert_eq!(c.character(PET), crate::small::CHARACTER);
        assert_eq!(
            c.set_persona(PET, &json!({"rates": null}), "claude")
                .unwrap(),
            json!({})
        );
    }

    #[test]
    fn a_relabel_reaches_a_running_router_though_the_row_keeps_its_id() {
        let mut c = memory();
        c.desktop("notification", json!({"app_id": "a"}));
        label(c.db.as_ref().unwrap(), 1, Route::Small, "claude").unwrap();
        // Every example embedded already, so nothing here asks Ollama.
        for e in c.examples_after(0) {
            c.set_embedding(e.id, &[1.0, 0.0]);
        }
        let shared: Shared = Arc::new(Mutex::new(c));
        let mut r = router::Router::default();
        let route_of = |r: &router::Router| {
            r.examples
                .iter()
                .find(|e| e.text.starts_with("a notification from a"))
                .map(|e| (e.id, e.route))
        };
        r.refresh(&shared, std::time::Duration::ZERO);
        let (id, route) = route_of(&r).unwrap();
        assert_eq!(route, Route::Small);
        shared
            .lock()
            .unwrap()
            .label(1, Route::Ignore, "claude")
            .unwrap();
        r.refresh(&shared, std::time::Duration::ZERO);
        assert_eq!(
            route_of(&r),
            Some((id, Route::Ignore)),
            "same id, new route"
        );
        assert_eq!(
            r.examples.len(),
            shared.lock().unwrap().example_keys().unwrap().len()
        );
        assert!(r.examples.iter().all(|e| e.embedding.is_some()));
    }

    #[test]
    fn desktop_events_go_out_and_reactions_are_their_outcome() {
        let mut c = memory();
        let (_, rx) = c.subscribe();
        c.desktop(
            "window_opened",
            json!({"app_id": "kitty", "window": 3, "shown": true}),
        );
        let m: Value = serde_json::from_str(&rx.try_recv().unwrap()).unwrap();
        assert_eq!(m["type"], "event");
        assert_eq!(m["kind"], "window_opened");
        assert_eq!(m["app_id"], "kitty");
        let id = m["id"].as_i64().unwrap();
        let at = m["sent_ns"].as_u64().unwrap() + 120_000_000;
        c.headset(
            &json!({"type": "behaviour", "from": "rest", "to": "investigate", "event": id, "at": at})
                .to_string(),
        )
        .unwrap();
        let db = c.db.as_ref().unwrap();
        let outcome: String = db
            .query_row("SELECT outcome FROM events WHERE id = ?1", [id], |r| {
                r.get(0)
            })
            .unwrap();
        let o: Value = serde_json::from_str(&outcome).unwrap();
        assert_eq!(o["behaviour"], "investigate");
        assert_eq!(o["latency_ms"], 120.0);
        let logged: i64 = db
            .query_row(
                "SELECT count(*) FROM events WHERE source = 'headset'",
                [],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(logged, 1);
    }

    #[test]
    fn changes_become_events_once_and_carry_no_titles() {
        let mut d = Desktop::default();
        let w = windows::Window {
            id: 7,
            identifier: "x".into(),
            app_id: "firefox".into(),
            title: "secret title".into(),
            shown: false,
            ai_visible: false,
        };
        let opened = d.window(&Change::Open(w.clone()));
        assert_eq!(opened.len(), 1);
        assert!(!opened[0].1.to_string().contains("secret"));
        assert!(d.window(&Change::Open(w)).is_empty(), "a title change");
        assert_eq!(d.window(&Change::Closed(7))[0].0, "window_closed");

        // What is there at start is no event; a new id is, with only its app.
        assert!(
            d.status("notifications", "1\n4\tslack\thi\tsecret body\t7")
                .is_empty()
        );
        let n = d.status(
            "notifications",
            "2\n5\tmail\tnew\tsecret body\t8\n4\tslack\thi\tsecret body\t7",
        );
        assert_eq!(n.len(), 1);
        assert_eq!(n[0].1, json!({"app_id": "mail"}));

        assert!(
            d.status("media", "spotify\tPaused\tsong\tartist")
                .is_empty()
        );
        assert_eq!(
            d.status("media", "spotify\tPlaying\tsong\tartist")[0].0,
            "media_started"
        );
        assert_eq!(
            d.status("media", "spotify\tPaused\tsong\tartist")[0].0,
            "media_stopped"
        );

        assert!(d.status("environment", "Hub").is_empty());
        assert_eq!(
            d.status("environment", "Void")[0].1,
            json!({"name": "Void"})
        );
    }
}
