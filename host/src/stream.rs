//! `zr-host stream [<window>...] [--port N]`: serve windows to the headset over TCP (wire protocol,
//! `proto/wire.md`). One connection lists the windows the policy allows; each shown window (one named here)
//! streams on a connection of its own.

use std::collections::{HashMap, HashSet};
use std::io::Write;
use std::net::{Shutdown, TcpListener};
use std::sync::atomic::{AtomicBool, AtomicI32, Ordering};
use std::sync::mpsc::{self, Receiver, RecvTimeoutError, Sender, TryRecvError};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use anyhow::{Context, bail};

use crate::apps::{self, App};
use crate::capture::{Capture, Captured};
use crate::companion;
use crate::hyprland::{self, Rect};
use crate::input::{self, Pointer, Run, Runs, SharedRuns};
use crate::keymap::Keymap;
use crate::layout::{self, Layout, Pose};
use crate::policy::Policy;
use crate::secure::{self, Stream};
use crate::stats::Samples;
use crate::status;
use crate::windows::{self, Change};
use crate::wire::{self, Fields, Message};
use crate::wl::monotonic_ns;
use crate::zr0::{self, Headless};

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
    /// Layout px the user sized the panel to.
    Resize {
        w: u16,
        h: u16,
    },
    /// From the VR keyboard: text to type, or one key combo (`keymap.rs` names), with when the headset sent it
    /// in host time (0 if its clock wasn't synced yet).
    Text(String, u64),
    Key(String, u64),
}

/// Typing injected into the window and not yet answered by a frame: (sent by the headset, injected), host ns.
/// The first frame presented after the injection is taken as the response, which holds for a terminal echoing
/// it; that frame's decode time minus the send time is the input → response latency (P3's exit criterion).
type Typed = Arc<Mutex<Vec<(u64, u64)>>>;

pub fn run(policy: Policy, targets: Vec<String>, port: u16) -> anyhow::Result<()> {
    // First, so an exit at any point after zr-0 appears still puts the windows back.
    let exits = catch_exit_signals()?;
    let key = secure::key()?;
    // Every interface: the headset comes over USB (adb reverse, so loopback) or Wi-Fi. Connections must still prove
    // the pairing key (secure.rs), and the firewall decides who can connect at all.
    let listener = TcpListener::bind(("0.0.0.0", port))?;
    println!("policy: {}", policy.source);
    let status = status::watch(&policy);
    let windows = windows::watch(policy, targets)?;
    let companions: companion::Shared = Arc::new(Mutex::new(companion::Companions::open()));
    companion::Companions::route(&companions);
    let memory = crate::memory::open();
    companion::Companions::bridge(&companions, status.clone(), memory.clone());
    companion::watch(companions.clone(), &windows, &status);
    crate::voice::start(&companions);
    companions.lock().unwrap().can_hear = crate::listen::start();
    companion::Companions::acknowledge(&companions);
    let layout: layout::Shared = Arc::new(Mutex::new(Layout::load()));
    let headless = match Headless::ensure() {
        Ok(h) => Some(Arc::new(h)),
        Err(e) => {
            println!(
                "no {}: {e:#}\nwindows stay where they are, and stall while hidden on the desktop",
                zr0::OUTPUT
            );
            None
        }
    };
    if let Some(h) = &headless {
        spawn_adopter(windows.clone(), h.clone(), layout.clone());
    }
    crate::scene::serve(
        windows.clone(),
        headless.clone(),
        companions.clone(),
        memory,
    );
    spawn_exit(exits, headless.clone());
    println!(
        "listening on port {port} (USB: adb reverse tcp:{port} tcp:{port}; Wi-Fi: this host's address)"
    );
    let result = accept(
        listener,
        key,
        windows,
        status,
        companions,
        headless.clone(),
        layout,
    );
    if let Some(h) = headless {
        h.release();
    }
    result
}

fn accept(
    listener: TcpListener,
    key: secure::Key,
    windows: windows::Shared,
    status: status::Shared,
    companions: companion::Shared,
    headless: Option<Arc<Headless>>,
    layout: layout::Shared,
) -> anyhow::Result<()> {
    loop {
        let (sock, peer) = listener.accept()?;
        let windows = windows.clone();
        let status = status.clone();
        let companions = companions.clone();
        let headless = headless.clone();
        let layout = layout.clone();
        // A failed session (headset gone, window closed) never stops the server or the other windows.
        std::thread::spawn(move || {
            let _ = sock.set_nodelay(true);
            let what = match secure::accept(sock, &key).and_then(|sock| open(&windows, sock)) {
                Ok(what) => what,
                Err(e) => return println!("connection from {peer} refused: {e:#}"),
            };
            let name = what.to_string();
            println!("{name}: started");
            match what.serve(&windows, &status, &companions, headless, &layout) {
                Ok(()) => println!("{name}: ended"),
                Err(e) => println!("{name}: ended: {e:#}"),
            }
        });
    }
}

/// Move each shown window to zr-0 as it appears, at the size its panel had last time, and put it back once it
/// isn't shown any more but still exists (denied after a title change).
fn spawn_adopter(windows: windows::Shared, headless: Arc<Headless>, layout: layout::Shared) {
    let (current, changes) = windows.lock().unwrap().subscribe();
    std::thread::spawn(move || {
        let mut identifiers = HashMap::new();
        let adopt = |identifiers: &mut HashMap<u32, String>, w: windows::Window| {
            let size = layout
                .lock()
                .unwrap()
                .saved(w.id, &w.app_id)
                .and_then(|s| s.size);
            if let Err(e) = headless.adopt(&w.identifier, size) {
                println!("couldn't move [{}] to {}: {e:#}", w.identifier, zr0::OUTPUT);
            }
            identifiers.insert(w.id, w.identifier);
        };
        for w in current.into_iter().filter(|w| w.shown) {
            adopt(&mut identifiers, w);
        }
        for change in changes {
            match change {
                Change::Open(w) if w.shown => adopt(&mut identifiers, w),
                Change::Open(w) => {
                    if identifiers.remove(&w.id).is_some() {
                        headless.restore(&w.identifier);
                    }
                }
                Change::Closed(id) => {
                    layout.lock().unwrap().release(id);
                    if let Some(identifier) = identifiers.remove(&id) {
                        headless.restore(&identifier);
                    }
                }
                Change::Place(..) => {}
            }
        }
    });
}

