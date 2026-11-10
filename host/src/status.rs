//! The VR shell's status modules (battery, Wi-Fi, Bluetooth, volume, media, tray, theme, notifications, environment): read from the desktop's own services,
//! sent to the headset when they change, and acted on when the user asks there.
//!
//! Each module's state is one string (proto/wire.md, STATUS): lines of tab-separated fields, the first line a
//! summary, any further ones list items. Empty means the module is unavailable (no battery, service not running)
//! or hidden by the policy.

use std::collections::{BTreeMap, HashMap};
use std::process::Command;
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use anyhow::{Context, bail};
use zbus::blocking::Connection;
use zbus::zvariant::{OwnedObjectPath, OwnedValue, Value};

use crate::environment;
use crate::herdr;
use crate::notifications;
use crate::policy::Policy;
use crate::theme;
use crate::tray;

pub const MODULES: &[&str] = &[
    "battery",
    "wifi",
    "bluetooth",
    "volume",
    "media",
    tray::MODULE,
    theme::MODULE,
    notifications::MODULE,
    environment::MODULE,
    herdr::MODULE,
];
/// The modules read by polling; notifications arrive as they happen (notifications.rs), the environment changes
/// only when the headset sets it.
const POLLED: &[&str] = &[
    "battery",
    "wifi",
    "bluetooth",
    "volume",
    "media",
    tray::MODULE,
    theme::MODULE,
];
const POLL: Duration = Duration::from_secs(1);

pub type Shared = Arc<Mutex<Status>>;
/// A module's name and its state.
pub type Update = (String, String);

pub struct Status {
    states: BTreeMap<&'static str, String>,
    subscribers: Vec<Sender<Update>>,
    /// Wakes the poller so an action's effect shows without waiting for the next poll.
    wake: Sender<()>,
    buses: Buses,
    shown: Vec<&'static str>,
    policy: Policy,
    pub(crate) notifications: notifications::List,
}

#[derive(Clone)]
struct Buses {
    system: Option<Connection>,
    session: Option<Connection>,
}

impl Status {
    /// The current state of every module, and every change after it.
    pub fn subscribe(&mut self) -> (Vec<Update>, Receiver<Update>) {
        let (tx, rx) = mpsc::channel();
        self.subscribers.push(tx);
        let current = self
            .states
            .iter()
            .map(|(m, s)| (m.to_string(), s.clone()))
            .collect();
        (current, rx)
    }

    pub(crate) fn set(&mut self, module: &'static str, state: String) {
        if self.states.get(module) == Some(&state) {
            return;
        }
        self.states.insert(module, state.clone());
        self.subscribers
            .retain(|s| s.send((module.to_string(), state.clone())).is_ok());
    }
}

/// Start the modules the policy shows. Without D-Bus the D-Bus modules stay unavailable; the rest still work.
pub fn watch(policy: &Policy) -> Shared {
    let buses = Buses {
        system: Connection::system()
            .inspect_err(|e| println!("status: no system bus: {e}"))
            .ok(),
        session: Connection::session()
            .inspect_err(|e| println!("status: no session bus: {e}"))
            .ok(),
    };
    let (wake, woken) = mpsc::channel();
    let status = Arc::new(Mutex::new(Status {
        states: BTreeMap::new(),
        subscribers: Vec::new(),
        wake,
        buses: buses.clone(),
        shown: MODULES
            .iter()
            .copied()
            .filter(|m| policy.shows_module(m))
            .collect(),
        policy: policy.clone(),
        notifications: notifications::List::default(),
    }));
    {
        let mut s = status.lock().unwrap();
        let state = if s.shown.contains(&notifications::MODULE) {
            notifications::watch(status.clone(), policy.clone());
            s.notifications.state()
        } else {
            String::new()
        };
        s.set(notifications::MODULE, state);
        let state = if s.shown.contains(&environment::MODULE) {
            environment::read()
        } else {
            String::new()
        };
        s.set(environment::MODULE, state);
    }
    let shared = status.clone();
    let policy = policy.clone();
    std::thread::spawn(move || {
        let mut errors: HashMap<&str, String> = HashMap::new();
        loop {
            let shown = shared.lock().unwrap().shown.clone();
            for module in POLLED {
                let state = if shown.contains(module) {
                    read(&buses, &policy, module).unwrap_or_else(|e| {
                        // Once per distinct error: a missing service would otherwise log every second.
                        let e = format!("{e:#}");
                        if errors.get(module) != Some(&e) {
                            println!("status: {module} unavailable: {e}");
                            errors.insert(module, e);
                        }
                        String::new()
                    })
                } else {
                    String::new()
                };
                shared.lock().unwrap().set(module, state);
            }
            // Several actions in a row need only one poll.
            if woken.recv_timeout(POLL).is_ok() {
                while woken.try_recv().is_ok() {}
            }
        }
    });
    status
}

