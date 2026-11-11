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

// Until the tools use it (slice 4, step 3).
#![allow(dead_code)]

use anyhow::{Context, bail, ensure};
use rusqlite::{Connection, OptionalExtension, params};
use serde::Deserialize;

/// Migration 3 (companion.rs runs it). `contradicts` links a claim to the one it is in dispute with, so a statement
/// that later settles the dispute knows what it settles. FTS5 tables are keyed by the row's id.
pub const SCHEMA: &str = "
    CREATE TABLE episodes (
        id INTEGER PRIMARY KEY, session TEXT NOT NULL, at INTEGER NOT NULL, summary TEXT NOT NULL,
        salience REAL NOT NULL, user_state TEXT, tags TEXT NOT NULL, draft INTEGER NOT NULL DEFAULT 0,
        embedding BLOB);
    CREATE TABLE claims (
        id INTEGER PRIMARY KEY, subject TEXT NOT NULL, predicate TEXT NOT NULL, object TEXT NOT NULL,
        polarity INTEGER NOT NULL, intensity REAL, scope TEXT NOT NULL, source TEXT NOT NULL,
        confidence REAL NOT NULL, half_life_days REAL NOT NULL, first_seen INTEGER NOT NULL,
        last_confirmed INTEGER NOT NULL, status TEXT NOT NULL, supersedes INTEGER, contradicts INTEGER,
        sensitivity TEXT NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, embedding BLOB);
    CREATE INDEX claims_belief ON claims (subject, predicate);
    CREATE TABLE claim_evidence (
        claim INTEGER NOT NULL, episode INTEGER NOT NULL, PRIMARY KEY (claim, episode)) WITHOUT ROWID;
    CREATE INDEX claim_evidence_episode ON claim_evidence (episode);
    CREATE TABLE commitments (
        id INTEGER PRIMARY KEY, who TEXT NOT NULL, what TEXT NOT NULL, made_at INTEGER NOT NULL, due INTEGER,
        status TEXT NOT NULL, evidence INTEGER);
    CREATE TABLE appraisals (
        id INTEGER PRIMARY KEY, dimension TEXT NOT NULL, at INTEGER NOT NULL, value REAL NOT NULL,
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

pub struct Memory {
    db: Connection,
}

impl Memory {
    pub fn with(db: Connection) -> Self {
        Self { db }
    }

    pub fn db(&self) -> &Connection {
        &self.db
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

    /// Remove what the user wants forgotten, and what existed only because of it: a claim takes the earlier versions
    /// it superseded and its evidence that nothing else uses; an episode takes the claims and commitments that had no
    /// other evidence; appraisals left with no reasons go.
    pub fn forget(&self, what: Forget) -> anyhow::Result<Forgotten> {
        let tx = self.db.unchecked_transaction()?;
        let out = forget(&tx, what)?;
        tx.commit()?;
        Ok(out)
    }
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

fn forget(db: &Connection, what: Forget) -> anyhow::Result<Forgotten> {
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

    const T0: i64 = 1_800_000_000_000;

    fn store() -> Memory {
        let db = Connection::open_in_memory().unwrap();
        crate::companion::migrate(&db).unwrap();
        Memory::with(db)
    }

    fn ep(m: &Memory, session: &str, summary: &str) -> i64 {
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

    fn c(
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
        let before = decayed(first.confidence, T0, Class::of("prefers").half_life_days(), false, later);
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
        let m = store();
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
    }

    #[test]
    fn forgetting_an_episode_takes_what_only_it_bore_out() {
        let m = store();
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
        let m = store();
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
}
