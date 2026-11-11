//! Memory (companions spec, Memory; ROADMAP P9 slice 4): what Claude and the user know of each other, kept as
//! evidence. Episodes (what happened, a few sentences each) are the source of truth; claims (subject, predicate,
//! object, in a scope) are beliefs that point to the episodes behind them, with how sure and how fresh they are;
//! commitments, appraisals and a rolling summary sit beside them. Claude writes it, reads it and, when the user asks,
//! removes from it, through zr-mcp. It lives in companions.db, on a connection of its own, so a recall waiting on
//! Ollama never holds up the pet or the router.
//!
//! Reconciling is code, not judgement, so it can be tested (M2): Claude says what it saw and how (stated, observed,
//! inferred) and names a claim it contradicts when the store can't see it; the rules below decide what that does to
//! what is already believed.

use anyhow::{Context, bail, ensure};
use rusqlite::{Connection, OptionalExtension, params};
use serde::Deserialize;
use std::collections::BTreeMap;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use serde_json::{Value, json};

mod vault;

/// Migration 3 (companion.rs runs it). Ids are never reused: a forgotten claim's id, still named in an old
/// transcript or summary, mustn't come to mean another. `contradicts` links a claim to the one it is in dispute with, so a statement
/// that later settles the dispute knows what it settles. FTS5 tables are keyed by the row's id.
pub const SCHEMA: &str = "
    CREATE TABLE episodes (
        id INTEGER PRIMARY KEY AUTOINCREMENT, session TEXT NOT NULL, at INTEGER NOT NULL, summary TEXT NOT NULL,
        salience REAL NOT NULL, user_state TEXT, tags TEXT NOT NULL, draft INTEGER NOT NULL DEFAULT 0,
        embedding BLOB);
    CREATE TABLE claims (
        id INTEGER PRIMARY KEY AUTOINCREMENT, subject TEXT NOT NULL, predicate TEXT NOT NULL, object TEXT NOT NULL,
        polarity INTEGER NOT NULL, intensity REAL, scope TEXT NOT NULL, source TEXT NOT NULL,
        confidence REAL NOT NULL, half_life_days REAL NOT NULL, first_seen INTEGER NOT NULL,
        last_confirmed INTEGER NOT NULL, status TEXT NOT NULL, supersedes INTEGER, contradicts INTEGER,
        sensitivity TEXT NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, embedding BLOB);
    CREATE INDEX claims_belief ON claims (subject, predicate);
    CREATE TABLE claim_evidence (
        claim INTEGER NOT NULL, episode INTEGER NOT NULL, PRIMARY KEY (claim, episode)) WITHOUT ROWID;
    CREATE INDEX claim_evidence_episode ON claim_evidence (episode);
    CREATE TABLE commitments (
        id INTEGER PRIMARY KEY AUTOINCREMENT, who TEXT NOT NULL, what TEXT NOT NULL, made_at INTEGER NOT NULL, due INTEGER,
        status TEXT NOT NULL, evidence INTEGER);
    CREATE TABLE appraisals (
        id INTEGER PRIMARY KEY AUTOINCREMENT, dimension TEXT NOT NULL, at INTEGER NOT NULL, value REAL NOT NULL,
        reasons TEXT NOT NULL);
    CREATE TABLE summaries (period TEXT PRIMARY KEY, text TEXT NOT NULL, at INTEGER NOT NULL);
    CREATE VIRTUAL TABLE episodes_fts USING fts5(summary, tags);
    CREATE VIRTUAL TABLE claims_fts USING fts5(text);
";

const DAY_MS: f64 = 86_400_000.0;
/// What one more independent sighting adds: a third of the doubt left.
const REINFORCE: f64 = 0.3;
/// Sessions an observed or inferred claim needs evidence from before it is believed rather than a hypothesis.
const PROMOTE_SESSIONS: i64 = 3;
/// The statuses of a claim still believed, or still in question.
const LIVE: &str = "status IN ('active', 'hypothesis', 'disputed')";
pub const DIMENSIONS: [&str; 5] = [
    "trust",
    "rapport",
    "predictability",
    "friction",
    "engagement",
];
pub const PERIODS: [&str; 4] = ["now", "week", "month", "milestones"];
/// The rolling summary is loaded every session: each part stays short.
const SUMMARY_MOST: usize = 1200;

/// How a claim is known, weakest first: an inference never overwrites what the user said.
#[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Debug, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Source {
    Inferred,
    Observed,
    Stated,
}

impl Source {
    pub fn name(self) -> &'static str {
        match self {
            Source::Inferred => "inferred",
            Source::Observed => "observed",
            Source::Stated => "stated",
        }
    }

    fn parse(s: &str) -> Source {
        match s {
            "stated" => Source::Stated,
            "observed" => Source::Observed,
            _ => Source::Inferred,
        }
    }

    fn initial(self) -> f64 {
        match self {
            Source::Stated => 0.95,
            Source::Observed => 0.6,
            Source::Inferred => 0.4,
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Debug, Default, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Sensitivity {
    #[default]
    Normal,
    Personal,
    Sensitive,
}

impl Sensitivity {
    pub fn name(self) -> &'static str {
        match self {
            Sensitivity::Normal => "normal",
            Sensitivity::Personal => "personal",
            Sensitivity::Sensitive => "sensitive",
        }
    }

    fn parse(s: &str) -> Sensitivity {
        match s {
            "sensitive" => Sensitivity::Sensitive,
            "personal" => Sensitivity::Personal,
            _ => Sensitivity::Normal,
        }
    }
}

/// What kind of belief a predicate makes: how long it lasts unconfirmed, and where the compact model puts it.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Class {
    Identity,
    Value,
    Preference,
    Tendency,
    Goal,
    Boundary,
    Other,
}

impl Class {
    pub fn of(predicate: &str) -> Class {
        match predicate {
            "is" | "is_a" | "named" | "called" | "works_as" | "works_at" | "works_on"
            | "lives_in" | "from" | "speaks" | "has" | "owns" | "born" => Class::Identity,
            "values" | "cares_about" | "tension" => Class::Value,
            "prefers" | "likes" | "dislikes" | "avoids" | "enjoys" | "uses" => Class::Preference,
            "tends_to" | "usually" | "often" => Class::Tendency,
            "goal" | "wants" | "plans" | "working_on" | "aims_to" | "learning" => Class::Goal,
            "boundary" | "never" | "must_not" => Class::Boundary,
            _ => Class::Other,
        }
    }

    /// The spec's "identity years, preferences months, current goals weeks".
    fn half_life_days(self) -> f64 {
        match self {
            Class::Identity => 3650.0,
            Class::Value | Class::Boundary => 730.0,
            Class::Preference | Class::Tendency => 180.0,
            Class::Goal => 30.0,
            Class::Other => 90.0,
        }
    }
}

/// Confidence now: halved every half-life since it was last confirmed. Pinned claims ("remember this") keep theirs.
pub fn decayed(
    confidence: f64,
    last_confirmed: i64,
    half_life_days: f64,
    pinned: bool,
    now: i64,
) -> f64 {
    if pinned {
        return confidence;
    }
    let days = ((now - last_confirmed).max(0)) as f64 / DAY_MS;
    confidence * 0.5f64.powf(days / half_life_days.max(1e-3))
}

#[derive(Deserialize, Clone, Debug, Default)]
pub struct EpisodeIn {
    pub summary: String,
    #[serde(default = "half")]
    pub salience: f64,
    #[serde(default)]
    pub tags: Vec<String>,
    /// The user's apparent state then (valence, energy, a note): of the moment, never a trait by itself.
    #[serde(default)]
    pub user_state: Option<serde_json::Value>,
}

fn half() -> f64 {
    0.5
}

fn one() -> i64 {
    1
}

#[derive(Deserialize, Clone, Debug)]
pub struct ClaimIn {
    pub subject: String,
    pub predicate: String,
    pub object: String,
    #[serde(default = "one")]
    pub polarity: i64,
    #[serde(default)]
    pub intensity: Option<f64>,
    #[serde(default)]
    pub scope: Option<String>,
    pub source: Source,
    #[serde(default)]
    pub sensitivity: Sensitivity,
    #[serde(default)]
    pub pinned: bool,
    /// A claim this one contradicts that the store can't tell by itself (another object of the same predicate).
    #[serde(default)]
    pub contradicts: Option<i64>,
    #[serde(default)]
    pub half_life_days: Option<f64>,
    /// Episode ids. `remember` adds the episode it writes with the claim.
    #[serde(default)]
    pub evidence: Vec<i64>,
}

/// What writing a claim did.
#[derive(Debug, Clone, PartialEq)]
pub struct Outcome {
    pub id: i64,
    /// `new`; `known` (no new evidence, nothing changed); `reinforced`; `split` (the opposite holds in another
    /// scope); `supersedes`; `disputed` (both now in question); `outweighed` (kept in dispute: what it
    /// contradicts is better known).
    pub became: &'static str,
    /// The claims it reinforced, split from, superseded or disputed.
    pub other: Vec<i64>,
    pub status: String,
    pub confidence: f64,
}

#[derive(Debug, Clone)]
struct Row {
    id: i64,
    scope: String,
    source: Source,
    confidence: f64,
    half_life_days: f64,
    last_confirmed: i64,
    status: String,
    pinned: bool,
    sensitivity: Sensitivity,
    contradicts: Option<i64>,
}

const ROW: &str = "id, scope, source, confidence, half_life_days, last_confirmed, status, pinned, sensitivity, \
                   contradicts";

fn row(r: &rusqlite::Row) -> rusqlite::Result<Row> {
    Ok(Row {
        id: r.get(0)?,
        scope: r.get(1)?,
        source: Source::parse(&r.get::<_, String>(2)?),
        confidence: r.get(3)?,
        half_life_days: r.get(4)?,
        last_confirmed: r.get(5)?,
        status: r.get(6)?,
        pinned: r.get(7)?,
        sensitivity: Sensitivity::parse(&r.get::<_, String>(8)?),
        contradicts: r.get(9)?,
    })
}

/// What `forget` removed.
#[derive(Debug, Default, Clone, PartialEq)]
pub struct Forgotten {
    pub claims: Vec<i64>,
    pub episodes: Vec<i64>,
    pub commitments: Vec<i64>,
    pub appraisals: Vec<i64>,
}

pub enum Forget {
    Claim(i64),
    Episode(i64),
    Commitment(i64),
}

pub type Shared = Arc<Mutex<Memory>>;

