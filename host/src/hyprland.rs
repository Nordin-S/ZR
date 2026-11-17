//! Hyprland IPC (the socket `hyprctl` uses): what the Wayland protocols don't tell us about a window.

use std::io::{Read, Write};
use std::os::unix::net::UnixStream;

use anyhow::{Context, bail};
use serde_json::Value;

/// Scale of the monitor the window with this ext-foreign-toplevel identifier is on. Hyprland uses the window's
/// stable ID in hex for that identifier, and `clients` reports it.
///
/// Only the scale is taken from Hyprland. Its window size is the layout target, which runs ahead of the buffer
/// the app has actually drawn while a resize is in progress.
pub fn scale(identifier: &str) -> anyhow::Result<f64> {
    let clients = parse(&request("j/clients")?)?;
    let monitors = parse(&request("j/monitors")?)?;
    scale_of(&monitors, monitor_of(client(&clients, identifier)?)?)
}

/// A rectangle in Hyprland's layout coordinates (logical px, shared by all monitors).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

/// Where a window sits, and the area an absolute pointer device spans: Hyprland maps such a device's full range
/// onto the bounding box of all enabled monitors.
pub struct Placement {
    /// Hyprland's window size here is its layout target; only the `point` test command uses it.
    pub window: Rect,
    pub layout: Rect,
}

/// `target` is a stable ID (the ext-foreign-toplevel identifier) or a class (app_id).
pub fn placement(target: &str) -> anyhow::Result<Placement> {
    let clients = parse(&request("j/clients")?)?;
    let monitors = parse(&request("j/monitors")?)?;
    placement_of(&clients, &monitors, target)
}

/// Focus (and raise) the window with this stable ID. The P3 pointer clicks whatever is on top at the cursor, so a
/// click meant for a panel's window must bring that window up first.
pub fn focus(identifier: &str) -> anyhow::Result<()> {
    // Hyprland 0.56 dispatchers are Lua; `dispatch X` evaluates `hl.dispatch(X)`.
    dispatch(&format!(
        "hl.dsp.focus({{ window = \"stableid:{identifier}\" }})"
    ))
}

/// Where a window lives on the desktop, to put it back after it has been on zr-0.
#[derive(Debug, PartialEq)]
pub struct Origin {
    /// As a workspace selector: an id, `name:<name>` or `special:<name>`.
    pub workspace: String,
    /// The monitor's name, to make the workspace on again if it has gone meanwhile.
    pub monitor: String,
    pub floating: bool,
    pub at: (f64, f64),
}

pub fn origin(identifier: &str) -> anyhow::Result<Origin> {
    let monitors = parse(&request("j/monitors")?)?;
    origin_of(
        client(&parse(&request("j/clients")?)?, identifier)?,
        &monitors,
    )
}

fn origin_of(c: &Value, monitors: &Value) -> anyhow::Result<Origin> {
    let name = c["workspace"]["name"]
        .as_str()
        .context("window has no workspace")?;
    let workspace = selector(name);
    let id = monitor_of(c)?;
    let monitor = list(monitors, "monitors")?
        .iter()
        .find(|m| m["id"].as_i64() == Some(id))
        .and_then(|m| m["name"].as_str())
        .with_context(|| format!("Hyprland has no monitor {id}"))?
        .to_string();
    Ok(Origin {
        workspace,
        monitor,
        floating: c["floating"].as_bool().unwrap_or(false),
        at: (
            c["at"][0].as_f64().unwrap_or(0.0),
            c["at"][1].as_f64().unwrap_or(0.0),
        ),
    })
}

/// The monitor a workspace (selected as in [`Origin`]) is on, or none if it doesn't exist: Hyprland drops a
/// workspace once it is empty and not shown.
pub fn workspace_monitor(selector: &str) -> anyhow::Result<Option<String>> {
    workspace_monitor_of(&parse(&request("j/workspaces")?)?, selector)
}

