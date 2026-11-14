//! Listening (avatar spec, Listening): what the user says to iris in VR, while they hold left X or the phone sign.
//! The headset sends the microphone's PCM as it records (HEAR); zr-host keeps it only until it is transcribed, by
//! whisper.cpp's `whisper-server` with `base.en`, started once and kept warm. On the CPU (`--no-gpu`): ggml picks
//! CUDA by itself, and there the first real utterance aborted on an allocation, the GPU's 6 GB taken by the renderer,
//! the encoder, the small LLM and her voice (2026-11-14). Warm on the CPU, a 7 s line: base.en 1.2 s, small.en 4.4 s,
//! the same words; base.en, as it adds least to her answer. The words go to iris's session (herdr.rs) and back to the
//! headset for her card; the audio is never written anywhere.
//!
//! Fail soft: without whisper-server or the model, the headset is told she can't hear, and nothing else changes.

use std::io::{Read, Write};
use std::net::{SocketAddr, TcpStream};
use std::os::unix::process::CommandExt;
use std::path::PathBuf;
use std::process::{Command, Stdio};
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::Value;

/// The headset's microphone rate, whisper's own.
pub const RATE: u32 = 16_000;
/// The longest the host keeps of one utterance (samples): a minute, past which the rest is dropped.
pub const MOST: usize = 60 * RATE as usize;
/// The least worth transcribing (samples): a tap of the button, not speech.
pub const LEAST: usize = RATE as usize * 3 / 10;
const ADDR: &str = "127.0.0.1:7611";
/// Whisper's warm time for a minute's audio is under 10 s on this CPU; past this it's stuck.
const DEADLINE: Duration = Duration::from_secs(30);

/// Below this peak (of full scale) there's no voice in it, only the room: whisper makes words of silence ("you").
const QUIET: f32 = 0.02;

/// `$ZR_WHISPER_MODEL`, or the model `dev.sh voice` puts in place.
fn model() -> Option<PathBuf> {
    std::env::var_os("ZR_WHISPER_MODEL")
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("HOME")
                .map(|h| PathBuf::from(h).join(".local/share/zr/whisper/ggml-base.en.bin"))
        })
        .filter(|p| p.exists())
}

/// How often a server that died is started again in one run, a while apart.
const RESTARTS: u32 = 5;
const RESTART_AFTER: Duration = Duration::from_secs(5);

/// Starts whisper-server for the host's life (it dies with zr-host), again if it dies; false, logged, when it can't.
pub fn start() -> bool {
    let cmd = match command() {
        Ok(c) => c,
        Err(e) => {
            println!("listen: iris can't hear: {e:#}");
            return false;
        }
    };
    let mut child = match cmd()
        .spawn()
        .context("whisper-server (the whisper.cpp package)")
    {
        Ok(c) => c,
        Err(e) => {
            println!("listen: iris can't hear: {e:#}");
            return false;
        }
    };
    std::thread::spawn(move || {
        for restart in 0..=RESTARTS {
            let started = Instant::now();
            // Up once it answers.
            while child.try_wait().ok().flatten().is_none() && TcpStream::connect(ADDR).is_err() {
                std::thread::sleep(Duration::from_millis(250));
            }
            if child.try_wait().ok().flatten().is_none() {
                println!(
                    "listen: whisper is up ({:.1} s)",
                    started.elapsed().as_secs_f64()
                );
            }
            let status = child.wait().map(|s| s.to_string()).unwrap_or_default();
            if restart == RESTARTS {
                println!("listen: whisper-server stopped ({status}); iris can't hear");
                return;
            }
            println!("listen: whisper-server stopped ({status}); again in {RESTART_AFTER:?}");
            std::thread::sleep(RESTART_AFTER);
            match cmd().spawn() {
                Ok(c) => child = c,
                Err(e) => {
                    println!("listen: whisper-server didn't start again: {e:#}; iris can't hear");
                    return;
                }
            }
        }
    });
    true
}

/// The server's command, made afresh for each start.
fn command() -> anyhow::Result<impl Fn() -> Command> {
    let model = model().context("no whisper model (./dev.sh voice puts one in place)")?;
    Ok(move || server(&model))
}

fn server(model: &std::path::Path) -> Command {
    let (host, port) = ADDR.split_once(':').unwrap();
    let mut cmd = Command::new("whisper-server");
    cmd.arg("-m").arg(model).args([
        "--host",
        host,
        "--port",
        port,
        "-t",
        "8",
        "--no-timestamps",
        "--no-gpu",
    ]);
    // Silero's voice detection beside the model, when there: only the stretches with speech in them reach whisper,
    // which otherwise hears words in a pause.
    let vad = model.with_file_name("ggml-silero-vad.bin");
    if vad.exists() {
        // Padded past Silero's 30 ms: at that it clipped a first word spoken right as the recording began.
        cmd.arg("--vad").arg("-vm").arg(&vad).args(["-vp", "250"]);
    }
    cmd.stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    // SAFETY: prctl only, between fork and exec: the server goes when zr-host does, however it ends.
    unsafe {
        cmd.pre_exec(|| {
            libc::prctl(libc::PR_SET_PDEATHSIG, libc::SIGTERM);
            Ok(())
        });
    }
    cmd
}

/// What whisper made of `pcm` (s16le mono at RATE): its words, or None when it heard nothing that was speech.
pub fn transcribe(pcm: &[u8]) -> anyhow::Result<Option<String>> {
    if peak(pcm) < QUIET {
        return Ok(None);
    }
    let text = post(&wav(pcm))?;
    Ok(words(&text))
}