/// One `remember`: an episode and what it bears out, in one transaction.
#[derive(Deserialize, Default)]
#[serde(deny_unknown_fields)]
pub struct RememberIn {
    #[serde(default)]
    pub episode: Option<EpisodeIn>,
    #[serde(default)]
    pub claims: Vec<ClaimIn>,
    #[serde(default)]
    pub commitments: Vec<CommitmentIn>,
    #[serde(default)]
    pub settle: Vec<SettleIn>,
    #[serde(default)]
    pub retract: Vec<i64>,
    #[serde(default)]
    pub appraisals: Vec<AppraisalIn>,
    /// The rolling summary's parts to replace (now, week, month, milestones); an empty text removes one.
    #[serde(default)]
    pub summary: BTreeMap<String, String>,
    /// Draft episodes (the small LLM's, of stretches without Claude) kept, with Claude's summary if it gave one.
    #[serde(default)]
    pub accept: Vec<AcceptIn>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct AcceptIn {
    pub episode: i64,
    #[serde(default)]
    pub summary: Option<String>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CommitmentIn {
    pub who: String,
    pub what: String,
    /// A local date, YYYY-MM-DD.
    #[serde(default)]
    pub due: Option<String>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SettleIn {
    pub commitment: i64,
    pub status: String,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct AppraisalIn {
    pub dimension: String,
    pub value: f64,
    /// `c12`, `e3`; none means the episode written with it.
    #[serde(default)]
    pub reasons: Vec<String>,
}

/// How long a write or a recall waits for Ollama to embed: not on any frame's path, and long enough to load the
/// model if it was unloaded.
const EMBED_WAIT: Duration = Duration::from_secs(5);
/// How alike (cosine) a claim must be to one just written to be shown beside it, for Claude to reconcile.
const SIMILAR: f32 = 0.7;

fn unix_ms() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

/// Memory from the file, or none (fail soft: zr-host runs without it, and the tools say so).
pub fn open() -> Option<Shared> {
    let m = Memory::open()
        .inspect_err(|e| println!("memory: not kept: {e:#}"))
        .ok()?;
    let shared = Arc::new(Mutex::new(m));
    // What was written while Ollama was away gets its vectors now.
    let s = shared.clone();
    std::thread::spawn(move || {
        s.lock().unwrap().write_vault();
        if let Err(e) = embed_pending(&s) {
            println!("memory: not embedded: {e:#}");
        }
    });
    Some(shared)
}

/// `forget`, and the vault rewritten without it.
pub fn forget(shared: &Shared, what: Forget) -> anyhow::Result<Forgotten> {
    let mut m = shared.lock().unwrap();
    let gone = m.forget(what)?;
    m.write_vault();
    Ok(gone)
}

/// A stretch without Claude as a draft episode, summarised by the small LLM from its digest (`first`..`last` are
/// its events): for Claude to accept, edit or forget. Never claims: the small LLM doesn't write memory.
pub fn draft(shared: &Shared, first: i64, last: i64, digest: &str) -> anyhow::Result<i64> {
    let answer = crate::ollama::chat(
        crate::small::MODEL,
        DRAFT_PROMPT,
        digest,
        &json!({"type": "object", "properties": {"summary": {"type": "string", "maxLength": 300}},
                "required": ["summary"]}),
        0.2,
        200,
        DRAFT_WAIT,
    )?;
    // After its first line the 0.8b model sometimes goes on to made-up metadata.
    let summary = serde_json::from_str::<Value>(&answer)
        .with_context(|| format!("the small LLM's answer {answer:?}"))?["summary"]
        .as_str()
        .and_then(|s| s.lines().next())
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .context("the small LLM gave no summary")?
        .to_string();
    let episode = EpisodeIn {
        summary,
        salience: 0.3,
        tags: vec!["away".into()],
        user_state: None,
    };
    let m = shared.lock().unwrap();
    let id = m.episode(&format!("draft:{first}-{last}"), unix_ms(), &episode, true)?;
    m.write_vault();
    Ok(id)
}

/// What the small LLM is told. Tried on a real digest, 2026-11-11, with qwen3.5:0.8b: about a second, and a usable
/// draft, though now and then with a clause the digest doesn't hold ("requiring immediate attention"), so drafts are
/// shown with their events for Claude to check.
const DRAFT_PROMPT: &str = "You write one memory of a stretch of time in the user's VR desktop, from a log digest. \
    Two or three short sentences in the past tense: what the user did (apps, windows, music, where they were) and \
    what their pet fox did. Leave out event ids, scores and routes. Say only what the digest says.";
const DRAFT_WAIT: Duration = Duration::from_secs(30);

/// Embed what isn't yet, Ollama called with the lock released.
pub fn embed_pending(shared: &Shared) -> anyhow::Result<()> {
    loop {
        let todo = shared.lock().unwrap().unembedded(32)?;
        if todo.is_empty() {
            return Ok(());
        }
        let texts: Vec<String> = todo
            .iter()
            .map(|t| format!("search_document: {}", t.2))
            .collect();
        let vectors = crate::ollama::embed(&texts, EMBED_WAIT)?;
        let mut m = shared.lock().unwrap();
        for ((kind, id, _), v) in todo.into_iter().zip(vectors) {
            m.set_embedding(kind, id, v)?;
        }
    }
}

/// `recall`: the compact model with no query, else what's remembered about it.
pub fn recall(shared: &Shared, query: Option<&str>, limit: usize) -> anyhow::Result<String> {
    let now = unix_ms();
    let Some(query) = query.map(str::trim).filter(|q| !q.is_empty()) else {
        return shared.lock().unwrap().compact(now);
    };
    let vector = crate::ollama::embed(&[format!("search_query: {query}")], EMBED_WAIT)
        .inspect_err(|e| println!("memory: recall by words only: {e:#}"))
        .ok()
        .map(|mut v| v.remove(0));
    let found = shared
        .lock()
        .unwrap()
        .recall(now, query, vector.as_deref(), limit)?;
    Ok(match vector {
        Some(_) => found,
        None => format!("(by words only: Ollama didn't answer)\n{found}"),
    })
}

/// `remember`, then the new rows embedded and each claim shown with those most like it.
pub fn remember(shared: &Shared, process: &str, write: RememberIn) -> anyhow::Result<Value> {
    let mut answer = shared
        .lock()
        .unwrap()
        .remember(process, unix_ms(), &write)?;
    let embedded = embed_pending(shared);
    let m = shared.lock().unwrap();
    m.write_vault();
    if let Some(claims) = answer["claims"].as_array_mut() {
        for c in claims {
            let id = c["id"]
                .as_str()
                .and_then(|i| i[1..].parse().ok())
                .unwrap_or(0);
            let other: Vec<i64> = c["other"]
                .as_array()
                .map(|o| {
                    o.iter()
                        .filter_map(|i| i.as_str()?[1..].parse().ok())
                        .collect()
                })
                .unwrap_or_default();
            let similar = m.similar(id, &other)?;
            if !similar.is_empty() {
                c["similar"] = json!(similar);
            }
        }
    }
    if let Err(e) = embedded {
        answer["note"] = json!(format!(
            "not embedded yet, so no similar claims ({e:#}); they will be on the next write"
        ));
    }
    Ok(answer)
}

pub struct Memory {
    db: Connection,
    /// Every embedded claim's and episode's vector, kept here: read from the file at each recall, 15k of them
    /// would take longer than M4's 50 ms by themselves.
    claim_vectors: Vec<(i64, Vec<f32>)>,
    episode_vectors: Vec<(i64, Vec<f32>)>,
}

#[derive(Clone, Copy, PartialEq, Eq, Hash, Debug)]
pub enum Kind {
    Claim,
    Episode,
}

impl Memory {
    /// Memory in companions.db, on a connection of its own.
    pub fn open() -> anyhow::Result<Self> {
        Self::load(crate::companion::Companions::file()?)
    }

    pub fn with(db: Connection) -> Self {
        Self {
            db,
            claim_vectors: Vec::new(),
            episode_vectors: Vec::new(),
        }
    }

    fn load(db: Connection) -> anyhow::Result<Self> {
        let mut m = Self::with(db);
        for (table, kind) in [("claims", Kind::Claim), ("episodes", Kind::Episode)] {
            let rows: Vec<(i64, Vec<u8>)> =
                m.db.prepare(&format!(
                    "SELECT id, embedding FROM {table} WHERE embedding IS NOT NULL"
                ))?
                .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
                .collect::<Result<_, _>>()?;
            *m.vectors(kind) = rows.into_iter().map(|(id, b)| (id, unblob(&b))).collect();
        }
        Ok(m)
    }

    fn vectors(&mut self, kind: Kind) -> &mut Vec<(i64, Vec<f32>)> {
        match kind {
            Kind::Claim => &mut self.claim_vectors,
            Kind::Episode => &mut self.episode_vectors,
        }
    }

    /// Claims and episodes not embedded yet (written while Ollama was away, or just now), with the text to embed.
    pub fn unembedded(&self, most: usize) -> anyhow::Result<Vec<(Kind, i64, String)>> {
        let mut out = Vec::new();
        let mut q = self.db.prepare(
            "SELECT id, subject, predicate, object, scope, polarity FROM claims WHERE embedding IS NULL LIMIT ?1",
        )?;
        let claims = q.query_map([most as i64], |r| {
            Ok((
                r.get::<_, i64>(0)?,
                claim_text(
                    &r.get::<_, String>(1)?,
                    &r.get::<_, String>(2)?,
                    &r.get::<_, String>(3)?,
                    &r.get::<_, String>(4)?,
                    r.get(5)?,
                ),
            ))
        })?;
        for c in claims {
            let (id, text) = c?;
            out.push((Kind::Claim, id, text));
        }
        let mut q = self
            .db
            .prepare("SELECT id, summary FROM episodes WHERE embedding IS NULL LIMIT ?1")?;
        for e in q.query_map([(most - out.len().min(most)) as i64], |r| {
            Ok((r.get(0)?, r.get(1)?))
        })? {
            let (id, text) = e?;
            out.push((Kind::Episode, id, text));
        }
        Ok(out)
    }

    pub fn set_embedding(&mut self, kind: Kind, id: i64, v: Vec<f32>) -> anyhow::Result<()> {
        let table = match kind {
            Kind::Claim => "claims",
            Kind::Episode => "episodes",
        };
        let n = self.db.execute(
            &format!("UPDATE {table} SET embedding = ?1 WHERE id = ?2"),
            params![blob(&v), id],
        )?;
        if n == 1 {
            let vs = self.vectors(kind);
            vs.retain(|(i, _)| *i != id);
            vs.push((id, v));
        }
        Ok(())
    }

    pub fn episode(
        &self,
        session: &str,
        now: i64,
        e: &EpisodeIn,
        draft: bool,
    ) -> anyhow::Result<i64> {
        let summary = e.summary.trim();
        ensure!(!summary.is_empty(), "an episode needs a summary");
        ensure!((0.0..=1.0).contains(&e.salience), "salience is 0..1");
        let tags = serde_json::to_string(&e.tags)?;
        self.db.execute(
            "INSERT INTO episodes (session, at, summary, salience, user_state, tags, draft)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
            params![
                session,
                now,
                summary,
                e.salience,
                e.user_state.as_ref().map(|s| s.to_string()),
                tags,
                draft
            ],
        )?;
        let id = self.db.last_insert_rowid();
        self.db.execute(
            "INSERT INTO episodes_fts (rowid, summary, tags) VALUES (?1, ?2, ?3)",
            params![id, summary, e.tags.join(" ")],
        )?;
        Ok(id)
    }

    /// Write a claim, reconciled against what is already believed (the module's rules), in one transaction.
    #[cfg(test)]
    pub fn claim(&self, now: i64, c: &ClaimIn) -> anyhow::Result<Outcome> {
        let tx = self.db.unchecked_transaction()?;
        let out = claim(&tx, now, c)?;
        tx.commit()?;
        Ok(out)
    }

    pub fn retract(&self, id: i64) -> anyhow::Result<()> {
        let n = self.db.execute(
            &format!("UPDATE claims SET status = 'retracted' WHERE id = ?1 AND {LIVE}"),
            [id],
        )?;
        ensure!(n == 1, "no claim {id} still believed");
        Ok(())
    }

    pub fn commit(
        &self,
        now: i64,
        who: &str,
        what: &str,
        due: Option<i64>,
        evidence: Option<i64>,
    ) -> anyhow::Result<i64> {
        let (who, what) = (who.trim().to_lowercase(), what.trim());
        ensure!(
            !who.is_empty() && !what.is_empty(),
            "a commitment needs who and what"
        );
        if let Some(e) = evidence {
            episode_exists(&self.db, e)?;
        }
        self.db.execute(
            "INSERT INTO commitments (who, what, made_at, due, status, evidence) VALUES (?1, ?2, ?3, ?4, 'open', ?5)",
            params![who, what, now, due, evidence],
        )?;
        Ok(self.db.last_insert_rowid())
    }

    pub fn settle(&self, id: i64, status: &str) -> anyhow::Result<()> {
        ensure!(
            matches!(status, "kept" | "dropped" | "open"),
            "a commitment is open, kept or dropped"
        );
        let n = self.db.execute(
            "UPDATE commitments SET status = ?1 WHERE id = ?2",
            params![status, id],
        )?;
        ensure!(n == 1, "no commitment {id}");
        Ok(())
    }

    /// An appraisal always points to its reasons: claims (`c12`) and episodes (`e3`) that exist.
    pub fn appraise(
        &self,
        now: i64,
        dimension: &str,
        value: f64,
        reasons: &[String],
    ) -> anyhow::Result<i64> {
        ensure!(
            DIMENSIONS.contains(&dimension),
            "dimension {dimension:?}: one of {DIMENSIONS:?}"
        );
        ensure!((-1.0..=1.0).contains(&value), "an appraisal is -1..1");
        ensure!(
            !reasons.is_empty(),
            "an appraisal needs its reasons: claim (c12) or episode (e3) ids"
        );
        for r in reasons {
            let (table, id) =
                reason(r).with_context(|| format!("reason {r:?}: c<claim id> or e<episode id>"))?;
            let n: i64 = self.db.query_row(
                &format!("SELECT count(*) FROM {table} WHERE id = ?1"),
                [id],
                |r| r.get(0),
            )?;
            ensure!(n == 1, "no {r}");
        }
        self.db.execute(
            "INSERT INTO appraisals (dimension, at, value, reasons) VALUES (?1, ?2, ?3, ?4)",
            params![dimension, now, value, serde_json::to_string(reasons)?],
        )?;
        Ok(self.db.last_insert_rowid())
    }

    pub fn summarise(&self, now: i64, period: &str, text: &str) -> anyhow::Result<()> {
        ensure!(
            PERIODS.contains(&period),
            "period {period:?}: one of {PERIODS:?}"
        );
        let text = text.trim();
        ensure!(
            text.chars().count() <= SUMMARY_MOST,
            "a summary is at most {SUMMARY_MOST} characters"
        );
        if text.is_empty() {
            self.db
                .execute("DELETE FROM summaries WHERE period = ?1", [period])?;
        } else {
            self.db.execute(
                "INSERT OR REPLACE INTO summaries (period, text, at) VALUES (?1, ?2, ?3)",
                params![period, text, now],
            )?;
        }
        Ok(())
    }

    /// One `remember`, all or nothing. The session an episode belongs to is the day and the zr-mcp process (one
    /// per Claude Code session): "independent" sightings for promotion are on different days or in different
    /// sessions.
    pub fn remember(&mut self, process: &str, now: i64, w: &RememberIn) -> anyhow::Result<Value> {
        let tx = self.db.unchecked_transaction()?;
        let today: String = self.db.query_row(
            "SELECT date(?1 / 1000, 'unixepoch', 'localtime')",
            [now],
            |r| r.get(0),
        )?;
        let session = format!("{today}/{process}");
        let episode = match &w.episode {
            Some(e) => Some(self.episode(&session, now, e, false)?),
            None => None,
        };
        let mut answer = json!({});
        if let Some(e) = episode {
            answer["episode"] = json!(format!("e{e}"));
        }
        let mut claims = Vec::new();
        for c in &w.claims {
            let mut c = c.clone();
            c.evidence.extend(episode);
            let out = claim(&self.db, now, &c).with_context(|| {
                format!("claim {:?} {:?} {:?}", c.subject, c.predicate, c.object)
            })?;
            claims.push(json!({
                "id": format!("c{}", out.id),
                "became": out.became,
                "other": out.other.iter().map(|o| format!("c{o}")).collect::<Vec<_>>(),
                "status": out.status,
                "confidence": (out.confidence * 100.0).round() / 100.0,
            }));
        }
        if !claims.is_empty() {
            answer["claims"] = json!(claims);
        }
        let mut made = Vec::new();
        for k in &w.commitments {
            let due = match &k.due {
                Some(d) => Some(
                    self.db
                        .query_row("SELECT unixepoch(?1, 'utc') * 1000", [d], |r| {
                            r.get::<_, Option<i64>>(0)
                        })?
                        .with_context(|| format!("due {d:?}: YYYY-MM-DD"))?,
                ),
                None => None,
            };
            made.push(format!(
                "k{}",
                self.commit(now, &k.who, &k.what, due, episode)?
            ));
        }
        if !made.is_empty() {
            answer["commitments"] = json!(made);
        }
        for s in &w.settle {
            self.settle(s.commitment, &s.status)?;
        }
        for &r in &w.retract {
            self.retract(r)?;
        }
        for a in &w.appraisals {
            let reasons = if a.reasons.is_empty() {
                episode.map(|e| vec![format!("e{e}")]).unwrap_or_default()
            } else {
                a.reasons.clone()
            };
            self.appraise(now, &a.dimension, a.value, &reasons)?;
        }
        for (period, text) in &w.summary {
            self.summarise(now, period, text)?;
        }
        let mut rewritten = Vec::new();
        for a in &w.accept {
            if self.accept(a.episode, a.summary.as_deref())? {
                rewritten.push(a.episode);
            }
        }
        tx.commit()?;
        self.episode_vectors.retain(|(i, _)| !rewritten.contains(i));
        answer["ok"] = json!(true);
        Ok(answer)
    }

    /// A draft episode made Claude's own, its summary replaced when given (and embedded again).
    /// Whether the summary changed, so its vector must go.
    fn accept(&self, id: i64, summary: Option<&str>) -> anyhow::Result<bool> {
        ensure!(
            self.db.execute(
                "UPDATE episodes SET draft = 0 WHERE id = ?1 AND draft = 1",
                [id]
            )? == 1,
            "no draft episode {id}"
        );
        if let Some(summary) = summary.map(str::trim).filter(|s| !s.is_empty()) {
            self.db.execute(
                "UPDATE episodes SET summary = ?1, embedding = NULL WHERE id = ?2",
                params![summary, id],
            )?;
            self.db.execute(
                "UPDATE episodes_fts SET summary = ?1 WHERE rowid = ?2",
                params![summary, id],
            )?;
            return Ok(true);
        }
        Ok(false)
    }

    /// Claims still believed or in question most like claim `id`, but for `except`, with how alike they are.
    pub fn similar(&self, id: i64, except: &[i64]) -> anyhow::Result<Vec<String>> {
        let Some((_, v)) = self.claim_vectors.iter().find(|(i, _)| *i == id) else {
            return Ok(Vec::new());
        };
        let mut near: Vec<(f32, i64)> = self
            .claim_vectors
            .iter()
            .filter(|(i, _)| *i != id && !except.contains(i))
            .map(|(i, w)| (v.iter().zip(w).map(|(a, b)| a * b).sum(), *i))
            .filter(|(s, _)| *s >= SIMILAR)
            .collect();
        near.sort_by(|a, b| b.0.total_cmp(&a.0));
        near.truncate(3);
        if near.is_empty() {
            return Ok(Vec::new());
        }
        let ids: Vec<String> = near.iter().map(|n| n.1.to_string()).collect();
        let claims = self.claims(
            unix_ms(),
            &format!("id IN ({}) AND {LIVE}", ids.join(",")),
            &[],
        )?;
        Ok(near
            .iter()
            .filter_map(|(s, i)| {
                Some(format!(
                    "{:.2} {}",
                    s,
                    claims.iter().find(|c| c.id == *i)?.line()
                ))
            })
            .collect())
    }

    /// Remove what the user wants forgotten, and what existed only because of it: a claim takes the earlier versions
    /// it superseded and its evidence that nothing else uses; an episode takes the claims and commitments that had no
    /// other evidence; appraisals left with no reasons go.
    pub fn forget(&mut self, what: Forget) -> anyhow::Result<Forgotten> {
        let tx = self.db.unchecked_transaction()?;
        let out = forget_rows(&tx, what)?;
        tx.commit()?;
        self.claim_vectors
            .retain(|(id, _)| !out.claims.contains(id));
        self.episode_vectors
            .retain(|(id, _)| !out.episodes.contains(id));
        Ok(out)
    }

    /// The compact model Claude loads at a session's start: who the user is to Claude and Claude to them, at most
    /// `COMPACT_CHARS`. Only claims believed (active) at 0.2 or more and not sensitive; hypotheses and disputes under
    /// open questions; each claim with its id, confidence, source and evidence.
    pub fn compact(&self, now: i64) -> anyhow::Result<String> {
        let claims = self.claims(now, &format!("{LIVE} AND sensitivity != 'sensitive'"), &[])?;
        let mut out = Budget::new(COMPACT_CHARS);
        let date: String = self.db.query_row(
            "SELECT date(?1 / 1000, 'unixepoch', 'localtime')",
            [now],
            |r| r.get(0),
        )?;
        out.line(&format!(
            "# Memory, {date}\n(c = claim, e = episode; [confidence, source]; `recall <topic>` for more, `forget <id>` \
             when the user asks)"
        ));

        let summaries: Vec<(String, String)> = self
            .db
            .prepare(
                "SELECT period, text FROM summaries ORDER BY CASE period WHEN 'now' THEN 0 WHEN 'week' THEN 1 \
                 WHEN 'month' THEN 2 ELSE 3 END",
            )?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
            .collect::<Result<_, _>>()?;
        if !summaries.is_empty() {
            out.section("Lately");
            for (period, text) in summaries {
                out.line(&format!("{period}: {text}"));
            }
        }

        let commitments: Vec<(i64, String, String, Option<String>)> = self
            .db
            .prepare(
                "SELECT id, who, what, date(due / 1000, 'unixepoch', 'localtime') FROM commitments
                 WHERE status = 'open' ORDER BY coalesce(due, made_at)",
            )?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)))?
            .collect::<Result<_, _>>()?;
        if !commitments.is_empty() {
            out.section("Open commitments");
            for (id, who, what, due) in commitments.iter().take(SECTION_MOST) {
                let due = due
                    .as_ref()
                    .map(|d| format!(" (by {d})"))
                    .unwrap_or_default();
                out.line(&format!("k{id} {who}: {what}{due}"));
            }
            out.more(commitments.len().saturating_sub(SECTION_MOST));
        }

        let drafts: Vec<(i64, String, String)> = self
            .db
            .prepare(
                "SELECT id, date(at / 1000, 'unixepoch', 'localtime') || ', events ' || substr(session, 7), summary
                 FROM episodes WHERE draft = 1 ORDER BY id",
            )?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?
            .collect::<Result<_, _>>()?;
        if !drafts.is_empty() {
            out.section("Drafts of while I was away (accept, edit or forget)");
            for (id, date, summary) in drafts.iter().take(SECTION_MOST) {
                out.line(&format!("e{id} ({date}): {summary}"));
            }
            out.more(drafts.len().saturating_sub(SECTION_MOST));
        }

        let dispositions = self.dispositions()?;
        if !dispositions.is_empty() {
            out.section("How I work with the user (style, never effort or honesty)");
            for d in dispositions {
                out.line(&d);
            }
        }

        let believed: Vec<&Claim> = claims
            .iter()
            .filter(|c| c.status == "active" && c.confidence >= LOADED_LEAST)
            .collect();
        let user: Vec<&Claim> = believed
            .iter()
            .copied()
            .filter(|c| c.subject == "user")
            .collect();
        for (class, title) in [
            (Class::Identity, "The user: who they are"),
            (Class::Value, "The user: values and tensions"),
            (Class::Preference, "The user: preferences"),
            (Class::Tendency, "The user: tendencies"),
            (Class::Goal, "The user: goals"),
            (Class::Boundary, "The user: boundaries"),
            (Class::Other, "The user: other"),
        ] {
            out.claims(
                title,
                user.iter()
                    .copied()
                    .filter(|c| Class::of(&c.predicate) == class),
            );
        }
        out.claims("Us", believed.iter().copied().filter(|c| c.subject == "us"));
        out.claims(
            "Claude",
            believed.iter().copied().filter(|c| c.subject == "claude"),
        );
        let mut others: Vec<&str> = believed
            .iter()
            .map(|c| c.subject.as_str())
            .filter(|s| !matches!(*s, "user" | "us" | "claude"))
            .collect();
        others.sort();
        others.dedup();
        for subject in others {
            out.claims(
                subject,
                believed.iter().copied().filter(|c| c.subject == subject),
            );
        }
        out.claims(
            "Open questions (ask, don't assume)",
            claims
                .iter()
                .filter(|c| c.status != "active" && c.confidence >= LOADED_LEAST),
        );
        Ok(out.done())
    }

    /// Claims matching `filter`, with their confidence decayed to `now`, surest first (pinned before all).
    fn claims(
        &self,
        now: i64,
        filter: &str,
        args: &[&dyn rusqlite::ToSql],
    ) -> anyhow::Result<Vec<Claim>> {
        let mut claims: Vec<Claim> = self
            .db
            .prepare(&format!(
                "SELECT id, subject, predicate, object, scope, polarity, source, confidence, half_life_days,
                     last_confirmed, status, pinned, intensity,
                     (SELECT group_concat(episode) FROM (SELECT episode FROM claim_evidence WHERE claim = id
                      ORDER BY episode DESC)),
                     sensitivity
                 FROM claims WHERE {filter}"
            ))?
            .query_map(args, |r| {
                let pinned: bool = r.get(11)?;
                Ok(Claim {
                    id: r.get(0)?,
                    subject: r.get(1)?,
                    predicate: r.get(2)?,
                    object: r.get(3)?,
                    scope: r.get(4)?,
                    polarity: r.get(5)?,
                    sensitive: r.get::<_, String>(14)? == "sensitive",
                    text: claim_text(
                        &r.get::<_, String>(1)?,
                        &r.get::<_, String>(2)?,
                        &r.get::<_, String>(3)?,
                        &r.get::<_, String>(4)?,
                        r.get(5)?,
                    ),
                    source: r.get(6)?,
                    confidence: decayed(r.get(7)?, r.get(9)?, r.get(8)?, pinned, now),
                    status: r.get(10)?,
                    pinned,
                    weight: r.get::<_, Option<f64>>(12)?.unwrap_or(1.0),
                    evidence: r
                        .get::<_, Option<String>>(13)?
                        .unwrap_or_default()
                        .split(',')
                        .filter_map(|e| e.parse().ok())
                        .collect(),
                })
            })?
            .collect::<Result<_, _>>()?;
        claims.sort_by(|a, b| {
            b.pinned
                .cmp(&a.pinned)
                .then((b.confidence * b.weight).total_cmp(&(a.confidence * a.weight)))
        });
        Ok(claims)
    }

    /// Each appraisal dimension's latest value and how it moved, and the dispositions they map to.
    fn dispositions(&self) -> anyhow::Result<Vec<String>> {
        let mut latest = std::collections::HashMap::new();
        let mut lines = Vec::new();
        for dim in DIMENSIONS {
            let history: Vec<(f64, String)> = self
                .db
                .prepare("SELECT value, reasons FROM appraisals WHERE dimension = ?1 ORDER BY at DESC, id DESC LIMIT ?2")?
                .query_map(params![dim, TREND_OVER as i64], |r| Ok((r.get(0)?, r.get(1)?)))?
                .collect::<Result<_, _>>()?;
            let Some((value, reasons)) = history.first() else {
                continue;
            };
            let trend = value - history.last().map_or(*value, |h| h.0);
            let reasons: Vec<String> = serde_json::from_str(reasons).unwrap_or_default();
            lines.push(format!(
                "{dim} {value:+.1} ({trend:+.1} over the last {}; {})",
                history.len(),
                reasons.join(" ")
            ));
            latest.insert(dim, *value);
        }
        if latest.is_empty() {
            return Ok(lines);
        }
        let get = |d: &str| latest.get(d).copied().unwrap_or(0.0);
        let mut said = Vec::new();
        for (key, value, from) in [
            ("autonomy", get("trust"), "trust"),
            (
                "check-ins",
                (get("friction") - get("predictability")) / 2.0,
                "friction, predictability",
            ),
            ("verbosity", get("friction") / 2.0, "friction"),
            (
                "challenge",
                (get("trust") + get("engagement")) / 2.0,
                "trust, engagement",
            ),
            ("humour", get("rapport"), "rapport"),
        ] {
            // Only what some appraisal bears on: an unappraised dimension isn't a neutral one.
            if from.split(", ").any(|d| latest.contains_key(d)) {
                said.push(format!("{key} {value:+.1} (from {from})"));
            }
        }
        lines.push(format!("dispositions: {}", said.join("; ")));
        Ok(lines)
    }

    /// Claims and episodes about `query`, by meaning (`query_vector`, when Ollama gave one) and by words (FTS5),
    /// merged by reciprocal rank. Sensitive claims come up here, asked for, never in the compact model.
    pub fn recall(
        &self,
        now: i64,
        query: &str,
        query_vector: Option<&[f32]>,
        limit: usize,
    ) -> anyhow::Result<String> {
        let mut score: std::collections::HashMap<(Kind, i64), f64> =
            std::collections::HashMap::new();
        let mut add = |kind: Kind, ranked: Vec<i64>| {
            for (rank, id) in ranked.into_iter().enumerate() {
                *score.entry((kind, id)).or_default() += 1.0 / (RRF_K + rank as f64 + 1.0);
            }
        };
        if let Some(q) = query_vector {
            add(Kind::Claim, nearest(&self.claim_vectors, q, CANDIDATES));
            add(Kind::Episode, nearest(&self.episode_vectors, q, CANDIDATES));
        }
        if let Some(words) = fts_query(query) {
            for (kind, table) in [(Kind::Claim, "claims_fts"), (Kind::Episode, "episodes_fts")] {
                let ids: Vec<i64> = self
                    .db
                    .prepare(&format!(
                        "SELECT rowid FROM {table} WHERE {table} MATCH ?1 ORDER BY bm25({table}) LIMIT ?2"
                    ))?
                    .query_map(params![words, CANDIDATES as i64], |r| r.get(0))?
                    .collect::<Result<_, _>>()?;
                add(kind, ids);
            }
        }
        // Claims before episodes at equal scores (beliefs are what episodes were distilled into), then the older.
        // Only claims still believed or in question; superseded and retracted ones are history.
        let mut ranked: Vec<((Kind, i64), f64)> = score.into_iter().collect();
        ranked.sort_by(|a, b| {
            b.1.total_cmp(&a.1)
                .then((a.0.0 == Kind::Episode).cmp(&(b.0.0 == Kind::Episode)))
                .then(a.0.1.cmp(&b.0.1))
        });
        let ids = |kind: Kind| -> String {
            ranked
                .iter()
                .filter(|r| r.0.0 == kind)
                .map(|r| r.0.1.to_string())
                .collect::<Vec<_>>()
                .join(",")
        };
        let claims = self.claims(
            now,
            &format!("id IN ({}) AND {LIVE}", ids(Kind::Claim)),
            &[],
        )?;
        let episodes: Vec<(i64, String, String, String, bool)> = self
            .db
            .prepare(&format!(
                "SELECT id, date(at / 1000, 'unixepoch', 'localtime'), summary, tags, draft FROM episodes
                 WHERE id IN ({})",
                ids(Kind::Episode)
            ))?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?)))?
            .collect::<Result<_, _>>()?;
        let mut lines = Vec::new();
        for ((kind, id), _) in &ranked {
            if lines.len() == limit {
                break;
            }
            match kind {
                Kind::Claim => {
                    if let Some(c) = claims.iter().find(|c| c.id == *id) {
                        lines.push(c.line());
                    }
                }
                Kind::Episode => {
                    if let Some((id, date, summary, tags, draft)) =
                        episodes.iter().find(|e| e.0 == *id)
                    {
                        let tags: Vec<String> = serde_json::from_str(tags).unwrap_or_default();
                        let draft = if *draft { " (draft)" } else { "" };
                        lines.push(format!(
                            "e{id} {date}{draft} [{}] {summary}",
                            tags.join(", ")
                        ));
                    }
                }
            }
        }
        if lines.is_empty() {
            return Ok(format!("Nothing remembered about {query:?}."));
        }
        Ok(lines.join("\n"))
    }
}

