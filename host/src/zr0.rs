//! The headless output `zr-0`: streamed windows live there while zr-host runs, so Hyprland keeps drawing
//! them whatever the physical monitors show. A window capture only gets a frame when the window's monitor
//! redraws with the window on it, so a window covered or on a hidden workspace of a physical monitor stalls.
//!
//! Windows go back where they came from when zr-host exits, and an output zr-host created is removed again.
//! If zr-host dies without that, `hyprctl output remove zr-0` brings the windows back: Hyprland moves a removed
//! output's workspaces to another monitor.

use std::collections::HashMap;
use std::sync::Mutex;
use std::time::{Duration, Instant};

use anyhow::bail;

use crate::hyprland::{self, Origin, Rect};

pub const OUTPUT: &str = "zr-0";
/// A headless output starts at the backend's default size (1920x1080), and apps such as Chromium never grow past
/// their monitor: a window sized past it is drawn at the monitor's size and the rest of its capture is black.
/// 4K at the scale zr-0 had in testing gives 3072x1728 layout px, the most the headset asks for; resize requests
/// are cut to what's usable on it. A config reload drops this rule (ARCHITECTURE.md, zr-0 size), so a monitor
/// profile that lists zr-0 must give it the same mode.
const RULE: &str = "hl.monitor({ output = \"zr-0\", mode = \"3840x2160@60\", position = \"auto-right\", scale = \"1.25\" })";

/// A monitor-profile daemon may disable an output it doesn't know shortly after it appears (hyprmoncfgd waits
/// 1.2 s by default), so the output only counts once it has stayed up this long.
const SETTLE: Duration = Duration::from_secs(3);

pub struct Headless {
    created: bool,
    moved: Mutex<HashMap<String, Origin>>,
}

impl Headless {
    pub fn ensure() -> anyhow::Result<Self> {
        let up = || hyprland::monitor_names().map(|n| n.iter().any(|n| n == OUTPUT));
        let created = !up()?;
        if created {
            hyprland::output(&format!("create headless {OUTPUT}"))?;
            println!("created headless output {OUTPUT}");
        }
        // Also for an existing zr-0: whoever made it may have left it at the default size.
        if let Err(e) = hyprland::eval(RULE) {
            println!(
                "couldn't size {OUTPUT} ({e:#}); windows taller or wider than it get a black margin"
            );
        }
        let start = Instant::now();
        while start.elapsed() < SETTLE {
            std::thread::sleep(Duration::from_millis(250));
            if !up()? {
                bail!(
                    "{OUTPUT} was disabled right after it appeared, most likely by a monitor-profile daemon. \
                     For hyprmoncfg, turn off \"disable displays outside the profile\" (U in hyprmoncfg) \
                     for the active profile. A disabled {OUTPUT} stays listed in `hyprctl monitors all`; \
                     enable it there before removing it"
                );
            }
        }
        // Hyprland brings a workspace back to the monitor it was made on when that monitor is added again: one made on
        // an earlier zr-0 comes here with the user's windows, out of sight (2026-11-17). Nothing is on zr-0 of zr-host's
        // yet, so whatever is here goes back.
        if created {
            send_back_workspaces();
        }
        // A monitor-profile daemon may have re-applied its own rule since; this is what windows really get.
        if let Ok(a) = hyprland::usable(OUTPUT) {
            println!(
                "{OUTPUT}: windows can use {:.0}x{:.0} at {:.0},{:.0}",
                a.w, a.h, a.x, a.y
            );
        }
        Ok(Self {
            created,
            moved: Mutex::new(HashMap::new()),
        })
    }

