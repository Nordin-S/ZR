//! Claude in the loop (companions spec, slice 3): the Claude Code session `iris`, in herdr (ARCHITECTURE decisions,
//! Companion's Claude). Its state is read every 2 s and published as the `claude` status module, the orb's presence;
//! events the router sends to `claude` interrupt it, one line each, at most one a minute and only while it is idle or
//! done. Never while it works (the interrupt waits) and never while it is blocked: a permission prompt is the user's.
//! An interrupt not sent within 5 minutes, or overtaken by a newer one, is left to the next digest.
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

/// The session's name in herdr: Claude's choice (the user's call, 2026-11-10).
pub const AGENT: &str = "iris";
pub const MODULE: &str = "claude";
const POLL: Duration = Duration::from_secs(2);
const GAP: Duration = Duration::from_secs(60);
const EXPIRES: Duration = Duration::from_secs(300);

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

pub struct Herdr;

impl Agent for Herdr {
    fn state(&mut self) -> State {
        let Ok(out) = Command::new("herdr").args(["agent", "get", AGENT]).output() else {
            return State::Absent;
        };
        let reply: Value = serde_json::from_slice(&out.stdout).unwrap_or(Value::Null);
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
}

/// What became of an interrupt, noted on its event in the log for the digest to pick up.
#[derive(Debug, PartialEq)]
pub enum Fate {
    Sent,
    /// Left to the digest: overtaken by a newer one, expired, or refused by herdr.
    Digest(&'static str),
}

/// The bridge's state, apart from its thread and clocks, so it can be tested.
pub struct Bridge<A: Agent> {
    agent: A,
    pub state: State,
    pending: Option<Interrupt>,
    last_sent: Option<Instant>,
}

impl<A: Agent> Bridge<A> {
    pub fn new(agent: A) -> Self {
        Bridge {
            agent,
            state: State::Absent,
            pending: None,
            last_sent: None,
        }
    }

    /// A new interrupt waits to be sent; one already waiting is overtaken and left to the digest.
    pub fn add(&mut self, i: Interrupt) -> Option<(i64, Fate)> {
        self.pending
            .replace(i)
            .map(|old| (old.event, Fate::Digest("overtaken")))
    }

    /// Reads the agent's state and sends what waits if it may go now. The fates of interrupts settled this time.
    pub fn tick(&mut self, now: Instant) -> Vec<(i64, Fate)> {
        self.state = self.agent.state();
        let mut settled = Vec::new();
        let Some(p) = &self.pending else {
            return settled;
        };
        if now.duration_since(p.at) > EXPIRES {
            let p = self.pending.take().unwrap();
            settled.push((p.event, Fate::Digest("expired")));
            return settled;
        }
        let gap_ok = self.last_sent.is_none_or(|t| now.duration_since(t) >= GAP);
        if !self.state.ready() || !gap_ok {
            return settled;
        }
        let p = self.pending.take().unwrap();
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
pub fn start(companions: companion::Shared, status: status::Shared) -> Sender<Interrupt> {
    let (tx, rx) = mpsc::channel::<Interrupt>();
    std::thread::spawn(move || run(Bridge::new(Herdr), rx, companions, status));
    tx
}

fn run(
    mut bridge: Bridge<Herdr>,
    rx: Receiver<Interrupt>,
    companions: companion::Shared,
    status: status::Shared,
) {
    let mut was = None;
    let mut next = Instant::now();
    loop {
        // An interrupt is tried as it comes (C1: within 2 s of the event), not at the next poll.
        match rx.recv_timeout(next.saturating_duration_since(Instant::now())) {
            Ok(i) => {
                if let Some((event, fate)) = bridge.add(i) {
                    settle(&companions, event, fate);
                }
            }
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => return,
        }
        let now = Instant::now();
        for (event, fate) in bridge.tick(now) {
            settle(&companions, event, fate);
        }
        next = now + POLL;
        if was != Some(bridge.state) {
            println!("claude: {AGENT} {}", bridge.state.name());
            status
                .lock()
                .unwrap()
                .set(MODULE, bridge.state.name().to_string());
            was = Some(bridge.state);
        }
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
    companions.lock().unwrap().note(event, note);
}

#[cfg(test)]
mod tests {
    use super::*;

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