fn workspace_monitor_of(workspaces: &Value, selector: &str) -> anyhow::Result<Option<String>> {
    let name = selector.strip_prefix("name:").unwrap_or(selector);
    Ok(list(workspaces, "workspaces")?
        .iter()
        .find(|w| w["name"].as_str() == Some(name))
        .and_then(|w| w["monitor"].as_str())
        .map(String::from))
}

/// A workspace's name as a selector: an id, `name:<name>` or `special:<name>`.
fn selector(name: &str) -> String {
    if name.parse::<i64>().is_ok() || name.starts_with("special:") {
        name.to_string()
    } else {
        format!("name:{name}")
    }
}

/// The workspaces on a monitor that hold windows, as selectors.
pub fn occupied_on(monitor: &str) -> anyhow::Result<Vec<String>> {
    occupied_on_of(&parse(&request("j/workspaces")?)?, monitor)
}

fn occupied_on_of(workspaces: &Value, monitor: &str) -> anyhow::Result<Vec<String>> {
    Ok(list(workspaces, "workspaces")?
        .iter()
        .filter(|w| w["monitor"].as_str() == Some(monitor) && w["windows"].as_i64() > Some(0))
        .filter_map(|w| w["name"].as_str().map(selector))
        .collect())
}

/// Move a workspace to a monitor. Hyprland then also forgets the monitor it was made on, to which it would bring the
/// workspace back if that monitor were added again. The monitor's shown workspace and the focus stay as they are.
pub fn move_workspace(selector: &str, monitor: &str) -> anyhow::Result<()> {
    dispatch(&format!(
        "hl.dsp.workspace.move({{ workspace = \"{selector}\", monitor = \"{monitor}\" }})"
    ))
}

/// Names of the enabled monitors.
pub fn monitor_names() -> anyhow::Result<Vec<String>> {
    Ok(list(&parse(&request("j/monitors")?)?, "monitors")?
        .iter()
        .filter_map(|m| m["name"].as_str().map(String::from))
        .collect())
}

/// `hyprctl output ...`: create or remove a headless output.
pub fn output(args: &str) -> anyhow::Result<()> {
    let reply = request(&format!("output {args}"))?;
    let reply = String::from_utf8_lossy(&reply);
    if reply.trim() != "ok" {
        bail!("`output {args}`: {}", reply.trim());
    }
    Ok(())
}

/// Run Lua in Hyprland's config, e.g. a monitor rule for an output zr-host made.
pub fn eval(lua: &str) -> anyhow::Result<()> {
    let reply = request(&format!("eval {lua}"))?;
    let reply = String::from_utf8_lossy(&reply);
    if reply.trim() != "ok" {
        bail!("Hyprland refused `{lua}`: {}", reply.trim());
    }
    Ok(())
}

/// The area windows can use on a monitor, in layout px: the monitor less what bars reserve. Apps such as
/// Chromium never grow past it, whatever size they are asked for.
pub fn usable(monitor: &str) -> anyhow::Result<Rect> {
    usable_of(&parse(&request("j/monitors")?)?, monitor)
}

fn usable_of(monitors: &Value, name: &str) -> anyhow::Result<Rect> {
    let m = list(monitors, "monitors")?
        .iter()
        .find(|m| m["name"].as_str() == Some(name))
        .with_context(|| format!("Hyprland has no monitor {name}"))?;
    let field = |key: &str| {
        m[key]
            .as_f64()
            .with_context(|| format!("monitor {name} has no `{key}`"))
    };
    let scale = field("scale")?;
    let (mut w, mut h) = (field("width")? / scale, field("height")? / scale);
    if m["transform"].as_i64().unwrap_or(0) % 2 == 1 {
        std::mem::swap(&mut w, &mut h);
    }
    // Left, top, right, bottom.
    let reserved = |i: usize| m["reserved"][i].as_f64().unwrap_or(0.0);
    Ok(Rect {
        x: field("x")? + reserved(0),
        y: field("y")? + reserved(1),
        w: w - reserved(0) - reserved(2),
        h: h - reserved(1) - reserved(3),
    })
}