    /// Move a window to zr-0, floating, remembering where it was, at `size` if given (the one its panel had
    /// last time). Already adopted windows are left alone.
    pub fn adopt(&self, identifier: &str, size: Option<(f64, f64)>) -> anyhow::Result<()> {
        if self.moved.lock().unwrap().contains_key(identifier) {
            return Ok(());
        }
        let origin = hyprland::origin(identifier)?;
        let w = format!("window = \"stableid:{identifier}\"");
        // Floating, so its size is its own rather than the layout's, and it can be sized to its panel later.
        hyprland::dispatch(&format!(
            "hl.dsp.window.float({{ action = \"enable\", {w} }})"
        ))?;
        hyprland::dispatch(&format!(
            "hl.dsp.window.move({{ monitor = \"{OUTPUT}\", follow = false, {w} }})"
        ))?;
        let at = place(identifier, size)?;
        println!(
            "moved [{identifier}] to {OUTPUT} at {:.0},{:.0} {:.0}x{:.0} (from workspace {})",
            at.x, at.y, at.w, at.h, origin.workspace
        );
        self.moved
            .lock()
            .unwrap()
            .insert(identifier.to_string(), origin);
        Ok(())
    }

    /// Whether the window is on zr-0, where resizing it can't disturb the user's layout on a physical monitor.
    pub fn holds(&self, identifier: &str) -> bool {
        self.moved.lock().unwrap().contains_key(identifier)
    }

    /// Put a window back where it came from if it still exists: it isn't shown any more. A closed window has
    /// nothing to go back to.
    pub fn restore(&self, identifier: &str) {
        let Some(origin) = self.moved.lock().unwrap().remove(identifier) else {
            return;
        };
        if hyprland::origin(identifier).is_err() {
            return;
        }
        if let Err(e) = put_back(identifier, &origin) {
            println!("couldn't put [{identifier}] back: {e:#}");
        }
    }

    /// Put every adopted window back, then remove the output if zr-host made it. Best effort: one window
    /// failing doesn't keep the others on zr-0.
    pub fn release(&self) {
        for (identifier, origin) in self.moved.lock().unwrap().drain() {
            if let Err(e) = put_back(&identifier, &origin) {
                println!("couldn't put [{identifier}] back: {e:#}");
            }
        }
        if self.created {
            match hyprland::output(&format!("remove {OUTPUT}")) {
                Ok(()) => println!("removed {OUTPUT}"),
                Err(e) => println!("couldn't remove {OUTPUT}: {e:#}"),
            }
        }
    }
}

/// Size a window (to `size`, or the size it has) and position it so it lies within zr-0's usable area. An app
/// never grows past that area, so the rest of a larger capture would be black; and the cursor never leaves a
/// monitor, so a part of the window outside it couldn't be pointed at. Returns where the window now is.
pub fn place(identifier: &str, size: Option<(f64, f64)>) -> anyhow::Result<Rect> {
    let area = hyprland::usable(OUTPUT)?;
    let now = hyprland::placement(identifier)?.window;
    let mut want = now;
    if let Some((w, h)) = size {
        (want.w, want.h) = (w, h);
    }
    let fitted = fit_into(want, area);
    let w = format!("window = \"stableid:{identifier}\"");
    if size.is_some() || (fitted.w, fitted.h) != (now.w, now.h) {
        hyprland::dispatch(&format!(
            "hl.dsp.window.resize({{ x = {:.0}, y = {:.0}, {w} }})",
            fitted.w, fitted.h
        ))?;
    }
    if (fitted.x, fitted.y) != (now.x, now.y) {
        hyprland::dispatch(&format!(
            "hl.dsp.window.move({{ x = {:.0}, y = {:.0}, {w} }})",
            fitted.x, fitted.y
        ))?;
    }
    Ok(fitted)
}

/// `window` cut to `area`'s size and shifted inside it, in whole layout px.
fn fit_into(window: Rect, area: Rect) -> Rect {
    let w = window.w.min(area.w).floor();
    let h = window.h.min(area.h).floor();
    Rect {
        x: window.x.clamp(area.x, area.x + area.w - w).round(),
        y: window.y.clamp(area.y, area.y + area.h - h).round(),
        w,
        h,
    }
}

