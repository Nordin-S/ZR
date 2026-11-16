//! The scene as AI may see it (P9): a Unix socket that `zr-mcp` reads, at `$XDG_RUNTIME_DIR/zr/scene.sock`, in a
//! directory only this user can enter. One JSON request per line, one JSON answer per line.
//!
//! Privacy is enforced here, not in `zr-mcp` or on the headset: a window's title goes out only while the user has
//! made that window visible to AI (`ai_visible`, set only from the headset). Denied windows never reach the registry,
//! so they never appear at all. Nothing here can change what is visible. AI may move and size panels and show or
//! hide windows on them, which reveals nothing of their content. It may type, press keys and click only in a
//! window on a panel that the user made visible to AI: acting in a window shows what it holds as surely as
//! reading it would.
//!
//! The companion's state and event log are served here too (companions spec, slice 3), and route labels taken: the
//! log never held a title or contents (companion.rs), so it needs no check of its own.

use std::io::{BufRead, BufReader, Write};
use std::os::unix::fs::{DirBuilderExt, PermissionsExt};
use std::os::unix::net::{UnixListener, UnixStream};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use anyhow::{Context, bail};
use serde_json::{Value, json};

use crate::companion;
use crate::hyprland;
use crate::input::{self, Pointer};
use crate::keymap::Keymap;
use crate::layout::Pose;
use crate::memory::{self, Forget};
use crate::router::Route;
use crate::windows::{self, Panel, Window};
use crate::zr0::Headless;

/// Panel metres per logical window pixel, as the headset sizes panels (ZrStream.metersPerPixel): a panel's size is
/// its window's, so text keeps one physical size, and sizing a panel means resizing its window.
const METERS_PER_PIXEL: f64 = 0.000625;
/// The window sizes the headset lets the user drag a panel to (PanelResize in ZrStream.cs), in logical px.
const MIN_PX: (f64, f64) = (320.0, 200.0);
const MAX_PX: (f64, f64) = (3072.0, 1728.0);

pub fn path() -> anyhow::Result<PathBuf> {
    let dir = std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?;
    Ok(PathBuf::from(dir).join("zr/scene.sock"))
}

