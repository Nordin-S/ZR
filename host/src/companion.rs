//! Companions (docs/companions-feature, slice 1): the pet's saved state and the event log in one SQLite file,
//! `~/.local/state/zr/companions.db` (never in git), and the desktop events the pet reacts to. The headset runs the
//! pet and sends its state every 5 s and on change (COMPANION_EVENT); the host keeps it and sends it back on the next
//! connection (COMPANION), so an app or a host restart continues where it stopped. The newer state wins: the headset
//! keeps its own copy for when the host is away.
//!
//! Desktop events carry the app_id and nothing else of a window or notification: no title, summary or body.
//! Windows and notifications the policy denies never get this far.

use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};

use anyhow::Context;
use rusqlite::{Connection, OptionalExtension, params};
use serde_json::{Value, json};

use crate::windows::{self, Change};
use crate::wl::monotonic_ns;
use crate::{environment, notifications, status, theme};

pub type Shared = Arc<Mutex<Companions>>;

/// The one pet of slice 1; more kinds and pets get rows of their own later.
const PET: i64 = 1;

pub struct Companions {
    /// None when the file can't be opened: the pet still runs on the headset and keeps its own state there.
    db: Option<Connection>,
    /// Each window-list connection's queue of COMPANION messages (JSON).
    subscribers: Vec<Sender<String>>,
    /// When each desktop event went out (host ns), to time the pet's reaction to it (N3).
    sent: HashMap<i64, u64>,
}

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
        Self {
            db,
            subscribers: Vec::new(),
            sent: HashMap::new(),
        }
    }

    fn connect(path: &Path) -> anyhow::Result<Connection> {
        if let Some(dir) = path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let db = Connection::open(path).with_context(|| path.display().to_string())?;
        migrate(&db)?;
        Ok(db)
    }

    /// The saved pet as a COMPANION message (`updated` 0 when none is saved, so the headset knows it has heard
    /// from the host before it keeps its own), and every message after it.
    pub fn subscribe(&mut self) -> (String, Receiver<String>) {
        let (tx, rx) = mpsc::channel();
        self.subscribers.push(tx);
        let state = self
            .state_message()
            .unwrap_or_else(|| json!({"type": "state", "updated": 0}).to_string());
        (state, rx)
    }

    fn state_message(&self) -> Option<String> {
        let db = self.db.as_ref()?;
        let row = db
            .query_row(
                "SELECT kind, name, state, persona, updated FROM companions WHERE id = ?1",
                [PET],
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
            .inspect_err(|e| println!("companions: can't read the pet: {e}"))
            .ok()??;
        let (kind, name, state, persona, updated) = row;
        Some(
            json!({
                "type": "state",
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

    /// A desktop event: logged, then sent to the headset with when it went out.
    pub fn desktop(&mut self, kind: &str, body: Value) {
        let sent_ns = monotonic_ns();
        let mut body = body;
        body["sent_ns"] = json!(sent_ns);
        let id = self.log("desktop", kind, &body).unwrap_or(0);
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
    }

    fn log(&self, source: &str, kind: &str, body: &Value) -> Option<i64> {
        let db = self.db.as_ref()?;
        db.execute(
            "INSERT INTO events (at, source, kind, body) VALUES (?1, ?2, ?3, ?4)",
            params![unix_ms(), source, kind, body.to_string()],
        )
        .inspect_err(|e| println!("companions: event not logged: {e}"))
        .ok()?;
        Some(db.last_insert_rowid())
    }

    /// COMPANION_EVENT from the headset: its state (kept when newer than ours), or a behaviour change, a reaction or
    /// something it perceived (logged; one that answers a desktop event is that event's outcome, with how long it
    /// took).
    pub fn headset(&mut self, json: &str) -> anyhow::Result<()> {
        let m: Value = serde_json::from_str(json).context("COMPANION_EVENT isn't JSON")?;
        let kind = m["type"]
            .as_str()
            .context("COMPANION_EVENT without a type")?;
        if kind == "state" {
            return self.save(&m);
        }
        self.log("headset", kind, &m);
        if let Some(event) = m["event"].as_i64().filter(|&e| e > 0) {
            self.react(event, &m);
        }
        Ok(())
    }

    fn save(&self, m: &Value) -> anyhow::Result<()> {
        let Some(db) = &self.db else {
            return Ok(());
        };
        let updated = m["updated"].as_i64().context("state without updated")?;
        let kind = m["kind"].as_str().context("state without kind")?;
        let name = m["name"].as_str().unwrap_or_default();
        // The persona is Claude's to set (slice 3), so the headset's state leaves it as it is.
        db.execute(
            "INSERT INTO companions (id, kind, name, state, persona, updated) VALUES (?1, ?2, ?3, ?4, '{}', ?5)
             ON CONFLICT(id) DO UPDATE SET kind = ?2, name = ?3, state = ?4, updated = ?5 WHERE ?5 >= updated",
            params![PET, kind, name, m["state"].to_string(), updated],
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

fn migrate(db: &Connection) -> rusqlite::Result<()> {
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
            desk.windows.insert(w.id);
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
    windows: HashSet<u32>,
    /// The newest notification id seen; None until the first state.
    notified: Option<i64>,
    playing: Option<String>,
    theme: Option<String>,
    environment: Option<String>,
}

impl Desktop {
    fn window(&mut self, c: &Change) -> Vec<(&'static str, Value)> {
        match c {
            Change::Open(w) if self.windows.insert(w.id) => {
                vec![(
                    "window_opened",
                    json!({"app_id": w.app_id, "window": w.id, "shown": w.shown}),
                )]
            }
            Change::Closed(id) if self.windows.remove(id) => {
                vec![("window_closed", json!({"window": id}))]
            }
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
        let none: Value = serde_json::from_str(&c.subscribe().0).unwrap();
        assert_eq!(none["updated"], 0);
        c.headset(&state(200, 0.5)).unwrap();
        c.headset(&state(100, 0.9)).unwrap();
        let m: Value = serde_json::from_str(&c.subscribe().0).unwrap();
        assert_eq!(m["state"]["energy"], 0.5);
        assert_eq!(m["updated"], 200);
        assert_eq!(m["persona"], json!({}));
        c.headset(&state(300, 0.25)).unwrap();
        let m: Value = serde_json::from_str(&c.subscribe().0).unwrap();
        assert_eq!(m["state"]["energy"], 0.25);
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
