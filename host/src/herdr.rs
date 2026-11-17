//! Claude in the loop (companions spec, slice 3): the Claude Code session `iris`, in herdr (ARCHITECTURE decisions,
//! Companion's Claude). Its state is read every 2 s and published as the `claude` status module, the orb's presence
//! (`looking` and what at, for a few seconds after Claude reads the scene or the pet, companion.rs);
//! events the router sends to `claude` interrupt it, one line each, at most one a minute and only while it is idle or
//! done. Never while it works (the interrupt waits) and never while it is blocked: a permission prompt is the user's.
//! An interrupt not sent within 5 minutes, or overtaken by a newer one, is left to the next digest.
//!
//! Digests (digest.rs) go every `digest_minutes` while something happened, under the same rule: while `iris` works
//! one waits, and a newer one replaces it, so at most one goes an interval and only the newest. Each sent is logged;
//! the next starts where it ended, a restart included.
//!
//! herdr's CLI is the interface (`herdr agent get`, `herdr agent prompt`), so nothing here links to it, and without
//! herdr or the agent the bridge does nothing.

use std::process::Command;
use std::sync::mpsc::{self, Receiver, RecvTimeoutError, Sender};
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::companion;
use crate::status;

fn unix_ms() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

/// The session's name in herdr: Claude's choice (the user's call, 2026-11-10).
pub const AGENT: &str = "iris";
pub const MODULE: &str = "claude";
const POLL: Duration = Duration::from_secs(2);
const GAP: Duration = Duration::from_secs(60);
const EXPIRES: Duration = Duration::from_secs(300);
/// What the user said, not yet given to iris: past this the moment has gone, and they're told.
const HEARD_EXPIRES: Duration = Duration::from_secs(120);
/// What's recalled with the user's words: the best few, each cut short, and no longer a wait for the embedding than
/// this (recall p95 31 ms with it warm; by words only past it), since she's answering aloud.
const RECALLED: usize = 3;
const RECALLED_CHARS: usize = 240;
const RECALL_WAIT: Duration = Duration::from_millis(1500);

