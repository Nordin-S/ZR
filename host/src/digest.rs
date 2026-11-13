//! Digests (companions spec, slice 3; C4): what `iris` is sent every `digest_minutes` (`~/.config/zr/companions.toml`,
//! 10 by default) while something happened. Counts per route and the router's escalations, what happened, what was
//! meant for Claude and how it reached it, the small LLM's intents and Claude's own plans, looks and persona changes
//! with their outcomes, the pet's behaviour over the stretch and its needs now, and what failed; each with the event
//! ids `companion_events` has the rest under. Built from the event log alone, which holds nothing AI may not see
//! (desktop events carry the app and nothing of a window), and capped at 2k tokens.

use std::collections::HashMap;
use std::ops::RangeInclusive;
use std::path::PathBuf;

use anyhow::{Context, bail};
use serde_json::Value;

pub const DEFAULT_MINUTES: u64 = 10;
const MINUTES: RangeInclusive<u64> = 1..=120;
/// 2k tokens at 2 characters a token: the first digest, ids and numbers mostly, came to about 2.3 in iris's context
/// (424 characters, some 185 tokens, 2026-11-10); prose runs nearer 4.
pub const MOST_CHARS: usize = 4000;
/// Items listed per section; past them, a count.
const LISTED: usize = 8;

/// `digest_minutes` from companions.toml; the default without the file or the key, and (said so) when it's wrong.
pub fn minutes() -> u64 {
    let Some(path) = config() else {
        return DEFAULT_MINUTES;
    };
    match std::fs::read_to_string(&path) {
        Ok(text) => parse(&text).unwrap_or_else(|e| {
            println!(
                "claude: {}: {e:#}; digests every {DEFAULT_MINUTES} min",
                path.display()
            );
            DEFAULT_MINUTES
        }),
        Err(_) => DEFAULT_MINUTES,
    }
}

fn parse(text: &str) -> anyhow::Result<u64> {
    let file: toml::Table = toml::from_str(text).context("not TOML")?;
    let Some(v) = file.get("digest_minutes") else {
        return Ok(DEFAULT_MINUTES);
    };
    let m = v.as_integer().context("digest_minutes: whole minutes")?;
    if m < 0 || !MINUTES.contains(&(m as u64)) {
        bail!("digest_minutes {m}: {}-{}", MINUTES.start(), MINUTES.end());
    }
    Ok(m as u64)
}

fn config() -> Option<PathBuf> {
    let dir = match std::env::var_os("XDG_CONFIG_HOME") {
        Some(d) if !d.is_empty() => PathBuf::from(d),
        _ => PathBuf::from(std::env::var_os("HOME")?).join(".config"),
    };
    Some(dir.join("zr/companions.toml"))
}

/// A logged event, as the digest reads it.
pub struct Row {
    pub id: i64,
    pub at: i64,
    pub source: String,
    pub kind: String,
    pub body: Value,
    pub route: Option<String>,
    pub scores: Value,
    pub text: Option<String>,
    pub outcome: Value,
}

