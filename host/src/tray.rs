//! The `tray` status module: the desktop's tray items (StatusNotifierItem) and their menus (dbusmenu), read on the
//! session bus. omarchy-shell is the tray's watcher and host; zr-host is just another reader of the same items.

use std::collections::HashMap;

use anyhow::{Context, bail};
use zbus::blocking::Connection;
use zbus::zvariant::OwnedValue as DeriveOwnedValue;
use zbus::zvariant::{OwnedValue, Type, Value};

use crate::policy::Policy;
use crate::status::line;

pub const MODULE: &str = "tray";
const WATCHER: &str = "org.kde.StatusNotifierWatcher";
const ITEM: &str = "org.kde.StatusNotifierItem";
const MENU: &str = "com.canonical.dbusmenu";

/// One item: its watcher entry (`service/path`, or a bare service at the default path) split up.
struct Item {
    key: String,
    service: String,
    path: String,
}

/// A summary line `count`, then per item `item, key, name`, each followed by its menu's entries
/// `entry, menu id, depth, enabled 0|1, label` in menu order, submenus expanded beneath their parent.
/// Separators are left out. Passive items (ones a tray hides) aren't listed.
pub fn read(bus: &Connection, policy: &Policy) -> anyhow::Result<String> {
    let mut items = 0;
    let mut lines = Vec::new();
    for item in items_of(bus)? {
        let get = |name: &str| -> Option<OwnedValue> {
            crate::status::get::<OwnedValue>(bus, &item.service, &item.path, ITEM, name).ok()
        };
        let text = |name: &str| {
            get(name)
                .and_then(|v| String::try_from(v).ok())
                .unwrap_or_default()
        };
        if text("Status") == "Passive" || !allowed(bus, policy, &item.service, &text("Id")) {
            continue;
        }
        // The tooltip's title is the app's own name for the item ("Claude"); Id is often an internal one.
        let tooltip = get("ToolTip")
            .and_then(|v| <(String, Vec<(i32, i32, Vec<u8>)>, String, String)>::try_from(v).ok())
            .map(|t| t.2)
            .unwrap_or_default();
        let name = [tooltip, text("Title"), text("Id")]
            .into_iter()
            .find(|n| !n.is_empty())
            .unwrap_or_default();
        items += 1;
        lines.push(line(&["item", &item.key, &name]));
        let menu = get("Menu").and_then(|v| zbus::zvariant::OwnedObjectPath::try_from(v).ok());
        if let Some(menu) = menu {
            match layout(bus, &item.service, menu.as_str()) {
                Ok(root) => entries(&root, &item.key, 0, &mut lines),
                Err(e) => println!("status: tray menu of {}: {e:#}", item.key),
            }
        }
    }
    lines.insert(0, items.to_string());
    Ok(lines.join("\n"))
}

/// `activate <key>` (what a left click on the icon does) or `menu <key> <menu id>` (picking a menu entry); only for
/// items and entries the tray lists now, so the headset can't call arbitrary objects.
pub fn act(bus: &Connection, policy: &Policy, action: &str, arg: &str) -> anyhow::Result<()> {
    let mut words = arg.split(' ');
    let key = words.next().unwrap_or("");
    let state = read(bus, policy)?;
    let section = section(&state, key);
    let item = items_of(bus)?
        .into_iter()
        .find(|i| i.key == key && !section.is_empty())
        .with_context(|| format!("{key} isn't a listed tray item"))?;
    match action {
        "activate" => {
            crate::status::call(
                bus,
                &item.service,
                &item.path,
                ITEM,
                "Activate",
                &(0i32, 0i32),
            )?;
        }
        "menu" => {
            let id: i32 = words.next().unwrap_or("").parse().context("menu id")?;
            if !section
                .iter()
                .any(|l| l.starts_with(&line(&["entry", &id.to_string(), ""])))
            {
                bail!("no menu entry {id} in {key}");
            }
            let menu: zbus::zvariant::OwnedObjectPath =
                crate::status::get(bus, &item.service, &item.path, ITEM, "Menu")?;
            crate::status::call(
                bus,
                &item.service,
                menu.as_str(),
                MENU,
                "Event",
                &(id, "clicked", Value::from(0i32), 0u32),
            )?;
        }
        _ => bail!("unknown action tray {action}"),
    }
    Ok(())
}

