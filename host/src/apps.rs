//! The launcher's apps: XDG desktop entries, and starting one the way the desktop does.

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};

use crate::policy::Policy;

#[derive(Clone, Debug, PartialEq)]
pub struct App {
    /// Desktop entry id (`org.gnome.Nautilus.desktop`), what `uwsm-app` launches.
    pub id: String,
    pub name: String,
    /// What its windows' app_id may be: StartupWMClass, the id without `.desktop`, the Exec program's name.
    pub app_ids: Vec<String>,
}

/// The apps to offer, by name: entries meant to be shown on this desktop, minus those whose windows the policy
/// denies by app_id. An entry in a directory earlier in the XDG search path hides one with the same id later on,
/// as menus do (a user's `Hidden=true` copy removes a system app).
pub fn scan(policy: &Policy) -> Vec<App> {
    let desktops: Vec<String> = std::env::var("XDG_CURRENT_DESKTOP")
        .unwrap_or_default()
        .split(':')
        .map(str::to_string)
        .collect();
    let mut seen = HashMap::new();
    for dir in data_dirs() {
        let mut found = Vec::new();
        collect(&dir.join("applications"), "", &mut found);
        for (id, path) in found {
            seen.entry(id.clone()).or_insert_with(|| {
                std::fs::read_to_string(&path)
                    .ok()
                    .and_then(|text| parse(&id, &text, &desktops))
            });
        }
    }
    let mut apps: Vec<App> = seen
        .into_values()
        .flatten()
        .filter(|a| a.app_ids.iter().all(|id| policy.allows_app(id)))
        .collect();
    apps.sort_by_key(|a| a.name.to_lowercase());
    apps
}

/// Start an app as the desktop's launcher does: in a systemd scope of its own under uwsm, so it belongs to the
/// session, not to zr-host, and outlives it. `setsid -f` returns at once.
pub fn launch(app: &App) -> anyhow::Result<()> {
    let mut child = Command::new("setsid")
        .args(["-f", "uwsm-app", "--", &app.id])
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()?;
    child.wait()?;
    println!("launched {} ({})", app.name, app.id);
    Ok(())
}

fn data_dirs() -> Vec<PathBuf> {
    let home = std::env::var_os("HOME")
        .map(PathBuf::from)
        .unwrap_or_default();
    let data_home = std::env::var_os("XDG_DATA_HOME")
        .filter(|d| !d.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| home.join(".local/share"));
    let dirs = std::env::var("XDG_DATA_DIRS")
        .ok()
        .filter(|d| !d.is_empty())
        .unwrap_or_else(|| "/usr/local/share:/usr/share".into());
    std::iter::once(data_home)
        .chain(dirs.split(':').map(PathBuf::from))
        .collect()
}

/// Entries in subdirectories get ids joined with `-` (`kde/foo.desktop` is `kde-foo.desktop`).
fn collect(dir: &Path, prefix: &str, out: &mut Vec<(String, PathBuf)>) {
    let Ok(entries) = std::fs::read_dir(dir) else {
        return;
    };
    for e in entries.flatten() {
        let path = e.path();
        let name = e.file_name().to_string_lossy().into_owned();
        if path.is_dir() {
            collect(&path, &format!("{prefix}{name}-"), out);
        } else if name.ends_with(".desktop") {
            out.push((format!("{prefix}{name}"), path));
        }
    }
}