/// The compact model's size: the spec's 2k tokens at ~4 characters a token.
const COMPACT_CHARS: usize = 8000;
/// Lines per section of the compact model, so no one section crowds out the rest.
const SECTION_MOST: usize = 8;
/// Below this a claim leaves the loaded model; it stays in storage and comes up in a recall by topic.
const LOADED_LEAST: f64 = 0.2;
/// Appraisals a trend is read over.
const TREND_OVER: usize = 5;
/// Reciprocal rank fusion's constant, as in its paper.
const RRF_K: f64 = 60.0;
/// How many each of the four rankings contributes.
const CANDIDATES: usize = 50;

struct Claim {
    id: i64,
    subject: String,
    predicate: String,
    object: String,
    scope: String,
    polarity: i64,
    sensitive: bool,
    text: String,
    source: String,
    confidence: f64,
    status: String,
    pinned: bool,
    weight: f64,
    evidence: Vec<i64>,
}

impl Claim {
    fn line(&self) -> String {
        let mut tags = format!("{:.2} {}", self.confidence, self.source);
        if self.pinned {
            tags += ", pinned";
        }
        if self.status != "active" {
            tags += &format!(", {}", self.status);
        }
        let mut evidence: Vec<String> = self
            .evidence
            .iter()
            .take(4)
            .map(|e| format!("e{e}"))
            .collect();
        if self.evidence.len() > 4 {
            evidence.push(format!("+{}", self.evidence.len() - 4));
        }
        format!(
            "c{} [{tags}] {} ({})",
            self.id,
            self.text,
            evidence.join(" ")
        )
    }
}