/// Each module's state once, for `zr-host probe`.
pub fn print(policy: &Policy) {
    let buses = Buses {
        system: Connection::system().ok(),
        session: Connection::session().ok(),
    };
    for module in MODULES {
        if !policy.shows_module(module) {
            println!("  {module}: hidden by the policy");
            continue;
        }
        if *module == notifications::MODULE {
            println!("  {module}: watched while streaming");
            continue;
        }
        if *module == environment::MODULE {
            println!("  {module}: {}", environment::read());
            continue;
        }
        match read(&buses, policy, module) {
            Ok(s) if s.is_empty() => println!("  {module}: not available"),
            Ok(s) => println!(
                "  {module}: {}",
                s.replace('\t', " | ").replace('\n', "\n    ")
            ),
            Err(e) => println!("  {module}: unavailable: {e:#}"),
        }
    }
}

/// No modules and no buses: for tests of what carries the status.
#[cfg(test)]
pub fn none() -> Shared {
    Arc::new(Mutex::new(Status {
        states: BTreeMap::new(),
        subscribers: Vec::new(),
        wake: mpsc::channel().0,
        buses: Buses {
            system: None,
            session: None,
        },
        shown: Vec::new(),
        policy: Policy::allow_all(),
        notifications: notifications::List::default(),
    }))
}

/// Do what the user asked on the headset. On a thread of its own: a Bluetooth connect can take seconds.
pub fn act(status: &Shared, module: &str, action: &str, arg: &str) -> anyhow::Result<()> {
    let (buses, wake, shown, policy) = {
        let s = status.lock().unwrap();
        (
            s.buses.clone(),
            s.wake.clone(),
            s.shown.contains(&module),
            s.policy.clone(),
        )
    };
    if !shown {
        bail!("{module} isn't a status module shown on the headset");
    }
    let (module, action, arg) = (module.to_string(), action.to_string(), arg.to_string());
    let status = status.clone();
    std::thread::spawn(move || {
        let done = if module == notifications::MODULE {
            session(&buses).and_then(|bus| notifications::act(&status, bus, &action, &arg))
        } else if module == environment::MODULE {
            environment::act(&status, &action, &arg)
        } else if module == tray::MODULE {
            session(&buses).and_then(|bus| tray::act(bus, &policy, &action, &arg))
        } else {
            perform(&buses, &module, &action, &arg)
        };
        match done {
            Ok(()) => println!("status: {module} {action} {arg}"),
            Err(e) => println!("status: {module} {action} {arg} failed: {e:#}"),
        }
        let _ = wake.send(());
    });
    Ok(())
}

fn read(buses: &Buses, policy: &Policy, module: &str) -> anyhow::Result<String> {
    match module {
        "battery" => battery(system(buses)?),
        "wifi" => wifi(system(buses)?),
        "bluetooth" => bluetooth(system(buses)?),
        "volume" => volume(),
        "media" => media(session(buses)?).map(|m| m.map(|m| m.state).unwrap_or_default()),
        tray::MODULE => tray::read(session(buses)?, policy),
        theme::MODULE => theme::read(),
        _ => unreachable!(),
    }
}

fn perform(buses: &Buses, module: &str, action: &str, arg: &str) -> anyhow::Result<()> {
    match (module, action) {
        ("wifi", "enable") => set(
            system(buses)?,
            NM,
            NM_PATH,
            NM,
            "WirelessEnabled",
            arg == "1",
        ),
        ("wifi", "connect") => {
            let bus = system(buses)?;
            let device = wifi_device(bus)?.context("no Wi-Fi device")?;
            let connection = OwnedObjectPath::try_from(arg.to_string())?;
            let root = OwnedObjectPath::try_from("/")?;
            call(
                bus,
                NM,
                NM_PATH,
                NM,
                "ActivateConnection",
                &(connection, device, root),
            )?;
            Ok(())
        }
        ("bluetooth", "power") => {
            let bus = system(buses)?;
            let adapter = bluez(bus)?.adapter.context("no Bluetooth adapter")?;
            set(bus, BLUEZ, &adapter, ADAPTER, "Powered", arg == "1")
        }
        ("bluetooth", "connect" | "disconnect") => {
            let bus = system(buses)?;
            // Only paired devices: the headset can't make the host talk to arbitrary objects.
            if !bluez(bus)?.devices.iter().any(|d| d.path == arg) {
                bail!("{arg} isn't a paired device");
            }
            let method = if action == "connect" {
                "Connect"
            } else {
                "Disconnect"
            };
            call(bus, BLUEZ, arg, DEVICE, method, &())?;
            Ok(())
        }
        ("volume", "set") => {
            let percent: u32 = arg.parse().context("volume")?;
            wpctl(&["set-volume", SINK, &format!("{}%", percent.min(100))])
        }
        ("volume", "mute") => wpctl(&["set-mute", SINK, "toggle"]),
        ("media", "play-pause" | "next" | "previous") => {
            let bus = session(buses)?;
            let player = media(bus)?.context("no media player")?;
            let method = match action {
                "play-pause" => "PlayPause",
                "next" => "Next",
                _ => "Previous",
            };
            call(bus, &player.name, MPRIS_PATH, PLAYER, method, &())?;
            Ok(())
        }
        _ => bail!("unknown action {module} {action}"),
    }
}