/// The app an entry describes, or None when it isn't one to offer (hidden, not an application, not for this
/// desktop). Only the unlocalized Name is read.
fn parse(id: &str, text: &str, desktops: &[String]) -> Option<App> {
    let mut fields = HashMap::new();
    let mut in_entry = false;
    for line in text.lines() {
        let line = line.trim();
        if line.starts_with('[') {
            in_entry = line == "[Desktop Entry]";
        } else if in_entry && let Some((k, v)) = line.split_once('=') {
            fields.entry(k.trim()).or_insert(v.trim());
        }
    }
    let get = |k: &str| fields.get(k).copied().unwrap_or("");
    let listed = |k: &str| get(k).split(';').any(|d| desktops.iter().any(|x| x == d));
    if get("Type") != "Application"
        || get("NoDisplay") == "true"
        || get("Hidden") == "true"
        || get("Name").is_empty()
        || get("Exec").is_empty()
        || (!get("OnlyShowIn").is_empty() && !listed("OnlyShowIn"))
        || listed("NotShowIn")
    {
        return None;
    }
    let stem = id.strip_suffix(".desktop").unwrap_or(id);
    let words = words(get("Exec"));
    let program = words
        .iter()
        .find(|w| *w != "env" && !w.contains('='))
        .and_then(|w| w.rsplit('/').next())
        .unwrap_or("");
    let mut app_ids = Vec::new();
    for a in [get("StartupWMClass"), stem, program] {
        if !a.is_empty() && !app_ids.iter().any(|x: &String| x.eq_ignore_ascii_case(a)) {
            app_ids.push(a.to_string());
        }
    }
    Some(App {
        id: id.to_string(),
        name: get("Name").to_string(),
        app_ids,
    })
}

/// An Exec line's words; double quotes group words with spaces in them.
fn words(exec: &str) -> Vec<String> {
    let mut words = Vec::new();
    let (mut word, mut quoted, mut any) = (String::new(), false, false);
    for c in exec.chars() {
        match c {
            '"' => (quoted, any) = (!quoted, true),
            c if c.is_whitespace() && !quoted => {
                if any {
                    words.push(std::mem::take(&mut word));
                }
                any = false;
            }
            c => {
                word.push(c);
                any = true;
            }
        }
    }
    if any {
        words.push(word);
    }
    words
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hypr() -> Vec<String> {
        vec!["Hyprland".into()]
    }

    #[test]
    fn reads_what_a_launcher_needs() {
        let app = parse(
            "org.gnome.Nautilus.desktop",
            "[Desktop Entry]\nName=Files\nName[de]=Dateien\nExec=env FOO=1 /usr/bin/nautilus --new-window %U\nType=Application\n\
             [Desktop Action new]\nName=New Window\nExec=other\n",
            &hypr(),
        )
        .unwrap();
        assert_eq!(app.name, "Files");
        assert_eq!(app.app_ids, ["org.gnome.Nautilus", "nautilus"]);
        let app = parse(
            "Alacritty.desktop",
            "[Desktop Entry]\nType=Application\nName=Alacritty\nExec=alacritty\nStartupWMClass=Alacritty\n",
            &hypr(),
        )
        .unwrap();
        assert_eq!(
            app.app_ids,
            ["Alacritty"],
            "the same name in other case counts once"
        );
        let app = parse(
            "qtcreator.desktop",
            "[Desktop Entry]\nType=Application\nName=Qt Creator\nExec=\"/opt/Qt Creator/qtcreator\" %F\n",
            &hypr(),
        )
        .unwrap();
        assert_eq!(app.app_ids, ["qtcreator"]);
    }

    #[test]
    fn leaves_out_what_menus_leave_out() {
        let entry =
            |extra: &str| format!("[Desktop Entry]\nType=Application\nName=X\nExec=x\n{extra}");
        for extra in [
            "NoDisplay=true",
            "Hidden=true",
            "OnlyShowIn=KDE;",
            "NotShowIn=GNOME;Hyprland;",
        ] {
            assert!(
                parse("x.desktop", &entry(extra), &hypr()).is_none(),
                "{extra}"
            );
        }
        assert!(parse("x.desktop", &entry("OnlyShowIn=Hyprland;"), &hypr()).is_some());
        assert!(
            parse(
                "x.desktop",
                "[Desktop Entry]\nType=Link\nName=X\nURL=y\n",
                &hypr()
            )
            .is_none()
        );
    }
}