/// The compact model as it's written, held to its size: what doesn't fit is counted, not cut mid-line.
struct Budget {
    text: String,
    most: usize,
    left_out: usize,
}

impl Budget {
    fn new(most: usize) -> Self {
        Self {
            text: String::new(),
            most,
            left_out: 0,
        }
    }

    fn line(&mut self, line: &str) {
        if self.text.len() + line.len() + 1 > self.most {
            self.left_out += 1;
            return;
        }
        self.text.push_str(line);
        self.text.push('\n');
    }

    fn section(&mut self, title: &str) {
        self.line(&format!("\n## {title}"));
    }

    fn more(&mut self, n: usize) {
        if n > 0 {
            self.line(&format!("(+{n} more)"));
        }
    }

    fn claims<'a>(&mut self, title: &str, claims: impl Iterator<Item = &'a Claim>) {
        let claims: Vec<&Claim> = claims.collect();
        if claims.is_empty() {
            return;
        }
        self.section(title);
        for c in claims.iter().take(SECTION_MOST) {
            self.line(&c.line());
        }
        self.more(claims.len().saturating_sub(SECTION_MOST));
    }

    fn done(mut self) -> String {
        if self.left_out > 0 {
            // Room was kept for this line: it's short, and the budget's last line is never that close.
            self.text += &format!(
                "({} lines left out for size; recall by topic)\n",
                self.left_out
            );
        }
        self.text
    }
}

