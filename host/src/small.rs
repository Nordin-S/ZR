//! The small LLM (companions spec, Small LLM; slice 2): qwen3.5 via Ollama, for events the router sends `small`,
//! the choices the companions' behaviour tables have no entry for. It picks who acts, the fox or iris (avatar spec,
//! the stack for two; iris only while her session is up), and what. Its answer is held to a JSON schema that admits
//! only intents that companion can carry out, so it is one of those or nothing, and checked again here. One call at a time:
//! events arriving meanwhile are coalesced to the newest, and a call over the deadline is dropped, the event left
//! to the behaviour layer (`local`), which the headset already gave it.

use std::sync::mpsc::{self, Receiver, Sender};
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::companion::{IRIS, PET, Shared};
use crate::ollama;

/// Picked by R3/R4, 0.8b first (spec).
pub const MODEL: &str = "qwen3.5:0.8b";
pub const DEADLINE: Duration = Duration::from_millis(1500);
const TEMPERATURE: f32 = 0.2;

pub const TARGETS: [&str; 3] = ["user", "event", "rail"];
pub const BEHAVIOURS: [&str; 4] = ["rest", "explore", "play", "sleep"];
pub const EMOTES: [&str; 10] = [
    "chirp",
    "query",
    "content",
    "sigh",
    "ears_perk",
    "ears_flat",
    "tail_wag",
    "play_bow",
    "stretch",
    "look_around",
];

/// Who the pet is: the persona's part Claude writes (spec: short), and may rewrite with `companion_persona`.
pub const CHARACTER: &str = "You are a small fox made of light, a pet who lives with your person in their VR space: \
a deck round a glowing core (the Hub) or an endless floor (the Void). You don't speak. Be gentle and brief, and \
keep out of your person's way while they work.";

/// Who iris is: her persona's part Claude writes (`companion_persona` with `iris`).
pub const IRIS_CHARACTER: &str = "iris is the person's AI, given a body of light: a figure of dark glass and amber \
lines who lives in the glowing core. She doesn't speak yet. She comes out to keep them company or to look into \
something with them, and goes back in when they need to work undisturbed.";

/// iris's targets to look at. Her intents have names of their own rather than a `companion` field beside the fox's:
/// at ~50-65 ms a token under constraint, that field's ten tokens made every answer, the fox's too, about 1 s
/// slower (`route-bench`, 2026-11-13). `parse` maps each back to the intent the headset takes.
pub const IRIS_TARGETS: [&str; 2] = ["user", "event"];
/// Her behaviours in a plan's steps (`plan.rs`) and as the headset takes them.
pub const IRIS_BEHAVIOURS: [&str; 2] = ["out", "in"];
/// Her gestures (slice 4): captured clips, but the nod, which is her look's.
pub const IRIS_GESTURES: [&str; 4] = ["wave", "nod", "shrug", "look"];

/// What each can do: fixed, since the schema holds the answer to these whatever the characters say.
const FOX_CHOICES: &str = "The fox can: go_to: walk to the user, to where the event happened (event), or to the \
deck's edge (rail). look_at: look at one of those for a few seconds. behave: rest, explore, play or sleep for a \
while. emote: a sound (chirp, query, content, sigh) or a gesture (ears_perk, ears_flat, tail_wag, play_bow, \
stretch, look_around). wait: stay where it is.";
const IRIS_CHOICES: &str = "Or iris answers it instead: iris_out: she comes out of the core. iris_in: she goes \
back into it. iris_come: she comes to the user. iris_look: she looks at the user or where the event happened \
(event) for a few seconds. iris_gesture: she waves, nods, shrugs or shades her eyes to look (look). iris_wait: she \
stays as she is.";

/// The system prompt: who each companion is and what it can do; iris only while she can act.
pub fn persona(fox: &str, iris: Option<&str>) -> String {
    match iris {
        None => format!(
            "{fox} {FOX_CHOICES}\nSomething just happened; pick the one thing the fox does next."
        ),
        Some(iris) => format!(
            "Two companions live with the person in their VR space.\nThe fox: {fox}\n{FOX_CHOICES}\n\
             iris: {iris}\n{IRIS_CHOICES}\nSomething just happened; pick which of them answers it and the one \
             thing it does next."
        ),
    }
}

/// Whether the event has a place to go to or look at: a window's panel or a notification's toast.
pub fn has_place(kind: &str) -> bool {
    matches!(kind, "window_opened" | "notification")
}

fn targets(place: bool) -> Vec<&'static str> {
    TARGETS
        .into_iter()
        .filter(|&t| place || t != "event")
        .collect()
}

