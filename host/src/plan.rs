//! Claude's plans for the pet (companions spec, `companion_plan`; slice 3): a few steps for the next seconds, the
//! same steps the small LLM's intents are (small.rs), run one after another on the headset. A step that can't start
//! or doesn't finish ends the plan (aborted, with which step), a gesture at the pet cuts it, and the plan expires
//! after `seconds` whatever it is doing. Checked here, so the headset gets only steps it can carry out.
//!
//! iris's plans (avatar spec, Claude in the loop) take her own steps: behave `out` or `in` (no seconds: done when she
//! is whole, or in), go_to the user or a window's panel, look_at, wait; no emote, as she has no sounds of her own.
//! Any step but `in` brings her out first. Since slice 4 she also points (`point_at` a window's panel at `u`, `v`,
//! 0-1 from its top left, or the pet), makes a gesture (`gesture`: wave, nod, shrug, or look, a hand shading her
//! eyes) and looks at the pet. Since slice 5 she says things (`say`: text by her head, at most SAY_MOST characters;
//! zr-host refuses a text with the title of a window not visible to AI in it, scene.rs).

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::small::{BEHAVIOURS, EMOTES, IRIS_GESTURES};

/// Steps a plan may hold, and its expiry in seconds (spec: the next 5-15 s).
pub const MOST_STEPS: usize = 5;
pub const SECONDS: std::ops::RangeInclusive<i64> = 2..=15;
pub const DEFAULT_SECONDS: i64 = 10;
/// Where a step goes or looks: the user, the deck's edge, or a window's panel (by id). No `event`: a plan answers
/// no one event.
pub const TARGETS: [&str; 3] = ["user", "rail", "window"];
/// iris's behaviours in a plan: out, in, or a game of fetch with the fox (play: done once she starts it, the game
/// going on by itself). The small LLM's intents keep to out and in (small.rs).
pub const IRIS_PLAN_BEHAVIOURS: [&str; 3] = ["out", "in", "play"];
/// Where iris goes: to the user, or by a window's panel (she has no walk to the rail).
pub const IRIS_GO: [&str; 2] = ["user", "window"];
/// What iris looks at, and points at (a window at u, v, or the pet).
pub const IRIS_LOOK: [&str; 4] = ["user", "rail", "window", "pet"];
pub const IRIS_POINT: [&str; 2] = ["window", "pet"];
/// The most a `say` holds (avatar spec, Claude in the loop): a longer reply belongs in the terminal.
pub const SAY_MOST: usize = 280;

/// A `say`'s text, trimmed and on one line: 1-SAY_MOST characters.
pub fn say(given: &Value) -> anyhow::Result<String> {
    let text = given
        .as_str()
        .context("say: text")?
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    let n = text.chars().count();
    if n == 0 || n > SAY_MOST {
        bail!("say: 1-{SAY_MOST} characters, not {n}");
    }
    Ok(text)
}

/// The steps as the headset takes them for the pet, or for iris, each with only its own fields, and the windows they
/// name (which must be on a panel: the caller checks).
pub fn steps(given: &Value, iris: bool) -> anyhow::Result<(Vec<Value>, Vec<u64>)> {
    let given = given.as_array().context("steps: a list")?;
    if given.is_empty() || given.len() > MOST_STEPS {
        bail!("steps: 1-{MOST_STEPS} of them");
    }
    let mut windows = Vec::new();
    let mut out = Vec::new();
    for (i, s) in given.iter().enumerate() {
        let at = |e: anyhow::Error| e.context(format!("step {i}"));
        let field = |k: &str| s[k].as_str().with_context(|| format!("no {k}"));
        let one_of = |k: &str, allowed: &[&str]| -> anyhow::Result<String> {
            let v = field(k)?;
            if !allowed.contains(&v) {
                bail!("{k} {v:?}: one of {}", allowed.join(", "));
            }
            Ok(v.to_string())
        };
        let seconds = || -> anyhow::Result<i64> {
            let v = s["seconds"].as_i64().context("no seconds")?;
            if !(1..=15).contains(&v) {
                bail!("seconds {v}: 1-15");
            }
            Ok(v)
        };
        let mut target = |allowed: &[&str]| -> anyhow::Result<Value> {
            let t = one_of("target", allowed)?;
            let mut v = json!({"target": t});
            if t == "window" {
                let w = s["window"]
                    .as_u64()
                    .context("target window: which, as window")?;
                windows.push(w);
                v["window"] = json!(w);
            }
            Ok(v)
        };
        let intent = field("intent").map_err(at)?;
        let mut step = match intent {
            "go_to" if iris => target(&IRIS_GO).map_err(at)?,
            "behave" if iris => {
                json!({"behaviour": one_of("behaviour", &IRIS_PLAN_BEHAVIOURS).map_err(at)?})
            }
            "emote" if iris => {
                bail!(
                    "step {i}: iris has no emotes: go_to, look_at, point_at, gesture, say, behave or wait"
                )
            }
            "look_at" if iris => {
                let mut v = target(&IRIS_LOOK).map_err(at)?;
                v["seconds"] = json!(seconds().map_err(at)?);
                v
            }
            "point_at" if iris => {
                let mut v = target(&IRIS_POINT).map_err(at)?;
                if v["target"] == "window" {
                    for k in ["u", "v"] {
                        let x = s[k]
                            .as_f64()
                            .filter(|x| (0.0..=1.0).contains(x))
                            .with_context(|| format!("point_at a window: {k}, 0-1"))
                            .map_err(at)?;
                        v[k] = json!(x);
                    }
                }
                v
            }
            "gesture" if iris => json!({"gesture": one_of("gesture", &IRIS_GESTURES).map_err(at)?}),
            "say" if iris => json!({"text": say(&s["text"]).map_err(at)?}),
            "go_to" => target(&TARGETS).map_err(at)?,
            "look_at" => {
                let mut v = target(&TARGETS).map_err(at)?;
                v["seconds"] = json!(seconds().map_err(at)?);
                v
            }
            "behave" => json!({
                "behaviour": one_of("behaviour", &BEHAVIOURS).map_err(at)?,
                "seconds": seconds().map_err(at)?,
            }),
            "emote" => json!({"emote": one_of("emote", &EMOTES).map_err(at)?}),
            "wait" => json!({"seconds": seconds().map_err(at)?}),
            other if iris => bail!(
                "step {i}: intent {other:?}: go_to, look_at, point_at, gesture, say, behave or wait"
            ),
            other => {
                bail!("step {i}: intent {other:?}: go_to, look_at, behave, emote or wait")
            }
        };
        step["intent"] = json!(intent);
        out.push(step);
    }
    Ok((out, windows))
}