fn system(buses: &Buses) -> anyhow::Result<&Connection> {
    buses.system.as_ref().context("no system bus")
}

fn session(buses: &Buses) -> anyhow::Result<&Connection> {
    buses.session.as_ref().context("no session bus")
}

pub(crate) fn call<B>(
    bus: &Connection,
    dest: &str,
    path: &str,
    iface: &str,
    method: &str,
    body: &B,
) -> anyhow::Result<zbus::Message>
where
    B: serde::Serialize + zbus::zvariant::DynamicType,
{
    bus.call_method(Some(dest), path, Some(iface), method, body)
        .with_context(|| format!("{dest} {path} {iface}.{method}"))
}

pub(crate) fn get<T>(
    bus: &Connection,
    dest: &str,
    path: &str,
    iface: &str,
    name: &str,
) -> anyhow::Result<T>
where
    T: TryFrom<OwnedValue>,
    T::Error: Into<zbus::zvariant::Error>,
{
    let reply = call(
        bus,
        dest,
        path,
        "org.freedesktop.DBus.Properties",
        "Get",
        &(iface, name),
    )?;
    let value: OwnedValue = reply.body().deserialize()?;
    T::try_from(value)
        .map_err(Into::into)
        .with_context(|| format!("{iface}.{name}"))
}

fn set(
    bus: &Connection,
    dest: &str,
    path: &str,
    iface: &str,
    name: &str,
    value: bool,
) -> anyhow::Result<()> {
    call(
        bus,
        dest,
        path,
        "org.freedesktop.DBus.Properties",
        "Set",
        &(iface, name, Value::from(value)),
    )?;
    Ok(())
}

/// Fields of one line: tabs and newlines in values (a song title) would break the format, so they become spaces.
pub(crate) fn line(fields: &[&str]) -> String {
    fields
        .iter()
        .map(|f| f.replace(['\t', '\n'], " "))
        .collect::<Vec<_>>()
        .join("\t")
}

const UPOWER: &str = "org.freedesktop.UPower";

/// `percent \t charging|discharging|full|empty|unknown \t minutes left (to empty or full; empty if unknown)`
fn battery(bus: &Connection) -> anyhow::Result<String> {
    let path = "/org/freedesktop/UPower/devices/DisplayDevice";
    let iface = "org.freedesktop.UPower.Device";
    if !get::<bool>(bus, UPOWER, path, iface, "IsPresent")? {
        return Ok(String::new());
    }
    let percent: f64 = get(bus, UPOWER, path, iface, "Percentage")?;
    let state = match get::<u32>(bus, UPOWER, path, iface, "State")? {
        1 | 5 => "charging",
        2 | 6 => "discharging",
        3 => "empty",
        4 => "full",
        _ => "unknown",
    };
    let to = if state == "charging" {
        "TimeToFull"
    } else {
        "TimeToEmpty"
    };
    let seconds: i64 = get(bus, UPOWER, path, iface, to)?;
    let minutes = if seconds > 0 {
        (seconds / 60).to_string()
    } else {
        String::new()
    };
    Ok(line(&[&format!("{percent:.0}"), state, &minutes]))
}

const NM: &str = "org.freedesktop.NetworkManager";
const NM_PATH: &str = "/org/freedesktop/NetworkManager";
const WIRELESS: &str = "org.freedesktop.NetworkManager.Device.Wireless";
const AP: &str = "org.freedesktop.NetworkManager.AccessPoint";

fn wifi_device(bus: &Connection) -> anyhow::Result<Option<OwnedObjectPath>> {
    let devices: Vec<OwnedObjectPath> = call(bus, NM, NM_PATH, NM, "GetDevices", &())?
        .body()
        .deserialize()?;
    for d in devices {
        if get::<u32>(
            bus,
            NM,
            &d,
            "org.freedesktop.NetworkManager.Device",
            "DeviceType",
        )? == 2
        {
            return Ok(Some(d));
        }
    }
    Ok(None)
}

