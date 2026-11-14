//! The router (companions spec, Router; slice 2): per event, before anything above the pet's behaviour layer sees
//! it, whether it is ignored, left to the headset's behaviour layer, sent to the small LLM or to Claude. An event
//! becomes a sentence (what happened, then a short line of state, logged and given to the small LLM); what happened
//! is embedded by `nomic-embed-text` (the state line in it only blurred the routes: see router-seed.tsv); each route
//! scores the mean similarity of its best two labelled examples, the best route wins, and a thin margin over the next
//! sends it one route up. The margin is fitted on the examples themselves (each left out in turn), not guessed.
//! With Ollama down, a fixed table routes instead.
//!
//! The sentence is built from what an event carries after the policy, so an app_id at most: never a title, a
//! summary or a body.

use std::collections::HashMap;
use std::sync::mpsc::{self, Sender};
use std::time::{Duration, Instant};

use serde_json::{Value, json};

use crate::companion::Shared;
use crate::{ollama, small};

/// Lowest to highest: escalation goes one to the right.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum Route {
    Ignore,
    Local,
    Small,
    Claude,
}

pub const ROUTES: [Route; 4] = [Route::Ignore, Route::Local, Route::Small, Route::Claude];

impl Route {
    pub fn name(self) -> &'static str {
        match self {
            Route::Ignore => "ignore",
            Route::Local => "local",
            Route::Small => "small",
            Route::Claude => "claude",
        }
    }

    pub fn parse(s: &str) -> Option<Route> {
        ROUTES.into_iter().find(|r| r.name() == s)
    }

    fn up(self) -> Route {
        match self {
            Route::Ignore => Route::Local,
            Route::Local => Route::Small,
            _ => Route::Claude,
        }
    }
}

/// Hand-written seed examples, `route<TAB>text`: the router's first labels, before the user's and Claude's.
pub const SEED: &str = include_str!("router-seed.tsv");

pub fn seed() -> Vec<(Route, String)> {
    SEED.lines()
        .filter(|l| !l.trim().is_empty() && !l.starts_with('#'))
        .filter_map(|l| {
            let (r, t) = l.split_once('\t')?;
            Some((Route::parse(r.trim())?, t.trim().to_string()))
        })
        .collect()
}

/// What happened, from a router text: the part before the state line (all of a seed's text).
pub fn event_part(text: &str) -> &str {
    text.split_once(STATE_START).map_or(text, |(e, _)| e)
}

const STATE_START: &str = ". In the ";

/// nomic-embed-text's prefix for texts compared as categories, on what happened.
pub fn prefixed(text: &str) -> String {
    format!("classification: {}", event_part(text))
}

/// What happened, as the router and the small LLM read it. Opposites are worded apart (opened / went away, started /
/// ended): the embedding hardly tells "opened" from "closed".
pub fn describe(kind: &str, body: &Value) -> String {
    let app = body["app_id"]
        .as_str()
        .filter(|a| !a.is_empty())
        .unwrap_or("an app");
    let name = body["name"].as_str().unwrap_or("another");
    match kind {
        "window_opened" if body["shown"].as_bool() == Some(true) => {
            format!("a new {app} window opened on a panel")
        }
        "window_opened" => format!("a new {app} window opened on the desktop"),
        "window_closed" => format!("the {app} window went away, closed"),
        "notification" => format!("a notification from {app}"),
        "media_started" => format!("music or video started playing in {app}"),
        "media_stopped" => format!("the music ended, {app} went quiet"),
        "theme_changed" => format!("the desktop theme changed to {name}"),
        "environment_changed" => format!("the user moved to the {name} environment"),
        "beckoned" => "the user held a hand out low to call the fox over".into(),
        "stroked" => "the user is stroking the fox's back".into(),
        "poked" => "the user poked the fox with the ray".into(),
        "threw_ball" => "the user threw the ball for the fox".into(),
        "attended" => "the user has been looking at the fox for a while".into(),
        "returned" => "the user came back after being away".into(),
        other => other.replace('_', " "),
    }
}

