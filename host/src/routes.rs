//! The router's tools (companions slice 2, R1-R4): `zr-host route-label` (the user labels logged events; each
//! label becomes a router example), `route-eval` (R2: the labelled events routed with their own text left out) and
//! `route-bench` (R1, R3 and R4's load: the router and the small LLM called in a loop, timed).

use std::io::{BufRead, Write};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use anyhow::Context;
use rusqlite::params;

use crate::companion::{self, Companions};
use crate::router::{self, ROUTES, Route, Router};
use crate::{ollama, small};

fn pct(v: &mut [f64], p: f64) -> f64 {
    if v.is_empty() {
        return f64::NAN;
    }
    v.sort_by(f64::total_cmp);
    v[((v.len() - 1) as f64 * p).round() as usize]
}

/// The router as zr-host builds it: every example in the file, embedded, the margin fitted.
fn router() -> anyhow::Result<Router> {
    let shared = Arc::new(Mutex::new(Companions::open()));
    let mut r = Router::default();
    r.refresh(&shared, Duration::from_secs(60));
    if r.examples.iter().all(|e| e.embedding.is_none()) {
        anyhow::bail!(
            "no example embedded: is Ollama running with {}?",
            ollama::EMBED_MODEL
        );
    }
    Ok(r)
}

/// Shows unlabelled texts the router routed, newest first, one per text; the label goes on every event with that
/// text and becomes an example.
pub fn label(limit: usize) -> anyhow::Result<()> {
    let db = Companions::file()?;
    let rows: Vec<(i64, String, String, String, i64)> = db
        .prepare(
            "SELECT max(id), text, route, scores, count(*) FROM events
             WHERE text IS NOT NULL AND label IS NULL AND source IN ('desktop', 'headset')
             GROUP BY text ORDER BY max(id) DESC LIMIT ?1",
        )?
        .query_map([limit as i64], |r| {
            Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?))
        })?
        .collect::<rusqlite::Result<_>>()?;
    let done: i64 = db.query_row(
        "SELECT count(DISTINCT text) FROM events WHERE label IS NOT NULL",
        [],
        |r| r.get(0),
    )?;
    println!(
        "{done} texts labelled so far; {} to go here. Routes: ignore (nothing for the pet), local (its behaviour \
         layer has it), small (a choice of its own for the small LLM), claude (Claude should hear of it).",
        rows.len()
    );
    let stdin = std::io::stdin();
    let mut lines = stdin.lock().lines();
    let mut labelled = 0;
    for (id, text, route, scores, count) in rows {
        println!("\n#{id} ({count}x) {text}\n  routed {route}: {scores}");
        print!("  [i]gnore [l]ocal [s]mall [c]laude, Enter = {route}, n = skip, q = quit: ");
        std::io::stdout().flush()?;
        let Some(answer) = lines.next().transpose()? else {
            break;
        };
        let pick = match answer.trim() {
            "" => Route::parse(&route),
            "q" => break,
            "n" => continue,
            a => ROUTES.into_iter().find(|r| r.name().starts_with(a)),
        };
        let Some(pick) = pick else {
            println!("  skipped: {answer:?} isn't a route");
            continue;
        };
        db.execute(
            "UPDATE events SET label = ?1 WHERE text = ?2 AND label IS NULL",
            params![pick.name(), text],
        )?;
        companion::label(&db, id, pick)?;
        labelled += 1;
    }
    println!("\n{labelled} labelled; zr-host takes them in at its next event");
    Ok(())
}

/// R2: each labelled text routed by every other example (its own left out), with the fitted margin.
pub fn eval() -> anyhow::Result<()> {
    let r = router()?;
    let db = Companions::file()?;
    let rows: Vec<(String, String, String, i64)> = db
        .prepare(
            "SELECT text, label, route, count(*) FROM events WHERE label IS NOT NULL AND text IS NOT NULL
             GROUP BY text",
        )?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)))?
        .collect::<rusqlite::Result<_>>()?;
    if rows.is_empty() {
        anyhow::bail!("no labelled events yet: zr-host route-label");
    }
    let mut confusion = [[0usize; 4]; 4];
    let (mut right, mut up, mut down, mut events, mut events_right, mut as_routed) =
        (0, 0, 0, 0, 0, 0);
    let mut ms = Vec::new();
    for (text, label, routed, count) in &rows {
        let truth = Route::parse(label).context("bad label")?;
        let v = match r
            .examples
            .iter()
            .find(|e| &e.text == text)
            .and_then(|e| e.embedding.clone())
        {
            Some(v) => v,
            None => {
                let start = Instant::now();
                let v =
                    ollama::embed(&[format!("classification: {text}")], Duration::from_secs(5))?;
                ms.push(start.elapsed().as_secs_f64() * 1000.0);
                v.into_iter().next().context("no embedding")?
            }
        };
        let d = r.decide(&v, Some(text));
        confusion[truth as usize][d.route as usize] += 1;
        events += *count as usize;
        if Route::parse(routed) == Some(truth) {
            as_routed += 1;
        }
        match d.route.cmp(&truth) {
            std::cmp::Ordering::Equal => {
                right += 1;
                events_right += *count as usize;
            }
            std::cmp::Ordering::Greater => up += 1,
            std::cmp::Ordering::Less => down += 1,
        }
    }
    let n = rows.len();
    println!(
        "{} examples ({} from the user), margin {:.3}",
        r.examples.len(),
        db.query_row(
            "SELECT count(*) FROM router_examples WHERE added_by = 'user'",
            [],
            |r| r.get::<_, i64>(0)
        )?,
        r.threshold
    );
    println!("labelled (rows) against routed (columns), each text left out of the examples:");
    println!(
        "{:>8} {:>7} {:>7} {:>7} {:>7}",
        "", "ignore", "local", "small", "claude"
    );
    for (i, row) in confusion.iter().enumerate() {
        println!(
            "{:>8} {:>7} {:>7} {:>7} {:>7}",
            ROUTES[i].name(),
            row[0],
            row[1],
            row[2],
            row[3]
        );
    }
    let misses = up + down;
    println!(
        "R2: {right}/{n} distinct texts right ({:.0}%; {events_right}/{events} events, {:.0}%); misses {up} up, {down} \
         down ({}); as routed live at the time: {as_routed}/{n}. Criterion: >= 90% on >= 100 events, misses up at \
         least half the time",
        100.0 * right as f64 / n as f64,
        100.0 * events_right as f64 / events.max(1) as f64,
        if misses == 0 {
            "none".to_string()
        } else {
            format!("{:.0}% up", 100.0 * up as f64 / misses as f64)
        }
    );
    println!(
        "  (the margin is fitted on the same examples, labelled texts among them: a slight leak into this score)"
    );
    if !ms.is_empty() {
        println!(
            "  embedding the texts without an example: p50 {:.0} ms, p95 {:.0} ms",
            pct(&mut ms.clone(), 0.5),
            pct(&mut ms, 0.95)
        );
    }
    Ok(())
}

