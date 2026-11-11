//! The small LLM (companions spec, Small LLM; slice 2): qwen3.5 via Ollama, for events the router sends `small`,
//! the choices the pet's behaviour table has no entry for. Its answer is held to a JSON schema that admits only
//! intents the pet can carry out, so it is one of those or nothing, and checked again here. One call at a time:
//! events arriving meanwhile are coalesced to the newest, and a call over the deadline is dropped, the event left
//! to the behaviour layer (`local`), which the headset already gave it.

use std::sync::mpsc::{self, Receiver, Sender};
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::companion::Shared;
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

/// What it can do: fixed, since the schema holds the answer to these whatever the character says.
const CHOICES: &str = "Something just happened; pick the one thing you do next. go_to: walk to the user, to where \
the event happened (event), or to the deck's edge (rail). look_at: look at one of those for a few seconds. behave: \
rest, explore, play or sleep for a while. emote: a sound (chirp, query, content, sigh) or a gesture (ears_perk, \
ears_flat, tail_wag, play_bow, stretch, look_around). wait: stay where you are.";

/// The system prompt for a character.
pub fn persona(character: &str) -> String {
    format!("{character} {CHOICES}")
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

/// The schema the answer is held to: one object per intent, each with only its own fields.
pub fn schema(place: bool) -> Value {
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
    json!({"anyOf": [
        one("go_to", json!({"target": target})),
        one("look_at", json!({"target": target, "seconds": seconds})),
        one("behave", json!({"behaviour": {"type": "string", "enum": BEHAVIOURS}, "seconds": seconds})),
        one("emote", json!({"emote": {"type": "string", "enum": EMOTES}})),
        one("wait", json!({"seconds": seconds})),
    ]})
}

/// The answer as an intent the pet can carry out, or why it isn't one.
pub fn parse(answer: &str, place: bool) -> anyhow::Result<Value> {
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
    Ok(match intent {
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
    })
}

/// One call: the intent and how long it took.
pub fn ask(
    kind: &str,
    text: &str,
    character: &str,
    deadline: Duration,
) -> (anyhow::Result<Value>, f64) {
    let start = Instant::now();
    let place = has_place(kind);
    let system = persona(character);
    let answer = ollama::chat(
        MODEL,
        &system,
        text,
        &schema(place),
        TEMPERATURE,
        64,
        deadline,
    );
    let ms = start.elapsed().as_secs_f64() * 1000.0;
    (answer.and_then(|a| parse(&a, place)), ms)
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
        let character = companions.lock().unwrap().character();
        let (intent, ms) = ask(&a.kind, &a.text, &character, DEADLINE);
        let ms = (ms * 10.0).round() / 10.0;
        let mut c = companions.lock().unwrap();
        match intent {
            Ok(intent) => {
                println!("small: event {} → {intent} in {ms:.0} ms", a.event);
                c.intend(a.event, &a.kind, &a.body, intent, ms, &a.text);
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
        assert_eq!(
            parse(r#"{"intent":"go_to","target":"event"}"#, true).unwrap()["target"],
            "event"
        );
        assert!(
            parse(r#"{"intent":"go_to","target":"event"}"#, false).is_err(),
            "no place to go to"
        );
        assert!(parse(r#"{"intent":"emote","emote":"bark"}"#, true).is_err());
        assert!(parse(r#"{"intent":"wait","seconds":40}"#, true).is_err());
        assert!(parse(r#"{"intent":"fly"}"#, true).is_err());
        assert!(parse("not json", true).is_err());
        let b = parse(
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
    fn the_schema_has_no_event_target_without_a_place() {
        let s = schema(false).to_string();
        assert!(!s.contains("\"event\""));
        assert!(schema(true).to_string().contains("\"event\""));
    }
}