/// Where the user is and what the companions are doing, in words (an embedding reads words better than numbers),
/// from the states the headset last sent: the fox's, then iris's once the headset has sent hers (avatar spec, the
/// stack for two). The router matches only what happened, before it (`event_part`); the small LLM and Claude read it.
pub fn state_line(pet: &Value, iris: &Value) -> String {
    let fox = fox_line(pet);
    if iris.is_null() {
        return format!("{fox}.");
    }
    format!("{fox}; {}.", iris_line(iris))
}

/// iris: asleep without her session, in the core, or out and what she does; lonely or curious when she is.
fn iris_line(state: &Value) -> String {
    let s = &state["state"];
    if s["present"] == false {
        return "iris is asleep".into();
    }
    let doing = match s["behaviour"].as_str().unwrap_or("in") {
        "in" => "in the core",
        "out" => "coming out of the core",
        "leave" => "going back into the core",
        "follow" => "moving to a new place by the user",
        "watch" => "out, watching the user work at a panel",
        "greet" => "out, greeting the user",
        "investigate" => "out, looking into something new",
        "come" => "coming to the user's hand",
        "intent" => "out, busy with something she was asked",
        "play" => "out, playing fetch with the fox",
        _ => "out, standing by the user",
    };
    let need = |k: &str| s[k].as_f64().unwrap_or(0.5);
    let mut moods = Vec::new();
    if need("company") > 0.7 {
        moods.push("lonely");
    }
    if need("curiosity") > 0.55 {
        moods.push("curious");
    }
    if moods.is_empty() {
        format!("iris is {doing}")
    } else {
        format!("iris is {doing}, {}", moods.join(" and "))
    }
}

fn fox_line(state: &Value) -> String {
    let s = &state["state"];
    let doing = match s["behaviour"].as_str().unwrap_or("rest") {
        "follow" => "following the user",
        "watch" => "watching the user work at a panel",
        "greet" => "greeting the user",
        "explore" => "exploring the deck",
        "play" => "playing with the user",
        "sleep" => "asleep",
        "investigate" => "looking into something new",
        "come" => "coming to the user's hand",
        "petted" => "being petted",
        "intent" => "busy with something it chose",
        "fetch" => "fetching the ball the user threw",
        _ => "resting by the user",
    };
    let need = |k: &str| s[k].as_f64().unwrap_or(0.5);
    let mut moods = Vec::new();
    if need("energy") < 0.25 {
        moods.push("tired");
    } else if need("energy") > 0.85 {
        moods.push("lively");
    }
    if need("curiosity") > 0.55 {
        moods.push("curious");
    }
    if need("affection") < 0.3 {
        moods.push("lonely");
    }
    if need("play") > 0.5 {
        moods.push("playful");
    }
    let place = s["environment"]
        .as_str()
        .filter(|e| !e.is_empty())
        .unwrap_or("Hub");
    let mood = if moods.is_empty() {
        String::new()
    } else {
        format!(", {}", moods.join(" and "))
    };
    format!("In the {place}; the fox is {doing}{mood}")
}

pub struct Example {
    pub id: i64,
    pub route: Route,
    pub text: String,
    pub embedding: Option<Vec<f32>>,
}

/// A routed event: the route taken, the one nearest, each route's score and the margin.
#[derive(Clone, Debug)]
pub struct Decision {
    pub route: Route,
    pub nearest: Route,
    pub scores: [f32; 4],
    pub margin: f32,
    pub ms: f64,
    /// Why the fixed table routed it instead (Ollama down or slow).
    pub fallback: Option<String>,
}