/// Serve the scene on its own thread. A failure to set up leaves zr-host streaming without it.
pub fn serve(
    windows: windows::Shared,
    headless: Option<Arc<Headless>>,
    companions: companion::Shared,
    memory: Option<memory::Shared>,
) {
    let listener = match listen() {
        Ok(l) => l,
        Err(e) => return println!("scene: not served ({e:#}); AI can't read the scene"),
    };
    std::thread::spawn(move || {
        for sock in listener.incoming() {
            let Ok(sock) = sock else { continue };
            let windows = windows.clone();
            let headless = headless.clone();
            let companions = companions.clone();
            let memory = memory.clone();
            std::thread::spawn(move || {
                if let Err(e) = answer(
                    sock,
                    &windows,
                    headless.as_deref(),
                    &companions,
                    memory.as_ref(),
                ) {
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
    headless: Option<&Headless>,
    companions: &companion::Shared,
    memory: Option<&memory::Shared>,
) -> anyhow::Result<()> {
    let mut out = sock.try_clone()?;
    for line in BufReader::new(sock).lines() {
        let line = line?;
        let reply = match serde_json::from_str::<Value>(&line) {
            Ok(req) => request(windows, headless, companions, memory, &req)
                .unwrap_or_else(|e| json!({ "error": format!("{e:#}") })),
            Err(e) => json!({ "error": format!("not JSON: {e}") }),
        };
        writeln!(out, "{reply}")?;
    }
    Ok(())
}

fn request(
    windows: &windows::Shared,
    headless: Option<&Headless>,
    companions: &companion::Shared,
    memory: Option<&memory::Shared>,
    req: &Value,
) -> anyhow::Result<Value> {
    let memory = || memory.context("memory isn't kept: zr-host couldn't open companions.db");
    let id = || -> anyhow::Result<u32> {
        let id = req["window"].as_u64().context("no window id")?;
        u32::try_from(id).context("window id out of range")
    };
    let number = |key: &str| req[key].as_f64().with_context(|| format!("no {key}"));
    match req["op"].as_str() {
        Some("windows") => {
            companions.lock().unwrap().looked_at("user");
            Ok(scene(&windows.lock().unwrap()))
        }
        // Moving, sizing or showing a panel reveals nothing of a window, so none needs it visible to AI.
        Some("move") => {
            let (id, az, el, d) = (
                id()?,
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
            let size = (req["width_m"].as_f64(), req["height_m"].as_f64());
            let (identifier, pose) = {
                let w = windows.lock().unwrap();
                let identifier = w
                    .shown(id)
                    .with_context(|| format!("window {id} isn't on a panel"))?;
                let head = w
                    .view()
                    .context("the headset isn't reporting where the user is")?
                    .head;
                (identifier, facing(&head, az, el, d))
            };
            let mut reply = json!({ "ok": true });
            // Sized first, so the pose the headset echoes back is saved with the new size. Hyprland is asked
            // outside the registry's lock, which the window list and every stream also take.
            if size != (None, None) {
                let now = hyprland::placement(&identifier)?.window;
                let (w, h) = window_px(size, (now.w, now.h))?;
                let at = crate::stream::resize(&identifier, headless, w, h)?;
                reply["size_m"] = json!([
                    round(at.w * METERS_PER_PIXEL),
                    round(at.h * METERS_PER_PIXEL)
                ]);
            }
            windows.lock().unwrap().place(id, pose)?;
            Ok(reply)
        }
        Some("type") => {
            let text = req["text"].as_str().context("no text")?;
            let identifier = operable(windows, id()?)?;
            let keys = Keymap::from_hyprland()?.text(text)?;
            input::send_keys(&identifier, &keys)?;
            Ok(json!({ "ok": true }))
        }
        Some("keys") => {
            let specs = req["keys"].as_array().context("no keys")?;
            let identifier = operable(windows, id()?)?;
            let keymap = Keymap::from_hyprland()?;
            let mut keys = Vec::new();
            for spec in specs {
                let spec = spec.as_str().context("keys must be strings")?;
                keys.push(keymap.window_combo(spec)?);
            }
            input::send_keys(&identifier, &keys)?;
            Ok(json!({ "ok": true }))
        }
        Some("click") => {
            let (x, y) = (number("x")?, number("y")?);
            if !(0.0..=1.0).contains(&x) || !(0.0..=1.0).contains(&y) {
                bail!("x and y are fractions of the window, 0..1 from its top left");
            }
            let button = match req["button"].as_str().unwrap_or("left") {
                "left" => input::LEFT,
                "right" => input::RIGHT,
                "middle" => input::MIDDLE,
                other => bail!("button {other:?}: left, right or middle"),
            };
            let identifier = operable(windows, id()?)?;
            click(&identifier, x, y, button)?;
            Ok(json!({ "ok": true }))
        }
        Some("show") => {
            let on = req["on_panel"].as_bool().context("no on_panel")?;
            windows.lock().unwrap().set_shown(id()?, on)?;
            Ok(json!({ "ok": true }))
        }
        // The event log holds no titles or contents (companion.rs): what it says is AI's to read.
        Some("orb_found") => {
            companions.lock().unwrap().orb_found()?;
            Ok(json!({ "ok": true }))
        }
        // iris's hooks (`zr-mcp hook`): the orb shows its failed tool calls and tells its interrupts from its finishes.
        Some("claude_hook") => {
            let event = req["event"].as_str().context("no event")?;
            let tool = req["tool"].as_str().unwrap_or("");
            companions.lock().unwrap().hook(event, tool)?;
            Ok(json!({ "ok": true }))
        }
        Some("companion_state") => {
            let who = companion::named(&req["companion"])?;
            let head = windows.lock().unwrap().view().map(|v| v.head);
            let mut c = companions.lock().unwrap();
            if who == companion::PET {
                c.looked_at("pet");
            }
            let (recent, _) = c.events(None, None, None, &Default::default(), 5)?;
            let mut state = pet(who, c.last(who), head.as_ref(), recent);
            state["persona"] = c.persona(who);
            Ok(state)
        }
        Some("companion_persona") => {
            let mut patch = serde_json::Map::new();
            for key in ["text", "rates"] {
                if let Some(v) = req.get(key) {
                    patch.insert(key.into(), v.clone());
                }
            }
            if patch.is_empty() {
                bail!("nothing to set: text, rates or both");
            }
            let who = companion::named(&req["companion"])?;
            let persona =
                companions
                    .lock()
                    .unwrap()
                    .set_persona(who, &Value::Object(patch), "claude")?;
            Ok(json!({ "persona": persona }))
        }
        Some("companion_events") => {
            let limit = req["limit"].as_u64().unwrap_or(50).clamp(1, 200) as usize;
            let filter = companion::EventFilter {
                kinds: req["kinds"]
                    .as_array()
                    .map(|k| {
                        k.iter()
                            .filter_map(|k| Some(k.as_str()?.to_string()))
                            .collect()
                    })
                    .unwrap_or_default(),
                source: req["source"].as_str().map(str::to_string),
                companion: match &req["companion"] {
                    Value::Null => None,
                    name => Some(companion::named(name)?),
                },
                contains: req["contains"]
                    .as_str()
                    .map(str::trim)
                    .filter(|w| !w.is_empty())
                    .map(str::to_string),
            };
            let (events, more) = companions.lock().unwrap().events(
                req["after_id"].as_i64(),
                req["since_unix_ms"].as_i64(),
                req["before_id"].as_i64(),
                &filter,
                limit,
            )?;
            Ok(json!({ "events": events, "more": more }))
        }
        // What a companion sees holds no window content and none of the user's own things (ZrPetEyes): it may go out.
        Some("companion_look") => {
            let who = companion::named(&req["companion"])?;
            companions
                .lock()
                .unwrap()
                .looked_at(if who == companion::IRIS {
                    "iris"
                } else {
                    "pet"
                });
            Ok(json!({ "jpeg_base64": companion::Companions::look(companions, who)? }))
        }
        Some("companion_say") => {
            let text = crate::plan::say(&req["text"])?;
            unspoken(windows, &text)?;
            let id = companions.lock().unwrap().say(&text)?;
            Ok(json!({ "said": id }))
        }
        Some("companion_plan") => {
            let who = companion::named(&req["companion"])?;
            let (steps, named) = crate::plan::steps(&req["steps"], who == companion::IRIS)?;
            for s in &steps {
                if let Some(text) = s["text"].as_str() {
                    unspoken(windows, text)?;
                }
            }
            let seconds = crate::plan::seconds(&req["seconds"])?;
            {
                let w = windows.lock().unwrap();
                for id in named {
                    let id = u32::try_from(id).context("window id out of range")?;
                    w.shown(id)
                        .with_context(|| format!("window {id} isn't on a panel"))?;
                }
            }
            companion::Companions::plan(companions, who, steps, seconds)
        }
        Some("route_label") => {
            let event = req["event"].as_i64().context("no event id")?;
            let name = req["route"].as_str().context("no route")?;
            let route = Route::parse(name)
                .with_context(|| format!("route {name:?}: ignore, local, small or claude"))?;
            companions.lock().unwrap().label(event, route, "claude")?;
            Ok(json!({ "ok": true }))
        }
        // Memory holds what Claude wrote: Claude only ever saw windows the user made visible to AI.
        Some("recall") => {
            let limit = req["limit"].as_u64().unwrap_or(10).clamp(1, 30) as usize;
            Ok(json!({ "text": memory::recall(memory()?, req["query"].as_str(), limit)? }))
        }
        Some("remember") => {
            let process = req["process"].as_str().context("no process")?;
            let write: memory::RememberIn = serde_json::from_value(req["write"].clone())?;
            memory::remember(memory()?, process, write)
        }
        Some("forget") => {
            let what = match (
                req["claim"].as_i64(),
                req["episode"].as_i64(),
                req["commitment"].as_i64(),
            ) {
                (Some(c), None, None) => Forget::Claim(c),
                (None, Some(e), None) => Forget::Episode(e),
                (None, None, Some(k)) => Forget::Commitment(k),
                _ => bail!("forget one thing: a claim, an episode or a commitment id"),
            };
            let gone = memory::forget(memory()?, what)?;
            let ids = |p: &str, v: &[i64]| v.iter().map(|i| format!("{p}{i}")).collect::<Vec<_>>();
            Ok(json!({
                "claims": ids("c", &gone.claims),
                "episodes": ids("e", &gone.episodes),
                "commitments": ids("k", &gone.commitments),
                "appraisals": gone.appraisals.len(),
            }))
        }
        _ => bail!("unknown op in {req}"),
    }
}

/// The identifier of a window AI may act in: on a panel, and visible to AI.
fn operable(windows: &windows::Shared, id: u32) -> anyhow::Result<String> {
    let w = windows.lock().unwrap();
    let w = w
        .windows()
        .iter()
        .find(|w| w.id == id)
        .with_context(|| format!("no window {id}"))?;
    if !w.ai_visible {
        bail!("window {id} isn't visible to AI; only the user can allow that, in VR");
    }
    if !w.shown {
        bail!("window {id} isn't on a panel");
    }
    Ok(w.identifier.clone())
}

/// The uinput pointer for clicks without the plugin, kept once made: a new device takes half a second to be
/// picked up.
static POINTER: Mutex<Option<Pointer>> = Mutex::new(None);

/// Press and release a button at (x, y), fractions of the window. With zr-hypr, straight to the window's
/// surface; otherwise with the uinput pointer, like a VR click without the plugin (the window is raised and
/// focused first), and the cursor is put back where the user had it.
/// What iris says must hold no title of a window the user didn't make visible to AI (avatar spec, A6): Claude only
/// ever saw those through other means (a terminal's output, memory), and the headset is no place for them.
fn unspoken(windows: &windows::Shared, text: &str) -> anyhow::Result<()> {
    if windows.lock().unwrap().hidden_title_in(text) {
        bail!("say: it names a window not visible to AI; leave it out");
    }
    Ok(())
}

fn click(identifier: &str, x: f64, y: f64, button: u8) -> anyhow::Result<()> {
    let placement = hyprland::placement(identifier)?;
    let w = placement.window;
    if hyprland::plugin() {
        let (px, py) = (x * w.w, y * w.h);
        for buttons in [button, 0] {
            hyprland::plugin_pointer(identifier, px, py, buttons)?
                .map_err(|refused| anyhow::anyhow!("zr-hypr refused the click: {refused}"))?;
        }
        return Ok(());
    }
    let mut pointer = POINTER.lock().unwrap();
    if pointer.is_none() {
        *pointer = Some(Pointer::open()?);
        std::thread::sleep(std::time::Duration::from_millis(500));
    }
    let pointer = pointer.as_mut().unwrap();
    let (cx, cy) = hyprland::cursor()?;
    let layout = placement.layout;
    let (ax, ay) = input::aim(w, layout, x, y);
    hyprland::focus(identifier)?;
    pointer.update(ax, ay, 0)?;
    pointer.update(ax, ay, button)?;
    pointer.update(ax, ay, 0)?;
    pointer.update((cx - layout.x) / layout.w, (cy - layout.y) / layout.h, 0)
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

/// The pet as AI sees it (companion_state): from the state the headset last sent, with where it is from the head
/// as for panels, and the newest events.
/// A companion as `companion_state` gives it: the pet with its four needs, or iris with hers and whether her
/// session is up.
fn pet(who: i64, last: &Value, head: Option<&Pose>, recent: Vec<Value>) -> Value {
    let key = if who == companion::IRIS {
        "iris"
    } else {
        "pet"
    };
    if last.is_null() {
        return json!({ key: null, "why": format!("the headset hasn't sent {key}'s state yet"), "recent": recent });
    }
    let st = &last["state"];
    let needs: &[&str] = if who == companion::IRIS {
        &["company", "curiosity"]
    } else {
        &companion::RATES
    };
    let mut pet = json!({
        "kind": last["kind"],
        "name": last["name"],
        "behaviour": st["behaviour"],
        "environment": st["environment"],
        "needs": needs.iter().map(|&n| (n.to_string(), round_need(&st[n]))).collect::<serde_json::Map<_, _>>(),
    });
    if who == companion::IRIS {
        pet["present"] = st["present"].clone();
    }
    if let Some(updated) = last["updated"].as_i64() {
        let now = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_or(0, |d| d.as_millis() as i64);
        pet["state_age_s"] = json!((now - updated) / 1000);
    }
    let tracking = last["tracking"].as_array().and_then(|a| {
        let v: Vec<f32> = a
            .iter()
            .filter_map(|x| x.as_f64())
            .map(|x| x as f32)
            .collect();
        <[f32; 3]>::try_from(v).ok()
    });
    if let (Some(head), Some(p)) = (head, tracking) {
        let (az, el, d) = from_head(head, p);
        pet["from_head"] =
            json!({ "azimuth_deg": round(az), "elevation_deg": round(el), "distance_m": round(d) });
    }
    json!({ key: pet, "recent": recent })
}

fn round_need(v: &Value) -> Value {
    v.as_f64().map_or(Value::Null, |x| json!(round(x)))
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

/// The window size in logical px for a panel of this width and/or height in metres; given one, the window keeps
/// the aspect it has now (`now`, in px). Cut to the sizes the headset itself allows.
fn window_px(
    (width, height): (Option<f64>, Option<f64>),
    now: (f64, f64),
) -> anyhow::Result<(u16, u16)> {
    let range = |px: (f64, f64)| px.0 * METERS_PER_PIXEL..=px.1 * METERS_PER_PIXEL;
    let (wr, hr) = (range((MIN_PX.0, MAX_PX.0)), range((MIN_PX.1, MAX_PX.1)));
    if width.is_some_and(|w| !wr.contains(&w)) || height.is_some_and(|h| !hr.contains(&h)) {
        bail!(
            "width must be {:.2}..{:.2} m, height {:.3}..{:.2} m",
            wr.start(),
            wr.end(),
            hr.start(),
            hr.end()
        );
    }
    let (w, h) = match (width, height) {
        (Some(w), Some(h)) => (w / METERS_PER_PIXEL, h / METERS_PER_PIXEL),
        (Some(w), None) => (w / METERS_PER_PIXEL, w / METERS_PER_PIXEL * now.1 / now.0),
        (None, Some(h)) => (h / METERS_PER_PIXEL * now.0 / now.1, h / METERS_PER_PIXEL),
        (None, None) => now,
    };
    Ok((
        w.round().clamp(MIN_PX.0, MAX_PX.0) as u16,
        h.round().clamp(MIN_PX.1, MAX_PX.1) as u16,
    ))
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
    fn ai_acts_only_in_windows_on_a_panel_and_visible_to_it() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            crate::policy::Policy::allow_all(),
            vec!["shown".into()],
        )));
        registry
            .lock()
            .unwrap()
            .sync([("1f", "shown", "a"), ("2f", "listed", "b")]);
        let (shown, listed) = (1, 2);
        let refused = |id| format!("{:#}", operable(&registry, id).unwrap_err());
        assert!(refused(shown).contains("isn't visible to AI"));
        registry
            .lock()
            .unwrap()
            .set_ai_visible(listed, true)
            .unwrap();
        assert!(refused(listed).contains("isn't on a panel"));
        registry
            .lock()
            .unwrap()
            .set_ai_visible(shown, true)
            .unwrap();
        assert_eq!(operable(&registry, shown).unwrap(), "1f");
        // The socket refuses before any key is looked up or sent.
        let reply = request(
            &registry,
            None,
            &companion::none(),
            None,
            &json!({ "op": "type", "window": listed, "text": "x" }),
        );
        assert!(format!("{:#}", reply.unwrap_err()).contains("isn't on a panel"));
    }

    #[test]
    fn the_pet_is_found_from_the_head_as_panels_are() {
        let last = json!({"kind": "fox", "name": "Fox", "updated": 1,
            "state": {"behaviour": "rest", "environment": "Hub", "energy": 0.9017, "x": 9.0, "z": 9.0},
            "tracking": [-1.5, 0.0, -1.0]});
        let p = pet(companion::PET, &last, Some(&head(0.0)), Vec::new());
        assert_eq!(p["pet"]["needs"]["energy"], 0.9);
        assert_eq!(p["pet"]["from_head"]["azimuth_deg"], -90.0);
        assert!(p["pet"]["from_head"]["elevation_deg"].as_f64().unwrap() < -30.0);
        assert!(
            pet(companion::PET, &last, None, Vec::new())["pet"]
                .get("from_head")
                .is_none()
        );
        assert!(pet(companion::PET, &Value::Null, None, Vec::new())["pet"].is_null());
    }

    #[test]
    fn a_panel_size_becomes_a_window_size_keeping_the_aspect_when_one_side_is_given() {
        let now = (1920.0, 1080.0);
        // A 32" 16:9 TV: 0.708 x 0.398 m.
        assert_eq!(
            window_px((Some(0.708), Some(0.398)), now).unwrap(),
            (1133, 637)
        );
        assert_eq!(window_px((Some(0.6), None), now).unwrap(), (960, 540));
        assert_eq!(window_px((None, Some(0.3375)), now).unwrap(), (960, 540));
        // Keeping the aspect may land past the headset's limits on the other side: cut there.
        assert_eq!(
            window_px((Some(1.9), None), (1000.0, 1000.0)).unwrap(),
            (3040, 1728)
        );
        assert!(window_px((Some(0.1), None), now).is_err());
        assert!(window_px((Some(1.0), Some(2.0)), now).is_err());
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
