//! The windows offered to the headset, followed as they open, close and change title: every window the policy
//! allows. Some are also shown, as panels: those matching the targets given on the command line, and those the
//! user picks or launches on the headset. The rest are only listed (app_id and title, nothing captured) to pick
//! from.

use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use crate::layout::Pose;
use crate::policy::Policy;
use crate::wl::Client;

#[derive(Clone, Debug, PartialEq)]
pub struct Window {
    /// Ours, small and stable for the window's lifetime; the wire uses it instead of the identifier string.
    pub id: u32,
    pub identifier: String,
    pub app_id: String,
    pub title: String,
    /// On a panel: moved to zr-0 and captured. Otherwise only listed.
    pub shown: bool,
    /// The user let AI see this window's title (and later its pixels). Off for every window until the user turns
    /// it on from the headset; nothing on the AI side can turn it on.
    pub ai_visible: bool,
}

#[derive(Clone, Debug, PartialEq)]
pub enum Change {
    /// A new window, or a known one whose title, app_id or shown state changed.
    Open(Window),
    /// Closed, or no longer allowed by the policy: either way it's gone for the headset.
    Closed(u32),
    /// Move a shown window's panel here (tracking space): asked by AI through the scene socket.
    Place(u32, Pose),
}

/// Where the headset last said the user's head and the panels are (wire VIEW, about once a second), all in its
/// tracking space.
#[derive(Clone, Debug, PartialEq)]
pub struct View {
    pub head: Pose,
    pub panels: Vec<Panel>,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Panel {
    pub id: u32,
    pub pose: Pose,
    /// Width and height in metres.
    pub size: [f32; 2],
}

pub type Shared = Arc<Mutex<Registry>>;

/// How long after a launch from the headset a new window counts as the launched app's, when its app_id doesn't
/// say so (web apps, terminal apps: their app_id isn't in the desktop entry).
const LAUNCH_WINDOW: Duration = Duration::from_secs(15);

/// An app launched from the headset whose window hasn't appeared yet: that window is shown when it does.
struct Launch {
    app_ids: Vec<String>,
    at: Instant,
}

pub struct Registry {
    policy: Policy,
    targets: Vec<String>,
    launches: Vec<Launch>,
    windows: Vec<Window>,
    next_id: u32,
    subscribers: Vec<Sender<Change>>,
    view: Option<View>,
}

impl Registry {
    pub fn new(policy: Policy, targets: Vec<String>) -> Self {
        Self {
            policy,
            targets,
            launches: Vec::new(),
            windows: Vec::new(),
            next_id: 1,
            subscribers: Vec::new(),
            view: None,
        }
    }

    pub fn view(&self) -> Option<&View> {
        self.view.as_ref()
    }

    /// The headset's latest VIEW; its panels are kept only for windows still shown.
    pub fn set_view(&mut self, mut view: View) {
        view.panels
            .retain(|p| self.windows.iter().any(|w| w.id == p.id && w.shown));
        self.view = Some(view);
    }

    /// Ask the headset to move a shown window's panel.
    pub fn place(&mut self, id: u32, pose: Pose) -> anyhow::Result<()> {
        if self.shown(id).is_none() {
            anyhow::bail!("window {id} isn't on a panel");
        }
        self.notify(vec![Change::Place(id, pose)]);
        Ok(())
    }

    /// The current windows, and every change after them.
    pub fn subscribe(&mut self) -> (Vec<Window>, Receiver<Change>) {
        let (tx, rx) = mpsc::channel();
        self.subscribers.push(tx);
        (self.windows.clone(), rx)
    }

    /// The identifier of a window shown on a panel: the only windows a stream may capture.
    pub fn shown(&self, id: u32) -> Option<String> {
        self.windows
            .iter()
            .find(|w| w.id == id && w.shown)
            .map(|w| w.identifier.clone())
    }

    /// Whether `text` holds the title of a window not visible to AI (anywhere in it, any case): what iris says must not
    /// (avatar spec, A6). Titles shorter than SECRET_LEAST say too little to be one (a terminal's `~`).
    pub fn hidden_title_in(&self, text: &str) -> bool {
        const SECRET_LEAST: usize = 4;
        let text = text.to_lowercase();
        self.windows.iter().any(|w| {
            let t = w.title.trim().to_lowercase();
            !w.ai_visible && t.chars().count() >= SECRET_LEAST && text.contains(&t)
        })
    }

