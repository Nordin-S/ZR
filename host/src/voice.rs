//! iris's voice (avatar spec, Voice): what she says is spoken as well as shown. Kokoro (af_bella, "the light" on it:
//! the user's pick, 2026-11-14) runs in a Python process of its own (`host/voice/iris-voice.py`), started once and
//! kept warm, as a warm line is ~0.1 s and a cold start seconds. The headset asks for a say's voice once it shows the
//! card (`said`), so a plan's say is heard when its step comes, not when the plan arrives; the text comes from what
//! the host itself accepted (plan.rs and scene.rs checked it), never from the headset.
//!
//! Fail soft: without the venv, or if the process dies, iris says things on her card alone.

use std::io::{BufRead, BufReader, Read, Write};
use std::path::PathBuf;
use std::process::{Command, Stdio};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};

use anyhow::Context;

use crate::companion::Shared;

const SCRIPT: &str = include_str!("../voice/iris-voice.py");
/// The model's own rate (Kokoro); the headset plays it as sent.
pub const RATE: u32 = 24_000;
/// Longest piece of PCM in one VOICE message (samples): a second, so a long sentence doesn't hold the window list's
/// other messages behind it.
const PIECE: usize = RATE as usize;

/// The process's stdin, once it is up.
pub struct Voice {
    to: Box<dyn Write + Send>,
    up: Arc<AtomicBool>,
}

impl Voice {
    /// For tests: lines go to `to`, and it is up.
    #[cfg(test)]
    pub fn to(to: Box<dyn Write + Send>) -> Self {
        Self {
            to,
            up: Arc::new(AtomicBool::new(true)),
        }
    }

    /// Whether it is loaded and listening.
    pub fn up(&self) -> bool {
        self.up.load(Ordering::Relaxed)
    }

    /// Speaks `text` as utterance (`id`, `step`): a say's id and 0, or a plan's id and its step's index.
    pub fn speak(&mut self, id: i64, step: u16, text: &str) -> anyhow::Result<()> {
        // One line each: the text's own tabs and newlines would end it early.
        let line: String = text
            .chars()
            .map(|c| if c.is_control() { ' ' } else { c })
            .collect();
        writeln!(self.to, "{}\t{line}", key(id, step))?;
        Ok(self.to.flush()?)
    }
}

/// An utterance's id to the process and back: the event's id, and the step in its low 16 bits.
fn key(id: i64, step: u16) -> u64 {
    ((id as u64) << 16) | step as u64
}

fn unkey(k: u64) -> (i64, u16) {
    ((k >> 16) as i64, k as u16)
}

/// `$ZR_VOICE_PYTHON`, or the venv `dev.sh voice` makes.
fn python() -> Option<PathBuf> {
    std::env::var_os("ZR_VOICE_PYTHON")
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("HOME")
                .map(|h| PathBuf::from(h).join(".local/share/zr/kokoro/bin/python"))
        })
        .filter(|p| p.exists())
}

/// Starts the voice and gives it to the companions; what it says goes out as VOICE (`voiced`). Logs and returns
/// without one when it can't start.
pub fn start(shared: &Shared) {
    if let Err(e) = spawn(shared) {
        println!("voice: iris speaks on her card only: {e:#}");
    }
}

fn spawn(shared: &Shared) -> anyhow::Result<()> {
    let python = python().context("no Kokoro venv (./dev.sh voice makes one)")?;
    let dir = PathBuf::from(std::env::var_os("XDG_RUNTIME_DIR").context("no XDG_RUNTIME_DIR")?)
        .join("zr");
    std::fs::create_dir_all(&dir)?;
    let script = dir.join("iris-voice.py");
    std::fs::write(&script, SCRIPT)?;
    let mut child = Command::new(&python)
        .arg("-I")
        .arg(&script)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .with_context(|| python.display().to_string())?;
    let up = Arc::new(AtomicBool::new(false));
    let (stdout, stderr) = (child.stdout.take().unwrap(), child.stderr.take().unwrap());
    shared.lock().unwrap().voice = Some(Voice {
        to: Box::new(child.stdin.take().unwrap()),
        up: up.clone(),
    });
    let flag = up.clone();
    std::thread::spawn(move || {
        let started = std::time::Instant::now();
        for line in BufReader::new(stderr).lines().map_while(Result::ok) {
            if line == "READY" {
                println!(
                    "voice: iris's voice is up ({:.1} s)",
                    started.elapsed().as_secs_f64()
                );
                flag.store(true, Ordering::Relaxed);
            } else if !line.contains("Warning") && !line.trim().is_empty() {
                println!("voice: {line}");
            }
        }
    });
    let shared = shared.clone();
    std::thread::spawn(move || {
        let end = read(stdout, &shared);
        up.store(false, Ordering::Relaxed);
        let status = child.wait().map(|s| s.to_string()).unwrap_or_default();
        println!("voice: iris's voice stopped ({status}): {end:#}; she speaks on her card only");
        shared.lock().unwrap().voice = None;
    });
    Ok(())
}

