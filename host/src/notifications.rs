//! The `notifications` status module: desktop notifications as they reach the desktop's notification daemon.
//!
//! omarchy-shell owns `org.freedesktop.Notifications` and stays the daemon: zr-host only watches the bus as a monitor
//! (read-only), seeing each Notify call, the id the daemon answers with, and NotificationClosed. Dismissing on the
//! headset asks the daemon to close the notification, as any client may.

use std::collections::{HashMap, VecDeque};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use anyhow::Context;
use zbus::MatchRule;
use zbus::blocking::{Connection, MessageIterator};
use zbus::message::Type;
use zbus::zvariant::OwnedValue;

use crate::policy::Policy;
use crate::status::{self, line};

pub const MODULE: &str = "notifications";
const DAEMON: &str = "org.freedesktop.Notifications";
const PATH: &str = "/org/freedesktop/Notifications";
/// Kept for the headset's list, newest first; older ones drop off.
const KEEP: usize = 20;
/// Without a daemon (the shell restarting), how long to wait before looking again.
const RETRY: Duration = Duration::from_secs(5);

#[derive(Clone, Debug, PartialEq)]
struct Notification {
    id: u32,
    app: String,
    summary: String,
    body: String,
    /// Unix seconds when it arrived.
    time: u64,
}

/// The notifications the headset lists.
#[derive(Default)]
pub struct List(VecDeque<Notification>);

impl List {
    /// Newest first: a summary line `count`, then per notification `id, app, summary, body, unix seconds`.
    pub fn state(&self) -> String {
        let mut lines = vec![self.0.len().to_string()];
        for n in &self.0 {
            lines.push(line(&[
                &n.id.to_string(),
                &n.app,
                &n.summary,
                &n.body,
                &n.time.to_string(),
            ]));
        }
        lines.join("\n")
    }

    /// A new notification, or a newer version of one (same id: the app replaced it), which moves to the top.
    fn add(&mut self, n: Notification) {
        self.0.retain(|o| o.id != n.id);
        self.0.push_front(n);
        self.0.truncate(KEEP);
    }

    fn remove(&mut self, id: u32) -> bool {
        let before = self.0.len();
        self.0.retain(|n| n.id != id);
        self.0.len() != before
    }
}

/// Watch the session bus for notifications, for as long as zr-host runs; the list goes out as the module's state.
pub fn watch(status: status::Shared, policy: Policy) {
    std::thread::spawn(move || {
        let mut last_error = String::new();
        loop {
            if let Err(e) = monitor(&status, &policy) {
                let e = format!("{e:#}");
                if e != last_error {
                    println!("notifications: {e}; retrying every {}s", RETRY.as_secs());
                    last_error = e;
                }
            }
            std::thread::sleep(RETRY);
        }
    });
}

