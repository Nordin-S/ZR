//! Ollama on localhost (companions spec, Router and Small LLM): plain HTTP/1.1 over a TcpStream, one request per
//! connection, so zr-host needs no HTTP crate and no async runtime. Every call has a deadline: a model that hangs
//! costs the caller that long and no more.

use std::io::{Read, Write};
use std::net::{SocketAddr, TcpStream};
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::{Value, json};

const ADDR: &str = "127.0.0.1:11434";
pub const EMBED_MODEL: &str = "nomic-embed-text";
/// Models stay loaded this long after the last call; `keep_warm` calls them more often than that.
const KEEP_ALIVE: &str = "30m";
/// Loading a model takes seconds, and Ollama gives up loading when the caller does (seen 2026-11-08): a router's
/// 250 ms call never loads one. So the models are loaded apart from events, with time to spare.
const LOAD_DEADLINE: Duration = Duration::from_secs(60);
const WARM_AGAIN: Duration = Duration::from_secs(600);
const RETRY: Duration = Duration::from_secs(30);

/// Keeps the embedding model and `chat` loaded for as long as zr-host runs: loads them now (retrying every 30 s while
/// Ollama isn't there) and again every 10 minutes, so they never unload between events.
pub fn keep_warm(chat: &'static str) {
    std::thread::spawn(move || {
        let mut was = [None, None];
        loop {
            let results = [
                embed(&["warm".to_string()], LOAD_DEADLINE).map(|_| ()),
                post(
                    "/api/generate",
                    &json!({"model": chat, "keep_alive": KEEP_ALIVE}),
                    LOAD_DEADLINE,
                )
                .map(|_| ()),
            ];
            for (i, (r, name)) in results.iter().zip([EMBED_MODEL, chat]).enumerate() {
                let ok = r.is_ok();
                if was[i] != Some(ok) {
                    match r {
                        Ok(()) => println!("ollama: {name} loaded"),
                        Err(e) => println!("ollama: {name} not loaded, retrying every 30 s: {e:#}"),
                    }
                }
                was[i] = Some(ok);
            }
            std::thread::sleep(if results.iter().all(|r| r.is_ok()) {
                WARM_AGAIN
            } else {
                RETRY
            });
        }
    });
}

/// POSTs `body` to `path` and returns the JSON answer, all within `deadline`.
pub fn post(path: &str, body: &Value, deadline: Duration) -> anyhow::Result<Value> {
    let start = Instant::now();
    let addr: SocketAddr = ADDR.parse()?;
    let mut sock = TcpStream::connect_timeout(&addr, deadline).context("Ollama isn't answering")?;
    let left = |what: &str| {
        deadline
            .checked_sub(start.elapsed())
            .filter(|d| !d.is_zero())
            .with_context(|| format!("Ollama: over {deadline:?} ({what})"))
    };
    sock.set_nodelay(true)?;
    let payload = body.to_string();
    sock.set_write_timeout(Some(left("connect")?))?;
    write!(
        sock,
        "POST {path} HTTP/1.1\r\nHost: {ADDR}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{payload}",
        payload.len()
    )?;
    let mut raw = Vec::new();
    let mut buf = [0u8; 16384];
    loop {
        sock.set_read_timeout(Some(left("answer")?))?;
        match sock.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => raw.extend_from_slice(&buf[..n]),
            Err(e)
                if matches!(
                    e.kind(),
                    std::io::ErrorKind::WouldBlock | std::io::ErrorKind::TimedOut
                ) =>
            {
                bail!("Ollama: over {deadline:?} (answer)")
            }
            Err(e) => return Err(e.into()),
        }
    }
    let split = raw
        .windows(4)
        .position(|w| w == b"\r\n\r\n")
        .context("Ollama: no HTTP header")?;
    let head = String::from_utf8_lossy(&raw[..split]);
    let status = head.split_whitespace().nth(1).unwrap_or_default();
    let mut body = raw[split + 4..].to_vec();
    if head.lines().any(|l| {
        l.to_ascii_lowercase()
            .starts_with("transfer-encoding: chunked")
    }) {
        body = unchunk(&body)?;
    }
    let answer: Value = serde_json::from_slice(&body).context("Ollama: answer isn't JSON")?;
    if status != "200" {
        bail!(
            "Ollama {status}: {}",
            answer["error"].as_str().unwrap_or("?")
        );
    }
    Ok(answer)
}

fn unchunk(mut b: &[u8]) -> anyhow::Result<Vec<u8>> {
    let mut out = Vec::new();
    loop {
        let eol = b
            .windows(2)
            .position(|w| w == b"\r\n")
            .context("bad chunk")?;
        let size = std::str::from_utf8(&b[..eol])?
            .split(';')
            .next()
            .unwrap_or("");
        let size = usize::from_str_radix(size.trim(), 16)?;
        b = &b[eol + 2..];
        if size == 0 {
            return Ok(out);
        }
        out.extend_from_slice(b.get(..size).context("short chunk")?);
        b = b.get(size + 2..).context("short chunk")?;
    }
}

/// Unit-length embeddings, one per text. On the GPU: on the CPU, with six windows streaming, the router's p95 went
/// from 56.6 ms to 160 (`dev.sh router-ab`, 2026-11-08), the CPU being the capture's and the test windows'.
pub fn embed(texts: &[String], deadline: Duration) -> anyhow::Result<Vec<Vec<f32>>> {
    let answer = post(
        "/api/embed",
        &json!({"model": EMBED_MODEL, "input": texts, "keep_alive": KEEP_ALIVE}),
        deadline,
    )?;
    let vectors = answer["embeddings"]
        .as_array()
        .context("Ollama: no embeddings")?;
    if vectors.len() != texts.len() {
        bail!(
            "Ollama: {} embeddings for {} texts",
            vectors.len(),
            texts.len()
        );
    }
    Ok(vectors
        .iter()
        .map(|v| {
            let mut v: Vec<f32> = v
                .as_array()
                .map(|a| {
                    a.iter()
                        .filter_map(|x| x.as_f64())
                        .map(|x| x as f32)
                        .collect()
                })
                .unwrap_or_default();
            let norm = v.iter().map(|x| x * x).sum::<f32>().sqrt();
            if norm > 0.0 {
                v.iter_mut().for_each(|x| *x /= norm);
            }
            v
        })
        .collect())
}

/// A chat turn with thinking off, held to `format` (a JSON schema), at temperature `temperature`, at most
/// `most_tokens` long. The answer's text.
pub fn chat(
    model: &str,
    system: &str,
    user: &str,
    format: &Value,
    temperature: f32,
    most_tokens: u32,
    deadline: Duration,
) -> anyhow::Result<String> {
    let answer = post(
        "/api/chat",
        &json!({
            "model": model,
            "stream": false,
            "think": false,
            "keep_alive": KEEP_ALIVE,
            "format": format,
            "options": {"temperature": temperature, "num_predict": most_tokens},
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
        }),
        deadline,
    )?;
    answer["message"]["content"]
        .as_str()
        .map(str::to_string)
        .context("Ollama: no message")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn chunked_bodies_are_joined() {
        assert_eq!(
            unchunk(b"4\r\n{\"a\"\r\n3\r\n:1}\r\n0\r\n\r\n").unwrap(),
            b"{\"a\":1}"
        );
    }
}