    pub fn identifier(&self, id: u32) -> Option<String> {
        self.windows
            .iter()
            .find(|w| w.id == id)
            .map(|w| w.identifier.clone())
    }

    pub fn app_id(&self, id: u32) -> Option<String> {
        self.windows
            .iter()
            .find(|w| w.id == id)
            .map(|w| w.app_id.clone())
    }

    /// Every window offered: the scene the AI side reads from (scene.rs filters it).
    pub fn windows(&self) -> &[Window] {
        &self.windows
    }

    pub fn policy(&self) -> &Policy {
        &self.policy
    }

    /// An app was launched from the headset: its next window is shown. `app_ids` are what that window's app_id
    /// may be.
    pub fn launched(&mut self, app_ids: Vec<String>) {
        self.launches.push(Launch {
            app_ids,
            at: Instant::now(),
        });
    }

    /// Whether a new window is one launched from the headset: one whose app_id a launch named, or else the first
    /// new window after the oldest recent launch.
    fn take_launch(&mut self, app_id: &str) -> bool {
        self.launches.retain(|l| l.at.elapsed() < LAUNCH_WINDOW);
        let named = self
            .launches
            .iter()
            .position(|l| l.app_ids.iter().any(|a| a.eq_ignore_ascii_case(app_id)));
        match named.or((!self.launches.is_empty()).then_some(0)) {
            Some(i) => {
                self.launches.remove(i);
                true
            }
            None => false,
        }
    }

    /// Show a listed window on a panel, or take a shown one off its panel (it stays listed).
    pub fn set_shown(&mut self, id: u32, shown: bool) -> anyhow::Result<()> {
        let w = self
            .windows
            .iter_mut()
            .find(|w| w.id == id)
            .ok_or_else(|| anyhow::anyhow!("no window {id} (closed or denied?)"))?;
        if w.shown != shown {
            w.shown = shown;
            let change = Change::Open(w.clone());
            self.notify(vec![change]);
        }
        Ok(())
    }

    /// Let AI see a window, or stop it. Only the headset calls this, at the user's request.
    pub fn set_ai_visible(&mut self, id: u32, visible: bool) -> anyhow::Result<()> {
        let w = self
            .windows
            .iter_mut()
            .find(|w| w.id == id)
            .ok_or_else(|| anyhow::anyhow!("no window {id} (closed or denied?)"))?;
        if w.ai_visible != visible {
            w.ai_visible = visible;
            let change = Change::Open(w.clone());
            self.notify(vec![change]);
        }
        Ok(())
    }

    /// Bring the list in line with the compositor's toplevels, given as (identifier, app_id, title).
    pub fn sync<'a>(&mut self, toplevels: impl IntoIterator<Item = (&'a str, &'a str, &'a str)>) {
        let mut changes = Vec::new();
        let mut seen = Vec::new();
        for (identifier, app_id, title) in toplevels {
            // A new toplevel's identifier arrives in a separate event; until then it can't be matched. A denied
            // window is dropped here, before anything about it is kept or sent; one that becomes denied (a title
            // change) closes like a window that went away.
            if identifier.is_empty() || !self.policy.allows(app_id, title) {
                continue;
            }
            seen.push(identifier.to_string());
            match self.windows.iter_mut().find(|w| w.identifier == identifier) {
                Some(w) if w.app_id == app_id && w.title == title => {}
                Some(w) => {
                    w.app_id = app_id.to_string();
                    w.title = title.to_string();
                    changes.push(Change::Open(w.clone()));
                }
                None => {
                    // The command line and launches decide only at first sight; after that the headset does (SHOW).
                    let shown = self.targets.iter().any(|t| t == identifier || t == app_id)
                        || self.take_launch(app_id);
                    let w = Window {
                        id: self.next_id,
                        identifier: identifier.to_string(),
                        app_id: app_id.to_string(),
                        title: title.to_string(),
                        shown,
                        ai_visible: false,
                    };
                    self.next_id += 1;
                    changes.push(Change::Open(w.clone()));
                    self.windows.push(w);
                }
            }
        }
        self.windows.retain(|w| {
            let open = seen.contains(&w.identifier);
            if !open {
                changes.push(Change::Closed(w.id));
            }
            open
        });
        self.notify(changes);
    }

    fn notify(&mut self, changes: Vec<Change>) {
        for change in changes {
            match &change {
                // A title only for a window visible to AI: these logs are read by AI (C3's canary found them).
                Change::Open(w) => println!(
                    "window {}{}{}: [{}] {}{}",
                    w.id,
                    if w.shown { "" } else { " (listed)" },
                    if w.ai_visible { " (visible to AI)" } else { "" },
                    w.identifier,
                    w.app_id,
                    if w.ai_visible {
                        format!(" — {}", w.title)
                    } else {
                        String::new()
                    }
                ),
                Change::Closed(id) => println!("window {id} closed"),
                Change::Place(id, p) => println!(
                    "window {id}: panel moved to {:.2},{:.2},{:.2}",
                    p.position[0], p.position[1], p.position[2]
                ),
            }
            // Subscribers whose headset is gone drop out here.
            self.subscribers.retain(|s| s.send(change.clone()).is_ok());
        }
    }
}