/// Write end of the pipe the signal handler pokes; -1 until it exists.
static EXIT_PIPE: AtomicI32 = AtomicI32::new(-1);

extern "C" fn on_exit_signal(_: libc::c_int) {
    // Only async-signal-safe work here: wake the exit thread, which does the rest.
    let fd = EXIT_PIPE.load(Ordering::Relaxed);
    if fd >= 0 {
        unsafe { libc::write(fd, [1u8].as_ptr().cast(), 1) };
    }
}

/// A real handler rather than blocking the signals and waiting for them on one thread: libraries (the NVIDIA
/// driver's among them) start threads that may unblock signals, and a signal landing on one of those would
/// kill the process with the windows still on zr-0. A handler runs on whichever thread receives it.
fn catch_exit_signals() -> anyhow::Result<i32> {
    let mut fds = [0; 2];
    if unsafe { libc::pipe2(fds.as_mut_ptr(), libc::O_CLOEXEC) } < 0 {
        bail!("pipe for signals: {}", std::io::Error::last_os_error());
    }
    EXIT_PIPE.store(fds[1], Ordering::Relaxed);
    for sig in [libc::SIGINT, libc::SIGTERM, libc::SIGHUP] {
        unsafe {
            let mut action = std::mem::zeroed::<libc::sigaction>();
            action.sa_sigaction = on_exit_signal as *const () as usize;
            action.sa_flags = libc::SA_RESTART;
            libc::sigemptyset(&mut action.sa_mask);
            if libc::sigaction(sig, &action, std::ptr::null_mut()) < 0 {
                bail!(
                    "handler for signal {sig}: {}",
                    std::io::Error::last_os_error()
                );
            }
        }
    }
    Ok(fds[0])
}

/// Ctrl+C, a closed terminal or a kill put the windows back before exiting, so none stay stranded on an output
/// nobody can see.
fn spawn_exit(exits: i32, headless: Option<Arc<Headless>>) {
    std::thread::spawn(move || {
        let mut byte = 0u8;
        while unsafe { libc::read(exits, (&mut byte as *mut u8).cast(), 1) } < 0 {}
        println!("exiting");
        if let Some(h) = headless {
            h.release();
        }
        println!("exited");
        let _ = std::io::Write::flush(&mut std::io::stdout());
        // Not process::exit: that runs the libraries' exit handlers, the NVIDIA driver's among them, while capture
        // and encode threads may be inside driver calls, and in testing the process then hung on every
        // SIGINT/SIGTERM. Everything zr-host must undo is done above.
        unsafe { libc::_exit(0) };
    });
}

/// What a connection is for, from the headset's first message.
enum Session {
    List(Stream),
    Window(u32, String, Stream),
}

impl std::fmt::Display for Session {
    fn fmt(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
        match self {
            Session::List(_) => write!(f, "window list"),
            Session::Window(id, _, _) => write!(f, "window {id}"),
        }
    }
}

impl Session {
    fn serve(
        self,
        windows: &windows::Shared,
        status: &status::Shared,
        companions: &companion::Shared,
        headless: Option<Arc<Headless>>,
        layout: &layout::Shared,
    ) -> anyhow::Result<()> {
        match self {
            Session::List(sock) => list(windows, status, companions, layout, sock),
            Session::Window(id, identifier, sock) => {
                serve(windows, id, &identifier, sock, headless)
            }
        }
    }
}

fn open(windows: &windows::Shared, mut sock: Stream) -> anyhow::Result<Session> {
    let (kind, payload) = wire::read(&mut sock)?;
    let mut f = Fields::new(&payload);
    let version = f.u16()?;
    if version != wire::VERSION {
        bail!(
            "headset speaks wire v{version}, this host v{}; rebuild both",
            wire::VERSION
        );
    }
    match kind {
        wire::LIST => Ok(Session::List(sock)),
        wire::OPEN => {
            let id = f.u32()?;
            let identifier = windows.lock().unwrap().shown(id).with_context(|| {
                format!("no shown window {id} (closed, denied or only listed?)")
            })?;
            Ok(Session::Window(id, identifier, sock))
        }
        other => bail!("expected LIST or OPEN first, got message type {other}"),
    }
}