/// The `n` nearest by cosine (the vectors are unit length), nearest first. Brute force: thousands need no index.
fn nearest(vectors: &[(i64, Vec<f32>)], q: &[f32], n: usize) -> Vec<i64> {
    let mut scored: Vec<(f32, i64)> = vectors
        .iter()
        .filter(|(_, v)| v.len() == q.len())
        .map(|(id, v)| (v.iter().zip(q).map(|(a, b)| a * b).sum(), *id))
        .collect();
    let n = n.min(scored.len());
    if n == 0 {
        return Vec::new();
    }
    scored.select_nth_unstable_by(n - 1, |a, b| b.0.total_cmp(&a.0));
    scored.truncate(n);
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));
    scored.into_iter().map(|(_, id)| id).collect()
}

/// The query's words, each quoted (so FTS5's syntax can't be typed by accident), any of them matching.
fn fts_query(query: &str) -> Option<String> {
    let words: Vec<String> = query
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| w.chars().count() > 1)
        .map(|w| format!("\"{w}\""))
        .collect();
    (!words.is_empty()).then(|| words.join(" OR "))
}

fn blob(v: &[f32]) -> Vec<u8> {
    v.iter().flat_map(|x| x.to_le_bytes()).collect()
}

fn unblob(b: &[u8]) -> Vec<f32> {
    b.chunks_exact(4)
        .map(|c| f32::from_le_bytes([c[0], c[1], c[2], c[3]]))
        .collect()
}

fn episode_exists(db: &Connection, id: i64) -> anyhow::Result<()> {
    let n: i64 = db.query_row("SELECT count(*) FROM episodes WHERE id = ?1", [id], |r| {
        r.get(0)
    })?;
    ensure!(n == 1, "no episode {id}");
    Ok(())
}

fn reason(r: &str) -> Option<(&'static str, i64)> {
    let table = match r.get(..1)? {
        "c" => "claims",
        "e" => "episodes",
        _ => return None,
    };
    Some((table, r[1..].parse().ok()?))
}

fn claim(db: &Connection, now: i64, c: &ClaimIn) -> anyhow::Result<Outcome> {
    let subject = c.subject.trim().to_lowercase();
    let predicate = c.predicate.trim().to_lowercase().replace(' ', "_");
    let object = c.object.trim();
    let scope = c.scope.as_deref().unwrap_or("").trim();
    ensure!(
        !subject.is_empty() && !predicate.is_empty() && !object.is_empty(),
        "a claim needs a subject, predicate and object"
    );
    ensure!(c.polarity == 1 || c.polarity == -1, "polarity is 1 or -1");
    if let Some(i) = c.intensity {
        ensure!((0.0..=1.0).contains(&i), "intensity is 0..1");
    }
    if c.sensitivity == Sensitivity::Sensitive && c.source != Source::Stated {
        bail!("a sensitive claim is kept only when the user states it and marks it so");
    }
    ensure!(
        !c.evidence.is_empty(),
        "a claim needs its evidence: episode ids"
    );
    for &e in &c.evidence {
        episode_exists(db, e)?;
    }

    let belief = "subject = ?1 AND predicate = ?2 AND lower(object) = lower(?3)";
    let same = db
        .query_row(
            &format!("SELECT {ROW} FROM claims WHERE {belief} AND lower(scope) = lower(?4) AND polarity = ?5 AND {LIVE}"),
            params![subject, predicate, object, scope, c.polarity],
            row,
        )
        .optional()?;
    if let Some(same) = same {
        return reinforce(db, now, same, c);
    }

    // What it contradicts: the opposite of the same belief in any scope, and the claim Claude named.
    let mut against: Vec<Row> = db
        .prepare(&format!(
            "SELECT {ROW} FROM claims WHERE {belief} AND polarity = ?4 AND {LIVE}"
        ))?
        .query_map(params![subject, predicate, object, -c.polarity], row)?
        .collect::<Result<_, _>>()?;
    if let Some(id) = c.contradicts {
        let named = db
            .query_row(
                &format!("SELECT {ROW} FROM claims WHERE id = ?1 AND {LIVE}"),
                [id],
                row,
            )
            .optional()?
            .with_context(|| format!("no claim {id} still believed"))?;
        if against.iter().all(|r| r.id != id) {
            against.push(named);
        }
    }

    let mut status = if c.source == Source::Stated {
        "active"
    } else {
        "hypothesis"
    };
    let (mut became, mut other) = ("new", Vec::new());
    let (mut superseded, mut disputed) = (Vec::new(), Vec::new());
    for o in &against {
        other.push(o.id);
        if !o.scope.eq_ignore_ascii_case(scope) {
            // Two scoped truths, not a contradiction.
            if became == "new" {
                became = "split";
            }
        } else if c.source == Source::Stated || c.source > o.source {
            superseded.push(o.id);
            became = "supersedes";
        } else if c.source == o.source {
            disputed.push(o.id);
            status = "disputed";
            became = "disputed";
        } else {
            status = "disputed";
            became = "outweighed";
            disputed.push(o.id);
        }
    }
    let confidence = c.source.initial();
    let half_life = c
        .half_life_days
        .unwrap_or_else(|| Class::of(&predicate).half_life_days());
    ensure!(half_life > 0.0, "a half-life is over 0 days");
    let contradicts = disputed.first().copied();
    db.execute(
        "INSERT INTO claims (subject, predicate, object, polarity, intensity, scope, source, confidence,
             half_life_days, first_seen, last_confirmed, status, supersedes, contradicts, sensitivity, pinned)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?10, ?11, ?12, ?13, ?14, ?15)",
        params![
            subject,
            predicate,
            object,
            c.polarity,
            c.intensity,
            scope,
            c.source.name(),
            confidence,
            half_life,
            now,
            status,
            superseded.first(),
            contradicts,
            c.sensitivity.name(),
            c.pinned
        ],
    )?;
    let id = db.last_insert_rowid();
    db.execute(
        "INSERT INTO claims_fts (rowid, text) VALUES (?1, ?2)",
        params![
            id,
            claim_text(&subject, &predicate, object, scope, c.polarity)
        ],
    )?;
    for &e in &c.evidence {
        db.execute(
            "INSERT OR IGNORE INTO claim_evidence (claim, episode) VALUES (?1, ?2)",
            params![id, e],
        )?;
    }
    for &o in &superseded {
        db.execute("UPDATE claims SET status = 'superseded' WHERE id = ?1", [o])?;
    }
    // An outweighed claim leaves what it contradicts as it was; equals both come into question.
    if became == "disputed" {
        for &o in &disputed {
            db.execute(
                "UPDATE claims SET status = 'disputed', contradicts = coalesce(contradicts, ?1) WHERE id = ?2",
                params![id, o],
            )?;
        }
    }
    let status = promote(db, id)?;
    Ok(Outcome {
        id,
        became,
        other,
        status,
        confidence,
    })
}

/// The text a claim is searched by, as it reads: "user prefers short answers (quick questions)".
pub fn claim_text(
    subject: &str,
    predicate: &str,
    object: &str,
    scope: &str,
    polarity: i64,
) -> String {
    let not = if polarity < 0 { "not " } else { "" };
    let predicate = predicate.replace('_', " ");
    if scope.is_empty() {
        format!("{subject} {not}{predicate} {object}")
    } else {
        format!("{subject} {not}{predicate} {object} ({scope})")
    }
}

/// The same belief seen again. Only new evidence counts: the same episode told twice is one sighting, which keeps a
/// belief from confirming itself.
fn reinforce(db: &Connection, now: i64, same: Row, c: &ClaimIn) -> anyhow::Result<Outcome> {
    let mut fresh = Vec::new();
    for &e in &c.evidence {
        if db.execute(
            "INSERT OR IGNORE INTO claim_evidence (claim, episode) VALUES (?1, ?2)",
            params![same.id, e],
        )? == 1
        {
            fresh.push(e);
        }
    }
    if fresh.is_empty() {
        return Ok(Outcome {
            id: same.id,
            became: "known",
            other: vec![same.id],
            status: same.status,
            confidence: same.confidence,
        });
    }
    let now_c = decayed(
        same.confidence,
        same.last_confirmed,
        same.half_life_days,
        same.pinned,
        now,
    );
    let confidence = (now_c + (1.0 - now_c) * REINFORCE).max(c.source.initial());
    let source = same.source.max(c.source);
    db.execute(
        "UPDATE claims SET confidence = ?1, last_confirmed = ?2, source = ?3, pinned = pinned OR ?4,
             sensitivity = ?5 WHERE id = ?6",
        params![
            confidence,
            now,
            source.name(),
            c.pinned,
            same.sensitivity.max(c.sensitivity).name(),
            same.id
        ],
    )?;
    // The user saying so settles a dispute or a hypothesis: what this was in dispute with is superseded.
    if c.source == Source::Stated && same.status != "active" {
        let partners: Vec<i64> = db
            .prepare(&format!(
                "SELECT id FROM claims WHERE (contradicts = ?1 OR id = ?2) AND id != ?1 AND {LIVE}"
            ))?
            .query_map(params![same.id, same.contradicts], |r| r.get(0))?
            .collect::<Result<_, _>>()?;
        for p in &partners {
            db.execute("UPDATE claims SET status = 'superseded' WHERE id = ?1", [p])?;
        }
        db.execute(
            "UPDATE claims SET status = 'active', contradicts = NULL, supersedes = coalesce(supersedes, ?1)
             WHERE id = ?2",
            params![partners.first(), same.id],
        )?;
    }
    let status = promote(db, same.id)?;
    Ok(Outcome {
        id: same.id,
        became: "reinforced",
        other: vec![same.id],
        status,
        confidence,
    })
}

/// A hypothesis becomes a belief once its evidence comes from enough separate sessions: one session's
/// impression, however often repeated in it, stays a hypothesis.
fn promote(db: &Connection, id: i64) -> anyhow::Result<String> {
    db.execute(
        "UPDATE claims SET status = 'active' WHERE id = ?1 AND status = 'hypothesis' AND ?2 <= (
             SELECT count(DISTINCT e.session) FROM claim_evidence ce JOIN episodes e ON e.id = ce.episode
             WHERE ce.claim = ?1)",
        params![id, PROMOTE_SESSIONS],
    )?;
    Ok(
        db.query_row("SELECT status FROM claims WHERE id = ?1", [id], |r| {
            r.get(0)
        })?,
    )
}

