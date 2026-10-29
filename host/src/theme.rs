//! The `theme` status module: the current Omarchy theme's palette, for the VR UI to take its colours from.

use std::path::PathBuf;
use std::process::Command;
use std::sync::Mutex;
use std::time::SystemTime;

use anyhow::Context;

use crate::status::line;

pub const MODULE: &str = "theme";

/// What a state was read from: the theme's name and its colors.toml's mtime.
type Stamp = (String, Option<SystemTime>);
/// The last state and its stamp: a theme changes only when the user switches, so the palette is read only then.
static LAST: Mutex<Option<(Stamp, String)>> = Mutex::new(None);

/// A summary line `name, dark|light`, then per palette key `key, #rrggbb`, as `omarchy-theme-color --all` resolves
/// them (Omarchy's own resolver, so aliases and fallbacks match every other themed app).
pub fn read() -> anyhow::Result<String> {
    let dir = state_dir()?;
    let name = std::fs::read_to_string(dir.join("theme.name"))
        .context("no current Omarchy theme")?
        .trim()
        .to_string();
    let mtime = std::fs::metadata(dir.join("theme/colors.toml"))
        .and_then(|m| m.modified())
        .ok();
    let stamp = (name.clone(), mtime);
    let mut last = LAST.lock().unwrap();
    if let Some((s, state)) = last.as_ref()
        && *s == stamp
    {
        return Ok(state.clone());
    }
    let out = Command::new("omarchy-theme-color")
        .arg("--all")
        .output()
        .context("omarchy-theme-color")?;
    anyhow::ensure!(out.status.success(), "omarchy-theme-color failed");
    let state = parse(&name, &String::from_utf8_lossy(&out.stdout));
    *last = Some((stamp, state.clone()));
    Ok(state)
}

fn state_dir() -> anyhow::Result<PathBuf> {
    let home = std::env::var_os("HOME").context("HOME is not set")?;
    Ok(PathBuf::from(home).join(".local/state/omarchy/current"))
}

fn parse(name: &str, all: &str) -> String {
    let mut mode = "dark";
    let mut colors = Vec::new();
    for l in all.lines() {
        let Some((key, value)) = l.split_once('\t') else {
            continue;
        };
        if key == "mode" {
            mode = if value == "light" { "light" } else { "dark" };
        } else if value.len() == 7 && value.starts_with('#') {
            colors.push(line(&[key, value]));
        }
    }
    std::iter::once(line(&[name, mode]))
        .chain(colors)
        .collect::<Vec<_>>()
        .join("\n")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn colours_and_mode_from_the_resolver() {
        assert_eq!(
            parse(
                "tokyo-night",
                "accent\t#7aa2f7\nmode\tdark\ntheme_type\tdark\nbackground\t#1a1b26\n"
            ),
            "tokyo-night\tdark\naccent\t#7aa2f7\nbackground\t#1a1b26"
        );
        assert!(parse("x", "mode\tlight\n").starts_with("x\tlight"));
    }
}
