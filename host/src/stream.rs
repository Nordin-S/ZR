//! `zr-host stream <window> [port]`: serve one window to the headset over TCP (wire protocol, `proto/wire.md`).

use std::collections::HashMap;
use std::io::Write;
use std::net::{Shutdown, TcpListener, TcpStream};
use std::sync::mpsc::{self, Receiver, TryRecvError};
use std::sync::{Arc, Mutex};

use anyhow::{Context, bail};

use crate::capture::{Capture, Captured};
use crate::hyprland::{self, Rect};
use crate::input::{self, Pointer, Run, Runs, SharedRuns};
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

/// Headset input, handled on its own thread: the stream loop blocks until the window next changes.
enum Input {
    Pointer {
        frame_id: u32,
        u: f32,
        v: f32,
        buttons: u8,
    },
    Scroll {
        vertical: i16,
        horizontal: i16,
    },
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
    let (input_tx, input_rx) = mpsc::channel();
    let events = spawn_reader(sock, writer.clone(), input_tx);
    let result = stream(target, &writer, &events, input_rx);
    // Unblocks the reader thread if we are the side giving up.
    let _ = writer.lock().unwrap().shutdown(Shutdown::Both);
    result
}

fn stream(
    target: &str,
    writer: &Mutex<TcpStream>,
    events: &Receiver<Event>,
    input: Receiver<Input>,
) -> anyhow::Result<()> {
    let mut capture = Capture::open(target)?;
    let runs = SharedRuns::default();
    spawn_input(capture.identifier.clone(), runs.clone(), input);
    let mut stats = Stats::new();
    let mut frame_id = 0u32;
    // One pass per window size: a resize keeps the connection and renegotiates with a new HELLO.
    loop {
        let (width, height) = capture.size();
        // Asked per HELLO: moving to a monitor with another scale also changes the buffer, so it brings a HELLO.
        let scale = hyprland::scale(&capture.identifier).unwrap_or_else(|e| {
            println!("no monitor scale from Hyprland ({e:#}); assuming 1");
            1.0
        });
        // From the captured buffer, so it always describes the frames that follow.
        let logical_w = (width as f64 / scale).round() as u32;
        let logical_h = (height as f64 / scale).round() as u32;
        println!("window {width}x{height} px, scale {scale}, logical {logical_w}x{logical_h}");
        runs.lock().unwrap().start(Run {
            first_frame: frame_id,
            logical_w,
            logical_h,
        });
        Message::new(wire::HELLO)
            .u16(wire::VERSION)
            .u16(width as u16)
            .u16(height as u16)
            .u16(logical_w as u16)
            .u16(logical_h as u16)
            .send(&mut *writer.lock().unwrap())?;
        loop {
            match events.recv()? {
                Event::Ready => break,
                // Late reports for frames of the previous size.
                Event::Report {
                    frame_id,
                    received_ns,
                    decoded_ns,
                } => stats.report(frame_id, received_ns, decoded_ns),
                Event::Closed(e) => return Err(e),
            }
        }
        println!("headset ready for {width}x{height}");

        // Fresh per size: the first frame is then an IDR carrying VPS/SPS/PPS for that size.
        let mut encoding = capture.encoder(FPS, BITRATE)?;
        loop {
            let frame = match capture.next_frame()? {
                Captured::Frame(frame) => frame,
                Captured::Resized => break,
            };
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
            stats.sent(frame_id, presented_ns, size);
            frame_id = frame_id.wrapping_add(1);

            loop {
                match events.try_recv() {
                    Ok(Event::Report {
                        frame_id,
                        received_ns,
                        decoded_ns,
                    }) => stats.report(frame_id, received_ns, decoded_ns),
                    Ok(Event::Ready) => {}
                    Ok(Event::Closed(e)) => return Err(e),
                    Err(TryRecvError::Empty) => break,
                    Err(TryRecvError::Disconnected) => bail!("reader thread gone"),
                }
            }
            // Frames the headset never reported (dropped or still in flight) must not pile up.
            stats
                .presented
                .retain(|&id, _| frame_id.wrapping_sub(id) < 1000);
        }
        // The encoder reads the old buffer, so it goes before the buffer is replaced.
        drop(encoding);
        capture.resize()?;
    }
}