/// An item's lines in the module's state: its `item` line, then its entries up to the next item; empty if unlisted.
fn section<'a>(state: &'a str, key: &str) -> Vec<&'a str> {
    let head = line(&["item", key, ""]);
    let mut lines = state.lines().skip_while(|l| !l.starts_with(&head));
    let Some(first) = lines.next() else {
        return Vec::new();
    };
    std::iter::once(first)
        .chain(lines.take_while(|l| l.starts_with("entry\t")))
        .collect()
}

fn items_of(bus: &Connection) -> anyhow::Result<Vec<Item>> {
    let keys: Vec<String> = crate::status::get(
        bus,
        WATCHER,
        "/StatusNotifierWatcher",
        WATCHER,
        "RegisteredStatusNotifierItems",
    )?;
    Ok(keys
        .into_iter()
        .map(|key| {
            let (service, path) = match key.find('/') {
                Some(i) => (key[..i].to_string(), key[i..].to_string()),
                None => (key.clone(), "/StatusNotifierItem".to_string()),
            };
            Item { key, service, path }
        })
        .collect())
}

/// The policy's app_id rules, against the item's Id and the name of the process behind it: a password manager's
/// tray menu can list vault entries.
fn allowed(bus: &Connection, policy: &Policy, service: &str, id: &str) -> bool {
    let process = crate::status::call(
        bus,
        "org.freedesktop.DBus",
        "/org/freedesktop/DBus",
        "org.freedesktop.DBus",
        "GetConnectionUnixProcessID",
        &service,
    )
    .ok()
    .and_then(|r| r.body().deserialize::<u32>().ok())
    .and_then(|pid| std::fs::read_to_string(format!("/proc/{pid}/comm")).ok())
    .unwrap_or_default();
    policy.allows_app(id) && policy.allows_app(process.trim())
}

/// A dbusmenu entry and its children: GetLayout's `(ia{sv}av)`.
#[derive(serde::Deserialize, Type, DeriveOwnedValue)]
struct Node {
    id: i32,
    props: HashMap<String, OwnedValue>,
    children: Vec<OwnedValue>,
}

/// The whole menu tree, from its root (id 0).
fn layout(bus: &Connection, service: &str, path: &str) -> anyhow::Result<Node> {
    let reply = crate::status::call(
        bus,
        service,
        path,
        MENU,
        "GetLayout",
        &(0i32, -1i32, Vec::<&str>::new()),
    )?;
    let (_, root): (u32, Node) = reply.body().deserialize()?;
    Ok(root)
}

fn entries(node: &Node, key: &str, depth: usize, lines: &mut Vec<String>) {
    let Node {
        id,
        props,
        children,
    } = node;
    let text = |name: &str| {
        props
            .get(name)
            .and_then(|v| <&str>::try_from(v).ok())
            .unwrap_or("")
    };
    let flag = |name: &str, default: bool| {
        props
            .get(name)
            .and_then(|v| bool::try_from(v).ok())
            .unwrap_or(default)
    };
    // The root is the menu itself, with no entry of its own.
    let child_depth = if *id == 0 {
        depth
    } else {
        if text("type") == "separator" || !flag("visible", true) {
            return;
        }
        // Mnemonic markers: "_Quit" is "Quit", "__" a literal underscore.
        let label = text("label")
            .replace("__", "\u{0}")
            .replace('_', "")
            .replace('\u{0}', "_");
        lines.push(line(&[
            "entry",
            &id.to_string(),
            &depth.to_string(),
            if flag("enabled", true) { "1" } else { "0" },
            &label,
        ]));
        depth + 1
    };
    for child in children {
        match child
            .try_clone()
            .map_err(anyhow::Error::from)
            .and_then(|c| Ok(Node::try_from(c)?))
        {
            Ok(child) => entries(&child, key, child_depth, lines),
            Err(e) => println!("status: tray menu entry of {key}: {e:#}"),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_item_owns_only_the_entries_below_it() {
        let state = "2\nitem\ta/x\tA\nentry\t1\t0\t1\tOpen\nitem\tb/x\tB\nentry\t2\t0\t1\tQuit";
        assert_eq!(
            section(state, "a/x"),
            ["item\ta/x\tA", "entry\t1\t0\t1\tOpen"]
        );
        assert_eq!(
            section(state, "b/x"),
            ["item\tb/x\tB", "entry\t2\t0\t1\tQuit"]
        );
        // A key that's a prefix of a listed one isn't that item.
        assert!(section(state, "a/").is_empty());
    }
}