pub fn dispatch(lua: &str) -> anyhow::Result<()> {
    let reply = request(&format!("dispatch {lua}"))?;
    let reply = String::from_utf8_lossy(&reply);
    if !reply.trim_start().starts_with("ok") {
        bail!("Hyprland refused `{lua}`: {}", reply.trim());
    }
    Ok(())
}

/// A string option's value (`hyprctl getoption`), e.g. `input:kb_layout`.
pub fn option_str(name: &str) -> anyhow::Result<String> {
    let v = parse(&request(&format!("j/getoption {name}"))?)?;
    Ok(v["str"]
        .as_str()
        .with_context(|| format!("{name} is not a string option"))?
        .to_string())
}

/// Press and release one key in a window without focusing it (Hyprland's `send_shortcut`, which hands it to the
/// window's surface, past any input method). `code` is evdev's; `mods` Hyprland's names (SHIFT, CTRL, ...).
pub fn send_key(identifier: &str, mods: &[&str], code: u16) -> anyhow::Result<()> {
    dispatch(&format!(
        "hl.dsp.send_shortcut({{ mods = \"{}\", key = \"code:{}\", window = \"stableid:{identifier}\" }})",
        mods.join(" "),
        // Hyprland takes xkb keycodes, evdev's plus 8.
        u32::from(code) + 8
    ))
}

pub fn cursor() -> anyhow::Result<(f64, f64)> {
    let pos = parse(&request("j/cursorpos")?)?;
    Ok((
        pos["x"].as_f64().context("cursorpos has no x")?,
        pos["y"].as_f64().context("cursorpos has no y")?,
    ))
}

fn placement_of(clients: &Value, monitors: &Value, target: &str) -> anyhow::Result<Placement> {
    let c = client(clients, target)?;
    let pair = |key: &str| -> anyhow::Result<(f64, f64)> {
        match (c[key][0].as_f64(), c[key][1].as_f64()) {
            (Some(a), Some(b)) => Ok((a, b)),
            _ => bail!("window {target} has no `{key}`"),
        }
    };
    let (x, y) = pair("at")?;
    let (w, h) = pair("size")?;
    Ok(Placement {
        window: Rect { x, y, w, h },
        layout: layout_of(monitors)?,
    })
}

fn layout_of(monitors: &Value) -> anyhow::Result<Rect> {
    let (mut x0, mut y0, mut x1, mut y1) = (f64::MAX, f64::MAX, f64::MIN, f64::MIN);
    for m in list(monitors, "monitors")? {
        let field = |key: &str| {
            m[key]
                .as_f64()
                .with_context(|| format!("monitor has no `{key}`"))
        };
        let scale = field("scale")?;
        // Monitor position is already logical; its size is the mode's pixels, before rotation and scale.
        let (mut w, mut h) = (field("width")? / scale, field("height")? / scale);
        if m["transform"].as_i64().unwrap_or(0) % 2 == 1 {
            std::mem::swap(&mut w, &mut h);
        }
        let (x, y) = (field("x")?, field("y")?);
        x0 = x0.min(x);
        y0 = y0.min(y);
        x1 = x1.max(x + w);
        y1 = y1.max(y + h);
    }
    if x1 <= x0 || y1 <= y0 {
        bail!("Hyprland reports no enabled monitor");
    }
    Ok(Rect {
        x: x0,
        y: y0,
        w: x1 - x0,
        h: y1 - y0,
    })
}

/// The stable ID of the window `target` names (a stable ID or a class).
pub fn stable_id(target: &str) -> anyhow::Result<String> {
    let clients = parse(&request("j/clients")?)?;
    let c = client(&clients, target)?;
    Ok(c["stableId"]
        .as_str()
        .with_context(|| format!("window {target} has no stableId"))?
        .to_string())
}

fn client<'a>(clients: &'a Value, target: &str) -> anyhow::Result<&'a Value> {
    let found = list(clients, "clients")?;
    found
        .iter()
        .find(|c| c["stableId"].as_str() == Some(target))
        .or_else(|| found.iter().find(|c| c["class"].as_str() == Some(target)))
        .with_context(|| format!("Hyprland has no window with stableId or class {target}"))
}