/// The digest of `rows` (oldest first, all after the last digest), the stretch from `from_ms` to `now_ms`; None if
/// nothing happened in it but the pet going about its own business.
pub fn build(
    rows: &[Row],
    state: &Value,
    iris: &Value,
    from_ms: i64,
    now_ms: i64,
) -> Option<String> {
    let happened = |r: &&Row| r.route.is_some() || r.source == "small" || r.source == "claude";
    let first = rows.iter().find(happened)?;
    let (first, last) = (rows[0].id.min(first.id), rows[rows.len() - 1].id);
    let minutes = ((now_ms - from_ms) as f64 / 60_000.0).round().max(1.0);
    let mut out = vec![format!(
        "[zr digest] the last {minutes} min, events {first}-{last} (companion_events after {} has them all).",
        first - 1
    )];
    let routed: Vec<&Row> = rows.iter().filter(|r| r.route.is_some()).collect();
    let mut failed = Vec::new();

    if !routed.is_empty() {
        let n = |route: &str| {
            routed
                .iter()
                .filter(|r| r.route.as_deref() == Some(route))
                .count()
        };
        let mut line = format!(
            "Routed {}: claude {}, small {}, local {}, ignore {}.",
            routed.len(),
            n("claude"),
            n("small"),
            n("local"),
            n("ignore")
        );
        let escalated: Vec<String> = routed
            .iter()
            .filter(|r| r.scores["escalated"] == true)
            .map(|r| {
                format!(
                    "{} {} (nearest {}, margin {}, sent {})",
                    r.id,
                    r.kind,
                    r.scores["nearest"].as_str().unwrap_or("?"),
                    r.scores["margin"],
                    r.route.as_deref().unwrap_or("?")
                )
            })
            .collect();
        if !escalated.is_empty() {
            line += &format!(" Escalated {}: {}.", escalated.len(), listed(&escalated));
        }
        out.push(line);
        let fallbacks: Vec<String> = routed
            .iter()
            .filter_map(|r| {
                r.scores["fallback"]
                    .as_str()
                    .map(|w| format!("{} ({w})", r.id))
            })
            .collect();
        if !fallbacks.is_empty() {
            failed.push(format!(
                "router down for {}, routed by the fixed table: {}",
                fallbacks.len(),
                listed(&fallbacks)
            ));
        }

        // What happened, by kind and app, in the order first seen.
        let mut groups: Vec<(String, Vec<i64>)> = Vec::new();
        for r in &routed {
            let who = if r.source == "desktop" {
                "desktop "
            } else {
                "perceived "
            };
            let key = match r.body["app_id"].as_str() {
                Some(app) => format!("{who}{} ({app})", r.kind),
                None => format!("{who}{}", r.kind),
            };
            match groups.iter_mut().find(|(k, _)| *k == key) {
                Some((_, ids)) => ids.push(r.id),
                None => groups.push((key, vec![r.id])),
            }
        }
        let groups: Vec<String> = groups
            .iter()
            .map(|(k, ids)| match ids.len() {
                1 => format!("{k} {}", ids[0]),
                n => format!("{k} x{n}, last {}", ids[n - 1]),
            })
            .collect();
        out.push(format!("Happened: {}.", listed(&groups)));
    }

    // Meant for Claude: interrupted, or left to this digest, which then carries what the interrupt would have.
    let mine: Vec<String> = routed
        .iter()
        .filter(|r| r.route.as_deref() == Some("claude"))
        .map(
            |r| match (r.outcome["claude"].as_str(), r.outcome["why"].as_str()) {
                (Some("interrupted"), _) => format!("{} interrupted you", r.id),
                (how, why) => format!(
                    "{} left to this digest ({}): {}",
                    r.id,
                    why.unwrap_or(if how.is_some() { "?" } else { "not sent" }),
                    r.text.as_deref().unwrap_or(&r.kind)
                ),
            },
        )
        .collect();
    if !mine.is_empty() {
        out.push(format!("For you: {}.", listed(&mine)));
    }

    // The small LLM: its intents and how the headset carried them out; calls that failed went `local`.
    let intents: Vec<String> = rows
        .iter()
        .filter(|r| r.source == "small" && r.kind == "intent")
        .map(|r| {
            let b = &r.body;
            let what = ["target", "behaviour", "emote"]
                .iter()
                .filter_map(|k| b[*k].as_str())
                .collect::<Vec<_>>()
                .join(" ");
            format!(
                "{} {} {what} on {} -> {} ({:.0} ms)",
                r.id,
                b["intent"].as_str().unwrap_or("?"),
                b["event"],
                r.outcome["outcome"].as_str().unwrap_or("no word"),
                b["ms"].as_f64().unwrap_or(0.0)
            )
        })
        .collect();
    let coalesced = routed
        .iter()
        .filter(|r| r.outcome["small"] == "coalesced")
        .count();
    if !intents.is_empty() || coalesced > 0 {
        let mut line = format!("Small LLM: {}", listed(&intents));
        if coalesced > 0 {
            line += &format!(
                "{}{coalesced} coalesced into a call in flight",
                if intents.is_empty() { "" } else { "; " }
            );
        }
        out.push(line + ".");
    }
    let small_failed: Vec<String> = routed
        .iter()
        .filter_map(|r| {
            let s = r.outcome["small"].as_str()?;
            (s != "intent" && s != "coalesced").then(|| format!("{} ({s})", r.id))
        })
        .collect();
    if !small_failed.is_empty() {
        failed.push(format!(
            "small LLM {}, sent local instead: {}",
            small_failed.len(),
            listed(&small_failed)
        ));
    }

    // Claude's own: plans with how they ended, looks, persona changes.
    let own: Vec<String> = rows
        .iter()
        .filter(|r| r.source == "claude")
        .map(|r| match r.kind.as_str() {
            "plan" => {
                let steps: Vec<&str> = r.body["steps"]
                    .as_array()
                    .map(|s| s.iter().filter_map(|s| s["intent"].as_str()).collect())
                    .unwrap_or_default();
                let o = &r.outcome;
                let ended = match o["outcome"].as_str() {
                    Some(how) => format!("{how} at step {}", o["step"]),
                    None if o["started_ms"].is_number() => "started, no end heard".into(),
                    None => "no word from the headset".into(),
                };
                format!("plan {} ({}) {ended}", r.id, steps.join(", "))
            }
            "look" => format!("look {}", r.id),
            "persona" => {
                let mut b = r.body.clone();
                if let Value::Object(m) = &mut b {
                    m.remove("by");
                }
                format!("persona {} {b}", r.id)
            }
            k => format!("{k} {}", r.id),
        })
        .collect();
    if !own.is_empty() {
        out.push(format!("Yours: {}.", listed(&own)));
    }

    let refused: Vec<String> = rows
        .iter()
        .filter(|r| r.source == "headset" && r.kind == "intent" && r.body["outcome"] == "refused")
        .map(|r| r.body["id"].to_string())
        .collect();
    if !refused.is_empty() {
        failed.push(format!("intents the headset refused: {}", listed(&refused)));
    }

    out.push(pet(rows, state, from_ms, now_ms));
    if !iris.is_null() {
        out.push(iris_line(rows, iris, from_ms, now_ms));
    }
    if !failed.is_empty() {
        out.push(format!("Failed: {}.", failed.join("; ")));
    }
    let mut text = out.join("\n");
    if text.len() > MOST_CHARS {
        let mut cut = MOST_CHARS - 40;
        while !text.is_char_boundary(cut) {
            cut -= 1;
        }
        text.truncate(cut);
        text += " ... (cut at 2k tokens)";
    }
    Some(text)
}