/// R1, R3 and R4's load: for `secs`, an event routed every 250 ms and one sent to the small LLM every 2 s (both far
/// more often than events come), timed. With `ab`, the load runs and rests by turns of that many seconds, each
/// turn printed with its unix ms, so a stream's numbers can be split by them.
pub fn bench(secs: u64, ab: Option<u64>) -> anyhow::Result<()> {
    let r = router()?;
    let db = Companions::file()?;
    let mut texts: Vec<(String, String)> = db
        .prepare(
            "SELECT text, kind FROM events WHERE text IS NOT NULL AND source IN ('desktop', 'headset')
             GROUP BY text ORDER BY max(id) DESC LIMIT 200",
        )?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<rusqlite::Result<_>>()?;
    if texts.len() < 20 {
        // Not enough logged yet: the seed's, with the kind they read as.
        texts.extend(router::seed().into_iter().map(|(_, t)| {
            let kind = if t.contains("window opened") {
                "window_opened"
            } else if t.contains("notification") {
                "notification"
            } else {
                "other"
            };
            (t, kind.to_string())
        }));
    }
    let (mut route_ms, mut small_ms) = (Vec::new(), Vec::new());
    let (mut valid, mut asked, mut late, mut failed) = (0, 0, 0, Vec::new());
    let start = Instant::now();
    let mut on = None;
    let (mut i, mut next_small) = (0usize, Duration::ZERO);
    while start.elapsed() < Duration::from_secs(secs) {
        let now = start.elapsed();
        let load = ab.is_none_or(|t| (now.as_secs() / t).is_multiple_of(2));
        if on != Some(load) {
            on = Some(load);
            let unix = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)?
                .as_millis();
            println!(
                "route-bench: load {} {unix}",
                if load { "on" } else { "off" }
            );
        }
        if !load {
            std::thread::sleep(Duration::from_millis(100));
            continue;
        }
        let (text, kind) = &texts[i % texts.len()];
        i += 1;
        let t = Instant::now();
        match ollama::embed(&[format!("classification: {text}")], Duration::from_secs(2)) {
            Ok(v) => {
                r.decide(&v[0], None);
                route_ms.push(t.elapsed().as_secs_f64() * 1000.0);
            }
            Err(e) => failed.push(format!("router: {e:#}")),
        }
        if now >= next_small {
            next_small = now + Duration::from_secs(2);
            // A longer deadline than zr-host's, to see the tail: over 1.5 s counts as late.
            let (intent, ms) = small::ask(kind, text, Duration::from_secs(5));
            asked += 1;
            small_ms.push(ms);
            if ms > small::DEADLINE.as_secs_f64() * 1000.0 {
                late += 1;
            }
            match intent {
                Ok(_) => valid += 1,
                Err(e) => failed.push(format!("small: {e:#}")),
            }
        }
        std::thread::sleep(Duration::from_millis(250).saturating_sub(t.elapsed()));
    }
    let n = route_ms.len();
    println!(
        "R1 router: {n} routed, p50 {:.1} ms, p95 {:.1} ms, max {:.1} ms (criterion p95 <= 60 ms with multi 6)",
        pct(&mut route_ms, 0.5),
        pct(&mut route_ms, 0.95),
        route_ms.last().copied().unwrap_or(f64::NAN)
    );
    println!(
        "R3 small LLM ({}): {valid}/{asked} valid intents, p50 {:.0} ms, p95 {:.0} ms, max {:.0} ms, {late} over 1.5 s \
         (criterion: all valid, p95 <= 1.5 s with multi 6)",
        small::MODEL,
        pct(&mut small_ms, 0.5),
        pct(&mut small_ms, 0.95),
        small_ms.last().copied().unwrap_or(f64::NAN)
    );
    failed.sort();
    failed.dedup();
    for f in failed.iter().take(5) {
        println!("  failed: {f}");
    }
    Ok(())
}