/// Read headset messages on their own thread so clock pings are answered while capture blocks.
fn spawn_reader(
    mut sock: TcpStream,
    writer: Arc<Mutex<TcpStream>>,
    input: mpsc::Sender<Input>,
) -> Receiver<Event> {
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
                    // The input thread outlives the reader only during teardown, so a failed send is harmless.
                    wire::POINTER => {
                        let _ = input.send(Input::Pointer {
                            frame_id: f.u32()?,
                            u: f.f32()?,
                            v: f.f32()?,
                            buttons: f.u8()?,
                        });
                    }
                    wire::SCROLL => {
                        let _ = input.send(Input::Scroll {
                            vertical: f.i16()?,
                            horizontal: f.i16()?,
                        });
                    }
                    other => bail!("unexpected message type {other}"),
                }
            }
        })();
        let e = result.unwrap_err().context("headset connection");
        let _ = tx.send(Event::Closed(e));
    });
    rx
}

/// Inject headset input until the connection closes. Input is optional: without uinput or Hyprland the stream
/// goes on and input is dropped.
fn spawn_input(identifier: String, runs: SharedRuns, input: Receiver<Input>) {
    std::thread::spawn(move || {
        let mut pointer = match Pointer::open() {
            Ok(p) => p,
            Err(e) => {
                println!("no input: {e:#}");
                for _ in input {}
                return;
            }
        };
        // Pointer moves come at the headset's frame rate; report each distinct failure once.
        let mut last_error = String::new();
        for event in input {
            let result = match event {
                Input::Pointer {
                    frame_id,
                    u,
                    v,
                    buttons,
                } => aim(&identifier, &runs, frame_id, u, v)
                    .and_then(|(x, y)| pointer.update(x, y, buttons)),
                Input::Scroll {
                    vertical,
                    horizontal,
                } => pointer.scroll(vertical.into(), horizontal.into()),
            };
            match result {
                Ok(()) => last_error.clear(),
                Err(e) => {
                    let e = format!("{e:#}");
                    if e != last_error {
                        println!("input dropped: {e}");
                        last_error = e;
                    }
                }
            }
        }
    });
}

/// The window's position is asked fresh each time, since it can move without a new HELLO; its size comes from
/// the run the headset's frame belongs to.
fn aim(
    identifier: &str,
    runs: &Mutex<Runs>,
    frame_id: u32,
    u: f32,
    v: f32,
) -> anyhow::Result<(f64, f64)> {
    let run = runs
        .lock()
        .unwrap()
        .of(frame_id)
        .with_context(|| format!("frame {frame_id} is older than any known window size"))?;
    let placement = hyprland::placement(identifier)?;
    let window = Rect {
        w: run.logical_w as f64,
        h: run.logical_h as f64,
        ..placement.window
    };
    Ok(input::aim(window, placement.layout, u.into(), v.into()))
}

/// Latencies measured from the compositor's presentation time, printed every few seconds.
struct Stats {
    /// Presentation time of each sent frame the headset has not reported yet.
    presented: HashMap<u32, u64>,
    period: Period,
}

impl Stats {
    fn new() -> Self {
        Self {
            presented: HashMap::new(),
            period: Period::new(),
        }
    }

    fn sent(&mut self, frame_id: u32, presented_ns: u64, size: usize) {
        let now = monotonic_ns();
        let p = &mut self.period;
        p.frames += 1;
        p.kib.push(size as u64 / 1024);
        p.sent.push(now - presented_ns);
        self.presented.insert(frame_id, presented_ns);
        if now - p.start >= REPORT_EVERY_NS {
            p.print(now);
            self.period = Period::new();
        }
    }

    fn report(&mut self, frame_id: u32, received_ns: u64, decoded_ns: u64) {
        if let Some(p) = self.presented.remove(&frame_id) {
            self.period.received.push(received_ns.saturating_sub(p));
            self.period.decoded.push(decoded_ns.saturating_sub(p));
        }
    }
}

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