/// The pet over the stretch: its share of time in each behaviour, how often it changed, and its needs now.
fn pet(rows: &[Row], state: &Value, from_ms: i64, now_ms: i64) -> String {
    let (shares, changes) = shares(rows, crate::companion::PET, state, from_ms, now_ms);
    let s = &state["state"];
    let need = |k: &str| {
        s[k].as_f64()
            .map(|v| format!("{k} {v:.2}"))
            .unwrap_or_else(|| format!("{k} ?"))
    };
    format!(
        "Pet: {shares}; {changes} behaviour changes. Needs now: {}, {}, {}, {}; in the {}.",
        need("energy"),
        need("curiosity"),
        need("affection"),
        need("play"),
        s["environment"].as_str().unwrap_or("?")
    )
}

/// iris over the stretch, as the pet (avatar spec, the stack for two).
fn iris_line(rows: &[Row], state: &Value, from_ms: i64, now_ms: i64) -> String {
    let (shares, changes) = shares(rows, crate::companion::IRIS, state, from_ms, now_ms);
    let s = &state["state"];
    let need = |k: &str| {
        s[k].as_f64()
            .map(|v| format!("{k} {v:.2}"))
            .unwrap_or_else(|| format!("{k} ?"))
    };
    format!(
        "iris: {shares}; {changes} behaviour changes. Needs now: {}, {}.",
        need("company"),
        need("curiosity")
    )
}

