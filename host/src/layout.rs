//! Where panels were left, kept across runs: per app, the pose the user last gave each of its panels and the
//! window's size then. The headset reports a pose when the user finishes moving or resizing a panel; when a window
//! of that app opens again, the host sizes it and sends the pose back with the window list.
//!
//! Several windows of one app take slots in the order they're open: the first gets the app's first saved layout,
//! the second its second. Poses are in the headset's tracking space, so they hold while its floor origin does.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use anyhow::Context;
use serde_json::{Value, json};

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Pose {
    pub position: [f32; 3],
    /// A unit quaternion: x, y, z, w.
    pub rotation: [f32; 4],
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Saved {
    pub pose: Pose,
    /// The window's size in layout px when the pose was saved.
    pub size: Option<(f64, f64)>,
}

pub type Shared = Arc<Mutex<Layout>>;

pub struct Layout {
    /// None when the file couldn't be read: then nothing is written either, so a damaged file isn't replaced.
    path: Option<PathBuf>,
    apps: HashMap<String, Vec<Option<Saved>>>,
    /// The slot each open window holds: (app_id, index into its app's list).
    slots: HashMap<u32, (String, usize)>,
}

impl Layout {
    /// `$XDG_STATE_HOME/zr/layout.json`, or `~/.local/state/zr/layout.json`. A missing file is an empty layout.
    pub fn load() -> Self {
        let path = std::env::var_os("XDG_STATE_HOME")
            .map(PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".local/state")))
            .map(|dir| dir.join("zr/layout.json"));
        let Some(path) = path else {
            println!("no XDG_STATE_HOME or HOME; panel layouts won't be kept");
            return Self::empty(None);
        };
        match std::fs::read(&path) {
            Ok(bytes) => match parse(&bytes) {
                Ok(apps) => Self {
                    path: Some(path),
                    apps,
                    slots: HashMap::new(),
                },
                Err(e) => {
                    println!(
                        "{} is unreadable ({e:#}); panel layouts won't be saved until it's fixed or removed",
                        path.display()
                    );
                    Self::empty(None)
                }
            },
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Self::empty(Some(path)),
            Err(e) => {
                println!(
                    "can't read {} ({e}); panel layouts won't be saved",
                    path.display()
                );
                Self::empty(None)
            }
        }
    }

    pub fn empty(path: Option<PathBuf>) -> Self {
        Self {
            path,
            apps: HashMap::new(),
            slots: HashMap::new(),
        }
    }

    /// The window's slot, taking the app's first free one the first time it's asked about.
    fn slot(&mut self, id: u32, app_id: &str) -> usize {
        if let Some((_, slot)) = self.slots.get(&id) {
            return *slot;
        }
        let taken: Vec<usize> = self
            .slots
            .values()
            .filter(|(app, _)| app == app_id)
            .map(|(_, s)| *s)
            .collect();
        let slot = (0..).find(|s| !taken.contains(s)).unwrap();
        self.slots.insert(id, (app_id.to_string(), slot));
        slot
    }

    /// What was saved for the slot this window gets.
    pub fn saved(&mut self, id: u32, app_id: &str) -> Option<Saved> {
        let slot = self.slot(id, app_id);
        self.apps.get(app_id)?.get(slot).copied().flatten()
    }

    /// What's saved for the slot this window already holds, without taking one: for readers like the scene.
    pub fn held(&self, id: u32) -> Option<Saved> {
        let (app_id, slot) = self.slots.get(&id)?;
        self.apps.get(app_id)?.get(*slot).copied().flatten()
    }

    /// The window closed: its slot is free for the app's next window.
    pub fn release(&mut self, id: u32) {
        self.slots.remove(&id);
    }

    /// Keep this pose (and size, if known; otherwise the one saved before) for the window's slot, and write the
    /// file.
    pub fn save(
        &mut self,
        id: u32,
        app_id: &str,
        pose: Pose,
        size: Option<(f64, f64)>,
    ) -> anyhow::Result<()> {
        let slot = self.slot(id, app_id);
        let list = self.apps.entry(app_id.to_string()).or_default();
        if list.len() <= slot {
            list.resize(slot + 1, None);
        }
        let size = size.or(list[slot].and_then(|s| s.size));
        list[slot] = Some(Saved { pose, size });
        let Some(path) = &self.path else {
            return Ok(());
        };
        std::fs::create_dir_all(path.parent().unwrap())?;
        // Through a temporary file, so a crash mid-write never leaves half a layout.
        let tmp = path.with_extension("json.tmp");
        std::fs::write(&tmp, serde_json::to_vec_pretty(&encode(&self.apps))?)?;
        std::fs::rename(&tmp, path).with_context(|| format!("writing {}", path.display()))
    }
}