/// Send the window list and the launcher's apps, then every window change, until the headset hangs up. A new
/// window's WINDOW is followed by PLACE when a pose was saved for it; the headset answers each finished move or
/// resize with PLACED, sends SHOW and LAUNCH when the user picks a window or an app, and AI when the user lets AI
/// see a window or stops it. The status modules follow
/// as STATUS, and ACTION acts on them. The pet's saved state follows as COMPANION, then the desktop events it reacts to;
/// the headset sends its state and behaviour as COMPANION_EVENT, and PING for the host clock it stamps them with.
fn list(
    windows: &windows::Shared,
    status: &status::Shared,
    companions: &companion::Shared,
    layout: &layout::Shared,
    mut sock: Stream,
) -> anyhow::Result<()> {
    let (current, changes) = windows.lock().unwrap().subscribe();
    // Only a newly shown window is placed: WINDOW also announces a title change, which mustn't pull its panel back.
    // A listed window has no panel to place until it's shown, and is placed again each time it is.
    let mut placed = HashSet::new();
    let mut send = |sock: &mut Stream, change: Change| -> anyhow::Result<()> {
        window_message(&change).send(sock)?;
        match change {
            Change::Open(w) if w.shown && placed.insert(w.id) => {
                if let Some(saved) = layout.lock().unwrap().saved(w.id, &w.app_id) {
                    place_message(w.id, saved.pose).send(sock)?;
                }
            }
            Change::Open(w) if !w.shown => {
                placed.remove(&w.id);
            }
            Change::Open(_) => {}
            Change::Closed(id) => {
                placed.remove(&id);
                layout.lock().unwrap().release(id);
            }
            Change::Place(..) => {}
        }
        Ok(())
    };
    for w in current {
        send(&mut sock, Change::Open(w))?;
    }
    // Read per connection: a reconnecting headset gets apps installed since.
    let policy = windows.lock().unwrap().policy().clone();
    let apps = apps::scan(&policy);
    apps_message(&apps).send(&mut sock)?;
    let (modules, module_changes) = status.lock().unwrap().subscribe();
    for (module, state) in modules {
        status_message(&module, &state).send(&mut sock)?;
    }
    let (states, companion_events) = companions.lock().unwrap().subscribe();
    let voice = companions.lock().unwrap().subscribe_voice();
    for state in &states {
        companion_message(state).send(&mut sock)?;
    }
    // One queue for all, so none waits on another.
    let (tx, out) = mpsc::channel();
    forward(changes, tx.clone(), Out::Window);
    forward(module_changes, tx.clone(), |(m, s)| Out::Status(m, s));
    forward(companion_events, tx.clone(), Out::Companion);
    forward(voice, tx, Out::Voice);

    let gone = Arc::new(AtomicBool::new(false));
    let mut reader = sock.try_clone()?;
    let mut pong = sock.try_clone()?;
    let (flag, windows, status, companions, layout) = (
        gone.clone(),
        windows.clone(),
        status.clone(),
        companions.clone(),
        layout.clone(),
    );
    std::thread::spawn(move || {
        // Ends with the connection: a read error is the headset going away.
        while let Ok((kind, payload)) = wire::read(&mut reader) {
            let received = monotonic_ns();
            let result = match kind {
                wire::PING => Fields::new(&payload).u64().and_then(|t0| {
                    Message::new(wire::PONG)
                        .u64(t0)
                        .u64(received)
                        .u64(monotonic_ns())
                        .send(&mut pong)?;
                    Ok(pong.flush()?)
                }),
                wire::COMPANION_EVENT => Fields::new(&payload)
                    .str()
                    .and_then(|json| companions.lock().unwrap().headset(&json)),
                wire::HEAR => companion::Companions::hear(&companions, &payload),
                wire::PLACED => save_placed(&windows, &layout, &payload),
                wire::SHOW => show(&windows, &payload),
                wire::AI => ai(&windows, &payload),
                wire::VIEW => view(&windows, &payload),
                wire::LAUNCH => launch(&windows, &apps, &payload),
                wire::ACTION => action(&status, &payload),
                other => Err(anyhow::anyhow!(
                    "unexpected message type {other} on the window list"
                )),
            };
            if let Err(e) = result {
                println!("window list: {e:#}");
            }
        }
        flag.store(true, Ordering::Relaxed);
    });
    while !gone.load(Ordering::Relaxed) {
        match out.recv_timeout(Duration::from_secs(1)) {
            Ok(Out::Window(change)) => send(&mut sock, change)?,
            Ok(Out::Status(module, state)) => status_message(&module, &state).send(&mut sock)?,
            Ok(Out::Companion(json)) => companion_message(&json).send(&mut sock)?,
            Ok(Out::Voice(payload)) => Message::new(wire::VOICE).bytes(&payload).send(&mut sock)?,
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => bail!("window registry and status gone"),
        }
    }
    Ok(())
}

/// What the window-list connection sends after the initial list.
enum Out {
    Window(Change),
    Status(String, String),
    Companion(String),
    /// A piece of iris's voice (voice.rs), its payload.
    Voice(Vec<u8>),
}

/// Ends when either side does: the source dropping its subscribers, or the connection its queue.
fn forward<T: Send + 'static>(
    from: Receiver<T>,
    to: Sender<Out>,
    wrap: impl Fn(T) -> Out + Send + 'static,
) {
    std::thread::spawn(move || {
        for v in from {
            if to.send(wrap(v)).is_err() {
                return;
            }
        }
    });
}

fn status_message(module: &str, state: &str) -> Message {
    Message::new(wire::STATUS).str(module).text(state)
}

fn companion_message(json: &str) -> Message {
    Message::new(wire::COMPANION).text(json)
}

/// ACTION: the user did something to a status module on the headset (a toggle, the volume, a media key).
fn action(status: &status::Shared, payload: &[u8]) -> anyhow::Result<()> {
    let mut f = Fields::new(payload);
    let (module, action, arg) = (f.str()?, f.str()?, f.str()?);
    status::act(status, &module, &action, &arg)
}

/// SHOW: the user picked a window on the headset to show on a panel, or took one off its panel.
fn show(windows: &windows::Shared, payload: &[u8]) -> anyhow::Result<()> {
    let mut f = Fields::new(payload);
    let id = f.u32()?;
    let shown = f.u8()? != 0;
    windows.lock().unwrap().set_shown(id, shown)
}

/// AI: the user let AI see a window on the headset, or stopped it. The only way a window becomes visible to AI.
fn ai(windows: &windows::Shared, payload: &[u8]) -> anyhow::Result<()> {
    let mut f = Fields::new(payload);
    let id = f.u32()?;
    let visible = f.u8()? != 0;
    windows.lock().unwrap().set_ai_visible(id, visible)
}

/// VIEW: where the user's head and the panels are now (tracking space), about once a second.
fn view(windows: &windows::Shared, payload: &[u8]) -> anyhow::Result<()> {
    let mut f = Fields::new(payload);
    let pose = |f: &mut Fields| -> anyhow::Result<Pose> {
        let mut v = [0f32; 7];
        for x in &mut v {
            *x = f.f32()?;
        }
        Ok(Pose {
            position: [v[0], v[1], v[2]],
            rotation: [v[3], v[4], v[5], v[6]],
        })
    };
    let head = pose(&mut f)?;
    let n = f.u16()?;
    let mut panels = Vec::with_capacity(n as usize);
    for _ in 0..n {
        let id = f.u32()?;
        let p = pose(&mut f)?;
        panels.push(windows::Panel {
            id,
            pose: p,
            size: [f.f32()?, f.f32()?],
        });
    }
    windows
        .lock()
        .unwrap()
        .set_view(windows::View { head, panels });
    Ok(())
}