/// Follow the compositor's toplevel list on its own Wayland connection and thread.
pub fn watch(policy: Policy, targets: Vec<String>) -> anyhow::Result<Shared> {
    let mut client = Client::connect()?;
    let _list = client.list_toplevels()?;
    let registry = Arc::new(Mutex::new(Registry::new(policy, targets)));
    let sync = |client: &Client, registry: &Shared| {
        let t = &client.state.toplevels;
        registry.lock().unwrap().sync(
            t.iter()
                .map(|t| (t.identifier.as_str(), t.app_id.as_str(), t.title.as_str())),
        );
    };
    sync(&client, &registry);
    let shared = registry.clone();
    std::thread::spawn(move || {
        let _list = _list;
        loop {
            if let Err(e) = client.queue.blocking_dispatch(&mut client.state) {
                // Without the list no new windows appear, but the open streams keep going.
                println!("window list lost: {e}");
                return;
            }
            sync(&client, &shared);
        }
    });
    Ok(registry)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn opened(id: u32, identifier: &str, title: &str, shown: bool) -> Change {
        Change::Open(Window {
            id,
            identifier: identifier.into(),
            app_id: "zr-test".into(),
            title: title.into(),
            shown,
            ai_visible: false,
        })
    }

    fn registry(targets: &[&str]) -> Registry {
        let policy = Policy::parse(
            "[[deny]]\napp_id = \"secret\"\n[[deny]]\ntitle = \"(?i)bank\"\n",
            "test".into(),
        )
        .unwrap();
        Registry::new(policy, targets.iter().map(|t| t.to_string()).collect())
    }

    #[test]
    fn lists_allowed_windows_and_shows_named_ones() {
        let mut r = registry(&["zr-test", "2a"]);
        let (initial, rx) = r.subscribe();
        assert!(initial.is_empty());

        r.sync([
            ("1f", "zr-test", "a"),
            ("20", "secret", "vault"),
            ("2a", "kitty", "mine"),
            ("2b", "kitty", "other"),
        ]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a", true));
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert_eq!((w.id, w.shown), (2, true), "named by identifier");
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert_eq!((w.id, w.app_id.as_str(), w.shown), (3, "kitty", false));
        assert!(rx.try_recv().is_err(), "denied windows are never sent");
        assert_eq!(r.shown(1).as_deref(), Some("1f"));
        assert_eq!(r.shown(3), None, "a listed window can't be streamed");

        // Unchanged: nothing sent. Title change: sent again with the same id.
        let rest = [("2a", "kitty", "mine"), ("2b", "kitty", "other")];
        r.sync([("1f", "zr-test", "a")].into_iter().chain(rest));
        assert!(rx.try_recv().is_err());
        r.sync([("1f", "zr-test", "a2")].into_iter().chain(rest));
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a2", true));

        // A title the policy denies closes the window for the headset, and it can't be streamed any more.
        r.sync([("1f", "zr-test", "My Bank")].into_iter().chain(rest));
        assert_eq!(rx.try_recv().unwrap(), Change::Closed(1));
        assert_eq!(r.shown(1), None);
        // Allowed again: back as a new window.
        r.sync([("1f", "zr-test", "a")].into_iter().chain(rest));
        assert_eq!(rx.try_recv().unwrap(), opened(4, "1f", "a", true));

        r.sync(rest);
        assert_eq!(rx.try_recv().unwrap(), Change::Closed(4));
        assert_eq!(r.identifier(2).as_deref(), Some("2a"));
        assert_eq!(r.identifier(4), None);

        // A late subscriber gets the current list.
        let (initial, _) = r.subscribe();
        assert_eq!(initial.len(), 2);
    }

    #[test]
    fn the_headset_shows_and_hides_windows() {
        let mut r = registry(&["zr-test"]);
        let (_, rx) = r.subscribe();
        r.sync([("1f", "zr-test", "a"), ("2a", "kitty", "b")]);
        rx.try_iter().count();

        r.set_shown(2, true).unwrap();
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert_eq!((w.id, w.shown), (2, true));
        assert_eq!(r.shown(2).as_deref(), Some("2a"));
        r.set_shown(2, true).unwrap();
        assert!(rx.try_recv().is_err(), "no change, nothing sent");

        // The command line only decides at first sight: a title change keeps what the headset chose.
        r.set_shown(1, false).unwrap();
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a", false));
        r.sync([("1f", "zr-test", "a2"), ("2a", "kitty", "b")]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a2", false));
        assert_eq!(r.shown(1), None);

        assert!(r.set_shown(9, true).is_err());
    }

    #[test]
    fn ai_visibility_is_off_until_the_user_turns_it_on() {
        let mut r = registry(&["zr-test"]);
        let (_, rx) = r.subscribe();
        r.sync([("1f", "zr-test", "a")]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a", true));
        assert!(!r.windows()[0].ai_visible);

        r.set_ai_visible(1, true).unwrap();
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert!(w.ai_visible);
        r.set_ai_visible(1, true).unwrap();
        assert!(rx.try_recv().is_err(), "no change, nothing sent");
        // A title change keeps it.
        r.sync([("1f", "zr-test", "b")]);
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert!(w.ai_visible);
        // Denied, then allowed again: a new window, not visible.
        r.sync([("1f", "zr-test", "bank")]);
        r.sync([("1f", "zr-test", "c")]);
        rx.try_iter().count();
        assert_eq!((r.windows()[0].id, r.windows()[0].ai_visible), (2, false));
        assert!(r.set_ai_visible(9, true).is_err());
    }

    #[test]
    fn launched_apps_open_shown() {
        let mut r = registry(&[]);
        r.sync([("1f", "kitty", "mine")]);
        let (_, rx) = r.subscribe();

        // Two launches: the window naming one takes that one, whatever the order.
        r.launched(vec!["org.gnome.Nautilus".into()]);
        r.launched(vec!["Alacritty".into()]);
        let rest = [("1f", "kitty", "mine")];
        r.sync(rest.into_iter().chain([("2a", "alacritty", "zsh")]));
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert_eq!((w.app_id.as_str(), w.shown), ("alacritty", true));
        // A web app's window names none: it takes the oldest launch left.
        let rest = [("1f", "kitty", "mine"), ("2a", "alacritty", "zsh")];
        r.sync(rest.into_iter().chain([("2b", "chrome-x-Default", "X")]));
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert!(w.shown);
        // Nothing launched: new windows are only listed.
        let rest = [
            ("1f", "kitty", "mine"),
            ("2a", "alacritty", "zsh"),
            ("2b", "chrome-x-Default", "X"),
        ];
        r.sync(
            rest.into_iter()
                .chain([("2c", "org.gnome.Nautilus", "Home")]),
        );
        let Change::Open(w) = rx.try_recv().unwrap() else {
            panic!()
        };
        assert!(!w.shown);
    }

    #[test]
    fn waits_for_the_identifier() {
        let mut r = registry(&["zr-test"]);
        let (_, rx) = r.subscribe();
        r.sync([("", "zr-test", "")]);
        assert!(rx.try_recv().is_err());
        r.sync([("1f", "zr-test", "a")]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a", true));
    }

    #[test]
    fn closed_subscribers_are_dropped() {
        let mut r = registry(&["zr-test"]);
        drop(r.subscribe());
        r.sync([("1f", "zr-test", "a")]);
        assert!(r.subscribers.is_empty());
    }

    #[test]
    fn a_title_not_visible_to_ai_is_found_in_text() {
        let mut r = registry(&[]);
        r.sync([("1f", "kitty", "Payroll 2026"), ("2a", "kitty", "~")]);
        assert!(r.hidden_title_in("look at payroll 2026 there"));
        assert!(
            !r.hidden_title_in("a terminal at ~"),
            "too short to be a secret"
        );
        r.set_ai_visible(1, true).unwrap();
        assert!(!r.hidden_title_in("look at payroll 2026 there"));
    }
}
