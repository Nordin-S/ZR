//! The `environment` status module: which of the headset's environments the user picked, kept across runs.
//!
//! The headset owns the environments (scenes built into the app); the host only remembers the name, as it does panel
//! layouts, because it's the scene-state authority (docs/ARCHITECTURE.md, Scene graph). Empty until the user picks
//! one: the headset then shows its default.

use std::path::PathBuf;

use anyhow::{Context, bail};

use crate::status::Shared;

pub const MODULE: &str = "environment";
// Names come from the headset's own list; this only keeps a bad one from breaking the state's line format.
const MAX_NAME: usize = 64;

/// `$XDG_STATE_HOME/zr/environment`, or `~/.local/state/zr/environment`.
fn path() -> Option<PathBuf> {
    std::env::var_os("XDG_STATE_HOME")
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".local/state")))
        .map(|dir| dir.join("zr/environment"))
}

/// The saved name, or empty when none was saved (or it can't be read).
pub fn read() -> String {
    let Some(path) = path() else {
        return String::new();
    };
    match std::fs::read_to_string(&path) {
        Ok(name) if valid(name.trim()) => name.trim().to_string(),
        Ok(_) => {
            println!("{}: not an environment name; ignored", path.display());
            String::new()
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => String::new(),
        Err(e) => {
            println!("can't read {} ({e})", path.display());
            String::new()
        }
    }
}

fn valid(name: &str) -> bool {
    !name.is_empty() && name.len() <= MAX_NAME && !name.chars().any(char::is_control)
}

/// `set <name>`: the headset's state follows, then the name is saved.
pub fn act(status: &Shared, action: &str, arg: &str) -> anyhow::Result<()> {
    if action != "set" {
        bail!("no environment action `{action}`");
    }
    if !valid(arg) {
        bail!("not an environment name: {arg:?}");
    }
    status.lock().unwrap().set(MODULE, arg.to_string());
    let path = path().context("no XDG_STATE_HOME or HOME; the environment won't be kept")?;
    std::fs::create_dir_all(path.parent().unwrap())?;
    std::fs::write(&path, format!("{arg}\n")).with_context(|| format!("writing {}", path.display()))
}

#[cfg(test)]
mod tests {
    use super::valid;

    #[test]
    fn names_fit_on_a_state_line() {
        assert!(valid("Void") && valid("Passthrough"));
        assert!(!valid("") && !valid("a\tb") && !valid("a\nb") && !valid(&"x".repeat(65)));
    }
}