fn monitor_of(client: &Value) -> anyhow::Result<i64> {
    client["monitor"]
        .as_i64()
        .with_context(|| format!("window {} is on no monitor", client["stableId"]))
}

fn scale_of(monitors: &Value, id: i64) -> anyhow::Result<f64> {
    let monitor = list(monitors, "monitors")?
        .iter()
        .find(|m| m["id"].as_i64() == Some(id))
        .with_context(|| format!("Hyprland has no monitor {id}"))?;
    match monitor["scale"].as_f64() {
        Some(scale) if scale > 0.0 => Ok(scale),
        _ => bail!("monitor {id} has no usable scale ({})", monitor["scale"]),
    }
}

/// The protocol zr-host speaks with the zr-hypr plugin (`PROTOCOL` in hypr/main.cpp).
pub const PLUGIN_PROTOCOL: u64 = 2;

/// Whether the zr-hypr plugin is loaded and speaks [`PLUGIN_PROTOCOL`]. Anything else, including no answer, means
/// the capture/uinput paths, so a missing or stale plugin never takes zr down. Says which on stdout.
pub fn plugin() -> bool {
    match request("zr version").and_then(|reply| plugin_protocol(&reply)) {
        Ok(Some(PLUGIN_PROTOCOL)) => {
            println!("zr-hypr plugin loaded, protocol {PLUGIN_PROTOCOL}");
            true
        }
        Ok(Some(p)) => {
            println!(
                "zr-hypr plugin speaks protocol {p}, zr-host {PLUGIN_PROTOCOL}: not used (rebuild and reload it)"
            );
            false
        }
        Ok(None) => {
            println!("no zr-hypr plugin: capture and uinput paths");
            false
        }
        Err(e) => {
            println!("zr-hypr plugin check failed ({e:#}): capture and uinput paths");
            false
        }
    }
}

/// A pointer event for the window with this stable ID, straight to its surface through the plugin; `x`, `y` in
/// the window's logical px. The real cursor doesn't move, and a covered window gets the event all the same.
///
/// The outer error means the plugin can't be reached (unloaded, IPC gone), so the caller falls back to uinput;
/// the inner one that the plugin refused this event (no surface there, window closed), which drops only it.
pub fn plugin_pointer(
    identifier: &str,
    x: f64,
    y: f64,
    buttons: u8,
) -> anyhow::Result<Result<(), String>> {
    plugin_reply(&request(&format!(
        "zr pointer {identifier} {x:.2} {y:.2} {buttons}"
    ))?)
}

/// Scroll where the last [`plugin_pointer`] for this window pointed, in 1/120 notches, positive up / right.
/// Errors as for [`plugin_pointer`].
pub fn plugin_scroll(
    identifier: &str,
    vertical: i32,
    horizontal: i32,
) -> anyhow::Result<Result<(), String>> {
    plugin_reply(&request(&format!(
        "zr scroll {identifier} {vertical} {horizontal}"
    ))?)
}

fn plugin_reply(reply: &[u8]) -> anyhow::Result<Result<(), String>> {
    let reply = String::from_utf8_lossy(reply);
    match reply.trim() {
        "ok" => Ok(Ok(())),
        "unknown request" => bail!("zr-hypr plugin is not loaded any more"),
        refused => Ok(Err(refused.to_owned())),
    }
}

/// The plugin's protocol from its `zr version` reply; `None` if Hyprland doesn't know the command.
fn plugin_protocol(reply: &[u8]) -> anyhow::Result<Option<u64>> {
    if reply.trim_ascii() == b"unknown request" {
        return Ok(None);
    }
    let v = parse(reply)?;
    if v["plugin"] != "zr-hypr" {
        bail!("`zr version` answered by something else: {v}");
    }
    v["protocol"]
        .as_u64()
        .map(Some)
        .with_context(|| format!("`zr version` reply has no protocol: {v}"))
}