/// Companion `who`'s share of the stretch in each behaviour, from its behaviour changes, and how many there were.
fn shares(rows: &[Row], who: i64, state: &Value, from_ms: i64, now_ms: i64) -> (String, usize) {
    let changes: Vec<&Row> = rows
        .iter()
        .filter(|r| {
            r.source == "headset"
                && r.kind == "behaviour"
                && r.body["companion"]
                    .as_i64()
                    .unwrap_or(crate::companion::PET)
                    == who
        })
        .collect();
    let s = &state["state"];
    let mut time: HashMap<String, i64> = HashMap::new();
    let mut doing = changes
        .first()
        .and_then(|r| r.body["from"].as_str())
        .or(s["behaviour"].as_str())
        .unwrap_or("rest")
        .to_string();
    let mut since = from_ms;
    for r in &changes {
        *time.entry(doing).or_default() += (r.at - since).max(0);
        doing = r.body["to"].as_str().unwrap_or("?").to_string();
        since = r.at;
    }
    *time.entry(doing).or_default() += (now_ms - since).max(0);
    let total = time.values().sum::<i64>().max(1);
    let mut shares: Vec<(String, i64)> = time.into_iter().filter(|(_, t)| *t > 0).collect();
    shares.sort_by(|a, b| b.1.cmp(&a.1).then(a.0.cmp(&b.0)));
    let shares: Vec<String> = shares
        .iter()
        .map(|(b, t)| format!("{b} {}%", (t * 100 + total / 2) / total))
        .collect();
    (shares.join(", "), changes.len())
}