/// First line `enabled 0|1 \t ssid connected to (empty if none) \t its signal %`; then one line per saved network in
/// range, strongest first: `connection path \t ssid \t signal %`. Unknown networks aren't offered: joining one needs
/// a password typed in VR.
fn wifi(bus: &Connection) -> anyhow::Result<String> {
    let Some(device) = wifi_device(bus)? else {
        return Ok(String::new());
    };
    let enabled: bool = get(bus, NM, NM_PATH, NM, "WirelessEnabled")?;
    let ssid_of = |ap: &OwnedObjectPath| -> anyhow::Result<(String, u8)> {
        let ssid: Vec<u8> = get(bus, NM, ap, AP, "Ssid")?;
        Ok((
            String::from_utf8_lossy(&ssid).into_owned(),
            get(bus, NM, ap, AP, "Strength")?,
        ))
    };
    let active: OwnedObjectPath = get(bus, NM, &device, WIRELESS, "ActiveAccessPoint")?;
    let (ssid, signal) = if active.as_str() == "/" {
        (String::new(), 0)
    } else {
        ssid_of(&active)?
    };
    let mut lines = vec![line(&[
        if enabled { "1" } else { "0" },
        &ssid,
        &signal.to_string(),
    ])];

    // Strongest signal per SSID in range.
    let mut in_range: HashMap<String, u8> = HashMap::new();
    let aps: Vec<OwnedObjectPath> = get(bus, NM, &device, WIRELESS, "AccessPoints")?;
    for ap in &aps {
        // An access point can vanish between the list and the read.
        if let Ok((s, strength)) = ssid_of(ap) {
            let best = in_range.entry(s).or_default();
            *best = (*best).max(strength);
        }
    }
    let settings = "/org/freedesktop/NetworkManager/Settings";
    let saved: Vec<OwnedObjectPath> = call(
        bus,
        NM,
        settings,
        "org.freedesktop.NetworkManager.Settings",
        "ListConnections",
        &(),
    )?
    .body()
    .deserialize()?;
    let mut networks = Vec::new();
    for c in saved {
        let config: HashMap<String, HashMap<String, OwnedValue>> = call(
            bus,
            NM,
            &c,
            "org.freedesktop.NetworkManager.Settings.Connection",
            "GetSettings",
            &(),
        )?
        .body()
        .deserialize()?;
        let Some(ssid) = config
            .get("802-11-wireless")
            .and_then(|w| w.get("ssid"))
            .and_then(|v| Vec::<u8>::try_from(v.try_clone().ok()?).ok())
        else {
            continue;
        };
        let ssid = String::from_utf8_lossy(&ssid).into_owned();
        if let Some(&strength) = in_range.get(&ssid) {
            networks.push((strength, c.to_string(), ssid));
        }
    }
    networks.sort_by(|a, b| b.0.cmp(&a.0));
    for (strength, path, ssid) in networks {
        lines.push(line(&[&path, &ssid, &strength.to_string()]));
    }
    Ok(lines.join("\n"))
}

const BLUEZ: &str = "org.bluez";
const ADAPTER: &str = "org.bluez.Adapter1";
const DEVICE: &str = "org.bluez.Device1";

struct Bluez {
    adapter: Option<String>,
    powered: bool,
    devices: Vec<BtDevice>,
}

struct BtDevice {
    path: String,
    name: String,
    connected: bool,
}

fn bluez(bus: &Connection) -> anyhow::Result<Bluez> {
    type Objects = HashMap<OwnedObjectPath, HashMap<String, HashMap<String, OwnedValue>>>;
    let objects: Objects = call(
        bus,
        BLUEZ,
        "/",
        "org.freedesktop.DBus.ObjectManager",
        "GetManagedObjects",
        &(),
    )?
    .body()
    .deserialize()?;
    let flag = |props: &HashMap<String, OwnedValue>, k: &str| {
        props
            .get(k)
            .and_then(|v| bool::try_from(v).ok())
            .unwrap_or(false)
    };
    let mut b = Bluez {
        adapter: None,
        powered: false,
        devices: Vec::new(),
    };
    for (path, ifaces) in &objects {
        if let Some(a) = ifaces.get(ADAPTER)
            && b.adapter.is_none()
        {
            b.adapter = Some(path.to_string());
            b.powered = flag(a, "Powered");
        }
        if let Some(d) = ifaces.get(DEVICE)
            && flag(d, "Paired")
        {
            let name = d
                .get("Alias")
                .or_else(|| d.get("Name"))
                .and_then(|v| <&str>::try_from(v).ok())
                .unwrap_or("?");
            b.devices.push(BtDevice {
                path: path.to_string(),
                name: name.to_string(),
                connected: flag(d, "Connected"),
            });
        }
    }
    b.devices
        .sort_by(|x, y| (!x.connected, &x.name).cmp(&(!y.connected, &y.name)));
    Ok(b)
}