/// `s` cut to at most `most` characters, at a character boundary, marked where it was cut.
fn shorten(s: &str, most: usize) -> String {
    match s.char_indices().nth(most) {
        Some((i, _)) => format!("{}…", &s[..i]),
        None => s.to_string(),
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum State {
    /// No herdr, or no agent of that name.
    Absent,
    Idle,
    Working,
    Blocked,
    Done,
    /// An agent herdr can't classify: not taken for ready.
    Unknown,
}

impl State {
    pub fn name(self) -> &'static str {
        match self {
            State::Absent => "absent",
            State::Idle => "idle",
            State::Working => "working",
            State::Blocked => "blocked",
            State::Done => "done",
            State::Unknown => "unknown",
        }
    }

    fn ready(self) -> bool {
        matches!(self, State::Idle | State::Done)
    }
}

/// What the bridge needs of herdr, so tests can hold an agent in any state.
pub trait Agent {
    fn state(&mut self) -> State;
    fn prompt(&mut self, text: &str) -> anyhow::Result<()>;
}

/// The folder iris's session runs in (`iris/` in the repo, with her own CLAUDE.md), by which an unnamed session is
/// known to be hers.
fn home() -> std::path::PathBuf {
    std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../iris")
}

/// How often an unnamed session is looked for while `iris` is absent.
const ADOPT_EVERY: Duration = Duration::from_secs(10);

#[derive(Default)]
pub struct Herdr {
    looked: Option<Instant>,
    /// What the last look found, so the same miss is said once.
    found: Option<String>,
}

impl Herdr {
    /// herdr has lost the name `iris` more than once while her session ran on (a herdr restart; 2026-11-14 and
    /// 2026-11-17), and zr-host then took her for asleep. A Claude session in her folder with no name is hers: it is
    /// named again. Two or more, or one named otherwise, are left to the user.
    fn adopt(&mut self) -> bool {
        if self.looked.is_some_and(|t| t.elapsed() < ADOPT_EVERY) {
            return false;
        }
        self.looked = Some(Instant::now());
        let Ok(out) = Command::new("herdr").args(["agent", "list"]).output() else {
            return false;
        };
        let list: Value = serde_json::from_slice(&out.stdout).unwrap_or(Value::Null);
        let home = std::fs::canonicalize(home()).unwrap_or_else(|_| home());
        let found = unnamed_in(&list, &home);
        let said = format!("{found:?}");
        let new = self.found.as_deref() != Some(said.as_str());
        self.found = Some(said);
        match found.as_slice() {
            [pane] => {
                let renamed = Command::new("herdr")
                    .args(["agent", "rename", pane, AGENT])
                    .output()
                    .is_ok_and(|o| o.status.success());
                println!(
                    "claude: herdr's session in {} had no name: {}",
                    home.display(),
                    if renamed {
                        format!("{pane} named {AGENT}")
                    } else {
                        format!("couldn't name {pane}")
                    }
                );
                renamed
            }
            [] => false,
            panes => {
                if new {
                    println!(
                        "claude: {} unnamed sessions in {} ({}): none named {AGENT}",
                        panes.len(),
                        home.display(),
                        panes.join(", ")
                    );
                }
                false
            }
        }
    }
}

/// The panes of unnamed Claude sessions running in `home`, from `herdr agent list`.
fn unnamed_in(list: &Value, home: &std::path::Path) -> Vec<String> {
    let Some(agents) = list["result"]["agents"].as_array() else {
        return Vec::new();
    };
    agents
        .iter()
        .filter(|a| a["agent"].as_str() == Some("claude"))
        .filter(|a| a["name"].as_str().is_none_or(str::is_empty))
        .filter(|a| {
            ["cwd", "foreground_cwd"].iter().any(|k| {
                a[*k]
                    .as_str()
                    .is_some_and(|d| std::fs::canonicalize(d).unwrap_or_else(|_| d.into()) == home)
            })
        })
        .filter_map(|a| a["pane_id"].as_str().map(String::from))
        .collect()
}

impl Agent for Herdr {
    fn state(&mut self) -> State {
        let get = || {
            let out = Command::new("herdr")
                .args(["agent", "get", AGENT])
                .output()
                .ok()?;
            serde_json::from_slice::<Value>(&out.stdout).ok()
        };
        let mut reply = get().unwrap_or(Value::Null);
        if reply["result"].is_null() && self.adopt() {
            reply = get().unwrap_or(Value::Null);
        }
        let info = &reply["result"];
        let status = info["agent"]["agent_status"]
            .as_str()
            .or_else(|| info["agent_status"].as_str());
        match status {
            Some("idle") => State::Idle,
            Some("working") => State::Working,
            Some("blocked") => State::Blocked,
            Some("done") => State::Done,
            Some(_) => State::Unknown,
            None => State::Absent,
        }
    }

    fn prompt(&mut self, text: &str) -> anyhow::Result<()> {
        let out = Command::new("herdr")
            .args(["agent", "prompt", AGENT, text])
            .output()
            .context("herdr")?;
        if !out.status.success() {
            let reply: Value = serde_json::from_slice(&out.stdout).unwrap_or(Value::Null);
            bail!(
                "herdr: {}",
                reply["error"]["code"].as_str().unwrap_or("prompt refused")
            );
        }
        Ok(())
    }
}

/// An event routed `claude`, to tell `iris` of.
pub struct Interrupt {
    pub event: i64,
    pub text: String,
    pub at: Instant,
    /// The user's own words to iris (listen.rs), not an event: each goes, in order, as soon as iris is ready,
    /// without the minute's gap.
    pub heard: bool,
    /// What memory holds on the user's words, recalled as they come (one line each), so she has it without having
    /// to think to ask (iris's own review of her memory, 2026-11-14).
    pub recalled: Vec<String>,
}

/// What became of an interrupt, noted on its event in the log for the digest to pick up.
#[derive(Debug, PartialEq)]
pub enum Fate {
    Sent,
    /// Left to the digest: overtaken by a newer one, expired, or refused by herdr.
    Digest(&'static str),
}

/// A digest for `iris`: the last event it covers, and when it was built (unix ms), where the next one's stretch
/// starts though this one may wait to go.
#[derive(Debug, PartialEq)]
pub struct Digest {
    pub upto: i64,
    pub built: i64,
    pub text: String,
}

/// The bridge's state, apart from its thread and clocks, so it can be tested.
pub struct Bridge<A: Agent> {
    agent: A,
    pub state: State,
    pending: Option<Interrupt>,
    /// What the user said to iris, oldest first.
    heard: std::collections::VecDeque<Interrupt>,
    last_sent: Option<Instant>,
    digest: Option<Digest>,
    /// The digest sent at the last tick, for the caller to log.
    pub digested: Option<Digest>,
}

impl<A: Agent> Bridge<A> {
    pub fn new(agent: A) -> Self {
        Bridge {
            agent,
            state: State::Absent,
            pending: None,
            heard: std::collections::VecDeque::new(),
            last_sent: None,
            digest: None,
            digested: None,
        }
    }

    /// A digest waits to be sent, in place of one still waiting: only the newest matters.
    pub fn digest(&mut self, d: Digest) {
        self.digest = Some(d);
    }

    /// A new interrupt waits to be sent; one already waiting is overtaken and left to the digest.
    pub fn add(&mut self, i: Interrupt) -> Option<(i64, Fate)> {
        if i.heard {
            self.heard.push_back(i);
            return None;
        }
        self.pending
            .replace(i)
            .map(|old| (old.event, Fate::Digest("overtaken")))
    }

    /// Reads the agent's state and sends what waits if it may go now: an interrupt first, else a digest, one prompt a
    /// tick (the agent is busy with it by the next). The fates of interrupts settled this time.
    pub fn tick(&mut self, now: Instant) -> Vec<(i64, Fate)> {
        self.state = self.agent.state();
        self.digested = None;
        let mut settled = Vec::new();
        if let Some(p) = &self.pending
            && now.duration_since(p.at) > EXPIRES
        {
            let p = self.pending.take().unwrap();
            settled.push((p.event, Fate::Digest("expired")));
        }
        while let Some(h) = self.heard.front()
            && now.duration_since(h.at) > HEARD_EXPIRES
        {
            let h = self.heard.pop_front().unwrap();
            settled.push((h.event, Fate::Digest("expired")));
        }
        if !self.state.ready() {
            return settled;
        }
        // The user's words first: they're talking to her.
        if let Some(h) = self.heard.pop_front() {
            let mut line = format!(
                "[zr] The user says to you in VR: \"{}\" (event {}). Answer aloud with companion_say.",
                h.text, h.event
            );
            if !h.recalled.is_empty() {
                line += &format!(" From memory (recall has more): {}", h.recalled.join(" | "));
            }
            settled.push((
                h.event,
                match self.agent.prompt(&line) {
                    Ok(()) => Fate::Sent,
                    Err(e) => {
                        println!("claude: what the user said ({}) not sent: {e:#}", h.event);
                        Fate::Digest("refused")
                    }
                },
            ));
            return settled;
        }
        let gap_ok = self.last_sent.is_none_or(|t| now.duration_since(t) >= GAP);
        let Some(p) = self.pending.take_if(|_| gap_ok) else {
            if let Some(d) = self.digest.take() {
                match self.agent.prompt(&d.text) {
                    Ok(()) => self.digested = Some(d),
                    // Not kept: the next digest covers its stretch too.
                    Err(e) => println!("claude: digest not sent: {e:#}"),
                }
            }
            return settled;
        };
        let line = format!(
            "[zr] {} (event {}; companion_events has more)",
            p.text, p.event
        );
        match self.agent.prompt(&line) {
            Ok(()) => {
                self.last_sent = Some(now);
                settled.push((p.event, Fate::Sent));
            }
            Err(e) => {
                println!("claude: interrupt for event {} not sent: {e:#}", p.event);
                settled.push((p.event, Fate::Digest("refused")));
            }
        }
        settled
    }
}

/// Starts the bridge to herdr's `iris`: its state on the `claude` status module, interrupts from the router.
pub fn start(
    companions: companion::Shared,
    status: status::Shared,
    memory: Option<crate::memory::Shared>,
) -> Sender<Interrupt> {
    let (tx, rx) = mpsc::channel::<Interrupt>();
    std::thread::spawn(move || {
        run(
            Bridge::new(Herdr::default()),
            rx,
            companions,
            status,
            memory,
        )
    });
    tx
}

/// How long iris must have been away for the digest she gets on her return to ask her to write the stretch to memory
/// herself. Until 2026-11-14 the small LLM drafted such stretches as episodes for her to check; its drafts put the
/// fox's energy on the user and invented reasons (iris's own review), and she reads the digest better than it does.
const AWAY_EPISODE: Duration = Duration::from_secs(3600);

fn run(
    mut bridge: Bridge<Herdr>,
    rx: Receiver<Interrupt>,
    companions: companion::Shared,
    status: status::Shared,
    memory: Option<crate::memory::Shared>,
) {
    let mut was = None;
    let mut next = Instant::now();
    let every = Duration::from_secs(crate::digest::minutes() * 60);
    let (mut upto, mut from) = companions.lock().unwrap().digested();
    // At most one an interval, a restart included: the first is due an interval after the last one went.
    let since = unix_ms() - from;
    let mut due = Instant::now() + every.saturating_sub(Duration::from_millis(since.max(0) as u64));
    // When iris was first seen gone (unix ms), until the digest on her return.
    let mut away_from: Option<i64> = None;
    println!("claude: digests every {} min", every.as_secs() / 60);
    loop {
        // An interrupt is tried as it comes (C1: within 2 s of the event), not at the next poll.
        match rx.recv_timeout(next.saturating_duration_since(Instant::now())) {
            Ok(mut i) => {
                if i.heard
                    && let Some(memory) = &memory
                {
                    let start = Instant::now();
                    i.recalled =
                        crate::memory::recall_lines(memory, &i.text, RECALLED, RECALL_WAIT)
                            .into_iter()
                            .map(|l| shorten(&l, RECALLED_CHARS))
                            .collect();
                    println!(
                        "claude: recalled {} for event {} in {} ms",
                        i.recalled.len(),
                        i.event,
                        start.elapsed().as_millis()
                    );
                }
                if let Some((event, fate)) = bridge.add(i) {
                    settle(&companions, event, fate);
                }
            }
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => return,
        }
        let now = Instant::now();
        if bridge.state == State::Absent {
            away_from.get_or_insert(unix_ms());
        }
        // Not while no one is there to read it: what happened meanwhile waits for her return, as one digest.
        if now >= due && bridge.state != State::Absent {
            due = now + every;
            let away = away_from
                .take()
                .filter(|&a| unix_ms() - a.max(from) >= AWAY_EPISODE.as_millis() as i64);
            if let Some((mut text, last)) = companions.lock().unwrap().digest(upto, from) {
                if let Some(a) = away {
                    let hours = (unix_ms() - a) as f64 / 3_600_000.0;
                    text = format!(
                        "[zr] You were away about {hours:.0} h. If this stretch holds anything worth keeping, \
                         write it to memory as an episode (remember, from what companion_events says, not from \
                         this digest's counts alone).\n{text}"
                    );
                }
                bridge.digest(Digest {
                    upto: last,
                    built: unix_ms(),
                    text,
                });
            }
        }
        for (event, fate) in bridge.tick(now) {
            settle(&companions, event, fate);
        }
        if let Some(d) = bridge.digested.take() {
            println!(
                "claude: digest to {AGENT}, events to {} ({} chars)",
                d.upto,
                d.text.len()
            );
            companions.lock().unwrap().digest_sent(&d);
            upto = d.upto;
            from = d.built;
        }
        // While a read is fresh the orb looks; the poll ends it within 2 s of LOOK_HOLD.
        let presence = companions.lock().unwrap().presence(bridge.state);
        next = now + POLL;
        if was != Some(bridge.state) {
            println!("claude: {AGENT} {}", bridge.state.name());
            was = Some(bridge.state);
        }
        status.lock().unwrap().set(MODULE, presence);
    }
}

fn settle(companions: &companion::Shared, event: i64, fate: Fate) {
    let note = match fate {
        Fate::Sent => {
            println!("claude: interrupted {AGENT} for event {event}");
            json!({"claude": "interrupted"})
        }
        Fate::Digest(why) => json!({"claude": "digest", "why": why}),
    };
    let mut c = companions.lock().unwrap();
    c.note(event, note);
    c.heard_fate(event, &fate);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_unnamed_claude_session_in_her_folder_is_hers() {
        let home = std::env::temp_dir();
        let h = home.to_str().unwrap();
        let list = serde_json::json!({"result": {"agents": [
            {"agent": "claude", "cwd": h, "pane_id": "w5:p1"},
            {"agent": "claude", "cwd": h, "name": "other", "pane_id": "w5:p2"},
            {"agent": "claude", "cwd": "/nowhere", "pane_id": "w1:p1"},
            {"agent": "codex", "cwd": h, "pane_id": "w6:p1"},
            {"agent": "claude", "cwd": "/nowhere", "foreground_cwd": h, "name": "", "pane_id": "w7:p1"},
        ]}});
        let home = std::fs::canonicalize(&home).unwrap();
        assert_eq!(unnamed_in(&list, &home), ["w5:p1", "w7:p1"]);
        assert!(unnamed_in(&Value::Null, &home).is_empty());
    }

    struct Fake {
        state: State,
        sent: Vec<String>,
        refuse: bool,
    }

    impl Agent for &mut Fake {
        fn state(&mut self) -> State {
            self.state
        }
        fn prompt(&mut self, text: &str) -> anyhow::Result<()> {
            if self.refuse {
                bail!("agent_blocked");
            }
            self.sent.push(text.to_string());
            Ok(())
        }
    }

    fn fake(state: State) -> Fake {
        Fake {
            state,
            sent: Vec::new(),
            refuse: false,
        }
    }

    fn interrupt(event: i64, at: Instant) -> Interrupt {
        Interrupt {
            event,
            text: format!("event {event}"),
            at,
            heard: false,
            recalled: Vec::new(),
        }
    }

    #[test]
    fn sent_only_while_idle_or_done() {
        let t0 = Instant::now();
        for (state, sent) in [
            (State::Idle, true),
            (State::Done, true),
            (State::Working, false),
            (State::Blocked, false),
            (State::Unknown, false),
            (State::Absent, false),
        ] {
            let mut f = fake(state);
            let mut b = Bridge::new(&mut f);
            b.add(interrupt(1, t0));
            let fates = b.tick(t0);
            assert_eq!(fates.is_empty(), !sent, "{state:?}");
            drop(b);
            assert_eq!(f.sent.len(), sent as usize, "{state:?}");
        }
    }

    #[test]
    fn the_users_words_go_first_in_order_without_the_gap_and_expire() {
        let t0 = Instant::now();
        let said = |event: i64, text: &str, at: Instant| Interrupt {
            event,
            text: text.to_string(),
            at,
            heard: true,
            recalled: Vec::new(),
        };
        let mut f = fake(State::Working);
        let mut b = Bridge::new(&mut f);
        b.add(interrupt(1, t0));
        assert_eq!(b.add(said(2, "come out", t0)), None, "not overtaken");
        b.add(said(3, "and wave", t0));
        b.add(said(4, "too late", t0));
        assert!(b.tick(t0).is_empty(), "waits while she works");
        b.agent.state = State::Idle;
        assert_eq!(b.tick(t0 + Duration::from_secs(2)), vec![(2, Fate::Sent)]);
        assert_eq!(b.tick(t0 + Duration::from_secs(4)), vec![(3, Fate::Sent)]);
        b.agent.state = State::Working;
        assert_eq!(
            b.tick(t0 + HEARD_EXPIRES + Duration::from_secs(1)),
            vec![(4, Fate::Digest("expired"))]
        );
        b.agent.state = State::Idle;
        assert_eq!(
            b.tick(t0 + Duration::from_secs(6)),
            vec![(1, Fate::Sent)],
            "the event after"
        );
        drop(b);
        assert_eq!(
            f.sent[0],
            "[zr] The user says to you in VR: \"come out\" (event 2). Answer aloud with companion_say."
        );
        assert_eq!(f.sent.len(), 3);
    }

    #[test]
    fn waits_while_working_then_goes() {
        let t0 = Instant::now();
        let mut f = fake(State::Working);
        let mut b = Bridge::new(&mut f);
        b.add(interrupt(7, t0));
        assert!(b.tick(t0 + Duration::from_secs(2)).is_empty());
        b.agent.state = State::Idle;
        assert_eq!(b.tick(t0 + Duration::from_secs(4)), vec![(7, Fate::Sent)]);
        drop(b);
        assert_eq!(
            f.sent,
            vec!["[zr] event 7 (event 7; companion_events has more)"]
        );
    }

    #[test]
    fn one_a_minute_newer_overtakes() {
        let t0 = Instant::now();
        let mut f = fake(State::Idle);
        let mut b = Bridge::new(&mut f);
        b.add(interrupt(1, t0));
        assert_eq!(b.tick(t0), vec![(1, Fate::Sent)]);
        b.add(interrupt(2, t0 + Duration::from_secs(5)));
        assert!(
            b.tick(t0 + Duration::from_secs(10)).is_empty(),
            "within the gap"
        );
        assert_eq!(
            b.add(interrupt(3, t0 + Duration::from_secs(20))),
            Some((2, Fate::Digest("overtaken")))
        );
        assert_eq!(b.tick(t0 + Duration::from_secs(61)), vec![(3, Fate::Sent)]);
    }

    #[test]
    fn expires_after_five_minutes() {
        let t0 = Instant::now();
        let mut f = fake(State::Blocked);
        let mut b = Bridge::new(&mut f);
        b.add(interrupt(4, t0));
        assert!(b.tick(t0 + Duration::from_secs(299)).is_empty());
        assert_eq!(
            b.tick(t0 + Duration::from_secs(301)),
            vec![(4, Fate::Digest("expired"))]
        );
    }

    fn digest(upto: i64) -> Digest {
        Digest {
            upto,
            built: 0,
            text: format!("digest to {upto}"),
        }
    }

    #[test]
    fn digests_wait_while_it_works_never_go_blocked_and_only_the_newest() {
        let t0 = Instant::now();
        let mut f = fake(State::Working);
        let mut b = Bridge::new(&mut f);
        b.digest(digest(10));
        b.tick(t0);
        assert!(b.digested.is_none(), "working");
        b.agent.state = State::Blocked;
        b.digest(digest(20));
        b.tick(t0);
        assert!(b.digested.is_none(), "blocked");
        b.agent.state = State::Idle;
        b.tick(t0);
        assert_eq!(b.digested, Some(digest(20)));
        b.tick(t0);
        assert!(b.digested.is_none(), "sent once");
        drop(b);
        assert_eq!(f.sent, vec!["digest to 20"]);
    }

    #[test]
    fn an_interrupt_goes_before_a_digest() {
        let t0 = Instant::now();
        let mut f = fake(State::Idle);
        let mut b = Bridge::new(&mut f);
        b.digest(digest(30));
        b.add(interrupt(31, t0));
        assert_eq!(b.tick(t0), vec![(31, Fate::Sent)]);
        assert!(b.digested.is_none());
        // Within the interrupts' gap, a digest still goes.
        b.tick(t0 + Duration::from_secs(2));
        assert_eq!(b.digested, Some(digest(30)));
    }

    #[test]
    fn refused_goes_to_the_digest() {
        let t0 = Instant::now();
        let mut f = fake(State::Idle);
        f.refuse = true;
        let mut b = Bridge::new(&mut f);
        b.add(interrupt(5, t0));
        assert_eq!(b.tick(t0), vec![(5, Fate::Digest("refused"))]);
    }
}