/// The process's frames, each sent on in pieces until it ends.
fn read(stdout: impl Read, shared: &Shared) -> anyhow::Error {
    let mut from = BufReader::new(stdout);
    loop {
        let mut head = [0u8; 13];
        if let Err(e) = from.read_exact(&mut head) {
            return e.into();
        }
        let k = u64::from_le_bytes(head[..8].try_into().unwrap());
        let n = u32::from_le_bytes(head[8..12].try_into().unwrap()) as usize;
        let mut pcm = vec![0u8; n * 2];
        if let Err(e) = from.read_exact(&mut pcm) {
            return e.into();
        }
        let (id, step) = unkey(k);
        let mut c = shared.lock().unwrap();
        for message in pieces(id, step, head[12] != 0, &pcm) {
            c.voiced(id, step, message);
        }
    }
}

/// VOICE payloads for one frame (proto/wire.md): `u64 id`, `u16 step`, `u8 last`, then s16le PCM; `last` only on the
/// final piece of the final frame. An empty last frame is one piece without samples.
fn pieces(id: i64, step: u16, last: bool, pcm: &[u8]) -> Vec<Vec<u8>> {
    let chunks: Vec<&[u8]> = if pcm.is_empty() {
        vec![&[]]
    } else {
        pcm.chunks(PIECE * 2).collect()
    };
    let n = chunks.len();
    chunks
        .into_iter()
        .enumerate()
        .map(|(i, c)| {
            let mut p = Vec::with_capacity(11 + c.len());
            p.extend_from_slice(&(id as u64).to_le_bytes());
            p.extend_from_slice(&step.to_le_bytes());
            p.push((last && i == n - 1) as u8);
            p.extend_from_slice(c);
            p
        })
        .collect()
}

/// The lines a test voice was given.
#[cfg(test)]
#[derive(Clone, Default)]
pub struct Heard(pub Arc<std::sync::Mutex<Vec<u8>>>);

#[cfg(test)]
impl Write for Heard {
    fn write(&mut self, b: &[u8]) -> std::io::Result<usize> {
        self.0.lock().unwrap().extend_from_slice(b);
        Ok(b.len())
    }
    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keys_carry_the_event_and_its_step() {
        assert_eq!(unkey(key(7627, 3)), (7627, 3));
        assert_eq!(unkey(key(1 << 40, 0)), (1 << 40, 0));
    }

    #[test]
    fn a_line_is_one_line_whatever_the_text_holds() {
        let heard = Heard::default();
        let mut v = Voice::to(Box::new(heard.clone()));
        v.speak(5, 2, "one\ttwo\nthree").unwrap();
        let line = String::from_utf8(heard.0.lock().unwrap().clone()).unwrap();
        assert_eq!(line, format!("{}\tone two three\n", key(5, 2)));
    }

    #[test]
    fn a_long_frame_goes_in_pieces_last_on_the_final_one() {
        let pcm = vec![1u8; PIECE * 2 * 2 + 10];
        let p = pieces(9, 1, true, &pcm);
        assert_eq!(p.len(), 3);
        assert_eq!(p.iter().map(|m| m[10]).collect::<Vec<_>>(), [0, 0, 1]);
        assert_eq!(u64::from_le_bytes(p[0][..8].try_into().unwrap()), 9);
        assert_eq!(u16::from_le_bytes(p[0][8..10].try_into().unwrap()), 1);
        assert_eq!(p.iter().map(|m| m.len() - 11).sum::<usize>(), pcm.len());
        assert_eq!(pieces(9, 0, false, &pcm).last().unwrap()[10], 0);
        let empty = pieces(9, 0, true, &[]);
        assert_eq!((empty.len(), empty[0].len(), empty[0][10]), (1, 11, 1));
    }
}
