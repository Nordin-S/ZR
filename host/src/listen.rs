//! Listening (avatar spec, Listening): what the user says to iris in VR, while they hold left X or the phone sign.
//! The headset sends the microphone's PCM as it records (HEAR); zr-host keeps it only until it is transcribed by
//! whisper.cpp's `whisper-server`, started once and kept warm. On the CPU (`--no-gpu`): ggml picks CUDA by itself, and
//! there the first real utterance aborted on an allocation, the GPU's 6 GB taken by the renderer, the encoder, the
//! small LLM and her voice (2026-11-14). The words go to iris's session (herdr.rs) and back to the headset for her
//! card; the audio is never written anywhere.
//!
//! The user speaks English and Swedish to her, so three servers: `tiny` only says which of the two it is, then
//! KBLab's Swedish `kb-whisper-base`, told it's Swedish, or `base.en` writes it down. How it came to that:
//! - base.en alone (2026-11-14; a 7 s line in 1.2 s, small.en 4.4 s, the same words) garbled every Swedish word.
//! - `base` finding the language itself: on short Swedish it guessed Japanese once and English twice live, and
//!   finding it doubled its time (11 s line: 1.5 s, 2.5 s).
//! - kb-whisper-base told it's Swedish: 10% of Swedish words wrong over 21 lines against base's 36%, but on the
//!   headset it turned the user's English into Swedish ("Tack för att du", 2026-11-16), and she answered in Swedish.
//!   Left to find the language, it calls everything Swedish (p 1.0 on plain English).
//! - Measured 2026-11-16 on 10 English lines (3 Piper voices) and 10 Swedish (2 Piper voices and Klara), as built:
//!   English heard as English 30/30, Swedish as Swedish 26/30, its misses words the same in both ("Status.",
//!   "Hej iris"), which base.en writes down right anyway; 1.74 s a line at p50 (p95 1.94 s), kb alone 1.2 s. kb and
//!   tiny at once, waiting on base.en only for English, made English 3.4 s: they slow each other on the CPU. Both
//!   models transcribing and keeping the surer one picked worse (27/30, 23/30).
//!
//! Fail soft: without whisper-server or a model, the headset is told she can't hear, and nothing else changes;
//! without tiny or base.en, one server hears as before, and English comes out in Swedish.

use std::io::{Read, Write};
use std::net::{SocketAddr, TcpStream};
use std::os::unix::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::OnceLock;
use std::time::{Duration, Instant};

use anyhow::{Context, bail};
use serde_json::Value;

/// The headset's microphone rate, whisper's own.
pub const RATE: u32 = 16_000;
/// The longest the host keeps of one utterance (samples): a minute, past which the rest is dropped.
pub const MOST: usize = 60 * RATE as usize;
/// The least worth transcribing (samples): a tap of the button, not speech.
pub const LEAST: usize = RATE as usize * 3 / 10;
/// The server that writes down Swedish, or the only one; the one for English; the one that picks between them.
const SWEDISH: &str = "127.0.0.1:7611";
const ENGLISH: &str = "127.0.0.1:7612";
const WHICH: &str = "127.0.0.1:7613";
/// Whisper's warm time for a minute's audio is under 10 s on this CPU; past this it's stuck.
const DEADLINE: Duration = Duration::from_secs(30);

/// Below this peak (of full scale) there's no voice in it, only the room: whisper makes words of silence ("you").
const QUIET: f32 = 0.02;

/// One whisper-server: where it answers and its model.
struct Ear {
    addr: &'static str,
    model: PathBuf,
}

/// Whether the three ears are up: else the one at SWEDISH hears alone.
static BOTH: OnceLock<bool> = OnceLock::new();

