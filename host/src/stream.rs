//! `zr-host stream <window> [port]`: serve one window to the headset over TCP (wire v0, `proto/wire.md`).

use std::collections::HashMap;
use std::io::Write;
use std::net::{Shutdown, TcpListener, TcpStream};
use std::sync::mpsc::{self, Receiver, TryRecvError};
use std::sync::{Arc, Mutex};

use anyhow::{Context, bail};

use crate::capture::Capture;
use crate::stats::Samples;
use crate::wire::{self, Fields, Message};
use crate::wl::monotonic_ns;

pub const DEFAULT_PORT: u16 = 7600;
const FPS: u32 = 90;
const BITRATE: u32 = 20_000_000;
const REPORT_EVERY_NS: u64 = 5_000_000_000;

enum Event {
    Ready,
    Report {
        frame_id: u32,
        received_ns: u64,
        decoded_ns: u64,
    },
    Closed(anyhow::Error),
}

pub fn run(target: &str, port: u16) -> anyhow::Result<()> {
    let listener = TcpListener::bind(("127.0.0.1", port))?;
    println!("listening on 127.0.0.1:{port} (USB: adb reverse tcp:{port} tcp:{port})");
    loop {
        let (sock, peer) = listener.accept()?;
        println!("headset connected from {peer}");
        // A failed session (headset gone, window closed) never stops the server.
        match serve(target, sock) {
            Ok(()) => println!("session ended"),
            Err(e) => println!("session ended: {e:#}"),
        }
    }
}

fn serve(target: &str, sock: TcpStream) -> anyhow::Result<()> {
    sock.set_nodelay(true)?;
    let writer = Arc::new(Mutex::new(sock.try_clone()?));
    let events = spawn_reader(sock, writer.clone());
    let result = stream(target, &writer, &events);
    // Unblocks the reader thread if we are the side giving up.
    let _ = writer.lock().unwrap().shutdown(Shutdown::Both);
    result
}

fn stream(target: &str, writer: &Mutex<TcpStream>, events: &Receiver<Event>) -> anyhow::Result<()> {
    let mut capture = Capture::open(target)?;
    Message::new(wire::HELLO)
        .u16(0)
        .u16(capture.width as u16)
        .u16(capture.height as u16)
        .send(&mut *writer.lock().unwrap())?;
    match events.recv()? {
        Event::Ready => println!("headset ready"),
        Event::Closed(e) => return Err(e),
        Event::Report { .. } => bail!("REPORT before READY"),
    }

    // Fresh per session: the first frame is then an IDR carrying VPS/SPS/PPS.
    let mut encoding = capture.encoder(FPS, BITRATE)?;
    let mut presented: HashMap<u32, u64> = HashMap::new();
    let mut period = Period::new();
    for frame_id in 0u32.. {
        let frame = capture.next_frame()?;
        let presented_ns = frame.presented_ns.unwrap_or(frame.ready_ns);
        let mut size = 0;
        encoding.encode(frame.ready_ns, |au| {
            size = au.len();
            let msg = Message::new(wire::VIDEO)
                .u32(frame_id)
                .u64(presented_ns)
                .bytes(au);
            Ok(msg.send(&mut *writer.lock().unwrap())?)
        })?;
        let sent = monotonic_ns();
        period.frames += 1;
        period.kib.push(size as u64 / 1024);
        period.sent.push(sent - presented_ns);
        presented.insert(frame_id, presented_ns);

        loop {
            match events.try_recv() {
                Ok(Event::Report {
                    frame_id,
                    received_ns,
                    decoded_ns,
                }) => {
                    if let Some(p) = presented.remove(&frame_id) {
                        period.received.push(received_ns.saturating_sub(p));
                        period.decoded.push(decoded_ns.saturating_sub(p));
                    }
                }
                Ok(Event::Ready) => {}
                Ok(Event::Closed(e)) => return Err(e),
                Err(TryRecvError::Empty) => break,
                Err(TryRecvError::Disconnected) => bail!("reader thread gone"),
            }
        }
        // Frames the headset never reported (dropped or still in flight) must not pile up.
        presented.retain(|&id, _| frame_id - id < 1000);

        if sent - period.start >= REPORT_EVERY_NS {
            period.print(sent);
            period = Period::new();
        }
    }
    Ok(())
}

/// Read headset messages on their own thread so clock pings are answered while capture blocks.
fn spawn_reader(mut sock: TcpStream, writer: Arc<Mutex<TcpStream>>) -> Receiver<Event> {
    let (tx, rx) = mpsc::channel();
    std::thread::spawn(move || {
        let result = (|| -> anyhow::Result<()> {
            loop {
                let (kind, payload) = wire::read(&mut sock)?;
                let received = monotonic_ns();
                let mut f = Fields::new(&payload);
                match kind {
                    wire::PING => {
                        let t0 = f.u64()?;
                        let mut w = writer.lock().unwrap();
                        Message::new(wire::PONG)
                            .u64(t0)
                            .u64(received)
                            .u64(monotonic_ns())
                            .send(&mut *w)?;
                        w.flush()?;
                    }
                    wire::READY => tx.send(Event::Ready)?,
                    wire::REPORT => tx.send(Event::Report {
                        frame_id: f.u32()?,
                        received_ns: f.u64()?,
                        decoded_ns: f.u64()?,
                    })?,
                    other => bail!("unexpected message type {other}"),
                }
            }
        })();
        let e = result.unwrap_err().context("headset connection");
        let _ = tx.send(Event::Closed(e));
    });
    rx
}

/// Stats for one reporting period; latencies are measured from the compositor's presentation time.
struct Period {
    start: u64,
    frames: u64,
    kib: Samples,
    sent: Samples,
    received: Samples,
    decoded: Samples,
}

impl Period {
    fn new() -> Self {
        Self {
            start: monotonic_ns(),
            frames: 0,
            kib: Samples::default(),
            sent: Samples::default(),
            received: Samples::default(),
            decoded: Samples::default(),
        }
    }

    fn print(&self, now: u64) {
        let secs = (now - self.start) as f64 / 1e9;
        println!(
            "{:.1} fps | frame KiB {}\n  presented -> sent      {}\n  presented -> received  {}\n  presented -> decoded   {}",
            self.frames as f64 / secs,
            self.kib.summary_raw(),
            self.sent.summary_ms(),
            self.received.summary_ms(),
            self.decoded.summary_ms(),
        );
    }
}

pub fn parse_port(arg: Option<&str>) -> anyhow::Result<u16> {
    arg.map_or(Ok(DEFAULT_PORT), |p| p.parse().context("port"))
}
