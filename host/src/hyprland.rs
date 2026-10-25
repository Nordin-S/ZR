//! Hyprland IPC (the socket `hyprctl` uses): window geometry the Wayland protocols don't expose.

use std::io::{Read, Write};
use std::os::unix::net::UnixStream;

use anyhow::{Context, bail};

/// Logical size (layout pixels, before monitor scale) of the window with this ext-foreign-toplevel
/// identifier. Hyprland uses the window's stable ID in hex for that identifier, and `clients` reports it.
pub fn logical_size(identifier: &str) -> anyhow::Result<(u32, u32)> {
    size_in_clients(&request("j/clients")?, identifier)
}

fn size_in_clients(reply: &[u8], identifier: &str) -> anyhow::Result<(u32, u32)> {
    let clients: serde_json::Value = serde_json::from_slice(reply)?;
    let client = clients
        .as_array()
        .context("`clients` reply is not a list")?
        .iter()
        .find(|c| c["stableId"].as_str() == Some(identifier))
        .with_context(|| format!("Hyprland has no window with stableId {identifier}"))?;
    let size = &client["size"];
    match (size[0].as_u64(), size[1].as_u64()) {
        (Some(w), Some(h)) if w > 0 && h > 0 => Ok((w as u32, h as u32)),
        _ => bail!("window {identifier} has no usable size ({size})"),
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

    // Trimmed `hyprctl clients -j` output, fields as Hyprland formats them.
    const CLIENTS: &str = r#"[{
    "address": "0x55d1c3f0a2b0",
    "at": [1200, 80],
    "size": [905, 1002],
    "class": "zr-test",
    "stableId": "1f"
},{
    "address": "0x55d1c3f0b9e0",
    "at": [0, 0],
    "size": [1920, 1080],
    "class": "kitty",
    "stableId": "20"
}]"#;

    #[test]
    fn finds_window_by_stable_id() {
        assert_eq!(
            size_in_clients(CLIENTS.as_bytes(), "20").unwrap(),
            (1920, 1080)
        );
        assert_eq!(
            size_in_clients(CLIENTS.as_bytes(), "1f").unwrap(),
            (905, 1002)
        );
    }

    #[test]
    fn unknown_window_is_an_error() {
        assert!(size_in_clients(CLIENTS.as_bytes(), "ff").is_err());
    }
}