/// The first LISTED, and how many more.
fn listed(items: &[String]) -> String {
    let mut s = items
        .iter()
        .take(LISTED)
        .cloned()
        .collect::<Vec<_>>()
        .join(", ");
    if items.len() > LISTED {
        s += &format!(" and {} more", items.len() - LISTED);
    }
    s
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn row(id: i64, at: i64, source: &str, kind: &str, body: Value) -> Row {
        Row {
            id,
            at,
            source: source.into(),
            kind: kind.into(),
            body,
            route: None,
            scores: Value::Null,
            text: None,
            outcome: Value::Null,
        }
    }

    fn routed(id: i64, source: &str, kind: &str, route: &str, body: Value) -> Row {
        Row {
            route: Some(route.into()),
            scores: json!({"escalated": false, "nearest": route, "margin": 0.3}),
            text: Some(format!("{kind} text")),
            ..row(id, id * 1000, source, kind, body)
        }
    }

    fn state() -> Value {
        json!({"state": {"behaviour": "rest", "energy": 0.8, "curiosity": 0.4, "affection": 0.9, "play": 0.3,
                         "environment": "Hub"}})
    }

    #[test]
    fn the_pet_on_its_own_is_no_digest() {
        let rows = vec![
            row(
                1,
                1000,
                "headset",
                "behaviour",
                json!({"from": "rest", "to": "explore"}),
            ),
            row(
                2,
                2000,
                "headset",
                "behaviour",
                json!({"from": "explore", "to": "rest"}),
            ),
        ];
        assert!(build(&rows, &state(), &Value::Null, 0, 600_000).is_none());
        assert!(build(&[], &state(), &Value::Null, 0, 600_000).is_none());
    }

    #[test]
    fn says_what_happened_what_was_meant_for_claude_and_how_things_ended() {
        let mut esc = routed(4, "headset", "poked", "small", json!({"kind": "poked"}));
        esc.scores = json!({"escalated": true, "nearest": "local", "margin": 0.05});
        esc.outcome = json!({"small": "intent", "intent": 6});
        let mut mine = routed(
            7,
            "desktop",
            "notification",
            "claude",
            json!({"app_id": "claude"}),
        );
        mine.outcome = json!({"claude": "digest", "why": "overtaken"});
        let mut sent = routed(
            8,
            "desktop",
            "notification",
            "claude",
            json!({"app_id": "claude"}),
        );
        sent.outcome = json!({"claude": "interrupted"});
        let mut slow = routed(
            9,
            "desktop",
            "window_opened",
            "small",
            json!({"app_id": "kitty"}),
        );
        slow.outcome = json!({"small": "timed out", "route": "local"});
        let mut down = routed(
            10,
            "desktop",
            "window_opened",
            "local",
            json!({"app_id": "kitty"}),
        );
        down.scores = json!({"fallback": "no router", "ms": 0});
        let mut intent = row(
            6,
            5000,
            "small",
            "intent",
            json!({"intent": "go_to", "target": "user", "event": 4, "ms": 420.4, "prompt": "p"}),
        );
        intent.outcome = json!({"outcome": "done"});
        let mut plan = row(
            11,
            11_000,
            "claude",
            "plan",
            json!({"seconds": 10, "steps": [{"intent": "wait", "seconds": 3}, {"intent": "go_to", "target": "user"}]}),
        );
        plan.outcome = json!({"started_ms": 8.5, "outcome": "aborted", "step": 1});
        let rows = vec![
            row(
                3,
                0,
                "headset",
                "behaviour",
                json!({"from": "sleep", "to": "rest"}),
            ),
            esc,
            row(
                5,
                300_000,
                "headset",
                "behaviour",
                json!({"from": "rest", "to": "play"}),
            ),
            intent,
            mine,
            sent,
            slow,
            down,
            plan,
            row(
                12,
                12_000,
                "claude",
                "persona",
                json!({"by": "claude", "rates": {"play": 1.5}}),
            ),
            row(
                13,
                13_000,
                "headset",
                "intent",
                json!({"id": 99, "outcome": "refused"}),
            ),
        ];
        let d = build(&rows, &state(), &Value::Null, 0, 600_000).unwrap();
        for want in [
            "the last 10 min, events 3-13 (companion_events after 2",
            "Routed 5: claude 2, small 2, local 1, ignore 0.",
            "Escalated 1: 4 poked (nearest local, margin 0.05, sent small)",
            "desktop notification (claude) x2, last 8",
            "desktop window_opened (kitty) x2, last 10",
            "perceived poked 4",
            "7 left to this digest (overtaken): notification text",
            "8 interrupted you",
            "6 go_to user on 4 -> done (420 ms)",
            "plan 11 (wait, go_to) aborted at step 1",
            "persona 12 {\"rates\":{\"play\":1.5}}",
            "Pet: play 50%, rest 50%; 2 behaviour changes.",
            "energy 0.80",
            "router down for 1, routed by the fixed table: 10 (no router)",
            "small LLM 1, sent local instead: 9 (timed out)",
            "intents the headset refused: 99",
        ] {
            assert!(d.contains(want), "missing {want:?} in\n{d}");
        }
        assert!(!d.contains("prompt"), "{d}");
    }

    #[test]
    fn long_stretches_are_listed_in_part_and_capped() {
        let rows: Vec<Row> = (1..=500)
            .map(|i| {
                let mut r = routed(
                    i,
                    "desktop",
                    "notification",
                    "claude",
                    json!({"app_id": format!("app{i}")}),
                );
                r.text = Some("x".repeat(1000));
                r
            })
            .collect();
        let d = build(&rows, &state(), &Value::Null, 0, 600_000).unwrap();
        assert!(d.len() <= MOST_CHARS, "{}", d.len());
        assert!(d.contains(" and 492 more"), "{d}");
    }

    #[test]
    fn digest_minutes_from_the_file() {
        assert_eq!(parse("").unwrap(), DEFAULT_MINUTES);
        assert_eq!(parse("digest_minutes = 3").unwrap(), 3);
        for bad in [
            "digest_minutes = 0",
            "digest_minutes = 500",
            "digest_minutes = \"ten\"",
            "x =",
        ] {
            assert!(parse(bad).is_err(), "{bad}");
        }
    }
}
