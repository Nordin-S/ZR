using System.Collections.Generic;
using UnityEngine;

/// The hand menu's pages and their rows, apart from how they are drawn (spec: Hands and Wrist Hub): the wrist hub's
/// list panel draws them, and its icon ring picks the top pages (Windows, Apps, Notifications, Sound, Connections,
/// Settings), which have no back row. Rebuilt every frame the hub is open, from the host's status modules
/// (ZrDesktop, proto/wire.md STATUS) and the headset's own state.
public class ZrMenuPages
{
    /// One row: its text, whether it does anything (drawn dim if not), what picking it does, and what happens every
    /// frame it is pointed at (the volume row's stick); a level's row also has − and + buttons at its ends.
    public struct Row
    {
        public string Label;
        public bool Active;
        public System.Action Action, Hover, Minus, Plus;
    }

    public enum Page { Windows, Window, Apps, Tray, TrayItem, Notifications, Sound, Connections, Wifi, Bluetooth, Link, Settings, Environment, Hub, PokeTest, SoundInVr }

    // Volume change at full stick deflection, in percent per second, and the fastest the host is asked to follow.
    const float VolumePerSecond = 60f;
    const float VolumeSendSeconds = 0.1f;
    // A press of Louder or Quieter, for a hand, which has no stick (percent).
    const int VolumeStep = 5;

    /// How many rows fit, and the characters of a row's text that do.
    public readonly int MaxRows, MaxLabel;
    /// Called when picking a row should close the menu (launching an app).
    public System.Action Close;
    /// First list row shown, in rows; the drawing scrolls it.
    public float Scroll;
    public Page Current { get; private set; } = Page.Windows;

    readonly ZrDesktop desktop;
    readonly List<Row> rows = new List<Row>();
    string trayItem; // the tray item's key on the TrayItem page
    int window; // the window's id on the Window page
    // The volume while the stick is changing it, ahead of the host's answer; -1 when not.
    float volume = -1;
    float volumeChangedAt, volumeSentAt;
    int volumeSent = -1;
    // Spec W3's poke test: presses so far, how many hit the target row, and the target (1-9).
    public const int PokeTestPresses = 50;
    int pokeCount, pokeHits, pokeTarget;
    readonly System.Random pokeRandom = new System.Random();

    public ZrMenuPages(ZrDesktop desktop, int maxRows, int maxLabel) => (this.desktop, MaxRows, MaxLabel) = (desktop, maxRows, maxLabel);

    public void Go(Page to)
    {
        Current = to;
        Scroll = 0;
    }

    /// Every frame the menu is open: sends a volume the stick set, at most every VolumeSendSeconds, and the value
    /// it stops at too.
    public void Tick()
    {
        if (desktop != null && volume >= 0 && (int)volume != volumeSent && Time.time - volumeSentAt >= VolumeSendSeconds)
        {
            volumeSent = (int)volume;
            volumeSentAt = Time.time;
            desktop.Act("volume", "set", volumeSent.ToString());
        }
        ZrSoundLevels.Flush();
        // The host's volume again once the user has let go of it.
        if (volume >= 0 && Time.time - volumeChangedAt > 1)
            volume = -1;
    }

    /// The current page's rows, at most MaxRows.
    public List<Row> Build()
    {
        rows.Clear();
        // Rows cut labels at MaxLabel; advice reads better broken at words over a few rows.
        void Wrap(string text)
        {
            var line = new System.Text.StringBuilder();
            foreach (var word in text.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > MaxLabel)
                {
                    Row(line.ToString(), null);
                    line.Clear();
                }
                line.Append(line.Length > 0 ? " " : "").Append(word);
            }
            if (line.Length > 0)
                Row(line.ToString(), null);
        }