fn iris_targets(place: bool) -> Vec<&'static str> {
    IRIS_TARGETS
        .into_iter()
        .filter(|&t| place || t != "event")
        .collect()
}

/// The schema the answer is held to: one object per intent, each with only its own fields; iris's while she can act.
pub fn schema(place: bool, iris: bool) -> Value {
    let target = json!({"type": "string", "enum": targets(place)});
    let seconds = json!({"type": "integer", "minimum": 1, "maximum": 15});
    let one = |name: &str, props: Value| {
        let mut required = vec![json!("intent")];
        let mut properties = serde_json::Map::new();
        properties.insert("intent".into(), json!({"const": name}));
        if let Value::Object(p) = props {
            for (k, v) in p {
                required.push(json!(k));
                properties.insert(k, v);
            }
        }
        json!({"type": "object", "properties": properties, "required": required, "additionalProperties": false})
    };
    let mut any = vec![
        one("go_to", json!({"target": target})),
        one("look_at", json!({"target": target, "seconds": seconds})),
        one(
            "behave",
            json!({"behaviour": {"type": "string", "enum": BEHAVIOURS}, "seconds": seconds}),
        ),
        one(
            "emote",
            json!({"emote": {"type": "string", "enum": EMOTES}}),
        ),
        one("wait", json!({"seconds": seconds})),
    ];
    if iris {
        let look = json!({"type": "string", "enum": iris_targets(place)});
        any.extend([
            one("iris_out", json!({})),
            one("iris_in", json!({})),
            one("iris_come", json!({})),
            one("iris_look", json!({"target": look, "seconds": seconds})),
            one(
                "iris_gesture",
                json!({"gesture": {"type": "string", "enum": IRIS_GESTURES}}),
            ),
            one("iris_wait", json!({"seconds": seconds})),
        ]);
    }
    json!({ "anyOf": any })
}

/// The answer as the companion and an intent it can carry out, or why it isn't one.
pub fn parse(answer: &str, place: bool, iris: bool) -> anyhow::Result<(i64, Value)> {
    let a: Value = serde_json::from_str(answer).context("not JSON")?;
    let field = |k: &str| a[k].as_str().with_context(|| format!("no {k}"));
    let one_of = |k: &str, allowed: &[&str]| -> anyhow::Result<String> {
        let v = field(k)?;
        if !allowed.contains(&v) {
            bail!("{k} {v:?} isn't one it can do");
        }
        Ok(v.to_string())
    };
    let seconds = || -> anyhow::Result<i64> {
        let s = a["seconds"].as_i64().context("no seconds")?;
        if !(1..=15).contains(&s) {
            bail!("seconds {s} out of 1-15");
        }
        Ok(s)
    };
    let intent = field("intent")?;
    if let Some(her) = intent.strip_prefix("iris_") {
        if !iris {
            bail!("iris can't act now");
        }
        return Ok((
            IRIS,
            match her {
                "out" | "in" => json!({"intent": "behave", "behaviour": her}),
                "come" => json!({"intent": "go_to", "target": "user"}),
                "look" => {
                    json!({"intent": "look_at", "target": one_of("target", &iris_targets(place))?,
                           "seconds": seconds()?})
                }
                "gesture" => {
                    json!({"intent": "gesture", "gesture": one_of("gesture", &IRIS_GESTURES)?})
                }
                "wait" => json!({"intent": "wait", "seconds": seconds()?}),
                _ => bail!("intent {intent:?} isn't one iris can do"),
            },
        ));
    }
    Ok((
        PET,
        match intent {
            "go_to" => json!({"intent": intent, "target": one_of("target", &targets(place))?}),
            "look_at" => {
                json!({"intent": intent, "target": one_of("target", &targets(place))?, "seconds": seconds()?})
            }
            "behave" => {
                json!({"intent": intent, "behaviour": one_of("behaviour", &BEHAVIOURS)?, "seconds": seconds()?})
            }
            "emote" => json!({"intent": intent, "emote": one_of("emote", &EMOTES)?}),
            "wait" => json!({"intent": intent, "seconds": seconds()?}),
            other => bail!("intent {other:?} isn't one it can do"),
        },
    ))
}

/// One call: the companion and its intent, and how long it took. `iris` is her character while she can act.
pub fn ask(
    kind: &str,
    text: &str,
    fox: &str,
    iris: Option<&str>,
    deadline: Duration,
) -> (anyhow::Result<(i64, Value)>, f64) {
    let start = Instant::now();
    let place = has_place(kind);
    let system = persona(fox, iris);
    let answer = ollama::chat(
        MODEL,
        &system,
        text,
        &schema(place, iris.is_some()),
        TEMPERATURE,
        64,
        deadline,
    );
    let ms = start.elapsed().as_secs_f64() * 1000.0;
    (answer.and_then(|a| parse(&a, place, iris.is_some())), ms)
}