/// The ears `dev.sh voice` puts in place: tiny, kb-whisper-base and base.en when all three are there; else the one
/// model there is, or `$ZR_WHISPER_MODEL`, alone.
fn ears() -> anyhow::Result<Vec<Ear>> {
    let one = |model: PathBuf| {
        vec![Ear {
            addr: SWEDISH,
            model,
        }]
    };
    if let Some(m) = std::env::var_os("ZR_WHISPER_MODEL") {
        let m = PathBuf::from(m);
        anyhow::ensure!(m.exists(), "no {}", m.display());
        return Ok(one(m));
    }
    let dir =
        PathBuf::from(std::env::var_os("HOME").context("no HOME")?).join(".local/share/zr/whisper");
    let (sv, en, which) = (
        dir.join("ggml-kb-base.bin"),
        dir.join("ggml-base.en.bin"),
        dir.join("ggml-tiny.bin"),
    );
    if sv.exists() && en.exists() && which.exists() {
        return Ok(vec![
            Ear {
                addr: SWEDISH,
                model: sv,
            },
            Ear {
                addr: ENGLISH,
                model: en,
            },
            Ear {
                addr: WHICH,
                model: which,
            },
        ]);
    }
    [sv, dir.join("ggml-base.bin"), en]
        .into_iter()
        .find(|p| p.exists())
        .map(one)
        .context("no whisper model (./dev.sh voice puts them in place)")
}

/// How often a server that died is started again in one run, a while apart.
const RESTARTS: u32 = 5;
const RESTART_AFTER: Duration = Duration::from_secs(5);

/// Starts the whisper-servers for the host's life (they die with zr-host), each again if it dies; false, logged,
/// when she can't hear.
pub fn start() -> bool {
    let ears = match ears() {
        Ok(e) => e,
        Err(e) => {
            println!("listen: iris can't hear: {e:#}");
            return false;
        }
    };
    let both = ears.len() == 3;
    let mut up = 0;
    for ear in ears {
        if keep(ear) {
            up += 1;
        } else if up == 0 {
            // The first is the one that writes down Swedish, or the only one: without it she can't hear.
            return false;
        }
    }
    let _ = BOTH.set(both && up == 3);
    if both && up < 3 {
        println!("listen: English and Swedish apart need all three servers; Swedish only");
    }
    true
}

/// Starts one ear's server and keeps it running; false, logged, when it can't start.
fn keep(ear: Ear) -> bool {
    let name = ear
        .model
        .file_name()
        .unwrap_or_default()
        .to_string_lossy()
        .into_owned();
    let mut child = match server(&ear)
        .spawn()
        .context("whisper-server (the whisper.cpp package)")
    {
        Ok(c) => c,
        Err(e) => {
            println!("listen: {name} can't hear: {e:#}");
            return false;
        }
    };
    std::thread::spawn(move || {
        for restart in 0..=RESTARTS {
            let started = Instant::now();
            // Up once it answers.
            while child.try_wait().ok().flatten().is_none() && TcpStream::connect(ear.addr).is_err()
            {
                std::thread::sleep(Duration::from_millis(250));
            }
            if child.try_wait().ok().flatten().is_none() {
                println!(
                    "listen: whisper is up with {name} ({:.1} s)",
                    started.elapsed().as_secs_f64()
                );
            }
            let status = child.wait().map(|s| s.to_string()).unwrap_or_default();
            if restart == RESTARTS {
                println!("listen: whisper-server with {name} stopped ({status}); not again");
                return;
            }
            println!(
                "listen: whisper-server with {name} stopped ({status}); again in {RESTART_AFTER:?}"
            );
            std::thread::sleep(RESTART_AFTER);
            match server(&ear).spawn() {
                Ok(c) => child = c,
                Err(e) => {
                    println!("listen: whisper-server with {name} didn't start again: {e:#}");
                    return;
                }
            }
        }
    });
    true
}

/// The language a model is told: KBLab's Swedish; an English-only one has only English; OpenAI's multilingual ones
/// find it.
fn language(model: &Path) -> Option<&'static str> {
    let name = model.to_string_lossy();
    if name.contains("kb-") {
        Some("sv")
    } else if name.contains(".en.") {
        None
    } else {
        Some("auto")
    }
}