/// First line `powered 0|1`; then one line per paired device, connected first: `path \t connected 0|1 \t name`.
fn bluetooth(bus: &Connection) -> anyhow::Result<String> {
    let b = bluez(bus)?;
    if b.adapter.is_none() {
        return Ok(String::new());
    }
    let mut lines = vec![(if b.powered { "1" } else { "0" }).to_string()];
    for d in &b.devices {
        lines.push(line(&[
            &d.path,
            if d.connected { "1" } else { "0" },
            &d.name,
        ]));
    }
    Ok(lines.join("\n"))
}

const SINK: &str = "@DEFAULT_AUDIO_SINK@";

fn wpctl(args: &[&str]) -> anyhow::Result<()> {
    let out = Command::new("wpctl").args(args).output().context("wpctl")?;
    if !out.status.success() {
        bail!(
            "wpctl {}: {}",
            args.join(" "),
            String::from_utf8_lossy(&out.stderr).trim()
        );
    }
    Ok(())
}

/// `percent \t muted 0|1`, of the default output.
fn volume() -> anyhow::Result<String> {
    let out = Command::new("wpctl")
        .args(["get-volume", SINK])
        .output()
        .context("wpctl")?;
    parse_volume(&String::from_utf8_lossy(&out.stdout))
}

/// `Volume: 0.69` or `Volume: 0.69 [MUTED]`.
fn parse_volume(text: &str) -> anyhow::Result<String> {
    let mut words = text.split_whitespace();
    if words.next() != Some("Volume:") {
        bail!("unexpected wpctl output `{}`", text.trim());
    }
    let level: f64 = words.next().context("no volume")?.parse()?;
    let muted = words.any(|w| w == "[MUTED]");
    Ok(line(&[
        &format!("{:.0}", level * 100.0),
        if muted { "1" } else { "0" },
    ]))
}

const MPRIS_PATH: &str = "/org/mpris/MediaPlayer2";
const PLAYER: &str = "org.mpris.MediaPlayer2.Player";

struct Player {
    name: String,
    state: String,
}

/// The player playing, or else the first one: `player name \t Playing|Paused|Stopped \t title \t artist`.
fn media(bus: &Connection) -> anyhow::Result<Option<Player>> {
    let names: Vec<String> = call(
        bus,
        "org.freedesktop.DBus",
        "/org/freedesktop/DBus",
        "org.freedesktop.DBus",
        "ListNames",
        &(),
    )?
    .body()
    .deserialize()?;
    let mut best: Option<Player> = None;
    for name in names
        .into_iter()
        .filter(|n| n.starts_with("org.mpris.MediaPlayer2."))
    {
        let Ok(playback) = get::<String>(bus, &name, MPRIS_PATH, PLAYER, "PlaybackStatus") else {
            continue;
        };
        let identity: String = get(bus, &name, MPRIS_PATH, "org.mpris.MediaPlayer2", "Identity")
            .unwrap_or_else(|_| name.clone());
        let metadata: HashMap<String, OwnedValue> =
            get(bus, &name, MPRIS_PATH, PLAYER, "Metadata").unwrap_or_default();
        let title = metadata
            .get("xesam:title")
            .and_then(|v| <&str>::try_from(v).ok())
            .unwrap_or("")
            .to_string();
        let artist = metadata
            .get("xesam:artist")
            .and_then(|v| Vec::<String>::try_from(v.try_clone().ok()?).ok())
            .map(|a| a.join(", "))
            .unwrap_or_default();
        let playing = playback == "Playing";
        let player = Player {
            state: line(&[&identity, &playback, &title, &artist]),
            name,
        };
        if playing {
            return Ok(Some(player));
        }
        best.get_or_insert(player);
    }
    Ok(best)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn volume_from_wpctl() {
        assert_eq!(parse_volume("Volume: 0.69\n").unwrap(), "69\t0");
        assert_eq!(parse_volume("Volume: 1.00 [MUTED]\n").unwrap(), "100\t1");
        assert!(parse_volume("").is_err());
    }

    #[test]
    fn values_cant_break_lines() {
        assert_eq!(line(&["a\tb", "c\nd"]), "a b\tc d");
    }
}
