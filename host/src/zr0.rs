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

use crate::hyprland::{self, Origin};

pub const OUTPUT: &str = "zr-0";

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
        Ok(Self {
            created,
            moved: Mutex::new(HashMap::new()),
        })
    }

    /// Move a window to zr-0, floating, remembering where it was. Already adopted windows are left alone.
    pub fn adopt(&self, identifier: &str) -> anyhow::Result<()> {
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
        println!(
            "moved [{identifier}] to {OUTPUT} (from workspace {})",
            origin.workspace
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

    /// A closed window has nothing to go back to.
    pub fn forget(&self, identifier: &str) {
        self.moved.lock().unwrap().remove(identifier);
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

fn put_back(identifier: &str, origin: &Origin) -> anyhow::Result<()> {
    let w = format!("window = \"stableid:{identifier}\"");
    hyprland::dispatch(&format!(
        "hl.dsp.window.move({{ workspace = \"{}\", follow = false, {w} }})",
        origin.workspace
    ))?;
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