fn server(ear: &Ear) -> Command {
    let (host, port) = ear.addr.split_once(':').unwrap();
    let mut cmd = Command::new("whisper-server");
    cmd.arg("-m").arg(&ear.model).args([
        "--host",
        host,
        "--port",
        port,
        "-t",
        "8",
        "--no-timestamps",
        "--no-gpu",
    ]);
    if let Some(lang) = language(&ear.model) {
        cmd.args(["-l", lang]);
    }
    // Silero's voice detection beside the model, when there: only the stretches with speech in them reach whisper,
    // which otherwise hears words in a pause.
    let vad = ear.model.with_file_name("ggml-silero-vad.bin");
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
    let wav = wav(pcm);
    if !BOTH.get().copied().unwrap_or(false) {
        return Ok(words(text(&post(SWEDISH, &wav, &[])?)));
    }
    // Plain JSON gives tiny's first guess only; asking for every language's chance runs its guessing twice (0.5 s
    // against 1.05 s a line).
    let english = match post(WHICH, &wav, &[("detect_language", "true")]) {
        Ok(found) => {
            let english = english(&found);
            println!(
                "listen: heard as {} ({})",
                if english { "English" } else { "Swedish" },
                found["language"].as_str().unwrap_or("?")
            );
            english
        }
        Err(e) => {
            println!("listen: no telling English from Swedish ({e:#}); as Swedish");
            false
        }
    };
    let answer = post(if english { ENGLISH } else { SWEDISH }, &wav, &[])?;
    Ok(words(text(&answer)))
}

/// Whether tiny's first guess is English. Any other is taken for Swedish, as its other guesses on short Swedish lines
/// are its neighbours or stranger (Finnish, Norwegian, Hindi for "Hej iris").
fn english(found: &Value) -> bool {
    found["language"].as_str() == Some("english")
}

fn text(answer: &Value) -> &str {
    answer["text"].as_str().unwrap_or_default()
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

/// POSTs the WAV to the whisper-server at `addr`, with these form fields (JSON unless one says otherwise), and
/// returns its answer.
fn post(addr: &str, wav: &[u8], fields: &[(&str, &str)]) -> anyhow::Result<Value> {
    let sock_addr: SocketAddr = addr.parse()?;
    let mut sock = TcpStream::connect_timeout(&sock_addr, Duration::from_secs(1))
        .with_context(|| format!("whisper-server at {addr} isn't answering"))?;
    sock.set_read_timeout(Some(DEADLINE))?;
    sock.set_write_timeout(Some(DEADLINE))?;
    let boundary = "zr-listen-7f3a";
    let mut body = Vec::with_capacity(wav.len() + 512);
    let json = [("response_format", "json")];
    let format = if fields.iter().any(|(k, _)| *k == "response_format") {
        &[][..]
    } else {
        &json[..]
    };
    for (k, v) in format.iter().chain(fields) {
        write!(
            body,
            "--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n"
        )?;
    }
    write!(
        body,
        "--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"said.wav\"\r\n\
         Content-Type: audio/wav\r\n\r\n"
    )?;
    body.extend_from_slice(wav);
    write!(body, "\r\n--{boundary}--\r\n")?;
    write!(
        sock,
        "POST /inference HTTP/1.1\r\nHost: {addr}\r\nContent-Type: multipart/form-data; boundary={boundary}\r\n\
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
    Ok(answer)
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
    fn only_english_is_english() {
        let found = |l: &str| serde_json::json!({ "text": "", "language": l });
        assert!(english(&found("english")));
        assert!(!english(&found("swedish")));
        assert!(!english(&found("hindi")));
        assert!(!english(&serde_json::json!({ "text": "" })));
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
        while TcpStream::connect(SWEDISH).is_err() && up.elapsed() < Duration::from_secs(30) {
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
