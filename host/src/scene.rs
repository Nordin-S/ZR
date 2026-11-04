//! The scene as AI may see it (P9): a Unix socket that `zr-mcp` reads, at `$XDG_RUNTIME_DIR/zr/scene.sock`, in a
//! directory only this user can enter. One JSON request per line, one JSON answer per line.
//!
//! Privacy is enforced here, not in `zr-mcp` or on the headset: a window's title goes out only while the user has
//! made that window visible to AI (`ai_visible`, set only from the headset). Denied windows never reach the registry,
//! so they never appear at all. Nothing here can change what is visible. AI may move panels and show or hide
//! windows on them, which reveals nothing of their content.

use std::io::{BufRead, BufReader, Write};
use std::os::unix::fs::{DirBuilderExt, PermissionsExt};
use std::os::unix::net::{UnixListener, UnixStream};
use std::path::PathBuf;

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::layout::Pose;
use crate::windows::{self, Panel, Window};

pub fn path() -> anyhow::Result<PathBuf> {
    let dir = std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?;
    Ok(PathBuf::from(dir).join("zr/scene.sock"))
}

/// Serve the scene on its own thread. A failure to set up leaves zr-host streaming without it.
pub fn serve(windows: windows::Shared) {
    let listener = match listen() {
        Ok(l) => l,
        Err(e) => return println!("scene: not served ({e:#}); AI can't read the scene"),
    };
    std::thread::spawn(move || {
        for sock in listener.incoming() {
            let Ok(sock) = sock else { continue };
            let windows = windows.clone();
            std::thread::spawn(move || {
                if let Err(e) = answer(sock, &windows) {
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

fn answer(sock: UnixStream, windows: &windows::Shared) -> anyhow::Result<()> {
    let mut out = sock.try_clone()?;
    for line in BufReader::new(sock).lines() {
        let line = line?;
        let reply = match serde_json::from_str::<Value>(&line) {
            Ok(req) => {
                request(windows, &req).unwrap_or_else(|e| json!({ "error": format!("{e:#}") }))
            }
            Err(e) => json!({ "error": format!("not JSON: {e}") }),
        };
        writeln!(out, "{reply}")?;
    }
    Ok(())
}

fn request(windows: &windows::Shared, req: &Value) -> anyhow::Result<Value> {
    let id = || -> anyhow::Result<u32> {
        let id = req["window"].as_u64().context("no window id")?;
        u32::try_from(id).context("window id out of range")
    };
    let number = |key: &str| req[key].as_f64().with_context(|| format!("no {key}"));
    match req["op"].as_str() {
        Some("windows") => Ok(scene(&windows.lock().unwrap())),
        // Moving or showing a panel reveals nothing of a window, so neither needs it visible to AI.
        Some("move") => {
            let (az, el, d) = (
                number("azimuth_deg")?,
                number("elevation_deg")?,
                number("distance_m")?,
            );
            if !(-180.0..=180.0).contains(&az)
                || !(-60.0..=60.0).contains(&el)
                || !(0.3..=8.0).contains(&d)
            {
                bail!("azimuth must be -180..180, elevation -60..60, distance 0.3..8 m");
            }
            let mut w = windows.lock().unwrap();
            let head = w
                .view()
                .context("the headset isn't reporting where the user is")?
                .head;
            w.place(id()?, facing(&head, az, el, d))?;
            Ok(json!({ "ok": true }))
        }
        Some("show") => {
            let on = req["on_panel"].as_bool().context("no on_panel")?;
            windows.lock().unwrap().set_shown(id()?, on)?;
            Ok(json!({ "ok": true }))
        }
        _ => bail!("unknown op in {req}"),
    }
}

/// Every window as AI may see it, and the user's head when the headset reports it.
fn scene(registry: &windows::Registry) -> Value {
    let view = registry.view();
    let list: Vec<Value> = registry
        .windows()
        .iter()
        .map(|w| {
            let panel = view.and_then(|v| Some((v.head, *v.panels.iter().find(|p| p.id == w.id)?)));
            entry(w, panel)
        })
        .collect();
    let mut scene = json!({ "windows": list });
    if let Some(v) = view {
        scene["head"] = json!({ "position": v.head.position, "rotation": v.head.rotation });
    }
    scene
}

/// One window as AI sees it, with its panel as the headset last reported it.
fn entry(w: &Window, panel: Option<(Pose, Panel)>) -> Value {
    let mut e = json!({
        "id": w.id,
        "app_id": w.app_id,
        "on_panel": w.shown,
        "visible_to_ai": w.ai_visible,
    });
    if w.ai_visible {
        e["title"] = json!(w.title);
    }
    if let Some((head, p)) = panel {
        let (az, el, d) = from_head(&head, p.pose.position);
        e["panel"] = json!({
            "position": p.pose.position,
            "rotation": p.pose.rotation,
            "size_m": p.size,
            "from_head": { "azimuth_deg": round(az), "elevation_deg": round(el), "distance_m": round(d) },
        });
    }
    e
}

fn round(v: f64) -> f64 {
    (v * 100.0).round() / 100.0
}

/// The head's facing on the floor plane (Unity: x right, y up, z forward), as (forward, right).
fn yaw_axes(head: &Pose) -> ([f64; 3], [f64; 3]) {
    let [x, y, z, w] = head.rotation.map(f64::from);
    // The head's forward axis, rotated (0, 0, 1).
    let (fx, fz) = (2.0 * (x * z + w * y), 1.0 - 2.0 * (x * x + y * y));
    let n = fx.hypot(fz).max(1e-9);
    let f = [fx / n, 0.0, fz / n];
    (f, [f[2], 0.0, -f[0]])
}

/// Where `p` is from the head: degrees right of where the user faces (negative left), degrees up, metres away.
fn from_head(head: &Pose, p: [f32; 3]) -> (f64, f64, f64) {
    let (f, r) = yaw_axes(head);
    let d: Vec<f64> = (0..3).map(|i| f64::from(p[i] - head.position[i])).collect();
    let (ahead, right) = (d[0] * f[0] + d[2] * f[2], d[0] * r[0] + d[2] * r[2]);
    let flat = ahead.hypot(right);
    (
        right.atan2(ahead).to_degrees(),
        d[1].atan2(flat).to_degrees(),
        flat.hypot(d[1]),
    )
}

/// A panel pose at that direction and distance from the head, upright and facing the user, as the headset keeps a
/// carried panel (ZrStream.Carry: its forward axis points away from the head).
fn facing(head: &Pose, azimuth: f64, elevation: f64, distance: f64) -> Pose {
    let (f, r) = yaw_axes(head);
    let (az, el) = (azimuth.to_radians(), elevation.to_radians());
    let dir: Vec<f64> = (0..3)
        .map(|i| {
            el.cos() * (az.cos() * f[i] + az.sin() * r[i]) + if i == 1 { el.sin() } else { 0.0 }
        })
        .collect();
    let position = std::array::from_fn(|i| head.position[i] + (distance * dir[i]) as f32);
    // Unity's LookRotation(dir, up): yaw about y, then pitch about x (positive pitches the forward axis down).
    let (yaw, pitch) = (dir[0].atan2(dir[2]), -dir[1].asin());
    let (sy, cy, sp, cp) = (
        (yaw / 2.0).sin(),
        (yaw / 2.0).cos(),
        (pitch / 2.0).sin(),
        (pitch / 2.0).cos(),
    );
    Pose {
        position,
        rotation: [cy * sp, sy * cp, -sy * sp, cy * cp].map(|v| v as f32),
    }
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

    fn head(yaw_deg: f64) -> Pose {
        let h = yaw_deg.to_radians() / 2.0;
        Pose {
            position: [0.5, 1.6, -1.0],
            rotation: [0.0, h.sin() as f32, 0.0, h.cos() as f32],
        }
    }

    #[test]
    fn left_is_negative_azimuth_whichever_way_the_user_faces() {
        // Facing +z, -x is to the left.
        let (az, el, d) = from_head(&head(0.0), [-1.5, 1.6, -1.0]);
        assert!(
            (az + 90.0).abs() < 1e-3 && el.abs() < 1e-3 && (d - 2.0).abs() < 1e-3,
            "{az} {el} {d}"
        );
        // Turned 90° right (facing +x), +z is to the left.
        let (az, _, _) = from_head(&head(90.0), [0.5, 1.6, 1.0]);
        assert!((az + 90.0).abs() < 1e-3, "{az}");
    }

    #[test]
    fn a_panel_placed_from_the_head_is_found_there_facing_away() {
        for (yaw, az, el, d) in [
            (0.0, -30.0, 0.0, 2.0),
            (120.0, 45.0, 20.0, 1.2),
            (-60.0, 170.0, -30.0, 3.0),
        ] {
            let h = head(yaw);
            let p = facing(&h, az, el, d);
            let (a, e, dist) = from_head(&h, p.position);
            assert!(
                (a - az).abs() < 1e-3 && (e - el).abs() < 1e-3 && (dist - d).abs() < 1e-4,
                "{a} {e} {dist}"
            );
            // The pose's forward axis points from the head to the panel.
            let [x, y, z, w] = p.rotation.map(f64::from);
            let fwd = [
                2.0 * (x * z + w * y),
                2.0 * (y * z - w * x),
                1.0 - 2.0 * (x * x + y * y),
            ];
            let to: Vec<f64> = (0..3)
                .map(|i| f64::from(p.position[i] - h.position[i]) / d)
                .collect();
            assert!(
                (0..3).all(|i| (fwd[i] - to[i]).abs() < 1e-3),
                "{fwd:?} {to:?}"
            );
        }
        // Straight ahead: upright, no rotation beyond the head's yaw.
        assert_eq!(
            facing(&head(0.0), 0.0, 0.0, 1.0).rotation,
            [0.0, 0.0, 0.0, 1.0]
        );
    }
}
