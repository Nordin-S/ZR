//! Claude's plans for the pet (companions spec, `companion_plan`; slice 3): a few steps for the next seconds, the
//! same steps the small LLM's intents are (small.rs), run one after another on the headset. A step that can't start
//! or doesn't finish ends the plan (aborted, with which step), a gesture at the pet cuts it, and the plan expires
//! after `seconds` whatever it is doing. Checked here, so the headset gets only steps it can carry out.
//!
//! iris's plans (avatar spec, Claude in the loop) take her own steps: behave `out` or `in` (no seconds: done when she
//! is whole, or in), go_to the user or a window's panel, look_at, wait; no emote, as she has no sounds of her own.
//! Any step but `in` brings her out first. Pointing, gestures and `say` come with slices 4 and 5.

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::small::{BEHAVIOURS, EMOTES, IRIS_BEHAVIOURS};

/// Steps a plan may hold, and its expiry in seconds (spec: the next 5-15 s).
pub const MOST_STEPS: usize = 5;
pub const SECONDS: std::ops::RangeInclusive<i64> = 2..=15;
pub const DEFAULT_SECONDS: i64 = 10;
/// Where a step goes or looks: the user, the deck's edge, or a window's panel (by id). No `event`: a plan answers
/// no one event.
pub const TARGETS: [&str; 3] = ["user", "rail", "window"];
/// Where iris goes: to the user, or by a window's panel (she has no walk to the rail).
pub const IRIS_GO: [&str; 2] = ["user", "window"];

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
                json!({"behaviour": one_of("behaviour", &IRIS_BEHAVIOURS).map_err(at)?})
            }
            "emote" if iris => {
                bail!("step {i}: iris has no emotes: go_to, look_at, behave or wait")
            }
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
        assert_eq!(w, [7, 7]);
        for bad in [
            json!([{"intent": "emote", "emote": "chirp"}]),
            json!([{"intent": "go_to", "target": "rail"}]),
            json!([{"intent": "behave", "behaviour": "sleep", "seconds": 3}]),
        ] {
            assert!(steps(&bad, true).is_err(), "{bad}");
        }
        assert!(steps(&json!([{"intent": "behave", "behaviour": "out"}]), false).is_err());
    }
}
