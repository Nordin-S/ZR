//! The windows offered to the headset: those matching the targets given on the command line, followed as they
//! open, close and change title.
//!
//! Only named windows are offered: until the policy file (P6) exists, nothing reaches the headset that the user
//! didn't ask for.

use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};

use crate::wl::Client;

#[derive(Clone, Debug, PartialEq)]
pub struct Window {
    /// Ours, small and stable for the window's lifetime; the wire uses it instead of the identifier string.
    pub id: u32,
    pub identifier: String,
    pub app_id: String,
    pub title: String,
}

#[derive(Clone, Debug, PartialEq)]
pub enum Change {
    /// A new window, or a known one whose title or app_id changed.
    Open(Window),
    Closed(u32),
}

pub type Shared = Arc<Mutex<Registry>>;

pub struct Registry {
    targets: Vec<String>,
    windows: Vec<Window>,
    next_id: u32,
    subscribers: Vec<Sender<Change>>,
}

impl Registry {
    pub fn new(targets: Vec<String>) -> Self {
        Self {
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
            // A new toplevel's identifier arrives in a separate event; until then it can't be matched.
            if identifier.is_empty() || !self.targets.iter().any(|t| t == identifier || t == app_id)
            {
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
                    let w = Window {
                        id: self.next_id,
                        identifier: identifier.to_string(),
                        app_id: app_id.to_string(),
                        title: title.to_string(),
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
                    "window {}: [{}] {} — {}",
                    w.id, w.identifier, w.app_id, w.title
                ),
                Change::Closed(id) => println!("window {id} closed"),
            }
            // Subscribers whose headset is gone drop out here.
            self.subscribers.retain(|s| s.send(change.clone()).is_ok());
        }
    }
}

/// Follow the compositor's toplevel list on its own Wayland connection and thread.
pub fn watch(targets: Vec<String>) -> anyhow::Result<Shared> {
    let mut client = Client::connect()?;
    let _list = client.list_toplevels()?;
    let registry = Arc::new(Mutex::new(Registry::new(targets)));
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

    fn opened(id: u32, identifier: &str, title: &str) -> Change {
        Change::Open(Window {
            id,
            identifier: identifier.into(),
            app_id: "zr-test".into(),
            title: title.into(),
        })
    }

    #[test]
    fn follows_matching_windows() {
        let mut r = Registry::new(vec!["zr-test".into(), "2a".into()]);
        let (initial, rx) = r.subscribe();
        assert!(initial.is_empty());

        r.sync([
            ("1f", "zr-test", "a"),
            ("20", "kitty", "mine"),
            ("2a", "zr-test", "b"),
        ]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a"));
        assert_eq!(rx.try_recv().unwrap(), opened(2, "2a", "b"));
        assert!(rx.try_recv().is_err(), "unmatched windows stay private");

        // Unchanged: nothing sent. Title change: sent again with the same id.
        r.sync([("1f", "zr-test", "a"), ("2a", "zr-test", "b")]);
        assert!(rx.try_recv().is_err());
        r.sync([("1f", "zr-test", "a2"), ("2a", "zr-test", "b")]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a2"));

        r.sync([("2a", "zr-test", "b")]);
        assert_eq!(rx.try_recv().unwrap(), Change::Closed(1));
        assert_eq!(r.identifier(2).as_deref(), Some("2a"));
        assert_eq!(r.identifier(1), None);

        // A late subscriber gets the current list.
        let (initial, _) = r.subscribe();
        assert_eq!(initial.len(), 1);
    }

    #[test]
    fn waits_for_the_identifier() {
        let mut r = Registry::new(vec!["zr-test".into()]);
        let (_, rx) = r.subscribe();
        r.sync([("", "zr-test", "")]);
        assert!(rx.try_recv().is_err());
        r.sync([("1f", "zr-test", "a")]);
        assert_eq!(rx.try_recv().unwrap(), opened(1, "1f", "a"));
    }

    #[test]
    fn closed_subscribers_are_dropped() {
        let mut r = Registry::new(vec!["zr-test".into()]);
        drop(r.subscribe());
        r.sync([("1f", "zr-test", "a")]);
        assert!(r.subscribers.is_empty());
    }
}