/// Whisper's text as words: without its marks for silence and noise (`[BLANK_AUDIO]`, `(wind blowing)`), trimmed;
/// None when nothing is left.
fn words(text: &str) -> Option<String> {
    let mut out = String::new();
    let mut depth = 0;
    for c in text.chars() {
        match c {
            '[' | '(' => depth += 1,
            ']' | ')' => depth = (depth - 1).max(0),
            _ if depth == 0 => out.push(c),
            _ => {}
        }
    }
    let out = out.split_whitespace().collect::<Vec<_>>().join(" ");
    (out.chars().any(char::is_alphanumeric)).then_some(out)
}

fn peak(pcm: &[u8]) -> f32 {
    pcm.chunks_exact(2)
        .map(|s| (i16::from_le_bytes([s[0], s[1]]) as f32 / 32768.0).abs())
        .fold(0.0, f32::max)
}

fn wav(pcm: &[u8]) -> Vec<u8> {
    let mut w = Vec::with_capacity(44 + pcm.len());
    let len = pcm.len() as u32;
    w.extend_from_slice(b"RIFF");
    w.extend_from_slice(&(36 + len).to_le_bytes());
    w.extend_from_slice(b"WAVEfmt ");
    w.extend_from_slice(&16u32.to_le_bytes());
    w.extend_from_slice(&1u16.to_le_bytes()); // PCM
    w.extend_from_slice(&1u16.to_le_bytes()); // mono
    w.extend_from_slice(&RATE.to_le_bytes());
    w.extend_from_slice(&(RATE * 2).to_le_bytes());
    w.extend_from_slice(&2u16.to_le_bytes());
    w.extend_from_slice(&16u16.to_le_bytes());
    w.extend_from_slice(b"data");
    w.extend_from_slice(&len.to_le_bytes());
    w.extend_from_slice(pcm);
    w
}

/// POSTs the WAV to whisper-server's /inference and returns its text.
fn post(wav: &[u8]) -> anyhow::Result<String> {
    let addr: SocketAddr = ADDR.parse()?;
    let mut sock = TcpStream::connect_timeout(&addr, Duration::from_secs(1))
        .context("whisper-server isn't answering")?;
    sock.set_read_timeout(Some(DEADLINE))?;
    sock.set_write_timeout(Some(DEADLINE))?;
    let boundary = "zr-listen-7f3a";
    let mut body = Vec::with_capacity(wav.len() + 512);
    write!(
        body,
        "--{boundary}\r\nContent-Disposition: form-data; name=\"response_format\"\r\n\r\njson\r\n\
         --{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"said.wav\"\r\n\
         Content-Type: audio/wav\r\n\r\n"
    )?;
    body.extend_from_slice(wav);
    write!(body, "\r\n--{boundary}--\r\n")?;
    write!(
        sock,
        "POST /inference HTTP/1.1\r\nHost: {ADDR}\r\nContent-Type: multipart/form-data; boundary={boundary}\r\n\
         Content-Length: {}\r\nConnection: close\r\n\r\n",
        body.len()
    )?;
    sock.write_all(&body)?;
    let mut raw = Vec::new();
    sock.read_to_end(&mut raw)
        .context("whisper-server's answer")?;
    let split = raw
        .windows(4)
        .position(|w| w == b"\r\n\r\n")
        .context("whisper-server: no HTTP header")?;
    let head = String::from_utf8_lossy(&raw[..split]);
    let status = head.split_whitespace().nth(1).unwrap_or_default();
    let answer: Value =
        serde_json::from_slice(&raw[split + 4..]).context("whisper-server: answer isn't JSON")?;
    if status != "200" {
        bail!(
            "whisper-server {status}: {}",
            answer["error"].as_str().unwrap_or("?")
        );
    }
    Ok(answer["text"].as_str().unwrap_or_default().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn whispers_marks_are_not_words() {
        assert_eq!(words(" [BLANK_AUDIO]"), None);
        assert_eq!(words(" (wind blowing) "), None);
        assert_eq!(words(" ..."), None);
        assert_eq!(
            words(" Hey iris, [music] come out\n please."),
            Some("Hey iris, come out please.".to_string())
        );
    }

    #[test]
    fn a_wav_says_what_it_holds() {
        let w = wav(&[0, 0, 1, 0]);
        assert_eq!(&w[..4], b"RIFF");
        assert_eq!(u32::from_le_bytes(w[24..28].try_into().unwrap()), RATE);
        assert_eq!(u32::from_le_bytes(w[40..44].try_into().unwrap()), 4);
        assert_eq!(w.len(), 48);
    }

    /// Against a running whisper-server with the model in place: `cargo test -- --ignored`.
    #[test]
    #[ignore]
    fn silence_is_heard_as_nothing() {
        assert!(start());
        let up = Instant::now();
        while TcpStream::connect(ADDR).is_err() && up.elapsed() < Duration::from_secs(30) {
            std::thread::sleep(Duration::from_millis(250));
        }
        // Not silence, so whisper gets it: a quiet hum with nothing said.
        let hum: Vec<u8> = (0..RATE * 2)
            .flat_map(|i| (((i as f32 * 0.05).sin() * 1500.0) as i16).to_le_bytes())
            .collect();
        assert_eq!(transcribe(&hum).unwrap(), None);
        assert_eq!(transcribe(&vec![0u8; RATE as usize * 2]).unwrap(), None);
    }
}