impl Decision {
    pub fn json(&self) -> Value {
        if let Some(why) = &self.fallback {
            return json!({"fallback": why, "ms": round(self.ms)});
        }
        let mut m = serde_json::Map::new();
        for (r, s) in ROUTES.iter().zip(self.scores) {
            m.insert(r.name().into(), json!(round(s as f64 * 100.0) / 100.0));
        }
        m.insert("nearest".into(), json!(self.nearest.name()));
        m.insert(
            "margin".into(),
            json!(round(self.margin as f64 * 100.0) / 100.0),
        );
        m.insert("escalated".into(), json!(self.route != self.nearest));
        m.insert("ms".into(), json!(round(self.ms)));
        Value::Object(m)
    }
}

fn round(v: f64) -> f64 {
    (v * 10.0).round() / 10.0
}

/// The fixed table for when Ollama isn't there: desktop events to the behaviour layer, the rest ignored.
pub fn fallback(source: &str) -> Route {
    if source == "desktop" {
        Route::Local
    } else {
        Route::Ignore
    }
}

/// How the examples route when each is left out in turn (the same text left out with it), and the escalation
/// margin that result implies.
#[derive(Clone, Copy)]
pub struct Fit {
    pub threshold: f32,
    pub right: usize,
    pub up: usize,
    pub down: usize,
    pub total: usize,
}

#[derive(Default)]
pub struct Router {
    pub examples: Vec<Example>,
    pub threshold: f32,
}

/// An embedding call's deadline while routing: past it the event takes the fixed table, so a stuck Ollama delays
/// a desktop event's trip to the headset by this much at most.
pub const EMBED_DEADLINE: Duration = Duration::from_millis(250);
/// Loading the model on the first call takes seconds.
const WARM_DEADLINE: Duration = Duration::from_secs(30);

impl Router {
    /// Each route's score for `v`: the mean similarity of its best two examples (its only one if it has one), -1 if
    /// none. `skip` leaves out examples of that event (whatever their state line).
    pub fn scores(&self, v: &[f32], skip: Option<&str>) -> [f32; 4] {
        let mut best = [[f32::NEG_INFINITY; 2]; 4];
        for e in &self.examples {
            let Some(emb) = &e.embedding else { continue };
            if skip.is_some_and(|s| event_part(s) == event_part(&e.text)) {
                continue;
            }
            let s: f32 = emb.iter().zip(v).map(|(a, b)| a * b).sum();
            let b = &mut best[e.route as usize];
            if s > b[0] {
                b[1] = b[0];
                b[0] = s;
            } else if s > b[1] {
                b[1] = s;
            }
        }
        best.map(|[a, b]| match (a.is_finite(), b.is_finite()) {
            (true, true) => (a + b) / 2.0,
            (true, false) => a,
            _ => -1.0,
        })
    }

    pub fn decide(&self, v: &[f32], skip: Option<&str>) -> Decision {
        let scores = self.scores(v, skip);
        let mut order: Vec<usize> = (0..4).collect();
        order.sort_by(|&a, &b| scores[b].total_cmp(&scores[a]));
        let nearest = ROUTES[order[0]];
        let margin = scores[order[0]] - scores[order[1]];
        Decision {
            route: if margin < self.threshold {
                nearest.up()
            } else {
                nearest
            },
            nearest,
            scores,
            margin,
            ms: 0.0,
            fallback: None,
        }
    }

