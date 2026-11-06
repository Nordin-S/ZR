using System.Collections.Generic;
using UnityEngine;

/// The hand menu's pages and their rows, apart from how they are drawn (spec: Hands and Wrist Hub, slice 2): the
/// flat menu draws them now, the wrist hub's list panel later. Rebuilt every frame the menu is open, from the
/// host's status modules (ZrDesktop, proto/wire.md STATUS) and the headset's own state; a page whose module is
/// unavailable isn't offered.
public class ZrMenuPages
{
    /// One row: its text, whether it does anything (drawn dim if not), what picking it does, and what happens every
    /// frame it is pointed at (the volume row's stick).
    public struct Row
    {
        public string Label;
        public bool Active;
        public System.Action Action, Hover;
    }

    public enum Page { Main, Windows, Window, Apps, Wifi, Bluetooth, Sound, Notifications, Tray, TrayItem, Settings, Environment, Link, PokeTest }

    // Volume change at full stick deflection, in percent per second, and the fastest the host is asked to follow.
    const float VolumePerSecond = 60f;
    const float VolumeSendSeconds = 0.1f;

    /// How many rows fit, and the characters of a row's text that do.
    public readonly int MaxRows, MaxLabel;
    /// Called when picking a row should close the menu (launching an app).
    public System.Action Close;
    /// First list row shown, in rows; the drawing scrolls it.
    public float Scroll;
    public Page Current { get; private set; } = Page.Main;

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
        // A list below a back row, from the scroll position, after `fixedRows` rows that don't scroll.
        void List(string title, int count, System.Action<int> row, System.Action fixedRows = null, int fixedCount = 0, Page back = Page.Main)
        {
            int header = rows.Count;
            Row($"‹ {title}", () => Go(back));
            fixedRows?.Invoke();
            int visible = MaxRows - 1 - fixedCount;
            Scroll = Mathf.Clamp(Scroll, 0, Mathf.Max(0, count - visible));
            int first = (int)Scroll;
            int last = Mathf.Min(count, first + visible);
            if (count > visible)
            {
                var r = rows[header];
                r.Label = $"‹ {title}   {first + 1}–{last} of {count}";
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
            case Page.Main:
            {
                var status = new List<string> { System.DateTime.Now.ToString("HH:mm") };
                if (battery != null)
                    status.Add($"{battery[0][0]}%{(battery[0][1] == "charging" ? " ↑" : "")}");
                if (wifi != null)
                    status.Add(wifi[0][0] != "1" ? "Wi-Fi off" : wifi[0][1] != "" ? wifi[0][1] : "no Wi-Fi");
                if (sound != null)
                    status.Add(sound[0][1] == "1" ? "muted" : $"vol {sound[0][0]}%");
                Row(string.Join("   ", status), null);
                if (media != null && media[0][2] != "")
                    Row($"{(media[0][1] == "Playing" ? "►" : "||")} {media[0][2]}", null);
                if (notifications != null)
                    Row($"Notifications ({notifications[0][0]})  ›", () => Go(Page.Notifications));
                if (tray != null && tray[0][0] != "0")
                    Row($"Tray ({tray[0][0]})  ›", () => Go(Page.Tray));
                Row($"Windows ({desktop.Windows.Count})  ›", () => Go(Page.Windows));
                Row($"Apps ({desktop.Apps.Count})  ›", () => Go(Page.Apps));
                if (wifi != null)
                    Row("Wi-Fi  ›", () => Go(Page.Wifi));
                if (bluetooth != null)
                    Row("Bluetooth  ›", () => Go(Page.Bluetooth));
                if (sound != null || media != null)
                    Row("Sound  ›", () => Go(Page.Sound));
                // The headset's own settings on a page of their own: with notifications and the tray up, the main page
                // had more rows than fit, and the last (Theme, Console) were cut (W4).
                Row("Settings  ›", () => Go(Page.Settings));
                break;
            }
            case Page.Settings:
                Row("‹ Settings", () => Go(Page.Main));
                Row($"Link: {ZrLink.Short(ZrLink.Current)}  ›", () => Go(Page.Link));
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
                });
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
                Row("‹ Link", () => Go(Page.Settings));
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
                List("Apps", desktop.Apps.Count, i =>
                {
                    string id = desktop.Apps[i].Id;
                    Row(desktop.Apps[i].Name, () =>
                    {
                        desktop.Launch(id);
                        Close?.Invoke();
                    });
                });
                break;
            case Page.Wifi:
                if (wifi == null)
                {
                    Go(Page.Main);
                    break;
                }
                bool wifiOn = wifi[0][0] == "1";
                // Saved networks in range, after the summary line; a filled dot marks the one connected.
                List("Wi-Fi", wifi.Length - 1, i =>
                {
                    var net = wifi[i + 1];
                    bool current = net[1] == wifi[0][1];
                    Row($"{(current ? "●" : "○")} {net[1]}   {net[2]}%", current ? null : () => desktop.Act("wifi", "connect", net[0]));
                }, () => Row($"Wi-Fi: {(wifiOn ? "on" : "off")}", () => desktop.Act("wifi", "enable", wifiOn ? "0" : "1")), 1);
                break;
            case Page.Bluetooth:
                if (bluetooth == null)
                {
                    Go(Page.Main);
                    break;
                }
                bool btOn = bluetooth[0][0] == "1";
                // Paired devices; a filled dot marks the connected ones, and trigger connects or disconnects.
                List("Bluetooth", bluetooth.Length - 1, i =>
                {
                    var d = bluetooth[i + 1];
                    bool connected = d[1] == "1";
                    Row($"{(connected ? "●" : "○")} {d[2]}", () => desktop.Act("bluetooth", connected ? "disconnect" : "connect", d[0]));
                }, () => Row($"Bluetooth: {(btOn ? "on" : "off")}", () => desktop.Act("bluetooth", "power", btOn ? "0" : "1")), 1);
                break;
            case Page.Sound:
                Row("‹ Sound", () => Go(Page.Main));
                if (sound != null)
                {
                    int host = int.Parse(sound[0][0]);
                    Row($"Volume: {(volume >= 0 ? (int)volume : host)}%   ‹ stick ›", null, () => ChangeVolume(host));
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
            case Page.Notifications:
                if (notifications == null)
                {
                    Go(Page.Main);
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
                    Go(Page.Main);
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
                });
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
    string[][] Module(string name)
    {
        if (!desktop.Status.TryGetValue(name, out var state) || state == "")
            return null;
        var lines = state.Split('\n');
        var fields = new string[lines.Length][];
        for (int i = 0; i < lines.Length; i++)
            fields[i] = lines[i].Split('\t');
        return fields;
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