fn put_back(identifier: &str, origin: &Origin) -> anyhow::Result<()> {
    let w = format!("window = \"stableid:{identifier}\"");
    // The workspace it left is gone if it was left empty and the user moved on, and Hyprland makes a missing workspace
    // on the focused monitor, which is zr-0 after a click in VR: the window was back, out of sight (2026-11-17). Made
    // just now, it holds only this window, so it can go to a monitor the user sees as a whole.
    let missing = hyprland::workspace_monitor(&origin.workspace)?.is_none();
    hyprland::dispatch(&format!(
        "hl.dsp.window.move({{ workspace = \"{}\", follow = false, {w} }})",
        origin.workspace
    ))?;
    if missing
        && hyprland::workspace_monitor(&origin.workspace)?.as_deref() == Some(OUTPUT)
        && let Some(home) = home(&origin.monitor)?
    {
        hyprland::move_workspace(&origin.workspace, &home)?;
    }
    if origin.floating {
        let (x, y) = origin.at;
        hyprland::dispatch(&format!("hl.dsp.window.move({{ x = {x}, y = {y}, {w} }})"))?;
    } else {
        hyprland::dispatch(&format!(
            "hl.dsp.window.float({{ action = \"disable\", {w} }})"
        ))?;
    }
    println!("put [{identifier}] back on workspace {}", origin.workspace);
    Ok(())
}

/// Every workspace with windows on zr-0 to another monitor. Best effort: a workspace left there is said so.
fn send_back_workspaces() {
    let (Ok(occupied), Ok(Some(home))) = (hyprland::occupied_on(OUTPUT), home("")) else {
        return;
    };
    for ws in occupied {
        match hyprland::move_workspace(&ws, &home) {
            Ok(()) => println!("workspace {ws} was brought to {OUTPUT}: back on {home}"),
            Err(e) => println!("workspace {ws} is on {OUTPUT}, out of sight: {e:#}"),
        }
    }
}

/// The monitor a window goes back to: the one it came from if it's still there, else any but zr-0.
fn home(came_from: &str) -> anyhow::Result<Option<String>> {
    Ok(home_among(&hyprland::monitor_names()?, came_from))
}

fn home_among(monitors: &[String], came_from: &str) -> Option<String> {
    let usable = |m: &&String| m.as_str() != OUTPUT;
    monitors
        .iter()
        .filter(usable)
        .find(|m| m.as_str() == came_from)
        .or_else(|| monitors.iter().find(usable))
        .cloned()
}

#[cfg(test)]
mod tests {
    use super::*;

    const AREA: Rect = Rect {
        x: 4828.0,
        y: -1148.0,
        w: 1536.0,
        h: 834.0,
    };

    #[test]
    fn a_window_above_the_area_moves_down_into_it() {
        let window = Rect {
            x: 5104.0,
            y: -1366.0,
            w: 1286.0,
            h: 821.0,
        };
        // Its right edge was past the area's too (5104 + 1286 > 4828 + 1536).
        let want = Rect {
            x: 5078.0,
            y: -1148.0,
            ..window
        };
        assert_eq!(fit_into(window, AREA), want);
    }

    #[test]
    fn a_window_larger_than_the_area_is_cut_to_it() {
        let window = Rect {
            x: 6000.0,
            y: -1000.0,
            w: 1604.0,
            h: 1604.0,
        };
        assert_eq!(fit_into(window, AREA), AREA);
    }

    #[test]
    fn a_window_inside_stays_put() {
        let window = Rect {
            x: 4900.0,
            y: -1100.0,
            w: 800.0,
            h: 600.0,
        };
        assert_eq!(fit_into(window, AREA), window);
    }

    #[test]
    fn a_window_goes_home_to_its_monitor_or_any_but_zr0() {
        let monitors: Vec<String> = ["zr-0", "eDP-1", "HDMI-A-1"].map(String::from).into();
        assert_eq!(
            home_among(&monitors, "HDMI-A-1").as_deref(),
            Some("HDMI-A-1")
        );
        assert_eq!(home_among(&monitors, "DP-2").as_deref(), Some("eDP-1"));
        assert_eq!(home_among(&monitors, OUTPUT).as_deref(), Some("eDP-1"));
        assert_eq!(home_among(&[OUTPUT.to_string()], OUTPUT), None);
    }
}