    /// Leaves each example out in turn and picks, of the margins at which misses go up at least as often as down
    /// (spec R2), the one routing the most right (the smallest of those); if none does, the one closest to it.
    pub fn fit(&mut self) -> Fit {
        let left_out: Vec<(Route, Route, f32)> = self
            .examples
            .iter()
            .filter_map(|e| {
                let d = self.decide(e.embedding.as_ref()?, Some(&e.text));
                Some((e.route, d.nearest, d.margin))
            })
            .collect();
        let mut candidates: Vec<f32> = left_out.iter().map(|x| x.2 + 1e-4).collect();
        candidates.push(0.0);
        candidates.sort_by(f32::total_cmp);
        let at = |t: f32| {
            let mut f = Fit {
                threshold: t,
                right: 0,
                up: 0,
                down: 0,
                total: left_out.len(),
            };
            for &(truth, nearest, margin) in &left_out {
                let r = if margin < t { nearest.up() } else { nearest };
                match r.cmp(&truth) {
                    std::cmp::Ordering::Equal => f.right += 1,
                    std::cmp::Ordering::Greater => f.up += 1,
                    std::cmp::Ordering::Less => f.down += 1,
                }
            }
            f
        };
        let fits: Vec<Fit> = candidates.iter().map(|&t| at(t)).collect();
        let fit = fits
            .iter()
            .filter(|f| f.down <= f.up)
            .max_by_key(|f| (f.right, std::cmp::Reverse(f.threshold.to_bits())))
            .or_else(|| {
                fits.iter()
                    .min_by_key(|f| (f.down as i64 - f.up as i64, -(f.right as i64)))
            })
            .copied()
            .unwrap_or_else(|| at(0.0));
        self.threshold = fit.threshold;
        fit
    }

    /// Embeds the examples that have none yet; true if all have one.
    fn embed_missing(&mut self, deadline: Duration) -> anyhow::Result<Vec<(i64, Vec<f32>)>> {
        let missing: Vec<usize> = (0..self.examples.len())
            .filter(|&i| self.examples[i].embedding.is_none())
            .collect();
        if missing.is_empty() {
            return Ok(Vec::new());
        }
        let texts: Vec<String> = missing
            .iter()
            .map(|&i| prefixed(&self.examples[i].text))
            .collect();
        let vectors = ollama::embed(&texts, deadline)?;
        let mut done = Vec::new();
        for (i, v) in missing.into_iter().zip(vectors) {
            done.push((self.examples[i].id, v.clone()));
            self.examples[i].embedding = Some(v);
        }
        Ok(done)
    }

    /// Routes `text`; Ollama failing, the fixed table does.
    pub fn route(&self, text: &str, source: &str) -> Decision {
        let start = Instant::now();
        let ms = || start.elapsed().as_secs_f64() * 1000.0;
        let ready = self.examples.iter().any(|e| e.embedding.is_some());
        let embedded = if ready {
            ollama::embed(&[prefixed(text)], EMBED_DEADLINE)
        } else {
            Err(anyhow::anyhow!("no examples embedded yet"))
        };
        match embedded {
            Ok(v) => {
                let mut d = self.decide(&v[0], None);
                d.ms = ms();
                d
            }
            Err(e) => Decision {
                route: fallback(source),
                nearest: fallback(source),
                scores: [0.0; 4],
                margin: 0.0,
                ms: ms(),
                fallback: Some(format!("{e:#}")),
            },
        }
    }

    /// Takes in the file's examples when they changed (the user's labels and Claude's), embeds any without one, and
    /// refits when anything changed.
    pub fn refresh(&mut self, companions: &Shared, deadline: Duration) {
        let (keys, after) = {
            let c = companions.lock().unwrap();
            (
                c.example_keys(),
                self.examples.iter().map(|e| e.id).max().unwrap_or(0),
            )
        };
        let mut changed = false;
        match keys {
            // A label replaces the event's earlier example, and SQLite may give the new row the old one's id
            // (companion::label), so rows are compared, not ids: any difference reloads them all, embeddings
            // kept by text.
            Some(keys) => {
                let same = keys.len() == self.examples.len()
                    && self.examples.iter().all(|x| {
                        keys.get(&x.id)
                            .is_some_and(|(r, t)| r == x.route.name() && *t == x.text)
                    });
                if !same {
                    let mut known: HashMap<String, Vec<f32>> = self
                        .examples
                        .drain(..)
                        .filter_map(|x| Some((x.text, x.embedding?)))
                        .collect();
                    let mut fresh = companions.lock().unwrap().examples_after(0);
                    let mut kept = Vec::new();
                    for e in &mut fresh {
                        if e.embedding.is_none()
                            && let Some(v) = known.remove(&e.text)
                        {
                            kept.push((e.id, v.clone()));
                            e.embedding = Some(v);
                        }
                    }
                    let c = companions.lock().unwrap();
                    for (id, v) in &kept {
                        c.set_embedding(*id, v);
                    }
                    self.examples = fresh;
                    changed = true;
                }
            }
            // No file: the seed, once.
            None => {
                let new = companions.lock().unwrap().examples_after(after);
                changed = !new.is_empty();
                self.examples.extend(new);
            }
        }
        match self.embed_missing(deadline) {
            Ok(done) if !done.is_empty() => {
                changed = true;
                let c = companions.lock().unwrap();
                for (id, v) in &done {
                    c.set_embedding(*id, v);
                }
            }
            Ok(_) => {}
            Err(e) => {
                if changed {
                    println!("router: examples not embedded: {e:#}");
                }
            }
        }
        if changed && self.examples.iter().any(|e| e.embedding.is_some()) {
            let f = self.fit();
            println!(
                "router: {} examples; each left out: {}/{} right, misses {} up and {} down; escalating under a margin of {:.3}",
                self.examples.len(),
                f.right,
                f.total,
                f.up,
                f.down,
                f.threshold
            );
        }
    }
}

