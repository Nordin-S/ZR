//! The windows offered to the headset, followed as they open, close and change title: every window the policy
//! allows. Those matching the targets given on the command line are also shown, as panels; the rest are only
//! listed (app_id and title, nothing captured) for the headset to pick from.

use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};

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
}

#[derive(Clone, Debug, PartialEq)]
pub enum Change {
    /// A new window, or a known one whose title, app_id or shown state changed.
    Open(Window),
    /// Closed, or no longer allowed by the policy: either way it's gone for the headset.
    Closed(u32),
}

pub type Shared = Arc<Mutex<Registry>>;

pub struct Registry {
    policy: Policy,
    targets: Vec<String>,
    windows: Vec<Window>,
    next_id: u32,
    subscribers: Vec<Sender<Change>>,
}

impl Registry {
    pub fn new(policy: Policy, targets: Vec<String>) -> Self {
        Self {
            policy,
            targets,
            windows: Vec::new(),
            next_id: 1,
            subscribers: Vec::new(),
        }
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
            let shown = self.targets.iter().any(|t| t == identifier || t == app_id);
            seen.push(identifier.to_string());
            match self.windows.iter_mut().find(|w| w.identifier == identifier) {
                Some(w) if w.app_id == app_id && w.title == title && w.shown == shown => {}
                Some(w) => {
                    w.app_id = app_id.to_string();
                    w.title = title.to_string();
                    w.shown = shown;
                    changes.push(Change::Open(w.clone()));
                }
                None => {
                    let w = Window {
                        id: self.next_id,
                        identifier: identifier.to_string(),
                        app_id: app_id.to_string(),
                        title: title.to_string(),
                        shown,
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
        for change in changes {
            match &change {
                Change::Open(w) => println!(
                    "window {}{}: [{}] {} — {}",
                    w.id,
                    if w.shown { "" } else { " (listed)" },
                    w.identifier,
                    w.app_id,
                    w.title
                ),
                Change::Closed(id) => println!("window {id} closed"),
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
}
