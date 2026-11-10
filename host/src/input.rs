//! Input from the headset: a uinput absolute pointer, aimed through Hyprland's layout, and a uinput keyboard.
//!
//! P3 path. It moves the real cursor and relies on Hyprland's click-to-focus; the plugin (P5) replaces it with
//! per-surface injection. Keys go to one window through Hyprland (`send_keys`), the uinput keyboard only as the
//! fallback, which types into the focused window.

use std::fs::{File, OpenOptions};
use std::io::Write;
use std::os::fd::AsRawFd;
use std::sync::{Arc, Mutex};

use anyhow::{Context, bail};

use crate::hyprland::{self, Rect};
use crate::keymap::{
    Combo, KEY_LEFTALT, KEY_LEFTCTRL, KEY_LEFTMETA, KEY_LEFTSHIFT, Keymap, LAST_KEY,
};

/// Geometry of each run of frames that started with a HELLO, so input lands where the frame the user was
/// looking at showed it, even when a resize has happened since.
#[derive(Default)]
pub struct Runs(Vec<Run>);

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Run {
    pub first_frame: u32,
    pub logical_w: u32,
    pub logical_h: u32,
}

pub type SharedRuns = Arc<Mutex<Runs>>;

impl Runs {
    /// Input arrives within a few frames, so only the last few sizes are worth keeping.
    const KEEP: usize = 8;

    pub fn start(&mut self, run: Run) {
        if self.0.len() == Self::KEEP {
            self.0.remove(0);
        }
        self.0.push(run);
    }

    /// The newest run that `frame` is not before; frame ids wrap, so "before" means less than half the range
    /// behind.
    pub fn of(&self, frame: u32) -> Option<Run> {
        self.0
            .iter()
            .rev()
            .find(|r| frame.wrapping_sub(r.first_frame) < 1 << 31)
            .copied()
    }
}

/// Where `(u, v)` in the window's picture (0..1, top-left origin) lands in the absolute pointer's range (0..1
/// over the layout box). `window` is the window's position with the logical size of the frame's run.
pub fn aim(window: Rect, layout: Rect, u: f64, v: f64) -> (f64, f64) {
    let x = window.x + u.clamp(0.0, 1.0) * window.w;
    let y = window.y + v.clamp(0.0, 1.0) * window.h;
    ((x - layout.x) / layout.w, (y - layout.y) / layout.h)
}

pub const LEFT: u8 = 1;
pub const RIGHT: u8 = 2;
pub const MIDDLE: u8 = 4;

/// A virtual absolute pointer with three buttons and a wheel, the same shape as a VM's USB tablet, which libinput
/// treats as a mouse that reports positions.
pub struct Pointer {
    dev: File,
    buttons: u8,
    /// Hi-res units toward the next whole notch, vertical and horizontal.
    notch_carry: [i32; 2],
}

const EV_SYN: u16 = 0;
const EV_KEY: u16 = 1;
const EV_REL: u16 = 2;
const EV_ABS: u16 = 3;
const SYN_REPORT: u16 = 0;
const BTN_LEFT: u16 = 0x110;
const BTN_RIGHT: u16 = 0x111;
const BTN_MIDDLE: u16 = 0x112;
const REL_HWHEEL: u16 = 0x06;
const REL_WHEEL: u16 = 0x08;
const REL_WHEEL_HI_RES: u16 = 0x0b;
const REL_HWHEEL_HI_RES: u16 = 0x0c;
const ABS_X: u16 = 0;
const ABS_Y: u16 = 1;
/// libinput normalizes positions as value / (max + 1); 16 bits keeps that far below a pixel on any layout.
const ABS_MAX: i32 = 65535;
/// One wheel detent in hi-res units (the kernel's convention).
pub const DETENT: i32 = 120;

// <linux/uinput.h> ioctls: _IO / _IOW('U', nr, size).
const UI_DEV_CREATE: libc::c_ulong = 0x5501;
const UI_DEV_DESTROY: libc::c_ulong = 0x5502;
const UI_DEV_SETUP: libc::c_ulong = 0x405c_5503;
const UI_ABS_SETUP: libc::c_ulong = 0x401c_5504;
const UI_SET_EVBIT: libc::c_ulong = 0x4004_5564;
const UI_SET_KEYBIT: libc::c_ulong = 0x4004_5565;
const UI_SET_RELBIT: libc::c_ulong = 0x4004_5566;
const UI_SET_ABSBIT: libc::c_ulong = 0x4004_5567;