fn list<'a>(v: &'a Value, what: &str) -> anyhow::Result<&'a Vec<Value>> {
    v.as_array()
        .with_context(|| format!("`{what}` reply is not a list"))
}

fn parse(reply: &[u8]) -> anyhow::Result<Value> {
    serde_json::from_slice(reply).context("Hyprland IPC reply is not JSON")
}

fn request(command: &str) -> anyhow::Result<Vec<u8>> {
    let runtime = std::env::var("XDG_RUNTIME_DIR").context("XDG_RUNTIME_DIR is not set")?;
    let instance =
        std::env::var("HYPRLAND_INSTANCE_SIGNATURE").context("not running under Hyprland")?;
    let mut sock = UnixStream::connect(format!("{runtime}/hypr/{instance}/.socket.sock"))
        .context("connecting to Hyprland's IPC socket")?;
    sock.write_all(command.as_bytes())?;
    let mut reply = Vec::new();
    sock.read_to_end(&mut reply)?;
    Ok(reply)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plugin_protocol_from_the_replies_hyprland_gives() {
        // As answered by a nested Hyprland 0.56 without and with the plugin loaded.
        assert_eq!(plugin_protocol(b"unknown request").unwrap(), None);
        assert_eq!(
            plugin_protocol(br#"{"plugin": "zr-hypr", "protocol": 1}"#).unwrap(),
            Some(1)
        );
        assert!(plugin_protocol(br#"{"plugin": "other", "protocol": 1}"#).is_err());
        assert!(plugin_protocol(b"zr: unknown request (try: zr version)").is_err());
    }

    #[test]
    fn plugin_replies_to_input() {
        assert_eq!(plugin_reply(b"ok").unwrap(), Ok(()));
        assert!(plugin_reply(b"unknown request").is_err());
        assert_eq!(
            plugin_reply(b"zr: no mapped window 1f").unwrap(),
            Err("zr: no mapped window 1f".to_owned())
        );
    }

    // Trimmed `hyprctl clients -j` / `monitors -j` output, fields as Hyprland formats them.
    const CLIENTS: &str = r#"[{
    "address": "0x55d1c3f0a2b0",
    "at": [3850, 40],
    "size": [1300, 900],
    "monitor": 1,
    "class": "zr-test",
    "stableId": "1f"
},{
    "address": "0x55d1c3f0b9e0",
    "at": [0, 0],
    "size": [1920, 1080],
    "monitor": 0,
    "class": "kitty",
    "stableId": "20"
}]"#;
    // eDP-1 at scale 1 left, zr-0 at 1.25 right of it, a portrait monitor (transform 1) below.
    const MONITORS: &str = r#"[{
    "id": 0,
    "name": "eDP-1",
    "width": 1920,
    "height": 1080,
    "x": 0,
    "y": 0,
    "scale": 1.00,
    "transform": 0
},{
    "id": 1,
    "name": "zr-0",
    "width": 3840,
    "height": 2160,
    "x": 1920,
    "y": 0,
    "scale": 1.25,
    "transform": 0
},{
    "id": 2,
    "name": "DP-1",
    "width": 1920,
    "height": 1080,
    "x": 0,
    "y": 1080,
    "scale": 1.00,
    "transform": 1
}]"#;

    fn json(s: &str) -> Value {
        parse(s.as_bytes()).unwrap()
    }

    #[test]
    fn finds_scale_by_stable_id() {
        let (clients, monitors) = (json(CLIENTS), json(MONITORS));
        let monitor = monitor_of(client(&clients, "1f").unwrap()).unwrap();
        assert_eq!(scale_of(&monitors, monitor).unwrap(), 1.25);
        let monitor = monitor_of(client(&clients, "20").unwrap()).unwrap();
        assert_eq!(scale_of(&monitors, monitor).unwrap(), 1.0);
    }

    #[test]
    fn unknown_window_or_monitor_is_an_error() {
        assert!(client(&json(CLIENTS), "ff").is_err());
        assert!(scale_of(&json(MONITORS), 7).is_err());
    }

    #[test]
    fn origin_keeps_workspace_selector_monitor_and_floating() {
        let monitors = json(MONITORS);
        let c: Value = parse(
            br#"{"at": [10, 20], "floating": true, "monitor": 1, "workspace": {"id": 3, "name": "3"}}"#,
        )
        .unwrap();
        let want = Origin {
            workspace: "3".into(),
            monitor: "zr-0".into(),
            floating: true,
            at: (10.0, 20.0),
        };
        assert_eq!(origin_of(&c, &monitors).unwrap(), want);
        let c: Value = parse(
            br#"{"at": [0, 0], "floating": false, "monitor": 0, "workspace": {"id": 9, "name": "web"}}"#,
        )
        .unwrap();
        assert_eq!(origin_of(&c, &monitors).unwrap().workspace, "name:web");
        let c: Value =
            parse(br#"{"at": [0, 0], "floating": false, "monitor": 0, "workspace": {"id": -98, "name": "special:magic"}}"#).unwrap();
        assert_eq!(origin_of(&c, &monitors).unwrap().workspace, "special:magic");
    }

    #[test]
    fn lists_the_occupied_workspaces_on_a_monitor() {
        let ws = json(
            r#"[{"name": "1", "monitor": "zr-0", "windows": 2}, {"name": "5", "monitor": "zr-0", "windows": 0},
                {"name": "web", "monitor": "zr-0", "windows": 1}, {"name": "2", "monitor": "eDP-1", "windows": 1}]"#,
        );
        assert_eq!(occupied_on_of(&ws, "zr-0").unwrap(), ["1", "name:web"]);
    }

    #[test]
    fn finds_a_workspace_by_selector_and_misses_a_gone_one() {
        let ws = json(
            r#"[{"id": 1, "name": "1", "monitor": "eDP-1"}, {"id": 9, "name": "web", "monitor": "zr-0"},
                {"id": -98, "name": "special:magic", "monitor": "eDP-1"}]"#,
        );
        assert_eq!(
            workspace_monitor_of(&ws, "1").unwrap().as_deref(),
            Some("eDP-1")
        );
        assert_eq!(
            workspace_monitor_of(&ws, "name:web").unwrap().as_deref(),
            Some("zr-0")
        );
        assert_eq!(
            workspace_monitor_of(&ws, "special:magic")
                .unwrap()
                .as_deref(),
            Some("eDP-1")
        );
        assert_eq!(workspace_monitor_of(&ws, "2").unwrap(), None);
    }

    #[test]
    fn usable_area_is_logical_size_less_reserved() {
        let monitors = json(
            r#"[{"name": "zr-0", "width": 3840, "height": 2160, "x": 4828, "y": -1178, "scale": 1.25,
                 "transform": 0, "reserved": [0, 30, 0, 10]}]"#,
        );
        let want = Rect {
            x: 4828.0,
            y: -1148.0,
            w: 3072.0,
            h: 1688.0,
        };
        assert_eq!(usable_of(&monitors, "zr-0").unwrap(), want);
        // No `reserved`: nothing taken.
        let want = Rect {
            x: 0.0,
            y: 0.0,
            w: 1920.0,
            h: 1080.0,
        };
        assert_eq!(usable_of(&json(MONITORS), "eDP-1").unwrap(), want);
        assert!(usable_of(&json(MONITORS), "zr-9").is_err());
    }

    #[test]
    fn layout_spans_all_monitors_in_logical_px() {
        let p = placement_of(&json(CLIENTS), &json(MONITORS), "zr-test").unwrap();
        // zr-0 is 3072 logical px wide; DP-1 is 1080 wide and 1920 tall once rotated.
        let layout = Rect {
            x: 0.0,
            y: 0.0,
            w: 1920.0 + 3072.0,
            h: 1080.0 + 1920.0,
        };
        assert_eq!(p.layout, layout);
        let window = Rect {
            x: 3850.0,
            y: 40.0,
            w: 1300.0,
            h: 900.0,
        };
        assert_eq!(p.window, window);
    }
}