/// An event waiting to be routed.
pub struct Pending {
    pub source: &'static str,
    pub kind: String,
    pub body: Value,
}

/// Routes events on a thread of its own, so no lock is held while Ollama answers: each is logged with its route,
/// scores and text, a desktop event not ignored goes on to the headset, and one routed `small` to the small LLM.
/// Events routed `claude` go on to the bridge (herdr.rs).
pub fn start(companions: Shared) -> Sender<Pending> {
    let (tx, rx) = mpsc::channel::<Pending>();
    ollama::keep_warm(small::MODEL);
    let small = small::start(companions.clone());
    std::thread::spawn(move || {
        let mut router = Router::default();
        router.refresh(&companions, WARM_DEADLINE);
        if router.examples.iter().all(|e| e.embedding.is_none()) {
            println!("router: Ollama not answering; events take the fixed table until it does");
        }
        for p in rx {
            router.refresh(&companions, EMBED_DEADLINE);
            let state = companions.lock().unwrap().state_line();
            let text = format!("{}. {state}", describe(&p.kind, &p.body));
            let d = router.route(&text, p.source);
            let id =
                companions
                    .lock()
                    .unwrap()
                    .routed(p.source, &p.kind, p.body.clone(), &text, &d);
            println!(
                "router: {} {:?} → {}{} in {:.0} ms",
                p.source,
                text,
                d.route.name(),
                d.fallback
                    .as_ref()
                    .map(|_| " (fixed table)".to_string())
                    .unwrap_or_else(|| format!(" (margin {:.3})", d.margin)),
                d.ms
            );
            if d.route == Route::Claude {
                companions.lock().unwrap().tell_claude(id, &text);
            }
            if d.route == Route::Small {
                let _ = small.send(small::Ask {
                    event: id,
                    kind: p.kind,
                    body: p.body,
                    text,
                });
            }
        }
    });
    tx
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ex(id: i64, route: Route, v: [f32; 2]) -> Example {
        let n = (v[0] * v[0] + v[1] * v[1]).sqrt();
        Example {
            id,
            route,
            text: format!("e{id}"),
            embedding: Some(vec![v[0] / n, v[1] / n]),
        }
    }

    #[test]
    fn the_seed_parses_with_every_route() {
        let s = seed();
        assert!(s.len() >= 30);
        for r in ROUTES {
            assert!(
                s.iter().filter(|e| e.0 == r).count() >= 4,
                "{} has too few seeds",
                r.name()
            );
        }
        let mut texts: Vec<&String> = s.iter().map(|e| &e.1).collect();
        texts.sort();
        texts.dedup();
        assert_eq!(texts.len(), s.len(), "seed texts must be unique");
    }

    #[test]
    fn best_two_per_route_and_a_thin_margin_goes_up() {
        let mut r = Router {
            examples: vec![
                ex(1, Route::Local, [1.0, 0.0]),
                ex(2, Route::Local, [0.9, 0.1]),
                ex(3, Route::Small, [0.0, 1.0]),
                ex(4, Route::Small, [0.1, 0.9]),
            ],
            threshold: 0.0,
        };
        let d = r.decide(&[1.0, 0.0], None);
        assert_eq!(d.route, Route::Local);
        assert!(
            d.scores[Route::Ignore as usize] < 0.0,
            "no examples: never wins"
        );
        let mid = std::f32::consts::FRAC_1_SQRT_2;
        let d = r.decide(&[mid, mid], None);
        assert!(d.margin < 0.05);
        r.threshold = 0.05;
        let d = r.decide(&[mid + 0.01, mid - 0.01], None);
        assert_eq!(d.nearest, Route::Local);
        assert_eq!(d.route, Route::Small, "thin margin: one route up");
    }

    #[test]
    fn the_fitted_margin_turns_misses_up() {
        // A local example sits among the ignore ones: left out, it routes ignore (down) unless escalated.
        let mut r = Router {
            examples: vec![
                ex(1, Route::Ignore, [1.0, 0.0]),
                ex(2, Route::Ignore, [1.0, 0.05]),
                ex(3, Route::Local, [1.0, 0.1]),
                ex(4, Route::Local, [0.0, 1.0]),
                ex(5, Route::Local, [0.05, 1.0]),
            ],
            threshold: 0.0,
        };
        // Unescalated, 4 right and e3 down. Escalating e2, nearest e3 and so the thinnest margin, sends it up: 3
        // right, 1 up, 1 down, the best that meets the rule (escalating e3 too, at ~0.85, gets none right).
        let f = r.fit();
        assert_eq!((f.right, f.up, f.down), (3, 1, 1));
        assert!(f.threshold > 0.0);
        assert_eq!(r.decide(&[1.0, 0.0], None).route, Route::Ignore);
    }

    #[test]
    fn the_text_carries_no_titles_and_reads_the_state() {
        let t = describe(
            "window_opened",
            &json!({"app_id": "firefox", "window": 3, "shown": true}),
        );
        assert_eq!(t, "a new firefox window opened on a panel");
        assert_eq!(
            event_part(&format!("{t}. {}", state_line(&Value::Null, &Value::Null))),
            t
        );
        assert_eq!(prefixed(&t), format!("classification: {t}"));
        assert_eq!(
            describe("notification", &json!({})),
            "a notification from an app"
        );
        let s = state_line(
            &json!({"state": {"behaviour": "sleep", "energy": 0.1, "curiosity": 0.2,
                                               "affection": 0.6, "play": 0.7, "environment": "Void"}}),
            &Value::Null,
        );
        assert_eq!(s, "In the Void; the fox is asleep, tired and playful.");
        assert_eq!(
            state_line(&Value::Null, &Value::Null),
            "In the Hub; the fox is resting by the user."
        );
        let iris = |st: Value| state_line(&Value::Null, &json!({"state": st}));
        assert_eq!(
            iris(json!({"behaviour": "watch", "company": 0.8, "curiosity": 0.2, "present": true})),
            "In the Hub; the fox is resting by the user; iris is out, watching the user work at a panel, lonely."
        );
        assert_eq!(
            iris(json!({"behaviour": "in", "present": false})),
            "In the Hub; the fox is resting by the user; iris is asleep."
        );
    }

    #[test]
    fn ollama_down_takes_the_fixed_table() {
        let r = Router::default();
        let d = r.route("a notification from slack", "desktop");
        assert_eq!(d.route, Route::Local);
        assert!(d.fallback.is_some());
        assert_eq!(
            r.route("the user poked the fox", "headset").route,
            Route::Ignore
        );
    }
}