fn encode(apps: &HashMap<String, Vec<Option<Saved>>>) -> Value {
    let apps: serde_json::Map<String, Value> = apps
        .iter()
        .map(|(app, list)| {
            let list = list
                .iter()
                .map(|s| match s {
                    None => Value::Null,
                    Some(s) => json!({
                        "position": s.pose.position,
                        "rotation": s.pose.rotation,
                        "size": s.size.map(|(w, h)| [w, h]),
                    }),
                })
                .collect();
            (app.clone(), Value::Array(list))
        })
        .collect();
    json!({ "version": 1, "apps": apps })
}

fn parse(bytes: &[u8]) -> anyhow::Result<HashMap<String, Vec<Option<Saved>>>> {
    let v: Value = serde_json::from_slice(bytes)?;
    let floats = |v: &Value, n: usize| -> anyhow::Result<Vec<f64>> {
        let a = v.as_array().context("expected a list")?;
        anyhow::ensure!(a.len() == n, "expected {n} numbers");
        a.iter()
            .map(|x| x.as_f64().context("expected a number"))
            .collect()
    };
    let mut apps = HashMap::new();
    for (app, list) in v["apps"].as_object().context("no `apps`")? {
        let list = list
            .as_array()
            .with_context(|| format!("`{app}` is not a list"))?
            .iter()
            .map(|s| -> anyhow::Result<Option<Saved>> {
                if s.is_null() {
                    return Ok(None);
                }
                let p = floats(&s["position"], 3)?;
                let r = floats(&s["rotation"], 4)?;
                let size = match &s["size"] {
                    Value::Null => None,
                    v => {
                        let wh = floats(v, 2)?;
                        Some((wh[0], wh[1]))
                    }
                };
                Ok(Some(Saved {
                    pose: Pose {
                        position: [p[0] as f32, p[1] as f32, p[2] as f32],
                        rotation: [r[0] as f32, r[1] as f32, r[2] as f32, r[3] as f32],
                    },
                    size,
                }))
            })
            .collect::<anyhow::Result<_>>()
            .with_context(|| format!("in `{app}`"))?;
        apps.insert(app.clone(), list);
    }
    Ok(apps)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pose(x: f32) -> Pose {
        Pose {
            position: [x, 1.5, 2.0],
            rotation: [0.0, 0.0, 0.0, 1.0],
        }
    }

    #[test]
    fn windows_of_one_app_take_slots_in_order_and_reuse_freed_ones() {
        let mut l = Layout::empty(None);
        assert_eq!(l.slot(1, "kitty"), 0);
        assert_eq!(l.slot(2, "kitty"), 1);
        assert_eq!(l.slot(3, "brave"), 0);
        assert_eq!(l.slot(1, "kitty"), 0, "a window keeps its slot");
        l.release(1);
        assert_eq!(
            l.slot(4, "kitty"),
            0,
            "the freed slot goes to the next window"
        );
    }

    #[test]
    fn a_reopened_window_gets_its_slots_pose_and_size() {
        let mut l = Layout::empty(None);
        l.save(1, "kitty", pose(-1.0), Some((800.0, 600.0)))
            .unwrap();
        l.save(2, "kitty", pose(1.0), None).unwrap();
        l.release(1);
        l.release(2);
        let first = l.saved(7, "kitty").unwrap();
        assert_eq!(first.pose, pose(-1.0));
        assert_eq!(first.size, Some((800.0, 600.0)));
        assert_eq!(l.saved(8, "kitty").unwrap().pose, pose(1.0));
        assert_eq!(
            l.saved(9, "kitty"),
            None,
            "a third window has nothing saved"
        );
        assert_eq!(l.saved(10, "brave"), None);
    }

    #[test]
    fn a_save_without_size_keeps_the_previous_size() {
        let mut l = Layout::empty(None);
        l.save(1, "kitty", pose(0.0), Some((800.0, 600.0))).unwrap();
        l.save(1, "kitty", pose(2.0), None).unwrap();
        assert_eq!(l.saved(1, "kitty").unwrap().size, Some((800.0, 600.0)));
    }

    #[test]
    fn the_file_round_trips() {
        let dir = std::env::temp_dir().join(format!("zr-layout-{}", std::process::id()));
        let path = dir.join("zr/layout.json");
        let mut l = Layout::empty(Some(path.clone()));
        l.save(1, "kitty", pose(-1.0), Some((800.0, 600.0)))
            .unwrap();
        l.save(3, "kitty", pose(1.0), None).unwrap();
        let apps = parse(&std::fs::read(&path).unwrap()).unwrap();
        assert_eq!(apps, l.apps);
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn a_damaged_file_is_an_error() {
        assert!(parse(b"{").is_err());
        assert!(
            parse(br#"{"apps": {"kitty": [{"position": [1, 2], "rotation": [0, 0, 0, 1]}]}}"#)
                .is_err()
        );
        assert_eq!(
            parse(br#"{"apps": {"kitty": [null]}}"#).unwrap()["kitty"],
            vec![None]
        );
    }
}