fn forget_rows(db: &Connection, what: Forget) -> anyhow::Result<Forgotten> {
    let mut gone = Forgotten::default();
    let mut claims = Vec::new();
    let mut episodes = Vec::new();
    match what {
        Forget::Claim(id) => {
            // The claim and every earlier version of it.
            let mut next = Some(id);
            while let Some(c) = next {
                let prev: Option<Option<i64>> = db
                    .query_row("SELECT supersedes FROM claims WHERE id = ?1", [c], |r| {
                        r.get(0)
                    })
                    .optional()?;
                let Some(prev) = prev else {
                    ensure!(c != id, "no claim {id}");
                    break;
                };
                if claims.contains(&c) {
                    break;
                }
                claims.push(c);
                next = prev;
            }
        }
        Forget::Episode(id) => {
            episode_exists(db, id)?;
            episodes.push(id);
        }
        Forget::Commitment(id) => {
            ensure!(
                db.execute("DELETE FROM commitments WHERE id = ?1", [id])? == 1,
                "no commitment {id}"
            );
            gone.commitments.push(id);
        }
    }
    while !claims.is_empty() || !episodes.is_empty() {
        for c in std::mem::take(&mut claims) {
            let evidence: Vec<i64> = db
                .prepare("SELECT episode FROM claim_evidence WHERE claim = ?1")?
                .query_map([c], |r| r.get(0))?
                .collect::<Result<_, _>>()?;
            db.execute("DELETE FROM claim_evidence WHERE claim = ?1", [c])?;
            db.execute("DELETE FROM claims WHERE id = ?1", [c])?;
            db.execute("DELETE FROM claims_fts WHERE rowid = ?1", [c])?;
            gone.claims.push(c);
            for e in evidence {
                let used: i64 = db.query_row(
                    "SELECT (SELECT count(*) FROM claim_evidence WHERE episode = ?1)
                          + (SELECT count(*) FROM commitments WHERE evidence = ?1)",
                    [e],
                    |r| r.get(0),
                )?;
                if used == 0 && !episodes.contains(&e) && !gone.episodes.contains(&e) {
                    episodes.push(e);
                }
            }
        }
        for e in std::mem::take(&mut episodes) {
            let derived: Vec<i64> = db
                .prepare("SELECT claim FROM claim_evidence WHERE episode = ?1")?
                .query_map([e], |r| r.get(0))?
                .collect::<Result<_, _>>()?;
            db.execute("DELETE FROM claim_evidence WHERE episode = ?1", [e])?;
            for c in derived {
                let left: i64 = db.query_row(
                    "SELECT count(*) FROM claim_evidence WHERE claim = ?1",
                    [c],
                    |r| r.get(0),
                )?;
                if left == 0 && !claims.contains(&c) {
                    claims.push(c);
                }
            }
            let commitments: Vec<i64> = db
                .prepare("SELECT id FROM commitments WHERE evidence = ?1")?
                .query_map([e], |r| r.get(0))?
                .collect::<Result<_, _>>()?;
            db.execute("DELETE FROM commitments WHERE evidence = ?1", [e])?;
            gone.commitments.extend(commitments);
            db.execute("DELETE FROM episodes WHERE id = ?1", [e])?;
            db.execute("DELETE FROM episodes_fts WHERE rowid = ?1", [e])?;
            gone.episodes.push(e);
        }
    }

    // What pointed at what went: links dropped, a dispute with nothing left to dispute reopened as it would be alone,
    // appraisals that lose their last reason removed.
    for &c in &gone.claims {
        db.execute(
            "UPDATE claims SET supersedes = NULL WHERE supersedes = ?1",
            [c],
        )?;
        let freed: Vec<i64> = db
            .prepare("SELECT id FROM claims WHERE contradicts = ?1")?
            .query_map([c], |r| r.get(0))?
            .collect::<Result<_, _>>()?;
        db.execute(
            "UPDATE claims SET contradicts = NULL WHERE contradicts = ?1",
            [c],
        )?;
        for f in freed {
            db.execute(
                "UPDATE claims SET status = CASE source WHEN 'stated' THEN 'active' ELSE 'hypothesis' END
                 WHERE id = ?1 AND status = 'disputed'
                   AND NOT EXISTS (SELECT 1 FROM claims WHERE contradicts = ?1 AND status = 'disputed')",
                [f],
            )?;
            promote(db, f)?;
        }
    }
    let removed: Vec<String> = gone
        .claims
        .iter()
        .map(|c| format!("c{c}"))
        .chain(gone.episodes.iter().map(|e| format!("e{e}")))
        .collect();
    if !removed.is_empty() {
        let rows: Vec<(i64, String)> = db
            .prepare("SELECT id, reasons FROM appraisals")?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
            .collect::<Result<_, _>>()?;
        for (id, reasons) in rows {
            let reasons: Vec<String> = serde_json::from_str(&reasons).unwrap_or_default();
            let kept: Vec<&String> = reasons.iter().filter(|r| !removed.contains(r)).collect();
            if kept.len() == reasons.len() {
                continue;
            }
            if kept.is_empty() {
                db.execute("DELETE FROM appraisals WHERE id = ?1", [id])?;
                gone.appraisals.push(id);
            } else {
                db.execute(
                    "UPDATE appraisals SET reasons = ?1 WHERE id = ?2",
                    params![serde_json::to_string(&kept)?, id],
                )?;
            }
        }
    }
    Ok(gone)
}

#[cfg(test)]
mod tests {
    use super::*;

    pub(crate) const T0: i64 = 1_800_000_000_000;

    pub(crate) fn store() -> Memory {
        let db = Connection::open_in_memory().unwrap();
        crate::companion::migrate(&db).unwrap();
        Memory::with(db)
    }

    pub(crate) fn ep(m: &Memory, session: &str, summary: &str) -> i64 {
        m.episode(
            session,
            T0,
            &EpisodeIn {
                summary: summary.into(),
                ..Default::default()
            },
            false,
        )
        .unwrap()
    }

    pub(crate) fn c(
        subject: &str,
        predicate: &str,
        object: &str,
        source: Source,
        evidence: &[i64],
    ) -> ClaimIn {
        ClaimIn {
            subject: subject.into(),
            predicate: predicate.into(),
            object: object.into(),
            polarity: 1,
            intensity: None,
            scope: None,
            source,
            sensitivity: Sensitivity::Normal,
            pinned: false,
            contradicts: None,
            half_life_days: None,
            evidence: evidence.to_vec(),
        }
    }

    fn status(m: &Memory, id: i64) -> String {
        m.db.query_row("SELECT status FROM claims WHERE id = ?1", [id], |r| {
            r.get(0)
        })
        .unwrap()
    }

    fn count(m: &Memory, sql: &str) -> i64 {
        m.db.query_row(sql, [], |r| r.get(0)).unwrap()
    }