#[repr(C)]
struct UinputSetup {
    bustype: u16,
    vendor: u16,
    product: u16,
    version: u16,
    name: [u8; 80],
    ff_effects_max: u32,
}

#[repr(C)]
struct UinputAbsSetup {
    code: u16,
    value: i32,
    minimum: i32,
    maximum: i32,
    fuzz: i32,
    flat: i32,
    resolution: i32,
}

const BUS_VIRTUAL: u16 = 0x06;

impl Pointer {
    /// The compositor needs a moment to pick up the new device; events sent before that are lost.
    pub fn open() -> anyhow::Result<Self> {
        let dev = OpenOptions::new()
            .write(true)
            .open("/dev/uinput")
            .context("opening /dev/uinput")?;
        let fd = dev.as_raw_fd();
        let set = |req, value: u16| ioctl(fd, req, value as libc::c_ulong);
        set(UI_SET_EVBIT, EV_KEY)?;
        for b in [BTN_LEFT, BTN_RIGHT, BTN_MIDDLE] {
            set(UI_SET_KEYBIT, b)?;
        }
        set(UI_SET_EVBIT, EV_REL)?;
        for r in [REL_WHEEL, REL_HWHEEL, REL_WHEEL_HI_RES, REL_HWHEEL_HI_RES] {
            set(UI_SET_RELBIT, r)?;
        }
        set(UI_SET_EVBIT, EV_ABS)?;
        for code in [ABS_X, ABS_Y] {
            set(UI_SET_ABSBIT, code)?;
            let abs = UinputAbsSetup {
                code,
                value: 0,
                minimum: 0,
                maximum: ABS_MAX,
                fuzz: 0,
                flat: 0,
                resolution: 0,
            };
            ioctl(fd, UI_ABS_SETUP, &abs as *const _ as libc::c_ulong)?;
        }
        let mut setup = UinputSetup {
            bustype: BUS_VIRTUAL,
            vendor: 0x7a72, // "zr"
            product: 1,
            version: 1,
            name: [0; 80],
            ff_effects_max: 0,
        };
        let name = b"zr pointer";
        setup.name[..name.len()].copy_from_slice(name);
        ioctl(fd, UI_DEV_SETUP, &setup as *const _ as libc::c_ulong)?;
        ioctl(fd, UI_DEV_CREATE, 0)?;
        Ok(Self {
            dev,
            buttons: 0,
            notch_carry: [0, 0],
        })
    }

    /// Move to `(x, y)` in 0..1 over the layout box, then apply button changes. Motion goes in its own report:
    /// libinput emits buttons as it reads them but motion only at the report's end, so a click in the same
    /// report would land at the old position.
    pub fn buttons(&self) -> u8 {
        self.buttons
    }

    pub fn update(&mut self, x: f64, y: f64, buttons: u8) -> anyhow::Result<()> {
        let abs = |n: f64| ((n * (ABS_MAX + 1) as f64) as i32).clamp(0, ABS_MAX);
        let mut events = vec![
            event(EV_ABS, ABS_X, abs(x)),
            event(EV_ABS, ABS_Y, abs(y)),
            event(EV_SYN, SYN_REPORT, 0),
        ];
        let changed = buttons ^ self.buttons;
        if changed != 0 {
            for (bit, code) in [(LEFT, BTN_LEFT), (RIGHT, BTN_RIGHT), (MIDDLE, BTN_MIDDLE)] {
                if changed & bit != 0 {
                    events.push(event(EV_KEY, code, (buttons & bit != 0) as i32));
                }
            }
            events.push(event(EV_SYN, SYN_REPORT, 0));
        }
        self.buttons = buttons;
        self.write(&events.concat())
    }

    /// Hi-res units (`DETENT` per notch); positive is up / right. Apps that only read whole notches get them
    /// from the kernel-style low-res events sent alongside. The headset sends a stick's scroll a few units a frame,
    /// so the notches are counted across calls, as a hi-res mouse's driver does; per call there would be none.
    pub fn scroll(&mut self, vertical: i32, horizontal: i32) -> anyhow::Result<()> {
        let mut events = Vec::new();
        for (axis, (value, hi, lo)) in [
            (vertical, REL_WHEEL_HI_RES, REL_WHEEL),
            (horizontal, REL_HWHEEL_HI_RES, REL_HWHEEL),
        ]
        .into_iter()
        .enumerate()
        {
            if value != 0 {
                events.push(event(EV_REL, hi, value));
                let notches = whole_notches(&mut self.notch_carry[axis], value);
                if notches != 0 {
                    events.push(event(EV_REL, lo, notches));
                }
            }
        }
        if events.is_empty() {
            return Ok(());
        }
        events.push(event(EV_SYN, SYN_REPORT, 0));
        self.write(&events.concat())
    }