        void Row(string label, System.Action action, System.Action hover = null)
        {
            if (rows.Count >= MaxRows)
                return;
            if (label.Length > MaxLabel)
                label = label.Substring(0, MaxLabel - 1) + "…";
            rows.Add(new Row { Label = label, Active = action != null || hover != null, Action = action, Hover = hover });
        }
        // A top page's title, or a back row on the others.
        void Title(string title, Page? back)
        {
            if (back is Page to)
                Row($"‹ {title}", () => Go(to));
            else
                Row(title, null);
        }
        // A list below its title, from the scroll position, after `fixedRows` rows that don't scroll.
        void List(string title, int count, System.Action<int> row, System.Action fixedRows = null, int fixedCount = 0, Page? back = null)
        {
            int header = rows.Count;
            Title(title, back);
            fixedRows?.Invoke();
            int visible = MaxRows - 1 - fixedCount;
            Scroll = Mathf.Clamp(Scroll, 0, Mathf.Max(0, count - visible));
            int first = (int)Scroll;
            int last = Mathf.Min(count, first + visible);
            if (count > visible)
            {
                var r = rows[header];
                r.Label = $"{r.Label}   {first + 1}–{last} of {count}";
                rows[header] = r;
            }
            for (int i = first; i < last; i++)
                row(i);
        }