    #[test]
    fn the_same_belief_from_new_evidence_reinforces_it_and_from_old_changes_nothing() {
        let m = store();
        let (e1, e2) = (ep(&m, "a", "said so"), ep(&m, "b", "said so again"));
        let first = m
            .claim(
                T0,
                &c("User", "prefers", "short answers", Source::Stated, &[e1]),
            )
            .unwrap();
        assert_eq!((first.became, first.status.as_str()), ("new", "active"));
        let again = m
            .claim(
                T0 + 1000,
                &c("user", "prefers", "Short Answers", Source::Stated, &[e1]),
            )
            .unwrap();
        assert_eq!(again.became, "known");
        let later = T0 + 10 * DAY_MS as i64;
        let more = m
            .claim(
                later,
                &c("user", "prefers", "short answers", Source::Observed, &[e2]),
            )
            .unwrap();
        assert_eq!((more.became, more.id), ("reinforced", first.id));
        let before = decayed(
            first.confidence,
            T0,
            Class::of("prefers").half_life_days(),
            false,
            later,
        );
        assert!(more.confidence > before, "{more:?} against {before}");
        let (last, source, evidence): (i64, String, i64) = m
            .db
            .query_row(
                "SELECT last_confirmed, source, (SELECT count(*) FROM claim_evidence WHERE claim = id)
                 FROM claims WHERE id = ?1",
                [first.id],
                |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)),
            )
            .unwrap();
        assert_eq!((last, source.as_str(), evidence), (later, "stated", 2));
    }

    #[test]
    fn the_opposite_in_another_scope_splits_rather_than_contradicts() {
        let m = store();
        let e = ep(&m, "a", "short answers please");
        let general = m
            .claim(
                T0,
                &c("user", "prefers", "short answers", Source::Stated, &[e]),
            )
            .unwrap();
        let mut learning = c("user", "prefers", "short answers", Source::Observed, &[e]);
        learning.polarity = -1;
        learning.scope = Some("learning new tech".into());
        let split = m.claim(T0, &learning).unwrap();
        assert_eq!(
            (split.became, split.other.clone()),
            ("split", vec![general.id])
        );
        assert_eq!(status(&m, general.id), "active");
        assert_eq!(status(&m, split.id), "hypothesis");
    }

    #[test]
    fn a_newer_statement_supersedes_and_so_does_a_stronger_source() {
        let m = store();
        let (e1, e2) = (ep(&m, "a", "a student"), ep(&m, "b", "started a job"));
        let old = m
            .claim(T0, &c("user", "works_as", "student", Source::Stated, &[e1]))
            .unwrap();
        let mut new = c("user", "works_as", "engineer", Source::Stated, &[e2]);
        new.contradicts = Some(old.id);
        let new = m.claim(T0, &new).unwrap();
        assert_eq!((new.became, new.status.as_str()), ("supersedes", "active"));
        assert_eq!(status(&m, old.id), "superseded");
        let sup: i64 =
            m.db.query_row(
                "SELECT supersedes FROM claims WHERE id = ?1",
                [new.id],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(sup, old.id);

        let guess = m
            .claim(T0, &c("user", "likes", "jazz", Source::Inferred, &[e1]))
            .unwrap();
        let mut seen = c("user", "likes", "jazz", Source::Observed, &[e2]);
        seen.polarity = -1;
        let seen = m.claim(T0, &seen).unwrap();
        assert_eq!(seen.became, "supersedes");
        assert_eq!(status(&m, guess.id), "superseded");
    }

    #[test]
    fn equals_dispute_and_the_users_word_settles_it() {
        let m = store();
        let (e1, e2, e3) = (ep(&m, "a", "x"), ep(&m, "b", "y"), ep(&m, "c", "asked"));
        let yes = m
            .claim(
                T0,
                &c("user", "tends_to", "work late", Source::Observed, &[e1]),
            )
            .unwrap();
        let mut no = c("user", "tends_to", "work late", Source::Observed, &[e2]);
        no.polarity = -1;
        let no = m.claim(T0, &no).unwrap();
        assert_eq!(no.became, "disputed");
        assert_eq!(status(&m, yes.id), "disputed");
        assert_eq!(status(&m, no.id), "disputed");

        let settled = m
            .claim(
                T0,
                &c("user", "tends_to", "work late", Source::Stated, &[e3]),
            )
            .unwrap();
        assert_eq!((settled.id, settled.status.as_str()), (yes.id, "active"));
        assert_eq!(status(&m, no.id), "superseded");
    }

    #[test]
    fn an_inference_never_overwrites_what_the_user_said() {
        let m = store();
        let (e1, e2) = (
            ep(&m, "a", "said they like jazz"),
            ep(&m, "b", "skipped a jazz song"),
        );
        let said = m
            .claim(T0, &c("user", "likes", "jazz", Source::Stated, &[e1]))
            .unwrap();
        let mut guess = c("user", "likes", "jazz", Source::Inferred, &[e2]);
        guess.polarity = -1;
        let guess = m.claim(T0, &guess).unwrap();
        assert_eq!(
            (guess.became, guess.status.as_str()),
            ("outweighed", "disputed")
        );
        assert_eq!(status(&m, said.id), "active");
        let conf: f64 =
            m.db.query_row(
                "SELECT confidence FROM claims WHERE id = ?1",
                [said.id],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(conf, Source::Stated.initial());
    }

    #[test]
    fn a_hypothesis_is_believed_once_three_sessions_bear_it_out() {
        let m = store();
        let e = [
            ep(&m, "a", "1"),
            ep(&m, "a", "2"),
            ep(&m, "b", "3"),
            ep(&m, "c", "4"),
        ];
        let h = m
            .claim(
                T0,
                &c(
                    "user",
                    "tends_to",
                    "push back on vague specs",
                    Source::Observed,
                    &e[..1],
                ),
            )
            .unwrap();
        assert_eq!(h.status, "hypothesis");
        let o = m
            .claim(
                T0,
                &c(
                    "user",
                    "tends_to",
                    "push back on vague specs",
                    Source::Observed,
                    &e[1..2],
                ),
            )
            .unwrap();
        assert_eq!(o.status, "hypothesis", "two episodes, one session");
        let o = m
            .claim(
                T0,
                &c(
                    "user",
                    "tends_to",
                    "push back on vague specs",
                    Source::Observed,
                    &e[2..3],
                ),
            )
            .unwrap();
        assert_eq!(o.status, "hypothesis");
        let o = m
            .claim(
                T0,
                &c(
                    "user",
                    "tends_to",
                    "push back on vague specs",
                    Source::Inferred,
                    &e[3..],
                ),
            )
            .unwrap();
        assert_eq!(o.status, "active");
    }

    #[test]
    fn confidence_halves_each_half_life_by_kind_and_pinned_keeps() {
        let half = |p: &str| Class::of(p).half_life_days();
        let day = DAY_MS as i64;
        assert!((decayed(0.8, T0, half("wants"), false, T0 + 30 * day) - 0.4).abs() < 1e-9);
        assert!(decayed(0.8, T0, half("works_as"), false, T0 + 30 * day) > 0.79);
        assert!((decayed(0.8, T0, half("prefers"), false, T0 + 360 * day) - 0.2).abs() < 1e-9);
        assert_eq!(decayed(0.8, T0, half("wants"), true, T0 + 3000 * day), 0.8);
        let m = store();
        let e = ep(&m, "a", "x");
        let mut slow = c("user", "wants", "a quiet week", Source::Stated, &[e]);
        slow.half_life_days = Some(7.0);
        let id = m.claim(T0, &slow).unwrap().id;
        let hl: f64 =
            m.db.query_row(
                "SELECT half_life_days FROM claims WHERE id = ?1",
                [id],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(hl, 7.0);
    }

    #[test]
    fn sensitive_claims_only_when_stated() {
        let m = store();
        let e = ep(&m, "a", "x");
        let mut guess = c("user", "has", "a health condition", Source::Inferred, &[e]);
        guess.sensitivity = Sensitivity::Sensitive;
        assert!(m.claim(T0, &guess).is_err());
        guess.source = Source::Stated;
        assert!(m.claim(T0, &guess).is_ok());
        assert!(
            m.claim(T0, &c("user", "likes", "x", Source::Stated, &[]))
                .is_err(),
            "no evidence"
        );
    }

    #[test]
    fn forgetting_a_claim_takes_its_versions_and_evidence_nothing_else_uses() {
        let mut m = store();
        let (e1, e2, shared) = (
            ep(&m, "a", "old job"),
            ep(&m, "b", "new job"),
            ep(&m, "c", "both"),
        );
        let old = m
            .claim(T0, &c("user", "works_as", "student", Source::Stated, &[e1]))
            .unwrap();
        let mut new = c(
            "user",
            "works_as",
            "engineer",
            Source::Stated,
            &[e2, shared],
        );
        new.contradicts = Some(old.id);
        let new = m.claim(T0, &new).unwrap();
        let other = m
            .claim(T0, &c("user", "likes", "tea", Source::Stated, &[shared]))
            .unwrap();
        let a = m
            .appraise(T0, "trust", 0.5, &[format!("c{}", new.id)])
            .unwrap();
        let b = m
            .appraise(
                T0,
                "rapport",
                0.5,
                &[format!("c{}", new.id), format!("c{}", other.id)],
            )
            .unwrap();

        let gone = m.forget(Forget::Claim(new.id)).unwrap();
        assert_eq!(gone.claims, [new.id, old.id]);
        let mut eps = gone.episodes.clone();
        eps.sort();
        assert_eq!(
            eps,
            [e1, e2],
            "the shared episode stays: another claim uses it"
        );
        assert_eq!(gone.appraisals, [a]);
        assert_eq!(status(&m, other.id), "active");
        let reasons: String =
            m.db.query_row("SELECT reasons FROM appraisals WHERE id = ?1", [b], |r| {
                r.get(0)
            })
            .unwrap();
        assert_eq!(reasons, format!("[\"c{}\"]", other.id));
        assert_eq!(
            count(
                &m,
                "SELECT count(*) FROM claims_fts WHERE claims_fts MATCH 'engineer OR student'"
            ),
            0
        );
        assert_eq!(
            count(
                &m,
                "SELECT count(*) FROM episodes_fts WHERE episodes_fts MATCH 'job'"
            ),
            0
        );
        assert!(m.forget(Forget::Claim(new.id)).is_err());
        assert!(ep(&m, "d", "later") > shared, "a forgotten id isn't reused");
    }

    #[test]
    fn forgetting_an_episode_takes_what_only_it_bore_out() {
        let mut m = store();
        let (gone_ep, kept_ep) = (ep(&m, "a", "the evening"), ep(&m, "b", "the morning"));
        let only = m
            .claim(
                T0,
                &c("user", "likes", "late films", Source::Stated, &[gone_ep]),
            )
            .unwrap();
        let both = m
            .claim(
                T0,
                &c("user", "likes", "tea", Source::Stated, &[gone_ep, kept_ep]),
            )
            .unwrap();
        let promise = m
            .commit(T0, "claude", "look at the logs", None, Some(gone_ep))
            .unwrap();
        let kept_promise = m
            .commit(T0, "user", "try the fox", None, Some(kept_ep))
            .unwrap();
        let mut against = c("user", "likes", "late films", Source::Stated, &[kept_ep]);
        against.polarity = -1;
        against.scope = Some("weeknights".into());
        let split = m.claim(T0, &against).unwrap();

        let gone = m.forget(Forget::Episode(gone_ep)).unwrap();
        assert_eq!(gone.episodes, [gone_ep]);
        assert_eq!(gone.claims, [only.id]);
        assert_eq!(gone.commitments, [promise]);
        assert_eq!(status(&m, both.id), "active");
        assert_eq!(status(&m, split.id), "active");
        assert_eq!(count(&m, "SELECT count(*) FROM claim_evidence"), 2);
        assert_eq!(
            count(
                &m,
                &format!("SELECT count(*) FROM commitments WHERE id = {kept_promise}")
            ),
            1
        );

        let gone = m.forget(Forget::Commitment(kept_promise)).unwrap();
        assert_eq!(gone.commitments, [kept_promise]);
    }

    #[test]
    fn a_dispute_whose_other_side_is_forgotten_reopens() {
        let mut m = store();
        let (e1, e2) = (ep(&m, "a", "x"), ep(&m, "b", "y"));
        let yes = m
            .claim(
                T0,
                &c("user", "tends_to", "work late", Source::Observed, &[e1]),
            )
            .unwrap();
        let mut no = c("user", "tends_to", "work late", Source::Observed, &[e2]);
        no.polarity = -1;
        let no = m.claim(T0, &no).unwrap();
        m.forget(Forget::Claim(no.id)).unwrap();
        assert_eq!(status(&m, yes.id), "hypothesis");
    }

    #[test]
    fn the_compact_model_holds_beliefs_with_evidence_and_leaves_out_the_faded_and_the_sensitive() {
        let mut m = store();
        let (e1, e2) = (ep(&m, "a", "first evening"), ep(&m, "b", "second"));
        let name = m
            .claim(T0, &c("user", "named", "Sam", Source::Stated, &[e1]))
            .unwrap();
        let mut pinned = c(
            "us",
            "agreed",
            "windows hidden from AI by default",
            Source::Stated,
            &[e2],
        );
        pinned.pinned = true;
        let pinned = m.claim(T0, &pinned).unwrap();
        let mut faded = c("user", "wants", "a quiet week", Source::Stated, &[e1]);
        faded.half_life_days = Some(1.0);
        m.claim(T0, &faded).unwrap();
        let mut health = c("user", "has", "a bad knee", Source::Stated, &[e2]);
        health.sensitivity = Sensitivity::Sensitive;
        m.claim(T0, &health).unwrap();
        let guess = m
            .claim(
                T0,
                &c("user", "tends_to", "work late", Source::Inferred, &[e2]),
            )
            .unwrap();
        m.commit(T0, "claude", "look at the router's misses", None, Some(e2))
            .unwrap();
        m.appraise(T0, "trust", 0.6, &[format!("e{e1}")]).unwrap();
        m.summarise(T0, "week", "built fetch with the fox").unwrap();

        let now = T0 + 10 * DAY_MS as i64;
        let model = m.compact(now).unwrap();
        assert!(
            model.contains(&format!(
                "c{} [0.95 stated] user named Sam (e{e1})",
                name.id
            )),
            "{model}"
        );
        assert!(
            model.contains(&format!(
                "c{} [0.95 stated, pinned] us agreed windows hidden",
                pinned.id
            )),
            "{model}"
        );
        assert!(
            !model.contains("quiet week"),
            "under 0.2 after ten half-lives"
        );
        assert!(!model.contains("knee"), "sensitive");
        assert!(
            model.contains(&format!("c{} [0.38 inferred, hypothesis]", guess.id)),
            "{model}"
        );
        assert!(model.contains("claude: look at the router's misses"));
        assert!(model.contains("autonomy +0.6 (from trust)"), "{model}");
        assert!(model.contains("week: built fetch with the fox"));

        // Asked for by topic, the sensitive claim comes up.
        let found = m.recall(now, "knee", None, 10).unwrap();
        assert!(found.contains("user has a bad knee"), "{found}");
        m.forget(Forget::Claim(name.id)).unwrap();
        assert!(!m.compact(now).unwrap().contains("Sam"));
    }

    #[test]
    fn the_compact_model_keeps_to_its_size() {
        let m = store();
        let e = ep(&m, "a", "x");
        for i in 0..400 {
            let subject = format!("project:p{i}");
            m.claim(
                T0,
                &c(
                    &subject,
                    "is",
                    &format!("a long-running project number {i} with a long description"),
                    Source::Stated,
                    &[e],
                ),
            )
            .unwrap();
        }
        let model = m.compact(T0).unwrap();
        assert!(model.len() <= COMPACT_CHARS + 80, "{}", model.len());
        assert!(model.contains("lines left out for size"));
    }

    #[test]
    fn recall_merges_meaning_and_words_by_rank() {
        let mut m = store();
        let (e1, e2) = (
            ep(&m, "a", "talked about the fox chasing the ball"),
            ep(&m, "b", "set up the keyboard"),
        );
        let fox = m
            .claim(T0, &c("pet:fox", "likes", "fetch", Source::Observed, &[e1]))
            .unwrap();
        let keys = m
            .claim(
                T0,
                &c("user", "prefers", "a split keyboard", Source::Stated, &[e2]),
            )
            .unwrap();
        // Two dimensions stand in for meaning: the query is near the fox claim, nowhere near the keyboard.
        m.set_embedding(Kind::Claim, fox.id, vec![1.0, 0.0])
            .unwrap();
        m.set_embedding(Kind::Claim, keys.id, vec![0.0, 1.0])
            .unwrap();
        m.set_embedding(Kind::Episode, e1, vec![0.9, 0.1]).unwrap();
        let found = m.recall(T0, "playing", Some(&[1.0, 0.0]), 2).unwrap();
        let lines: Vec<&str> = found.lines().collect();
        assert!(lines[0].starts_with(&format!("c{}", fox.id)), "{found}");
        assert!(lines[1].starts_with(&format!("e{e1}")), "{found}");
        let found = m.recall(T0, "keyboard", None, 5).unwrap();
        assert!(
            found
                .lines()
                .any(|l| l.starts_with(&format!("c{}", keys.id))),
            "{found}"
        );
        assert!(
            found.lines().any(|l| l.starts_with(&format!("e{e2}"))),
            "{found}"
        );
        assert!(
            m.recall(T0, "\"OR NEAR(", None, 5).is_ok(),
            "FTS5 syntax is quoted away"
        );
        m.forget(Forget::Claim(fox.id)).unwrap();
        assert!(m.claim_vectors.iter().all(|(id, _)| *id != fox.id));
        assert_eq!(m.unembedded(10).unwrap().len(), 1, "the keyboard episode");
    }

    #[test]
    fn remember_writes_all_or_nothing_with_the_episode_as_evidence() {
        let mut m = store();
        let w: RememberIn = serde_json::from_value(json!({
            "episode": {"summary": "the user named the fox", "tags": ["fox"]},
            "claims": [{"subject": "pet:fox", "predicate": "named", "object": "Ember", "source": "stated"}],
            "commitments": [{"who": "claude", "what": "call it by name", "due": "2026-11-20"}],
            "appraisals": [{"dimension": "rapport", "value": 0.4}],
            "summary": {"now": "naming the fox"}
        }))
        .unwrap();
        let a = m.remember("p1", T0, &w).unwrap();
        assert_eq!(a["episode"], "e1");
        assert_eq!(a["claims"][0]["became"], "new");
        assert_eq!(a["commitments"][0], "k1");
        let model = m.compact(T0).unwrap();
        assert!(model.contains("pet:fox named Ember (e1)"), "{model}");
        assert!(
            model.contains("rapport +0.4 (+0.0 over the last 1; e1)"),
            "{model}"
        );
        assert!(model.contains("(by 2026-11-20)"), "{model}");
        let session: String =
            m.db.query_row("SELECT session FROM episodes", [], |r| r.get(0))
                .unwrap();
        assert!(session.ends_with("/p1"), "{session}");

        let bad: RememberIn = serde_json::from_value(json!({
            "episode": {"summary": "half a write"},
            "claims": [{"subject": "user", "predicate": "has", "object": "x", "source": "inferred",
                        "sensitivity": "sensitive"}]
        }))
        .unwrap();
        assert!(m.remember("p1", T0, &bad).is_err());
        assert_eq!(count(&m, "SELECT count(*) FROM episodes"), 1, "rolled back");
        assert!(
            serde_json::from_value::<RememberIn>(json!({"claim": []})).is_err(),
            "unknown fields refused"
        );
    }

    #[test]
    fn drafts_wait_for_claude_to_accept_edit_or_forget_them() {
        let mut m = store();
        let d = m
            .episode(
                "draft:10-20",
                T0,
                &EpisodeIn {
                    summary: "The user closed a window while the fox slept at 94%.".into(),
                    ..Default::default()
                },
                true,
            )
            .unwrap();
        m.set_embedding(Kind::Episode, d, vec![1.0]).unwrap();
        let model = m.compact(T0).unwrap();
        assert!(
            model.contains(&format!("e{d} (2027-01-15, events 10-20): The user")),
            "{model}"
        );
        let w: RememberIn = serde_json::from_value(json!({
            "accept": [{"episode": d, "summary": "The user tidied the desktop; the fox slept through it."}]
        }))
        .unwrap();
        m.remember("p", T0, &w).unwrap();
        assert!(!m.compact(T0).unwrap().contains("Drafts"));
        assert_eq!(
            count(
                &m,
                "SELECT count(*) FROM episodes_fts WHERE episodes_fts MATCH 'tidied'"
            ),
            1
        );
        assert_eq!(m.unembedded(5).unwrap().len(), 1, "embedded again");
        assert!(m.remember("p", T0, &w).is_err(), "no longer a draft");
    }

    /// The small LLM drafting from a real digest's shape. Needs Ollama: `cargo test --release draft_live -- --ignored
    /// --nocapture`.
    #[test]
    #[ignore]
    fn draft_live() {
        let shared = Arc::new(Mutex::new(store()));
        let digest = "[zr digest] the last 60 min, events 4678-4722.\nRouted 8: claude 0, small 0, local 7, ignore 1.\n\
            Happened: desktop window_closed (brave-app.slack.com) 4678, perceived attended x3, desktop notification \
            (zr-test) x2.\nPet: sleep 94%, rest 4%, play 1%; 27 behaviour changes. Needs now: energy 0.86; in the Hub.";
        let t = std::time::Instant::now();
        let e = draft(&shared, 4678, 4722, digest).unwrap();
        let summary: String = shared
            .lock()
            .unwrap()
            .db
            .query_row(
                "SELECT summary FROM episodes WHERE id = ?1 AND draft = 1",
                [e],
                |r| r.get(0),
            )
            .unwrap();
        println!("{:.1} s: {summary}", t.elapsed().as_secs_f64());
    }

    /// M4: recall over 10k claims and 5k episodes, the query embedded by Ollama as in use. Words from the keyboard's
    /// lexicon, drawn about as often as they're used (log-uniform by rank); vectors random, since a cosine costs the
    /// same whatever it holds. Run with `MEMORY_BENCH_DB=<file> cargo test --release memory_bench -- --ignored
    /// --nocapture`.
    #[test]
    #[ignore]
    fn memory_bench() {
        let path = std::env::var("MEMORY_BENCH_DB").expect("MEMORY_BENCH_DB");
        let _ = std::fs::remove_file(&path);
        let lexicon: Vec<(String, f64)> = serde_json::from_str(
            &std::fs::read_to_string("../quest/Assets/Resources/Keyboard/en-v1/en_lexicon.json")
                .unwrap(),
        )
        .unwrap();
        let words: Vec<&str> = lexicon.iter().map(|w| w.0.as_str()).take(20_000).collect();
        let mut seed = 0x9e3779b97f4a7c15u64;
        let mut rand = move || {
            seed ^= seed << 13;
            seed ^= seed >> 7;
            seed ^= seed << 17;
            (seed >> 11) as f64 / (1u64 << 53) as f64
        };
        let phrase = |n: usize, rand: &mut dyn FnMut() -> f64| -> String {
            (0..n)
                .map(|_| words[((words.len() as f64).powf(rand()) as usize).min(words.len() - 1)])
                .collect::<Vec<_>>()
                .join(" ")
        };
        let vector = |rand: &mut dyn FnMut() -> f64| -> Vec<f32> {
            let v: Vec<f32> = (0..768).map(|_| rand() as f32 - 0.5).collect();
            let n = v.iter().map(|x| x * x).sum::<f32>().sqrt();
            v.into_iter().map(|x| x / n).collect()
        };
        {
            let db = Connection::open(&path).unwrap();
            db.pragma_update(None, "journal_mode", "WAL").unwrap();
            crate::companion::migrate(&db).unwrap();
            let mut m = Memory::with(db);
            let tx = m.db.unchecked_transaction().unwrap();
            let mut eps = Vec::new();
            for i in 0..5000 {
                let summary = phrase(25, &mut rand);
                let e = EpisodeIn {
                    summary,
                    tags: vec![phrase(1, &mut rand)],
                    ..Default::default()
                };
                eps.push(m.episode(&format!("s{}", i / 5), T0, &e, false).unwrap());
            }
            let subjects = ["user", "us", "claude", "pet:fox", "project:zr", "place:hub"];
            let predicates = [
                "prefers", "likes", "tends_to", "values", "wants", "is", "uses", "avoids",
            ];
            let mut ids = Vec::new();
            for i in 0..10_000 {
                let mut claim = c(
                    subjects[i % subjects.len()],
                    predicates[(i / 6) % predicates.len()],
                    &format!("{} {i}", phrase(3, &mut rand)),
                    [Source::Stated, Source::Observed, Source::Inferred][i % 3],
                    &[eps[(rand() * eps.len() as f64) as usize]],
                );
                claim.scope = (i % 4 == 0).then(|| phrase(2, &mut rand));
                ids.push(claim_in_tx(&m, &claim));
            }
            drop(tx.commit());
            for e in eps {
                m.set_embedding(Kind::Episode, e, vector(&mut rand))
                    .unwrap();
            }
            for c in ids {
                m.set_embedding(Kind::Claim, c, vector(&mut rand)).unwrap();
            }
        }
        let load = std::time::Instant::now();
        let m = Memory::load(Connection::open(&path).unwrap()).unwrap();
        println!(
            "loaded 15k vectors in {:.1} ms",
            load.elapsed().as_secs_f64() * 1e3
        );
        let compact = std::time::Instant::now();
        let model = m.compact(T0).unwrap();
        println!(
            "compact model: {:.1} ms, {} characters",
            compact.elapsed().as_secs_f64() * 1e3,
            model.len()
        );
        let (mut embed, mut search, mut total) = (Vec::new(), Vec::new(), Vec::new());
        for i in 0..220 {
            let query = phrase(2 + i % 3, &mut rand);
            let t = std::time::Instant::now();
            let q = crate::ollama::embed(
                &[format!("search_query: {query}")],
                std::time::Duration::from_secs(5),
            )
            .unwrap()
            .remove(0);
            let t1 = std::time::Instant::now();
            let found = m.recall(T0, &query, Some(&q), 10).unwrap();
            let t2 = std::time::Instant::now();
            assert!(!found.is_empty());
            // The first few warm the model and the page cache.
            if i >= 20 {
                embed.push((t1 - t).as_secs_f64() * 1e3);
                search.push((t2 - t1).as_secs_f64() * 1e3);
                total.push((t2 - t).as_secs_f64() * 1e3);
            }
        }
        for (name, v) in [
            ("embed", &mut embed),
            ("search", &mut search),
            ("recall", &mut total),
        ] {
            v.sort_by(f64::total_cmp);
            println!(
                "{name}: p50 {:.1} ms, p95 {:.1} ms, max {:.1} ms (n {})",
                v[v.len() / 2],
                v[v.len() * 95 / 100],
                v[v.len() - 1],
                v.len()
            );
        }
    }

    fn claim_in_tx(m: &Memory, c: &ClaimIn) -> i64 {
        claim(&m.db, T0, c).unwrap().id
    }
}