fn apps_message(apps: &[App]) -> Message {
    let mut m = Message::new(wire::APPS).u16(apps.len() as u16);
    for a in apps {
        m = m.str(&a.id).str(&a.name);
    }
    m
}

/// LAUNCH: start an app picked in the headset's launcher; its window opens on a panel.
fn launch(windows: &windows::Shared, apps: &[App], payload: &[u8]) -> anyhow::Result<()> {
    let id = Fields::new(payload).str()?;
    // Only apps this connection offered: the headset can't start arbitrary entries, or ones the policy hides.
    let app = apps
        .iter()
        .find(|a| a.id == id)
        .with_context(|| format!("LAUNCH for {id}, which isn't offered"))?;
    // Before the launch, so the window can't appear before it's expected.
    windows.lock().unwrap().launched(app.app_ids.clone());
    apps::launch(app)
}

fn place_message(id: u32, pose: Pose) -> Message {
    let mut m = Message::new(wire::PLACE).u32(id);
    for v in pose.position.into_iter().chain(pose.rotation) {
        m = m.f32(v);
    }
    m
}

/// PLACED: keep the panel's pose, with the window's size now, for the next time this app's window opens.
fn save_placed(
    windows: &windows::Shared,
    layout: &layout::Shared,
    payload: &[u8],
) -> anyhow::Result<()> {
    let mut f = Fields::new(payload);
    let id = f.u32()?;
    let mut v = [0f32; 7];
    for x in &mut v {
        *x = f.f32()?;
    }
    let pose = Pose {
        position: [v[0], v[1], v[2]],
        rotation: [v[3], v[4], v[5], v[6]],
    };
    let (app_id, identifier) = {
        let w = windows.lock().unwrap();
        (w.app_id(id), w.identifier(id))
    };
    let (Some(app_id), Some(identifier)) = (app_id, identifier) else {
        bail!("PLACED for window {id}, which has closed");
    };
    let size = hyprland::placement(&identifier)
        .ok()
        .map(|p| (p.window.w, p.window.h));
    layout.lock().unwrap().save(id, &app_id, pose, size)?;
    println!(
        "[{identifier}] {app_id} layout saved: at {:.2},{:.2},{:.2}{}",
        v[0],
        v[1],
        v[2],
        size.map(|(w, h)| format!(", {w:.0}x{h:.0}"))
            .unwrap_or_default()
    );
    Ok(())
}

/// What the window-list connection sends for a change: WINDOW, or PLACE for a panel moved by AI.
fn window_message(change: &Change) -> Message {
    match change {
        Change::Place(id, pose) => place_message(*id, *pose),
        Change::Open(w) => Message::new(wire::WINDOW)
            .u32(w.id)
            .u8(if w.shown { wire::SHOWN } else { wire::LISTED })
            .u8(w.ai_visible as u8)
            .str(&w.app_id)
            .str(&w.title),
        Change::Closed(id) => Message::new(wire::WINDOW)
            .u32(*id)
            .u8(wire::CLOSED)
            .u8(0)
            .str("")
            .str(""),
    }
}

fn serve(
    windows: &windows::Shared,
    id: u32,
    target: &str,
    sock: Stream,
    headless: Option<Arc<Headless>>,
) -> anyhow::Result<()> {
    let writer = Arc::new(Mutex::new(sock.try_clone()?));
    let (input_tx, input_rx) = mpsc::channel();
    let events = spawn_reader(sock, writer.clone(), input_tx);
    let still_shown = || windows.lock().unwrap().shown(id).is_some();
    let result = stream(target, still_shown, &writer, &events, input_rx, headless);
    // Unblocks the reader thread if we are the side giving up.
    let _ = writer.lock().unwrap().shutdown(Shutdown::Both);
    result
}

fn stream(
    target: &str,
    still_shown: impl Fn() -> bool,
    writer: &Mutex<Stream>,
    events: &Receiver<Event>,
    input: Receiver<Input>,
    headless: Option<Arc<Headless>>,
) -> anyhow::Result<()> {
    let mut capture = Capture::open(target)?;
    let runs = SharedRuns::default();
    let typed = Typed::default();
    spawn_input(
        capture.identifier.clone(),
        runs.clone(),
        typed.clone(),
        input,
        headless,
    );
    let mut stats = Stats::new(format!("[{}]", capture.identifier));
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
            // Checked per frame, after the capture: a window the policy denies since its title changed, or that
            // went back to only listed, sends nothing more. The frame that was on screen when the title changed
            // may already have gone out; a title rule can't cover what the window showed before it.
            if !still_shown() {
                bail!("no longer shown (denied by the policy, or closed)");
            }
            let presented_ns = frame.presented_ns.unwrap_or(frame.ready_ns);
            let mut size = 0;
            let mut stage = Stage {
                captured: frame.ready_ns.saturating_sub(presented_ns),
                ..Stage::default()
            };
            let encode_start = monotonic_ns();
            encoding.encode(frame.ready_ns, |au| {
                size = au.len();
                let encoded = monotonic_ns();
                stage.encode = encoded - encode_start;
                let msg = Message::new(wire::VIDEO)
                    .u32(frame_id)
                    .u64(presented_ns)
                    .bytes(au);
                let mut w = writer.lock().unwrap();
                let locked = monotonic_ns();
                stage.lock = locked - encoded;
                msg.send(&mut *w)?;
                stage.write = monotonic_ns() - locked;
                Ok(())
            })?;
            stats.sent(frame_id, presented_ns, size, &stage);
            {
                let mut t = typed.lock().unwrap();
                // Typing that the window showed only seconds later (nothing changed on screen, then something
                // else did) isn't a response time, so only frames within a second of it count.
                let answered: Vec<u64> = t
                    .iter()
                    .filter(|&&(_, injected)| {
                        injected <= presented_ns && presented_ns - injected < 1_000_000_000
                    })
                    .map(|&(sent, _)| sent)
                    .collect();
                t.retain(|&(_, injected)| injected > presented_ns);
                if !answered.is_empty() {
                    stats.typed.insert(frame_id, answered);
                }
            }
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
            stats
                .typed
                .retain(|&id, _| frame_id.wrapping_sub(id) < 1000);
        }
        // The encoder reads the old buffer, so it goes before the buffer is replaced.
        drop(encoding);
        capture.resize()?;
    }
}