    fn write(&mut self, bytes: &[u8]) -> anyhow::Result<()> {
        self.dev.write_all(bytes).context("writing to uinput")
    }
}

/// Adds `value` hi-res units to `carry` and takes out the whole notches. A turn of direction starts the count
/// afresh, so a notch never needs undoing the other way first.
fn whole_notches(carry: &mut i32, value: i32) -> i32 {
    if carry.signum() * value.signum() < 0 {
        *carry = 0;
    }
    *carry += value;
    let notches = *carry / DETENT;
    *carry -= notches * DETENT;
    notches
}

impl Drop for Pointer {
    fn drop(&mut self) {
        // Destroying the device also releases any button still held.
        let _ = ioctl(self.dev.as_raw_fd(), UI_DEV_DESTROY, 0);
    }
}

/// A virtual keyboard. It gets Hyprland's input config like any keyboard, so `Keymap::from_hyprland` says what its
/// keys type.
pub struct Keyboard {
    dev: File,
}

/// Between key events. Sent in one burst, keys reach an input method that re-sends them (fcitx5) out of step:
/// Shift stuck, keys and Compose sequences lost.
const PACE: std::time::Duration = std::time::Duration::from_millis(5);

/// KEY_ESC ..= KEY_MICMUTE: every key a keyboard has; libinput only takes a device as a keyboard if it has them.
const KEYS: std::ops::RangeInclusive<u16> = 1..=LAST_KEY;

impl Keyboard {
    pub fn open() -> anyhow::Result<Self> {
        let dev = OpenOptions::new()
            .write(true)
            .open("/dev/uinput")
            .context("opening /dev/uinput")?;
        let fd = dev.as_raw_fd();
        ioctl(fd, UI_SET_EVBIT, EV_KEY as libc::c_ulong)?;
        for k in KEYS {
            ioctl(fd, UI_SET_KEYBIT, k as libc::c_ulong)?;
        }
        let mut setup = UinputSetup {
            bustype: BUS_VIRTUAL,
            vendor: 0x7a72, // "zr"
            product: 2,
            version: 1,
            name: [0; 80],
            ff_effects_max: 0,
        };
        let name = b"zr keyboard";
        setup.name[..name.len()].copy_from_slice(name);
        ioctl(fd, UI_DEV_SETUP, &setup as *const _ as libc::c_ulong)?;
        ioctl(fd, UI_DEV_CREATE, 0)?;
        // The compositor needs a moment to pick up the new device; keys sent before that are lost.
        std::thread::sleep(std::time::Duration::from_millis(500));
        Ok(Self { dev })
    }

    /// Press each combo in turn: modifiers down, key down and up, modifiers up.
    pub fn press(&mut self, combos: &[Combo]) -> anyhow::Result<()> {
        for c in combos {
            self.tap(&c.mods, c.key)?;
        }
        Ok(())
    }

    fn tap(&mut self, mods: &[u16], key: u16) -> anyhow::Result<()> {
        let mut steps: Vec<(u16, bool)> = mods.iter().map(|&m| (m, true)).collect();
        steps.extend([(key, true), (key, false)]);
        steps.extend(mods.iter().rev().map(|&m| (m, false)));
        for (code, down) in steps {
            let report = [
                event(EV_KEY, code, down as i32),
                event(EV_SYN, SYN_REPORT, 0),
            ];
            self.dev
                .write_all(&report.concat())
                .context("writing to uinput")?;
            std::thread::sleep(PACE);
        }
        Ok(())
    }
}

impl Drop for Keyboard {
    fn drop(&mut self) {
        // Destroying the device also releases any key still held.
        let _ = ioctl(self.dev.as_raw_fd(), UI_DEV_DESTROY, 0);
    }
}

