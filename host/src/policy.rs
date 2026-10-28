//! Which windows may reach the headset: `~/.config/zr/policy.toml`.
//!
//! Every window is offered unless a deny rule matches it. A denied window is never listed, never captured, and its
//! title never leaves zr-host. Without a policy file the built-in rules below apply; a policy file replaces them
//! entirely, so copy the ones you want to keep.

use std::path::PathBuf;

use anyhow::Context;
use regex::Regex;
use serde::Deserialize;

/// Used when there's no policy file: the windows that show secrets or ask for them. Broad and case-insensitive,
/// because a missed password prompt is worse than an over-matched window.
pub const BUILT_IN: &str = r#"
[[deny]]
app_id = "(?i)1password|onepassword|bitwarden|keepass|proton-?pass"

[[deny]]
app_id = "(?i)pinentry|polkit|gcr-prompter"
"#;

#[derive(Clone)]
pub struct Policy {
    /// Where the rules came from, to say so.
    pub source: String,
    deny: Vec<Rule>,
    hide_modules: Vec<String>,
}

/// Matches a window when every field it has matches (a regex searched anywhere in the value; `^...$` anchors it).
#[derive(Clone)]
struct Rule {
    app_id: Option<Regex>,
    title: Option<Regex>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct File {
    #[serde(default)]
    deny: Vec<RuleFile>,
    #[serde(default)]
    hide_modules: Vec<String>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct RuleFile {
    app_id: Option<String>,
    title: Option<String>,
}

impl Policy {
    /// The user's policy file, or the built-in rules if there is none. A file that doesn't parse is an error:
    /// silently falling back would offer windows the user meant to deny.
    pub fn load() -> anyhow::Result<Self> {
        let path = path()?;
        match std::fs::read_to_string(&path) {
            Ok(text) => Self::parse(&text, path.display().to_string()),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                Self::parse(BUILT_IN, format!("built-in rules (no {})", path.display()))
            }
            Err(e) => Err(e).with_context(|| format!("reading {}", path.display())),
        }
    }

    pub fn parse(text: &str, source: String) -> anyhow::Result<Self> {
        let file: File = toml::from_str(text).with_context(|| format!("parsing {source}"))?;
        let regex = |field: &str, value: Option<String>| {
            value
                .map(|v| {
                    Regex::new(&v).with_context(|| format!("{source}: deny rule {field} `{v}`"))
                })
                .transpose()
        };
        let deny = file
            .deny
            .into_iter()
            .map(|r| {
                anyhow::ensure!(
                    r.app_id.is_some() || r.title.is_some(),
                    "{source}: a deny rule needs app_id or title (an empty rule would deny every window)"
                );
                Ok(Rule {
                    app_id: regex("app_id", r.app_id)?,
                    title: regex("title", r.title)?,
                })
            })
            .collect::<anyhow::Result<_>>()?;
        for m in &file.hide_modules {
            anyhow::ensure!(
                crate::status::MODULES.contains(&m.as_str()),
                "{source}: hide_modules: no module `{m}` (there are {})",
                crate::status::MODULES.join(", ")
            );
        }
        Ok(Self {
            source,
            deny,
            hide_modules: file.hide_modules,
        })
    }

    #[cfg(test)]
    pub fn allow_all() -> Self {
        Self::parse("", "test".into()).unwrap()
    }

    /// Whether an app's windows may be offered, knowing only an app_id it may have: the launcher's question. A
    /// rule with a title can't decide that, so only app_id-only rules count.
    pub fn allows_app(&self, app_id: &str) -> bool {
        !self
            .deny
            .iter()
            .any(|r| r.title.is_none() && r.app_id.as_ref().is_some_and(|re| re.is_match(app_id)))
    }

    /// Whether a status module (battery, media, ...) goes to the headset at all.
    pub fn shows_module(&self, module: &str) -> bool {
        !self.hide_modules.iter().any(|m| m == module)
    }

    pub fn allows(&self, app_id: &str, title: &str) -> bool {
        !self.deny.iter().any(|r| {
            r.app_id.as_ref().is_none_or(|re| re.is_match(app_id))
                && r.title.as_ref().is_none_or(|re| re.is_match(title))
        })
    }
}

fn path() -> anyhow::Result<PathBuf> {
    let config = match std::env::var_os("XDG_CONFIG_HOME") {
        Some(dir) if !dir.is_empty() => PathBuf::from(dir),
        _ => PathBuf::from(std::env::var_os("HOME").context("HOME is not set")?).join(".config"),
    };
    Ok(config.join("zr/policy.toml"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn built_in_rules_deny_secrets_and_nothing_else() {
        let p = Policy::parse(BUILT_IN, "built-in".into()).unwrap();
        for app_id in [
            "1Password",
            "com.onepassword.OnePassword",
            "Bitwarden",
            "org.keepassxc.KeePassXC",
            "org.gnupg.pinentry-qt",
            "hyprpolkitagent",
            "gcr-prompter",
        ] {
            assert!(!p.allows(app_id, ""), "{app_id} should be denied");
        }
        for app_id in [
            "chromium",
            "brave-browser",
            "kitty",
            "org.gnome.Nautilus",
            "mpv",
        ] {
            assert!(
                p.allows(app_id, "Bitwarden — vault"),
                "{app_id} should be offered"
            );
        }
    }

    #[test]
    fn a_rule_needs_all_its_fields() {
        let p = Policy::parse(
            "[[deny]]\napp_id = \"^brave-browser$\"\ntitle = \"(?i)bank\"\n",
            "test".into(),
        )
        .unwrap();
        assert!(!p.allows("brave-browser", "My Bank — login"));
        assert!(p.allows("brave-browser", "News"));
        assert!(p.allows("chromium", "My Bank — login"));
        assert!(
            p.allows_app("brave-browser"),
            "a title rule doesn't hide the app"
        );
        let p = Policy::parse(BUILT_IN, "built-in".into()).unwrap();
        assert!(!p.allows_app("1password"));
    }

    #[test]
    fn mistakes_are_errors_not_open_doors() {
        assert!(Policy::parse("[[deny]]\n", "t".into()).is_err());
        assert!(Policy::parse("[[deny]]\napp_id = \"(\"\n", "t".into()).is_err());
        assert!(Policy::parse("[[deny]]\nclass = \"kitty\"\n", "t".into()).is_err());
        assert!(Policy::parse("deny = 3\n", "t".into()).is_err());
        assert!(
            Policy::parse("", "t".into())
                .unwrap()
                .allows("anything", "at all")
        );
        assert!(Policy::parse("hide_modules = [\"musik\"]\n", "t".into()).is_err());
        let p = Policy::parse("hide_modules = [\"media\"]\n", "t".into()).unwrap();
        assert!(!p.shows_module("media") && p.shows_module("battery"));
    }
}