/// The plan's expiry: given, else the default.
pub fn seconds(given: &Value) -> anyhow::Result<i64> {
    if given.is_null() {
        return Ok(DEFAULT_SECONDS);
    }
    let s = given.as_i64().context("seconds: whole seconds")?;
    if !SECONDS.contains(&s) {
        bail!("seconds {s}: {}-{}", SECONDS.start(), SECONDS.end());
    }
    Ok(s)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_steps_it_can_carry_out_and_only_their_own_fields() {
        let (s, w) = steps(
            &json!([
            {"intent": "go_to", "target": "window", "window": 4, "seconds": 3},
            {"intent": "look_at", "target": "user", "seconds": 2},
            {"intent": "emote", "emote": "tail_wag"},
            ]),
            false,
        )
        .unwrap();
        assert_eq!(
            s[0],
            json!({"intent": "go_to", "target": "window", "window": 4})
        );
        assert_eq!(w, [4]);
        assert_eq!(s[2], json!({"intent": "emote", "emote": "tail_wag"}));
        for bad in [
            json!([]),
            json!([{"intent": "fly"}]),
            json!([{"intent": "go_to", "target": "event"}]),
            json!([{"intent": "go_to", "target": "window"}]),
            json!([{"intent": "wait", "seconds": 30}]),
            json!([{"intent": "behave", "behaviour": "follow", "seconds": 3}]),
            json!(vec![json!({"intent": "emote", "emote": "chirp"}); 6]),
        ] {
            assert!(steps(&bad, false).is_err(), "{bad}");
        }
        let e = format!(
            "{:#}",
            steps(
                &json!([{"intent": "wait", "seconds": 2}, {"intent": "x"}]),
                false
            )
            .unwrap_err()
        );
        assert!(e.contains("step 1"), "{e}");
        assert_eq!(seconds(&Value::Null).unwrap(), 10);
        assert!(seconds(&json!(1)).is_err());
        assert!(seconds(&json!(16)).is_err());
    }

    #[test]
    fn iris_takes_her_own_steps() {
        let (s, w) = steps(
            &json!([
                {"intent": "behave", "behaviour": "out", "seconds": 4},
                {"intent": "go_to", "target": "window", "window": 7},
                {"intent": "look_at", "target": "window", "window": 7, "seconds": 3},
                {"intent": "behave", "behaviour": "in"},
            ]),
            true,
        )
        .unwrap();
        assert_eq!(s[0], json!({"intent": "behave", "behaviour": "out"}));
        assert!(steps(&json!([{"intent": "behave", "behaviour": "play"}]), true).is_ok());
        assert_eq!(w, [7, 7]);
        for bad in [
            json!([{"intent": "emote", "emote": "chirp"}]),
            json!([{"intent": "go_to", "target": "rail"}]),
            json!([{"intent": "behave", "behaviour": "sleep", "seconds": 3}]),
            json!([{"intent": "point_at", "target": "window", "window": 7}]),
            json!([{"intent": "point_at", "target": "window", "window": 7, "u": 1.5, "v": 0.5}]),
            json!([{"intent": "point_at", "target": "user"}]),
            json!([{"intent": "gesture", "gesture": "tail_wag"}]),
        ] {
            assert!(steps(&bad, true).is_err(), "{bad}");
        }
        let (s, w) = steps(
            &json!([
                {"intent": "point_at", "target": "window", "window": 3, "u": 0.25, "v": 0.5, "seconds": 2},
                {"intent": "point_at", "target": "pet"},
                {"intent": "gesture", "gesture": "nod"},
                {"intent": "look_at", "target": "pet", "seconds": 2},
            ]),
            true,
        )
        .unwrap();
        assert_eq!(
            s[0],
            json!({"intent": "point_at", "target": "window", "window": 3, "u": 0.25, "v": 0.5})
        );
        assert_eq!(s[1], json!({"intent": "point_at", "target": "pet"}));
        assert_eq!(s[2], json!({"intent": "gesture", "gesture": "nod"}));
        assert_eq!(w, [3]);
        assert!(steps(&json!([{"intent": "gesture", "gesture": "wave"}]), false).is_err());
        let (s, _) = steps(
            &json!([{"intent": "say", "text": "  that one,\n the left  "}]),
            true,
        )
        .unwrap();
        assert_eq!(s[0], json!({"intent": "say", "text": "that one, the left"}));
        assert!(steps(&json!([{"intent": "say", "text": " "}]), true).is_err());
        assert!(steps(&json!([{"intent": "say", "text": "a".repeat(281)}]), true).is_err());
        assert!(steps(&json!([{"intent": "say", "text": "hi"}]), false).is_err());
        assert!(steps(&json!([{"intent": "behave", "behaviour": "out"}]), false).is_err());
    }
}