        if (desktop == null)
        {
            Row($"Console: {(ZrConsole.Shown ? "on" : "off")}", () => ZrConsole.Shown = !ZrConsole.Shown);
            return rows;
        }
        var battery = Module("battery");
        var wifi = Module("wifi");
        var bluetooth = Module("bluetooth");
        var sound = Module("volume");
        var media = Module("media");
        var notifications = Module("notifications");
        var tray = Module("tray");
        switch (Current)
        {
            case Page.Connections:
                Title("Connections", null);
                if (wifi != null)
                    Row($"Wi-Fi: {(wifi[0][0] != "1" ? "off" : wifi[0][1] != "" ? wifi[0][1] : "not connected")}  ›", () => Go(Page.Wifi));
                if (bluetooth != null)
                    Row($"Bluetooth: {(bluetooth[0][0] == "1" ? "on" : "off")}  ›", () => Go(Page.Bluetooth));
                Row($"Link: {ZrLink.Short(ZrLink.Current)}  ›", () => Go(Page.Link));
                break;
            case Page.Settings:
                Title("Settings", null);
                Row($"Hub: {ZrHandMenu.Scale * 100:F0}%  ›", () => Go(Page.Hub));
                if (ZrEnvironment.Instance != null)
                    Row($"Environment: {ZrEnvironment.Instance.Current}  ›", () => Go(Page.Environment));
                if (ZrTheme.DesktopTheme != null)
                    Row($"Theme: {(ZrTheme.Omarchy ? ZrTheme.DesktopTheme : "zr")}", () => ZrTheme.Omarchy = !ZrTheme.Omarchy);
                Row($"Console: {(ZrConsole.Shown ? "on" : "off")}", () => ZrConsole.Shown = !ZrConsole.Shown);
                Row("Poke test  ›", () =>
                {
                    pokeCount = pokeHits = 0;
                    pokeTarget = pokeRandom.Next(1, MaxRows);
                    Go(Page.PokeTest);
                });
                break;
            case Page.Hub:
                // The wrist hub's size and place, kept on the headset.
                Title($"Hub: {ZrHandMenu.Scale * 100:F0}%", Page.Settings);
                Row("Larger", () => ZrHandMenu.Resize(1));
                Row("Smaller", () => ZrHandMenu.Resize(-1));
                Row(ZrInput.IsHand ? "Move: pinch and drag" : "Move: with hands only", ZrInput.IsHand ? ZrHandMenu.Move : null);
                Row("Reset size and place", ZrHandMenu.ResetPlace);
                break;
            case Page.PokeTest:
            {
                // Spec W3: poke the marked row; each press is logged (and timed, with how far the menu moved, by
                // ZrHandMenu), and the next row is marked.
                bool done = pokeCount >= PokeTestPresses;
                Row(done ? $"‹ Poke test   done: {pokeHits} of {pokeCount} on target"
                    : $"‹ Poke test   {pokeCount}/{PokeTestPresses}   on target {pokeHits}", () => Go(Page.Settings));
                for (int i = 1; i < MaxRows; i++)
                {
                    int n = i;
                    Row(!done && n == pokeTarget ? $"→   {n}   ←" : $"      {n}", done ? null : () => PokeTestPress(n));
                }
                break;
            }
            case Page.Windows:
                var windows = new List<KeyValuePair<int, ZrDesktop.Window>>(desktop.Windows);
                List("Windows", windows.Count, i =>
                {
                    var (id, w) = (windows[i].Key, windows[i].Value);
                    // A filled dot marks the windows on panels, a diamond those AI may see.
                    Row($"{(w.Shown ? "●" : "○")}{(w.Ai ? "◆" : "")} {w.App} — {w.Title}  ›", () =>
                    {
                        Go(Page.Window);
                        window = id;
                    });
                },
                // Over the list, where the panels are dealt with (Settings is full).
                () => Row($"Panels: {(desktop.PanelsFollow ? "follow me" : "stay put")}", () => desktop.PanelsFollow = !desktop.PanelsFollow),
                1);
                break;
            case Page.Window:
            {
                // Closed or denied meanwhile: back to the list.
                if (!desktop.Windows.TryGetValue(window, out var w))
                {
                    Go(Page.Windows);
                    break;
                }
                int id = window;
                Row($"‹ {w.App}", () => Go(Page.Windows));
                Row(w.Title, null);
                Row($"On a panel: {(w.Shown ? "yes" : "no")}", () => desktop.Show(id, !w.Shown));
                Row($"Visible to AI: {(w.Ai ? "on ◆" : "off")}", () => desktop.SetAi(id, !w.Ai));
                break;
            }
            case Page.Environment:
            {
                var env = ZrEnvironment.Instance;
                List("Environment", env.environments.Length, i =>
                {
                    string name = env.environments[i].Name;
                    Row($"{(name == env.Current ? "●" : "○")} {name}", () => env.Pick(name));
                }, back: Page.Settings);
                break;
            }
            case Page.Link:
            {
                // P7's link monitor (ZrLink): numbers over the last 3 s, then what to try if something is off.
                var l = ZrLink.Current;
                Title("Link", Page.Connections);
                if (!l.Known)
                {
                    Row("Not connected to the host", null);
                    break;
                }
                Row(l.Usb ? "USB (adb reverse)" : l.Dbm != 0 ? $"Wi-Fi {l.Mhz} MHz, signal {l.Dbm} dBm, {l.Mbps} Mb/s" : "Wi-Fi", null);
                Row(l.Pings > 0 ? $"Ping {l.PingP50:F1} ms, p95 {l.PingP95:F1} ms" : "Ping: no samples yet", null);
                Row(l.Frames > 0 ? $"Windows {l.FrameP50:F0} ms behind, p95 {l.FrameP95:F0} ms" : "Windows: none streaming", null);
                Row(l.Problem == null ? "Good" : $"⚠ {char.ToUpper(l.Problem[0])}{l.Problem.Substring(1)}", null);
                if (l.Tip != null)
                    Wrap(l.Tip);
                if (!l.Usb)
                    Wrap("Best (docs/WIFI.md): a 5/6 GHz network just for the headset, the router in sight a few metres away, the laptop wired");
                break;
            }
            case Page.Apps:
            {
                // The tray's apps first, when there are any: the ring has no place of its own for them.
                bool hasTray = tray != null && tray[0][0] != "0";
                List("Apps", desktop.Apps.Count, i =>
                {
                    string id = desktop.Apps[i].Id;
                    Row(desktop.Apps[i].Name, () =>
                    {
                        desktop.Launch(id);
                        Close?.Invoke();
                    });
                }, hasTray ? () => Row($"Tray ({tray[0][0]})  ›", () => Go(Page.Tray)) : null, hasTray ? 1 : 0);
                break;
            }
            case Page.Wifi:
                if (wifi == null)
                {
                    Go(Page.Connections);
                    break;
                }
                bool wifiOn = wifi[0][0] == "1";
                // Saved networks in range, after the summary line; a filled dot marks the one connected.
                List("Wi-Fi", wifi.Length - 1, i =>
                {
                    var net = wifi[i + 1];
                    bool current = net[1] == wifi[0][1];
                    Row($"{(current ? "●" : "○")} {net[1]}   {net[2]}%", current ? null : () => desktop.Act("wifi", "connect", net[0]));
                }, () => Row($"Wi-Fi: {(wifiOn ? "on" : "off")}", () => desktop.Act("wifi", "enable", wifiOn ? "0" : "1")), 1, Page.Connections);
                break;
            case Page.Bluetooth:
                if (bluetooth == null)
                {
                    Go(Page.Connections);
                    break;
                }
                bool btOn = bluetooth[0][0] == "1";
                // Paired devices; a filled dot marks the connected ones, and trigger connects or disconnects.
                List("Bluetooth", bluetooth.Length - 1, i =>
                {
                    var d = bluetooth[i + 1];
                    bool connected = d[1] == "1";
                    Row($"{(connected ? "●" : "○")} {d[2]}", () => desktop.Act("bluetooth", connected ? "disconnect" : "connect", d[0]));
                }, () => Row($"Bluetooth: {(btOn ? "on" : "off")}", () => desktop.Act("bluetooth", "power", btOn ? "0" : "1")), 1, Page.Connections);
                break;
            case Page.Sound:
                Title("Sound", null);
                Row("Sound in VR  ›", () => Go(Page.SoundInVr));
                if (sound == null && media == null)
                    Row("Not available", null);
                if (sound != null)
                {
                    int host = int.Parse(sound[0][0]);
                    int now = volume >= 0 ? (int)volume : host;
                    Row($"Volume: {now}%   ‹ stick ›", null, () => ChangeVolume(host));
                    Row("Louder", () => StepVolume(now, VolumeStep));
                    Row("Quieter", () => StepVolume(now, -VolumeStep));
                    Row($"Mute: {(sound[0][1] == "1" ? "on" : "off")}", () => desktop.Act("volume", "mute"));
                }
                if (media != null)
                {
                    Row($"{media[0][0]}: {media[0][1]}", null);
                    if (media[0][2] != "")
                        Row(media[0][3] != "" ? $"{media[0][2]} — {media[0][3]}" : media[0][2], null);
                    Row(media[0][1] == "Playing" ? "Pause" : "Play", () => desktop.Act("media", "play-pause"));
                    Row("Next", () => desktop.Act("media", "next"));
                    Row("Previous", () => desktop.Act("media", "previous"));
                }
                break;
            case Page.SoundInVr:
                // The headset's own levels (ZrSoundLevels), the user's layout (2026-11-14): − and + either side step it,
                // the row itself turns it off and on, and the stick on it sets it.
                Title("Sound in VR", Page.Sound);
                for (int i = 0; i < ZrSoundLevels.Names.Length; i++)
                {
                    var k = (ZrSoundLevels.Kind)i;
                    Row($"{ZrSoundLevels.Names[i]} {(ZrSoundLevels.Off(k) ? "off" : $"{ZrSoundLevels.Level(k) * 100:F0}%")}",
                        () => ZrSoundLevels.Toggle(k),
                        () =>
                        {
                            if (ZrInput.Stick.x != 0)
                                ZrSoundLevels.Set(k, ZrSoundLevels.Level(k) + ZrInput.Stick.x * VolumePerSecond / 100 * Time.deltaTime);
                        });
                    var r = rows[rows.Count - 1];
                    r.Minus = () => ZrSoundLevels.Nudge(k, -1);
                    r.Plus = () => ZrSoundLevels.Nudge(k, 1);
                    rows[rows.Count - 1] = r;
                }
                break;
            case Page.Notifications:
                if (notifications == null)
                {
                    Title("Notifications", null);
                    Row("Not available", null);
                    break;
                }
                List("Notifications", notifications.Length - 1, i =>
                {
                    var f = notifications[i + 1];
                    string text = f[3] != "" ? $"{f[2]} — {f[3]}" : f[2];
                    Row(f[1] != "" ? $"{f[1]}: {text}" : text, () => desktop.Act("notifications", "dismiss", f[0]));
                }, () => Row("Clear all", notifications.Length > 1 ? () => desktop.Act("notifications", "clear") : null), 1);
                break;
            case Page.Tray:
            {
                if (tray == null)
                {
                    Go(Page.Apps);
                    break;
                }
                var items = new List<string[]>();
                foreach (var f in tray)
                    if (f[0] == "item" && f.Length >= 3)
                        items.Add(f);
                List("Tray", items.Count, i =>
                {
                    string key = items[i][1];
                    Row($"{items[i][2]}  ›", () =>
                    {
                        Go(Page.TrayItem);
                        trayItem = key;
                    });
                }, back: Page.Apps);
                break;
            }
            case Page.TrayItem:
            {
                // Its lines: the item, then its menu's entries up to the next item. Gone (the app quit): back.
                int at = tray == null ? -1 : System.Array.FindIndex(tray, f => f[0] == "item" && f.Length >= 3 && f[1] == trayItem);
                if (at < 0)
                {
                    Go(Page.Tray);
                    break;
                }
                var entries = new List<string[]>();
                for (int i = at + 1; i < tray.Length && tray[i][0] == "entry" && tray[i].Length >= 5; i++)
                    entries.Add(tray[i]);
                string key = trayItem;
                List(tray[at][2], entries.Count, i =>
                {
                    var e = entries[i];
                    string label = new string(' ', 3 * int.Parse(e[2])) + e[4];
                    Row(label, e[3] == "1" ? () => desktop.Act("tray", "menu", $"{key} {e[1]}") : null);
                }, () => Row("Open", () => desktop.Act("tray", "activate", key)), 1, Page.Tray);
                break;
            }
        }
        return rows;
    }

    void PokeTestPress(int row)
    {
        pokeCount++;
        bool hit = row == pokeTarget;
        if (hit)
            pokeHits++;
        Debug.Log($"zr: poke test {pokeCount}/{PokeTestPresses} target {pokeTarget} pressed {row} {(hit ? "hit" : "miss")}");
        if (pokeCount == PokeTestPresses)
            Debug.Log($"zr: poke test done, {pokeHits} of {pokeCount} on target");
        // Never the same row twice running: each press is a fresh reach, not a repeat.
        int next;
        do
            next = pokeRandom.Next(1, MaxRows);
        while (next == pokeTarget);
        pokeTarget = next;
    }

    /// A status module's lines, each split into fields; null when the host has it unavailable.
    public string[][] Module(string name)
    {
        if (!desktop.Status.TryGetValue(name, out var state) || state == "")
            return null;
        var lines = state.Split('\n');
        var fields = new string[lines.Length][];
        for (int i = 0; i < lines.Length; i++)
            fields[i] = lines[i].Split('\t');
        return fields;
    }

    /// Louder or Quieter: the volume a step from where it is now, sent at once.
    void StepVolume(int now, int step)
    {
        volume = Mathf.Clamp(now + step, 0, 100);
        volumeChangedAt = Time.time;
        volumeSentAt = -1;
    }

    /// While the ray is on the volume row: the right stick's left and right change the volume, shown at once; Tick
    /// sends it to the host at most every VolumeSendSeconds.
    void ChangeVolume(int host)
    {
        float x = ZrInput.Stick.x;
        if (x == 0)
            return;
        if (volume < 0)
            volume = host;
        volume = Mathf.Clamp(volume + x * VolumePerSecond * Time.deltaTime, 0, 100);
        volumeChangedAt = Time.time;
    }
}
