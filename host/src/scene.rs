//! The scene as AI may see it (P9): a Unix socket that `zr-mcp` reads, at `$XDG_RUNTIME_DIR/zr/scene.sock`, in a
//! directory only this user can enter. One JSON request per line, one JSON answer per line.
//!
//! Privacy is enforced here, not in `zr-mcp` or on the headset: a window's title goes out only while the user has
//! made that window visible to AI (`ai_visible`, set only from the headset). Denied windows never reach the registry,
//! so they never appear at all. Nothing here can change what is visible.

use std::io::{BufRead, BufReader, Write};
use std::os::unix::fs::{DirBuilderExt, PermissionsExt};
use std::os::unix::net::{UnixListener, UnixStream};
use std::path::PathBuf;

use anyhow::Context;
use serde_json::{Value, json};

use crate::layout;
use crate::windows::{self, Window};

pub fn path() -> anyhow::Result<PathBuf> {
    let dir = std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?;
    Ok(PathBuf::from(dir).join("zr/scene.sock"))
}

/// Serve the scene on its own thread. A failure to set up leaves zr-host streaming without it.
pub fn serve(windows: windows::Shared, layout: layout::Shared) {
    let listener = match listen() {
        Ok(l) => l,
        Err(e) => return println!("scene: not served ({e:#}); AI can't read the scene"),
    };
    std::thread::spawn(move || {
        for sock in listener.incoming() {
            let Ok(sock) = sock else { continue };
            let (windows, layout) = (windows.clone(), layout.clone());
            std::thread::spawn(move || {
                if let Err(e) = answer(sock, &windows, &layout) {
                    println!("scene: client: {e:#}");
                }
            });
        }
    });
}

fn listen() -> anyhow::Result<UnixListener> {
    let path = path()?;
    let dir = path.parent().unwrap();
    std::fs::DirBuilder::new()
        .recursive(true)
        .mode(0o700)
        .create(dir)?;
    std::fs::set_permissions(dir, std::fs::Permissions::from_mode(0o700))?;
    // Left by a zr-host that died; a running one holds the stream port, so this one wouldn't have got this far.
    let _ = std::fs::remove_file(&path);
    let listener = UnixListener::bind(&path).with_context(|| format!("{}", path.display()))?;
    println!("scene: {}", path.display());
    Ok(listener)
}

fn answer(
    sock: UnixStream,
    windows: &windows::Shared,
    layout: &layout::Shared,
) -> anyhow::Result<()> {
    let mut out = sock.try_clone()?;
    for line in BufReader::new(sock).lines() {
        let line = line?;
        let reply = match serde_json::from_str::<Value>(&line) {
            Ok(req) => match req["op"].as_str() {
                Some("windows") => json!({ "windows": scene(windows, layout) }),
                _ => json!({ "error": format!("unknown op in {line}") }),
            },
            Err(e) => json!({ "error": format!("not JSON: {e}") }),
        };
        writeln!(out, "{reply}")?;
    }
    Ok(())
}

fn scene(windows: &windows::Shared, layout: &layout::Shared) -> Vec<Value> {
    let list = windows.lock().unwrap().windows().to_vec();
    let layout = layout.lock().unwrap();
    list.iter()
        .map(|w| entry(w, w.shown.then(|| layout.held(w.id)).flatten()))
        .collect()
}

/// One window as AI sees it.
fn entry(w: &Window, saved: Option<layout::Saved>) -> Value {
    let mut e = json!({
        "id": w.id,
        "app_id": w.app_id,
        "on_panel": w.shown,
        "visible_to_ai": w.ai_visible,
    });
    if w.ai_visible {
        e["title"] = json!(w.title);
    }
    if let Some(s) = saved {
        // Tracking space, metres; where the user last left the panel (not yet where it is if never moved).
        e["panel"] = json!({ "position": s.pose.position, "rotation": s.pose.rotation });
    }
    e
}

#[cfg(test)]
mod tests {
    use super::*;

    fn window(ai_visible: bool) -> Window {
        Window {
            id: 3,
            identifier: "1f".into(),
            app_id: "kitty".into(),
            title: "secret plans".into(),
            shown: true,
            ai_visible,
        }
    }

    #[test]
    fn titles_only_for_windows_visible_to_ai() {
        let hidden = entry(&window(false), None);
        assert!(hidden.get("title").is_none());
        assert!(!hidden.to_string().contains("secret"));
        assert_eq!(hidden["app_id"], "kitty");
        assert_eq!(entry(&window(true), None)["title"], "secret plans");
    }
}