/// Read headset messages on their own thread so clock pings are answered while capture blocks.
fn spawn_reader(
    mut sock: Stream,
    writer: Arc<Mutex<Stream>>,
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
                    wire::RESIZE => {
                        let _ = input.send(Input::Resize {
                            w: f.u16()?,
                            h: f.u16()?,
                        });
                    }
                    wire::TEXT => {
                        let _ = input.send(Input::Text(f.str()?, f.u64().unwrap_or(0)));
                    }
                    wire::KEY => {
                        let _ = input.send(Input::Key(f.str()?, f.u64().unwrap_or(0)));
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
fn spawn_input(
    identifier: String,
    runs: SharedRuns,
    typed: Typed,
    input: Receiver<Input>,
    headless: Option<Arc<Headless>>,
) {
    std::thread::spawn(move || {
        // Asked per window, so a plugin loaded while zr-host runs is used from the next window on.
        let mut plugin = hyprland::plugin();
        // Resizing goes through Hyprland alone, so it still works without uinput. uinput is opened even when
        // the plugin is there: it is the fallback if the plugin goes away mid-session.
        let mut pointer = Pointer::open()
            .map_err(|e| println!("no pointer input: {e:#}"))
            .ok();
        // Pointer moves come at the headset's frame rate; report each distinct failure once.
        let mut last_error = String::new();
        // Compiled at the first key, not per word: it reads Hyprland's options and the user's Compose file.
        let mut keymap: Option<Keymap> = None;
        for event in input {
            if let Input::Text(_, sent_ns) | Input::Key(_, sent_ns) = event {
                let start = std::time::Instant::now();
                match type_keys(&identifier, &mut keymap, &event) {
                    Ok(sent) => {
                        if sent_ns > 0 {
                            let now = monotonic_ns();
                            let mut t = typed.lock().unwrap();
                            // Typing still unanswered 100 ms on changed nothing on screen (Backspace on an
                            // empty line): the next frame answers this typing, not that.
                            t.retain(|&(_, injected)| now - injected < 100_000_000);
                            t.push((sent_ns, now));
                        }
                        println!(
                            "keyboard: {} via {sent:?} in {:.1} ms",
                            match &event {
                                Input::Text(t, _) => format!("{} characters", t.chars().count()),
                                _ => "a key".into(),
                            },
                            start.elapsed().as_secs_f64() * 1e3
                        )
                    }
                    // Never echoes the text: it is what the user typed.
                    Err(e) => println!("keyboard input dropped: {e:#}"),
                }
                continue;
            }
            if plugin && !matches!(event, Input::Resize { .. }) {
                let injected = match event {
                    Input::Pointer {
                        frame_id,
                        u,
                        v,
                        buttons,
                    } => match run_of(&runs, frame_id) {
                        Ok(run) => hyprland::plugin_pointer(
                            &identifier,
                            f64::from(u) * f64::from(run.logical_w),
                            f64::from(v) * f64::from(run.logical_h),
                            buttons,
                        ),
                        Err(e) => Ok(Err(format!("{e:#}"))),
                    },
                    Input::Scroll {
                        vertical,
                        horizontal,
                    } => hyprland::plugin_scroll(&identifier, vertical.into(), horizontal.into()),
                    Input::Resize { .. } | Input::Text(..) | Input::Key(..) => {
                        unreachable!("handled above or through Hyprland below")
                    }
                };
                match injected {
                    Ok(Ok(())) => {
                        last_error.clear();
                        continue;
                    }
                    Ok(Err(refused)) => {
                        if refused != last_error {
                            println!("input dropped: {refused}");
                            last_error = refused;
                        }
                        continue;
                    }
                    Err(e) => {
                        println!("zr-hypr input failed ({e:#}): uinput from now on");
                        plugin = false;
                    }
                }
            }
            let result = match (event, pointer.as_mut()) {
                (
                    Input::Pointer {
                        frame_id,
                        u,
                        v,
                        buttons,
                    },
                    Some(pointer),
                ) => {
                    // The first press of a click raises the window, so the click can't land in one covering
                    // it on the desktop. A failure only costs that guarantee, so the click still goes ahead.
                    if buttons != 0
                        && pointer.buttons() == 0
                        && let Err(e) = hyprland::focus(&identifier)
                    {
                        println!("focus before click: {e:#}");
                    }
                    aim(&identifier, &runs, frame_id, u, v)
                        .and_then(|(x, y)| pointer.update(x, y, buttons))
                }
                (
                    Input::Scroll {
                        vertical,
                        horizontal,
                    },
                    Some(pointer),
                ) => pointer.scroll(vertical.into(), horizontal.into()),
                (Input::Resize { w, h }, _) => {
                    resize(&identifier, headless.as_deref(), w, h).map(|_| ())
                }
                (Input::Text(..) | Input::Key(..), _) => unreachable!("typed above"),
                (_, None) => continue,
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

/// Type the VR keyboard's text or key into the window. A keymap that failed to compile is tried again at the
/// next key, so a Hyprland hiccup costs one word, not the session's typing.
fn type_keys(
    identifier: &str,
    keymap: &mut Option<Keymap>,
    event: &Input,
) -> anyhow::Result<input::Sent> {
    if keymap.is_none() {
        *keymap = Some(Keymap::from_hyprland()?);
    }
    let keymap = keymap.as_ref().unwrap();
    let keys = match event {
        Input::Text(text, _) => keymap.text(text)?,
        Input::Key(spec, _) => vec![keymap.window_combo(spec)?],
        _ => unreachable!("only keyboard input is typed"),
    };
    input::send_keys(identifier, &keys)
}

/// Only windows zr-host moved to zr-0 follow their panel's size: on a physical monitor, resizing one would
/// rearrange the user's own layout. Returns where the window now is, cut to what fits on zr-0.
pub(crate) fn resize(
    identifier: &str,
    headless: Option<&Headless>,
    w: u16,
    h: u16,
) -> anyhow::Result<hyprland::Rect> {
    if !headless.is_some_and(|z| z.holds(identifier)) {
        bail!(
            "resize to {w}x{h} refused: [{identifier}] is not on {}, so it keeps its size",
            zr0::OUTPUT
        );
    }
    if w == 0 || h == 0 {
        bail!("resize refused: headset asked for a {w}x{h} window");
    }
    let at = zr0::place(identifier, Some((w.into(), h.into())))?;
    // At most ten a second while the user drags; the new size shows up as the next HELLO's line.
    println!(
        "[{identifier}] resize to {w}x{h} requested, placed at {:.0},{:.0} {:.0}x{:.0}",
        at.x, at.y, at.w, at.h
    );
    Ok(at)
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
    let run = run_of(runs, frame_id)?;
    let placement = hyprland::placement(identifier)?;
    let window = Rect {
        w: run.logical_w as f64,
        h: run.logical_h as f64,
        ..placement.window
    };
    Ok(input::aim(window, placement.layout, u.into(), v.into()))
}

/// The window size the headset saw when it showed this frame: its u, v are fractions of that.
fn run_of(runs: &Mutex<Runs>, frame_id: u32) -> anyhow::Result<Run> {
    runs.lock()
        .unwrap()
        .of(frame_id)
        .with_context(|| format!("frame {frame_id} is older than any known window size"))
}

/// Latencies measured from the compositor's presentation time, printed every few seconds.
struct Stats {
    /// Which window, at the start of each report: with several streaming, their reports interleave.
    label: String,
    /// Presentation time of each sent frame the headset has not reported yet.
    presented: HashMap<u32, u64>,
    /// Frames answering typing: the typing's send times (Typed).
    typed: HashMap<u32, Vec<u64>>,
    /// Every typing response this connection, for percentiles over a whole test rather than 5 s at a time.
    session_typed: Samples,
    period: Period,
}

impl Stats {
    fn new(label: String) -> Self {
        Self {
            label,
            presented: HashMap::new(),
            typed: HashMap::new(),
            session_typed: Samples::default(),
            period: Period::new(),
        }
    }

    fn sent(&mut self, frame_id: u32, presented_ns: u64, size: usize, stage: &Stage) {
        let now = monotonic_ns();
        let p = &mut self.period;
        p.frames += 1;
        p.captured.push(stage.captured);
        p.encode.push(stage.encode);
        p.lock.push(stage.lock);
        p.write.push(stage.write);
        p.kib.push(size as u64 / 1024);
        p.sent.push(now - presented_ns);
        self.presented.insert(frame_id, presented_ns);
        if now - p.start >= REPORT_EVERY_NS {
            p.print(&self.label, now);
            if !p.typed.is_empty() {
                println!(
                    "  typed -> decoded, all  {}",
                    self.session_typed.summary_ms()
                );
            }
            self.period = Period::new();
        }
    }

    fn report(&mut self, frame_id: u32, received_ns: u64, decoded_ns: u64) {
        if let Some(p) = self.presented.remove(&frame_id) {
            self.period.received.push(received_ns.saturating_sub(p));
            self.period.decoded.push(decoded_ns.saturating_sub(p));
        }
        for sent in self.typed.remove(&frame_id).unwrap_or_default() {
            let latency = decoded_ns.saturating_sub(sent);
            self.period.typed.push(latency);
            self.session_typed.push(latency);
        }
    }
}

/// Where a frame's presented → sent time went (P7: the 6-window regression): presented → captured, the
/// encode, waiting for the connection's lock, and encrypting and writing to the socket.
#[derive(Default)]
struct Stage {
    captured: u64,
    encode: u64,
    lock: u64,
    write: u64,
}

struct Period {
    start: u64,
    frames: u64,
    kib: Samples,
    captured: Samples,
    encode: Samples,
    lock: Samples,
    write: Samples,
    sent: Samples,
    received: Samples,
    decoded: Samples,
    typed: Samples,
}

impl Period {
    fn new() -> Self {
        Self {
            start: monotonic_ns(),
            frames: 0,
            kib: Samples::default(),
            captured: Samples::default(),
            encode: Samples::default(),
            lock: Samples::default(),
            write: Samples::default(),
            sent: Samples::default(),
            received: Samples::default(),
            decoded: Samples::default(),
            typed: Samples::default(),
        }
    }

    fn print(&self, label: &str, now: u64) {
        let secs = (now - self.start) as f64 / 1e9;
        println!(
            "{label} {:.1} fps | frame KiB {}\n  presented -> captured  {}\n  encode                 {}\n  lock                   {}\n  encrypt + write        {}\n  presented -> sent      {}\n  presented -> received  {}\n  presented -> decoded   {}",
            self.frames as f64 / secs,
            self.kib.summary_raw(),
            self.captured.summary_ms(),
            self.encode.summary_ms(),
            self.lock.summary_ms(),
            self.write.summary_ms(),
            self.sent.summary_ms(),
            self.received.summary_ms(),
            self.decoded.summary_ms(),
        );
        if !self.typed.is_empty() {
            println!("  typed -> decoded       {}", self.typed.summary_ms());
        }
    }
}

/// `<window>... [--port N]`
pub fn parse_args(args: &[&str]) -> anyhow::Result<(Vec<String>, u16)> {
    let mut targets = Vec::new();
    let mut port = DEFAULT_PORT;
    let mut args = args.iter();
    while let Some(&a) = args.next() {
        if a == "--port" {
            port = args
                .next()
                .context("--port needs a value")?
                .parse()
                .context("port")?;
        } else {
            targets.push(a.to_string());
        }
    }
    Ok((targets, port))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Read;
    use std::net::{TcpListener, TcpStream};

    const KEY: secure::Key = [5; 32];

    /// The headset's end of a paired connection.
    fn headset(addr: std::net::SocketAddr) -> Stream {
        secure::connect(TcpStream::connect(addr).unwrap(), &KEY).unwrap()
    }

    /// The host's end of the next connection.
    fn host(listener: &TcpListener) -> Stream {
        secure::accept(listener.accept().unwrap().0, &KEY).unwrap()
    }

    #[test]
    fn window_list_over_a_socket() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            Policy::allow_all(),
            vec!["zr-test".into()],
        )));
        registry.lock().unwrap().sync([("1f", "zr-test", "a")]);
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let shared = registry.clone();
        std::thread::spawn(move || {
            let _ = open(&shared, host(&listener)).unwrap().serve(
                &shared,
                &status::none(),
                &companion::none(),
                None,
                &Arc::new(Mutex::new(Layout::empty(None))),
            );
        });

        let mut headset = headset(addr);
        Message::new(wire::LIST)
            .u16(wire::VERSION)
            .send(&mut headset)
            .unwrap();
        let mut to_host = headset.try_clone().unwrap();
        let mut expect = |id: u32, open: u8, app: &str, title: &str| {
            let mut len = [0u8; 4];
            headset.read_exact(&mut len).unwrap();
            let mut msg = vec![0u8; u32::from_le_bytes(len) as usize];
            headset.read_exact(&mut msg).unwrap();
            let mut want = vec![wire::WINDOW];
            want.extend_from_slice(&id.to_le_bytes());
            want.push(open);
            want.push(0); // not visible to AI: nothing on the headset turned it on
            for s in [app, title] {
                want.extend_from_slice(&(s.len() as u16).to_le_bytes());
                want.extend_from_slice(s.as_bytes());
            }
            assert_eq!(msg, want);
        };
        expect(1, wire::SHOWN, "zr-test", "a");
        assert_eq!(
            read_message(&mut to_host)[0],
            wire::APPS,
            "the launcher's apps follow the initial list"
        );
        for who in ["the pet's", "iris's"] {
            assert_eq!(
                read_message(&mut to_host)[0],
                wire::COMPANION,
                "then {who} saved state"
            );
        }
        // Changes after the initial list follow on the same connection; an unnamed window is only listed.
        registry
            .lock()
            .unwrap()
            .sync([("1f", "zr-test", "a"), ("2a", "kitty", "ö")]);
        expect(2, wire::LISTED, "kitty", "ö");
        // The user picks it on the headset: it comes back shown.
        Message::new(wire::SHOW)
            .u32(2)
            .u8(1)
            .send(&mut to_host)
            .unwrap();
        expect(2, wire::SHOWN, "kitty", "ö");
        registry.lock().unwrap().sync([("2a", "kitty", "ö")]);
        expect(1, wire::CLOSED, "", "");
    }

    #[test]
    fn ai_visibility_view_and_moves_by_ai_over_a_socket() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            Policy::allow_all(),
            vec!["zr-test".into()],
        )));
        registry.lock().unwrap().sync([("1f", "zr-test", "a")]);
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let shared = registry.clone();
        std::thread::spawn(move || {
            let _ = open(&shared, host(&listener)).unwrap().serve(
                &shared,
                &status::none(),
                &companion::none(),
                None,
                &Arc::new(Mutex::new(Layout::empty(None))),
            );
        });
        let mut headset = headset(addr);
        Message::new(wire::LIST)
            .u16(wire::VERSION)
            .send(&mut headset)
            .unwrap();
        assert_eq!(
            read_message(&mut headset)[..7],
            [wire::WINDOW, 1, 0, 0, 0, wire::SHOWN, 0]
        );
        assert_eq!(read_message(&mut headset)[0], wire::APPS);
        for _ in crate::companion::COMPANIONS {
            assert_eq!(read_message(&mut headset)[0], wire::COMPANION);
        }

        // The user lets AI see it: confirmed with the flag set.
        Message::new(wire::AI)
            .u32(1)
            .u8(1)
            .send(&mut headset)
            .unwrap();
        assert_eq!(
            read_message(&mut headset)[..7],
            [wire::WINDOW, 1, 0, 0, 0, wire::SHOWN, 1]
        );

        // VIEW: the head, and the panel of window 1 (a panel of an unknown window 9 is dropped).
        let mut view = Message::new(wire::VIEW);
        for v in [0.0, 1.6, 0.0, 0.0, 0.0, 0.0, 1.0] {
            view = view.f32(v);
        }
        view = view.u16(2);
        for id in [1, 9] {
            view = view.u32(id);
            for v in [-1.0, 1.6, 1.0, 0.0, 0.0, 0.0, 1.0, 1.2, 0.7] {
                view = view.f32(v);
            }
        }
        view.send(&mut headset).unwrap();
        let mut seen = None;
        for _ in 0..200 {
            seen = registry.lock().unwrap().view().cloned();
            if seen.is_some() {
                break;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        let seen = seen.expect("VIEW reached the registry");
        assert_eq!(seen.head.position, [0.0, 1.6, 0.0]);
        assert_eq!(seen.panels.len(), 1);
        assert_eq!((seen.panels[0].id, seen.panels[0].size), (1, [1.2, 0.7]));

        // AI moves the panel: PLACE goes to the headset.
        let pose = Pose {
            position: [0.5, 1.5, 2.0],
            rotation: [0.0, 0.0, 0.0, 1.0],
        };
        registry.lock().unwrap().place(1, pose).unwrap();
        let place = read_message(&mut headset);
        assert_eq!(place[..5], [wire::PLACE, 1, 0, 0, 0]);
        assert_eq!(place[5..9], 0.5f32.to_le_bytes());
        assert!(
            registry.lock().unwrap().place(9, pose).is_err(),
            "no such panel"
        );
    }

    fn read_message(sock: &mut Stream) -> Vec<u8> {
        let mut len = [0u8; 4];
        sock.read_exact(&mut len).unwrap();
        let mut msg = vec![0u8; u32::from_le_bytes(len) as usize];
        sock.read_exact(&mut msg).unwrap();
        msg
    }

    #[test]
    fn saved_poses_go_out_with_new_windows_and_placed_ones_are_kept() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            Policy::allow_all(),
            vec!["kitty".into()],
        )));
        registry.lock().unwrap().sync([("1f", "kitty", "a")]);
        let layout: layout::Shared = Arc::new(Mutex::new(Layout::empty(None)));
        let pose = |x: f32| Pose {
            position: [x, 1.5, -2.0],
            rotation: [0.0, 0.6, 0.0, 0.8],
        };
        // Saved by an earlier kitty window, closed since.
        layout
            .lock()
            .unwrap()
            .save(99, "kitty", pose(-1.0), None)
            .unwrap();
        layout.lock().unwrap().release(99);
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let (shared, kept) = (registry.clone(), layout.clone());
        std::thread::spawn(move || {
            let _ = open(&shared, host(&listener)).unwrap().serve(
                &shared,
                &status::none(),
                &companion::none(),
                None,
                &kept,
            );
        });

        let mut headset = headset(addr);
        Message::new(wire::LIST)
            .u16(wire::VERSION)
            .send(&mut headset)
            .unwrap();
        assert_eq!(read_message(&mut headset)[0], wire::WINDOW);
        let mut want = Vec::new();
        place_message(1, pose(-1.0)).send(&mut want).unwrap();
        assert_eq!(
            read_message(&mut headset),
            want[4..],
            "the saved pose follows the window"
        );
        assert_eq!(read_message(&mut headset)[0], wire::APPS);
        for _ in crate::companion::COMPANIONS {
            assert_eq!(read_message(&mut headset)[0], wire::COMPANION);
        }
        // A new title is announced, but the panel stays where the user has it now.
        registry.lock().unwrap().sync([("1f", "kitty", "b")]);
        assert_eq!(read_message(&mut headset)[0], wire::WINDOW);
        // A second kitty window has nothing saved, so no PLACE follows its WINDOW; the next message would be
        // the one after it.
        registry
            .lock()
            .unwrap()
            .sync([("1f", "kitty", "b"), ("2a", "kitty", "c")]);
        assert_eq!(read_message(&mut headset)[0], wire::WINDOW);
        registry.lock().unwrap().sync([("1f", "kitty", "b")]);
        assert_eq!(read_message(&mut headset)[..5], [wire::WINDOW, 2, 0, 0, 0]);

        // The user moves the first panel: the new pose is kept for that window's slot.
        let mut placed = Message::new(wire::PLACED).u32(1);
        for v in [2.0, 1.5, -2.0, 0.0, 0.6, 0.0, 0.8] {
            placed = placed.f32(v);
        }
        placed.send(&mut headset).unwrap();
        let deadline = std::time::Instant::now() + Duration::from_secs(5);
        loop {
            let saved = layout.lock().unwrap().saved(1, "kitty").map(|s| s.pose);
            if saved == Some(pose(2.0)) {
                break;
            }
            assert!(
                std::time::Instant::now() < deadline,
                "PLACED wasn't kept: {saved:?}"
            );
            std::thread::sleep(Duration::from_millis(10));
        }
    }

    #[test]
    fn open_refuses_unknown_and_unshown_windows_and_old_versions() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            Policy::allow_all(),
            vec![],
        )));
        registry
            .lock()
            .unwrap()
            .sync([("1f", "kitty", "listed only")]);
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        for msg in [
            Message::new(wire::OPEN).u16(wire::VERSION).u32(7),
            Message::new(wire::OPEN).u16(wire::VERSION).u32(1),
            Message::new(wire::LIST).u16(wire::VERSION - 1),
        ] {
            let client = std::thread::spawn(move || {
                let mut headset = headset(addr);
                msg.send(&mut headset).unwrap();
                headset
            });
            let sock = host(&listener);
            let _headset = client.join().unwrap();
            assert!(open(&registry, sock).is_err());
        }
    }

    #[test]
    fn launch_only_starts_offered_apps() {
        let registry = Arc::new(Mutex::new(windows::Registry::new(
            Policy::allow_all(),
            vec![],
        )));
        let payload = Message::new(wire::LAUNCH).str("evil.desktop");
        let mut bytes = Vec::new();
        payload.send(&mut bytes).unwrap();
        assert!(launch(&registry, &[], &bytes[5..]).is_err());
    }

    #[test]
    fn resize_reaches_the_input_thread() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let client = std::thread::spawn(move || headset(addr));
        let sock = host(&listener);
        let mut headset = client.join().unwrap();
        let (tx, rx) = mpsc::channel();
        let _events = spawn_reader(sock.try_clone().unwrap(), Arc::new(Mutex::new(sock)), tx);
        Message::new(wire::RESIZE)
            .u16(1600)
            .u16(900)
            .send(&mut headset)
            .unwrap();
        match rx.recv_timeout(Duration::from_secs(5)).unwrap() {
            Input::Resize { w, h } => assert_eq!((w, h), (1600, 900)),
            _ => panic!("expected a resize"),
        }
        // Without zr-0 the window stays as the user's layout has it, and Hyprland is never asked.
        assert!(resize("1f", None, 1600, 900).is_err());
    }

    #[test]
    fn exit_signals_reach_the_pipe() {
        let fd = catch_exit_signals().unwrap();
        // Raised from this test's thread among the harness's others, as a terminal's Ctrl+C would land anywhere.
        unsafe { libc::raise(libc::SIGTERM) };
        let mut byte = 0u8;
        assert_eq!(
            unsafe { libc::read(fd, (&mut byte as *mut u8).cast(), 1) },
            1
        );
    }

    #[test]
    fn titles_are_cut_on_a_character_boundary() {
        let mut out = Vec::new();
        Message::new(wire::WINDOW)
            .str(&"é".repeat(300))
            .send(&mut out)
            .unwrap();
        let n = u16::from_le_bytes([out[5], out[6]]) as usize;
        assert_eq!(n, 512);
        assert!(std::str::from_utf8(&out[7..7 + n]).is_ok());
    }
}