/// A `struct input_event`; the kernel fills in the time.
fn event(kind: u16, code: u16, value: i32) -> Vec<u8> {
    let mut e = vec![0u8; std::mem::size_of::<libc::timeval>()];
    e.extend_from_slice(&kind.to_ne_bytes());
    e.extend_from_slice(&code.to_ne_bytes());
    e.extend_from_slice(&value.to_ne_bytes());
    e
}

fn ioctl(fd: i32, req: libc::c_ulong, arg: libc::c_ulong) -> anyhow::Result<()> {
    if unsafe { libc::ioctl(fd, req as _, arg) } < 0 {
        bail!("uinput ioctl {req:#x}: {}", std::io::Error::last_os_error());
    }
    Ok(())
}

/// `zr-host point <identifier|app_id> <u> <v> [click]`: aim the pointer at a spot in a window and report how far
/// the cursor landed from it, to check the mapping without the headset.
pub fn point(target: &str, u: f64, v: f64, click: bool) -> anyhow::Result<()> {
    let mut pointer = Pointer::open()?;
    std::thread::sleep(std::time::Duration::from_millis(500));
    let placement = hyprland::placement(target)?;
    let w = placement.window;
    let (x, y) = aim(w, placement.layout, u, v);
    pointer.update(x, y, 0)?;
    if click {
        pointer.update(x, y, LEFT)?;
        pointer.update(x, y, 0)?;
    }
    std::thread::sleep(std::time::Duration::from_millis(100));
    let (cx, cy) = hyprland::cursor()?;
    let (ex, ey) = (w.x + u * w.w, w.y + v * w.h);
    println!(
        "window at {},{} size {}x{}, layout {:?}\nwanted {ex:.1},{ey:.1}, cursor at {cx},{cy}: off by {:.1},{:.1} px",
        w.x,
        w.y,
        w.w,
        w.h,
        placement.layout,
        cx - ex,
        cy - ey
    );
    Ok(())
}

/// Scroll `units` hi-res wheel units (`DETENT` per notch, positive up) at `(u, v)` in a window, in the headset's
/// stick-sized steps of 13 a frame at 90 fps, so the laptop check takes the path the headset's scroll does.
pub fn scroll_at(target: &str, u: f64, v: f64, units: i32) -> anyhow::Result<()> {
    let mut pointer = Pointer::open()?;
    std::thread::sleep(std::time::Duration::from_millis(500));
    let placement = hyprland::placement(target)?;
    let (x, y) = aim(placement.window, placement.layout, u, v);
    pointer.update(x, y, 0)?;
    let step = 13 * units.signum();
    let mut left = units;
    while left != 0 {
        let s = if left.abs() < step.abs() { left } else { step };
        pointer.scroll(s, 0)?;
        left -= s;
        std::thread::sleep(std::time::Duration::from_micros(11_111));
    }
    std::thread::sleep(std::time::Duration::from_millis(100));
    println!(
        "scrolled {units} units ({:.2} notches)",
        units as f64 / DETENT as f64
    );
    Ok(())
}

/// Which way keys went.
#[derive(Debug, PartialEq)]
pub enum Sent {
    /// Straight to the window by Hyprland: focus and cursor untouched.
    Hyprland,
    /// Hyprland refused, so through the uinput keyboard after focusing the window.
    Uinput,
}

/// Press each key in turn in one window (`identifier`, a stable ID). Hyprland's `send_shortcut` gives each key
/// to the window without focusing it, so the user's focus, cursor and typing elsewhere are untouched, and it
/// goes past the input method, so the keys need no pacing. Only if Hyprland refuses the first key does this fall
/// back to the uinput keyboard, which needs the window focused.
pub fn send_keys(identifier: &str, keys: &[Combo]) -> anyhow::Result<Sent> {
    let mut keys = keys.iter();
    let Some(first) = keys.next() else {
        return Ok(Sent::Hyprland);
    };
    let send = |c: &Combo| {
        let mods: Vec<&str> = c
            .mods
            .iter()
            .map(|m| match *m {
                KEY_LEFTSHIFT => "SHIFT",
                KEY_LEFTCTRL => "CTRL",
                KEY_LEFTALT => "ALT",
                KEY_LEFTMETA => "SUPER",
                _ => unreachable!("keymap.rs makes no other modifiers"),
            })
            .collect();
        hyprland::send_key(identifier, &mods, c.key)
    };
    if let Err(e) = send(first) {
        println!("send_shortcut refused ({e:#}); keys through uinput");
        let mut keyboard = Keyboard::open()?;
        hyprland::focus(identifier)?;
        keyboard.press(
            &std::iter::once(first)
                .chain(keys)
                .cloned()
                .collect::<Vec<_>>(),
        )?;
        // Dropping the device too soon after the last key loses it.
        std::thread::sleep(std::time::Duration::from_millis(100));
        return Ok(Sent::Uinput);
    }
    for c in keys {
        send(c)?;
    }
    Ok(Sent::Hyprland)
}