/// One monitor connection, until the daemon goes away (its name changes owner) or the bus fails.
fn monitor(status: &status::Shared, policy: &Policy) -> anyhow::Result<()> {
    let conn = Connection::session()?;
    let owner: String = conn
        .call_method(
            Some("org.freedesktop.DBus"),
            "/org/freedesktop/DBus",
            Some("org.freedesktop.DBus"),
            "GetNameOwner",
            &DAEMON,
        )
        .context("no notification daemon")?
        .body()
        .deserialize()?;
    let rules = [
        format!("type='method_call',interface='{DAEMON}',member='Notify'"),
        // The daemon's answers carry the new notification's id; only replies from it, not the whole bus's.
        format!("type='method_return',sender='{owner}'"),
        format!("type='signal',sender='{owner}',interface='{DAEMON}',member='NotificationClosed'"),
        format!(
            "type='signal',sender='org.freedesktop.DBus',member='NameOwnerChanged',arg0='{DAEMON}'"
        ),
    ];
    let rules = rules
        .iter()
        .map(|r| MatchRule::try_from(r.as_str()))
        .collect::<Result<Vec<_>, _>>()?;
    // Before the bus starts forwarding, so nothing slips past between the two.
    let messages = MessageIterator::from(&conn);
    zbus::blocking::fdo::MonitoringProxy::new(&conn)?.become_monitor(&rules, 0)?;
    println!("notifications: watching {DAEMON} ({owner})");

    // Notify calls waiting for the daemon's reply, by (caller, serial).
    let mut pending: HashMap<(String, u32), Option<Notification>> = HashMap::new();
    for msg in messages {
        let msg = msg?;
        let header = msg.header();
        match header.message_type() {
            Type::MethodCall => {
                let Some(sender) = header.sender() else {
                    continue;
                };
                type Notify = (
                    String,
                    u32,
                    String,
                    String,
                    String,
                    Vec<String>,
                    HashMap<String, OwnedValue>,
                    i32,
                );
                let (app, _, _, summary, body, _, hints, _): Notify = match msg.body().deserialize()
                {
                    Ok(n) => n,
                    Err(e) => {
                        println!("notifications: unreadable Notify: {e}");
                        continue;
                    }
                };
                let entry = hints
                    .get("desktop-entry")
                    .and_then(|v| <&str>::try_from(v).ok())
                    .unwrap_or("")
                    .to_string();
                // Kept as None when the policy denies the app, so its reply is recognised and dropped too.
                let allowed =
                    policy.allows_app(&app) && (entry.is_empty() || policy.allows_app(&entry));
                pending.insert(
                    (sender.to_string(), header.primary().serial_num().get()),
                    allowed.then(|| Notification {
                        id: 0,
                        app,
                        summary: plain(&summary),
                        body: plain(&body),
                        time: SystemTime::now()
                            .duration_since(UNIX_EPOCH)
                            .map_or(0, |d| d.as_secs()),
                    }),
                );
                // Callers that never got a reply (they died) mustn't pile up.
                if pending.len() > 64 {
                    pending.clear();
                }
            }
            Type::MethodReturn => {
                let (Some(dest), Some(serial)) = (header.destination(), header.reply_serial())
                else {
                    continue;
                };
                let Some(n) = pending.remove(&(dest.to_string(), serial.get())) else {
                    continue;
                };
                let (Some(mut n), Ok(id)) = (n, msg.body().deserialize::<u32>()) else {
                    continue;
                };
                n.id = id;
                update(status, |list| {
                    list.add(n);
                    true
                });
            }
            Type::Signal if header.member().is_some_and(|m| m == "NameOwnerChanged") => {
                anyhow::bail!("{DAEMON} changed owner");
            }
            Type::Signal => {
                let Ok((id, reason)) = msg.body().deserialize::<(u32, u32)>() else {
                    continue;
                };
                // 1 is expiry: the desktop's popup timed out, but the headset keeps it in its list until the user
                // dismisses it, as a notification centre does.
                if reason != 1 {
                    update(status, |list| list.remove(id));
                }
            }
            Type::Error => {}
        }
    }
    anyhow::bail!("bus connection closed")
}

/// Change the list and send it out if it changed.
fn update(status: &status::Shared, change: impl FnOnce(&mut List) -> bool) {
    let mut s = status.lock().unwrap();
    if change(&mut s.notifications) {
        let state = s.notifications.state();
        s.set(MODULE, state);
    }
}

/// `dismiss <id>` or `clear` from the headset: gone from the list at once, and the daemon is asked to close them.
pub fn act(
    status: &status::Shared,
    bus: &Connection,
    action: &str,
    arg: &str,
) -> anyhow::Result<()> {
    let ids: Vec<u32> = match action {
        "dismiss" => vec![arg.parse().context("notification id")?],
        "clear" => status
            .lock()
            .unwrap()
            .notifications
            .0
            .iter()
            .map(|n| n.id)
            .collect(),
        _ => anyhow::bail!("unknown action notifications {action}"),
    };
    update(status, |list| {
        ids.iter().fold(false, |any, id| list.remove(*id) | any)
    });
    for id in ids {
        // An expired notification is already closed on the desktop; the daemon may say so, which is fine.
        let _ = bus.call_method(Some(DAEMON), PATH, Some(DAEMON), "CloseNotification", &id);
    }
    Ok(())
}

/// Notification bodies may carry a little markup (`<b>`, `<a href>`); the headset shows plain text.
fn plain(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut in_tag = false;
    for c in text.chars() {
        match c {
            '<' => in_tag = true,
            '>' if in_tag => in_tag = false,
            c if !in_tag => out.push(c),
            _ => {}
        }
    }
    out.replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&quot;", "\"")
        .replace("&apos;", "'")
        .replace("&amp;", "&")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn n(id: u32, summary: &str) -> Notification {
        Notification {
            id,
            app: "app".into(),
            summary: summary.into(),
            body: "b\tody".into(),
            time: 7,
        }
    }

    #[test]
    fn newest_first_and_replaced_in_place_of_the_old() {
        let mut list = List::default();
        list.add(n(1, "one"));
        list.add(n(2, "two"));
        list.add(n(1, "one again"));
        assert_eq!(
            list.state(),
            "2\n1\tapp\tone again\tb ody\t7\n2\tapp\ttwo\tb ody\t7"
        );
        assert!(list.remove(2));
        assert!(!list.remove(2));
        for i in 0..30 {
            list.add(n(10 + i, "x"));
        }
        assert_eq!(list.0.len(), KEEP);
    }

    #[test]
    fn markup_becomes_plain_text() {
        assert_eq!(
            plain("<b>Hi</b> <a href=\"x\">there</a> &amp; &lt;you&gt;"),
            "Hi there & <you>"
        );
    }
}