/// An event routed `small`.
pub struct Ask {
    pub event: i64,
    pub kind: String,
    pub body: Value,
    pub text: String,
}

pub fn start(companions: Shared) -> Sender<Ask> {
    let (tx, rx) = mpsc::channel::<Ask>();
    std::thread::spawn(move || run(companions, rx));
    tx
}

fn run(companions: Shared, rx: Receiver<Ask>) {
    while let Ok(mut a) = rx.recv() {
        while let Ok(newer) = rx.try_recv() {
            companions
                .lock()
                .unwrap()
                .note(a.event, json!({"small": "coalesced", "route": "local"}));
            a = newer;
        }
        let (fox, iris) = {
            let c = companions.lock().unwrap();
            (
                c.character(PET),
                c.iris_present().then(|| c.character(IRIS)),
            )
        };
        let (intent, ms) = ask(&a.kind, &a.text, &fox, iris.as_deref(), DEADLINE);
        let ms = (ms * 10.0).round() / 10.0;
        let mut c = companions.lock().unwrap();
        match intent {
            Ok((who, intent)) => {
                println!(
                    "small: event {} → companion {who} {intent} in {ms:.0} ms",
                    a.event
                );
                c.intend(a.event, &a.kind, &a.body, who, intent, ms, &a.text);
            }
            Err(e) => {
                println!(
                    "small: event {} left local after {ms:.0} ms: {e:#}",
                    a.event
                );
                c.note(
                    a.event,
                    json!({"small": format!("{e:#}"), "small_ms": ms, "route": "local"}),
                );
                c.error("the small LLM failed");
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_intents_it_can_carry_out() {
        let pet =
            |a: &str, place: bool| parse(a, place, false).map(|(w, i)| (assert_eq!(w, PET), i).1);
        assert_eq!(
            pet(r#"{"intent":"go_to","target":"event"}"#, true).unwrap()["target"],
            "event"
        );
        assert!(
            pet(r#"{"intent":"go_to","target":"event"}"#, false).is_err(),
            "no place to go to"
        );
        assert!(pet(r#"{"intent":"emote","emote":"bark"}"#, true).is_err());
        assert!(pet(r#"{"intent":"wait","seconds":40}"#, true).is_err());
        assert!(pet(r#"{"intent":"fly"}"#, true).is_err());
        assert!(pet("not json", true).is_err());
        let b = pet(
            r#"{"intent":"behave","behaviour":"play","seconds":8,"extra":1}"#,
            true,
        )
        .unwrap();
        assert_eq!(
            b,
            json!({"intent": "behave", "behaviour": "play", "seconds": 8})
        );
    }

    #[test]
    fn iris_acts_only_while_she_can_and_only_as_she_can() {
        let out = r#"{"intent":"iris_out"}"#;
        assert!(parse(out, true, false).is_err(), "her session is down");
        assert_eq!(
            parse(out, true, true).unwrap(),
            (IRIS, json!({"intent": "behave", "behaviour": "out"}))
        );
        for bad in [
            r#"{"intent":"iris_sleep"}"#,
            r#"{"intent":"iris_gesture","gesture":"tail_wag"}"#,
            r#"{"intent":"iris_look","target":"rail","seconds":3}"#,
        ] {
            assert!(parse(bad, true, true).is_err(), "{bad}");
        }
        assert!(
            parse(
                r#"{"intent":"iris_look","target":"event","seconds":3}"#,
                false,
                true
            )
            .is_err(),
            "no place to look at"
        );
        assert_eq!(
            parse(r#"{"intent":"iris_come"}"#, true, true).unwrap(),
            (IRIS, json!({"intent": "go_to", "target": "user"}))
        );
        assert_eq!(
            parse(r#"{"intent":"iris_gesture","gesture":"nod"}"#, true, true).unwrap(),
            (IRIS, json!({"intent": "gesture", "gesture": "nod"}))
        );
        assert!(!schema(true, false).to_string().contains("iris_"));
        assert!(schema(true, true).to_string().contains("iris_"));
        assert!(!persona("a fox", None).contains("iris"));
        assert!(persona("a fox", Some("iris, light")).contains("iris, light"));
    }

    #[test]
    fn the_schema_has_no_event_target_without_a_place() {
        let s = schema(false, true).to_string();
        assert!(!s.contains("\"event\""));
        assert!(schema(true, true).to_string().contains("\"event\""));
    }
}