/// `zr-host type <identifier|app_id> <text>`: type into a window, to check keys without the headset.
pub fn type_into(target: &str, text: &str) -> anyhow::Result<()> {
    let keys = Keymap::from_hyprland()?.text(text)?;
    let start = std::time::Instant::now();
    let sent = send_keys(&hyprland::stable_id(target)?, &keys)?;
    println!(
        "{} key presses via {sent:?} in {:.1} ms",
        keys.len(),
        start.elapsed().as_secs_f64() * 1e3
    );
    Ok(())
}

/// `zr-host keys <identifier|app_id> <combo>...`: the same for key combos such as `ctrl+c` or `Return`.
pub fn keys_into(target: &str, combos: &[&str]) -> anyhow::Result<()> {
    let keymap = Keymap::from_hyprland()?;
    let keys = combos
        .iter()
        .map(|c| keymap.combo(c))
        .collect::<anyhow::Result<Vec<_>>>()?;
    let sent = send_keys(&hyprland::stable_id(target)?, &keys)?;
    println!("{} key presses via {sent:?}", keys.len());
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stick_steps_add_up_to_notches() {
        let mut carry = 0;
        // ~10 notches a second at 90 fps.
        let notches: i32 = (0..90).map(|_| whole_notches(&mut carry, 13)).sum();
        assert_eq!(notches, 9);
        assert_eq!(carry, 90 * 13 - 9 * DETENT);
        assert_eq!(whole_notches(&mut carry, -13), 0);
        assert_eq!(carry, -13);
        assert_eq!(whole_notches(&mut carry, -240), -2);
        assert_eq!(whole_notches(&mut carry, 360), 3);
    }

    fn run(first_frame: u32, w: u32) -> Run {
        Run {
            first_frame,
            logical_w: w,
            logical_h: 100,
        }
    }

    #[test]
    fn frames_map_to_the_run_they_were_sent_in() {
        let mut runs = Runs::default();
        assert_eq!(runs.of(0), None);
        runs.start(run(0, 1));
        runs.start(run(10, 2));
        assert_eq!(runs.of(9).unwrap().logical_w, 1);
        assert_eq!(runs.of(10).unwrap().logical_w, 2);
        assert_eq!(runs.of(500).unwrap().logical_w, 2);
    }

    #[test]
    fn runs_survive_frame_id_wrap() {
        let mut runs = Runs::default();
        runs.start(run(u32::MAX - 5, 1));
        runs.start(run(3, 2));
        assert_eq!(runs.of(u32::MAX).unwrap().logical_w, 1);
        assert_eq!(runs.of(4).unwrap().logical_w, 2);
    }

    #[test]
    fn keeps_only_recent_runs() {
        let mut runs = Runs::default();
        for i in 0..20 {
            runs.start(run(i * 10, i));
        }
        assert_eq!(runs.0.len(), Runs::KEEP);
        assert_eq!(runs.of(5), None);
    }

    #[test]
    fn aims_through_the_layout_box() {
        let layout = Rect {
            x: -1000.0,
            y: 0.0,
            w: 4000.0,
            h: 2000.0,
        };
        let window = Rect {
            x: 1000.0,
            y: 500.0,
            w: 800.0,
            h: 600.0,
        };
        assert_eq!(aim(window, layout, 0.0, 0.0), (0.5, 0.25));
        assert_eq!(aim(window, layout, 0.5, 1.0), (0.6, 0.55));
        // A ray just off the panel's edge still lands inside the window.
        assert_eq!(aim(window, layout, 1.5, -0.1), (0.7, 0.25));
    }

    #[test]
    fn input_event_layout() {
        assert_eq!(event(EV_KEY, BTN_LEFT, 1).len(), 24);
        assert_eq!(std::mem::size_of::<UinputSetup>(), 92);
        assert_eq!(std::mem::size_of::<UinputAbsSetup>(), 28);
    }
}
