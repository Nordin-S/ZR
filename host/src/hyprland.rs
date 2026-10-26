//! Hyprland IPC (the socket `hyprctl` uses): what the Wayland protocols don't tell us about a window.

use std::io::{Read, Write};
use std::os::unix::net::UnixStream;

use anyhow::{Context, bail};

/// Scale of the monitor the window with this ext-foreign-toplevel identifier is on. Hyprland uses the window's
/// stable ID in hex for that identifier, and `clients` reports it.
///
/// Only the scale is taken from Hyprland. Its window size is the layout target, which runs ahead of the buffer
/// the app has actually drawn while a resize is in progress.
pub fn scale(identifier: &str) -> anyhow::Result<f64> {
    let monitor = monitor_of(&request("j/clients")?, identifier)?;
    scale_of(&request("j/monitors")?, monitor)
}

fn monitor_of(clients: &[u8], identifier: &str) -> anyhow::Result<i64> {
    let clients: serde_json::Value = serde_json::from_slice(clients)?;
    let client = clients
        .as_array()
        .context("`clients` reply is not a list")?
        .iter()
        .find(|c| c["stableId"].as_str() == Some(identifier))
        .with_context(|| format!("Hyprland has no window with stableId {identifier}"))?;
    client["monitor"]
        .as_i64()
        .with_context(|| format!("window {identifier} is on no monitor"))
}

fn scale_of(monitors: &[u8], id: i64) -> anyhow::Result<f64> {
    let monitors: serde_json::Value = serde_json::from_slice(monitors)?;
    let monitor = monitors
        .as_array()
        .context("`monitors` reply is not a list")?
        .iter()
        .find(|m| m["id"].as_i64() == Some(id))
        .with_context(|| format!("Hyprland has no monitor {id}"))?;
    match monitor["scale"].as_f64() {
        Some(scale) if scale > 0.0 => Ok(scale),
        _ => bail!("monitor {id} has no usable scale ({})", monitor["scale"]),
    }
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

    // Trimmed `hyprctl clients -j` / `monitors -j` output, fields as Hyprland formats them.
    const CLIENTS: &str = r#"[{
    "address": "0x55d1c3f0a2b0",
    "size": [1300, 900],
    "monitor": 1,
    "class": "zr-test",
    "stableId": "1f"
},{
    "address": "0x55d1c3f0b9e0",
    "size": [1920, 1080],
    "monitor": 0,
    "class": "kitty",
    "stableId": "20"
}]"#;
    const MONITORS: &str = r#"[{
    "id": 0,
    "name": "eDP-1",
    "scale": 1.00
},{
    "id": 1,
    "name": "zr-0",
    "scale": 1.25
}]"#;

    #[test]
    fn finds_scale_by_stable_id() {
        let monitor = monitor_of(CLIENTS.as_bytes(), "1f").unwrap();
        assert_eq!(scale_of(MONITORS.as_bytes(), monitor).unwrap(), 1.25);
        let monitor = monitor_of(CLIENTS.as_bytes(), "20").unwrap();
        assert_eq!(scale_of(MONITORS.as_bytes(), monitor).unwrap(), 1.0);
    }

    #[test]
    fn unknown_window_or_monitor_is_an_error() {
        assert!(monitor_of(CLIENTS.as_bytes(), "ff").is_err());
        assert!(scale_of(MONITORS.as_bytes(), 7).is_err());
    }
}
