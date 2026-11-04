//! `zr-mcp`: an MCP server (stdio, JSON-RPC 2.0, one message per line) that lets an AI agent read the zr scene.
//! It holds no state and enforces nothing itself: it asks zr-host's scene socket (host/src/scene.rs), which decides
//! what AI may see. So an agent talking to this sees window titles only for windows the user made visible to AI.
//!
//! Registered with an MCP client as a local stdio server, e.g. `claude mcp add zr -- <path>/zr-mcp`.

use std::io::{BufRead, BufReader, Write};
use std::os::unix::net::UnixStream;
use std::path::PathBuf;

use anyhow::{Context, bail};
use serde_json::{Value, json};

/// Protocol revisions this server speaks; the newest is offered when the client asks for one not listed.
const PROTOCOLS: [&str; 4] = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

fn main() -> anyhow::Result<()> {
    let stdin = std::io::stdin();
    let mut stdout = std::io::stdout();
    for line in stdin.lock().lines() {
        let line = line?;
        if line.trim().is_empty() {
            continue;
        }
        if let Some(reply) = handle(&line) {
            writeln!(stdout, "{reply}")?;
            stdout.flush()?;
        }
    }
    Ok(())
}

/// The reply to one message; none for notifications.
fn handle(line: &str) -> Option<Value> {
    let msg: Value = match serde_json::from_str(line) {
        Ok(v) => v,
        Err(e) => return Some(error(Value::Null, -32700, &format!("parse error: {e}"))),
    };
    let id = msg.get("id")?.clone();
    let method = msg["method"].as_str().unwrap_or("");
    let result = match method {
        "initialize" => {
            let asked = msg["params"]["protocolVersion"].as_str().unwrap_or("");
            let version = PROTOCOLS
                .iter()
                .find(|v| **v == asked)
                .unwrap_or(&PROTOCOLS[0]);
            json!({
                "protocolVersion": version,
                "capabilities": { "tools": {} },
                "serverInfo": { "name": "zr", "version": env!("CARGO_PKG_VERSION") },
                "instructions": "zr is the user's XR desktop: their Linux windows on panels in a VR headset. \
                    Window titles (and later contents) are visible only for windows the user made visible to AI \
                    in VR; for the others you see only the app. Don't ask the user to turn visibility on unless \
                    the task needs it.",
            })
        }
        "ping" => json!({}),
        "tools/list" => json!({ "tools": tools() }),
        "tools/call" => call(&msg["params"]),
        _ => return Some(error(id, -32601, &format!("method not found: {method}"))),
    };
    Some(json!({ "jsonrpc": "2.0", "id": id, "result": result }))
}

fn error(id: Value, code: i64, message: &str) -> Value {
    json!({ "jsonrpc": "2.0", "id": id, "error": { "code": code, "message": message } })
}

fn tools() -> Value {
    json!([{
        "name": "list_windows",
        "description": "The user's desktop windows that zr offers to the headset. Each has an id, its app_id, \
            whether it is on a panel in VR (on_panel), and whether the user made it visible to AI (visible_to_ai). \
            Only windows visible to AI carry their title. A panel's pose is in the headset's tracking space \
            (metres, y up; rotation a quaternion x, y, z, w), where the user last left it, if they moved it.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true },
    }])
}

/// A tool's result; errors go back as a tool result the model can read, not as a protocol error.
fn call(params: &Value) -> Value {
    let outcome = match params["name"].as_str() {
        Some("list_windows") => ask(json!({ "op": "windows" })),
        other => Err(anyhow::anyhow!("unknown tool {other:?}")),
    };
    match outcome {
        Ok(v) => json!({
            "content": [{ "type": "text", "text": serde_json::to_string_pretty(&v).unwrap() }],
            "structuredContent": v,
        }),
        Err(e) => {
            json!({ "content": [{ "type": "text", "text": format!("{e:#}") }], "isError": true })
        }
    }
}

/// One request to zr-host's scene socket.
fn ask(request: Value) -> anyhow::Result<Value> {
    let path = socket()?;
    let mut sock = UnixStream::connect(&path).with_context(|| {
        format!(
            "zr-host isn't serving the scene at {} (is `zr-host stream` running?)",
            path.display()
        )
    })?;
    writeln!(sock, "{request}")?;
    let mut line = String::new();
    BufReader::new(&sock).read_line(&mut line)?;
    let reply: Value = serde_json::from_str(&line).context("zr-host's answer isn't JSON")?;
    if let Some(e) = reply.get("error") {
        bail!("zr-host: {e}");
    }
    Ok(reply)
}

/// Where zr-host serves it (host/src/scene.rs).
fn socket() -> anyhow::Result<PathBuf> {
    let dir = std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?;
    Ok(PathBuf::from(dir).join("zr/scene.sock"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn initializes_lists_tools_and_ignores_notifications() {
        let init = handle(r#"{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"#)
            .unwrap();
        assert_eq!(init["result"]["protocolVersion"], "2025-06-18");
        assert!(handle(r#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#).is_none());
        let tools = handle(r#"{"jsonrpc":"2.0","id":2,"method":"tools/list"}"#).unwrap();
        assert_eq!(tools["result"]["tools"][0]["name"], "list_windows");
        let unknown = handle(r#"{"jsonrpc":"2.0","id":3,"method":"nope"}"#).unwrap();
        assert_eq!(unknown["error"]["code"], -32601);
    }

    #[test]
    fn an_unknown_tool_is_a_tool_error() {
        let r = handle(r#"{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"x"}}"#)
            .unwrap();
        assert_eq!(r["result"]["isError"], true);
    }
}
