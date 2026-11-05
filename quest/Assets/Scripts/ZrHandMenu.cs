using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// The hand menu above the left controller, opened and closed with a tap on the left menu button (with hands, the
/// left-palm pinch) and operated with the right ray and trigger, or the right hand's pinch ray and pinch (ZrInput).
/// The main page starts with a status line (clock, battery, Wi-Fi, volume) and has the debug console on or off; it
/// leads to:
/// - Windows: every window the host offers, those on panels marked (◆ those visible to AI); each leads to its page,
///   which shows it on a panel or takes it off, and lets AI see it or not (off until turned on here).
/// - Apps: the launcher; trigger starts the app, its window opens on a panel, and the menu closes.
/// - Wi-Fi, Bluetooth: on or off, and the saved networks in range or the paired devices to connect to.
/// - Sound: volume (right stick left and right on its row), mute, and the media player's controls.
/// - Notifications: the desktop's, newest first; trigger dismisses one, or all (ZrToast shows new ones briefly).
/// - Tray: the desktop's tray items; one leads to Open (the icon's click) and its menu, submenus indented.
/// - Environment: the world around the panels (ZrEnvironment), the one shown marked.
/// Long lists scroll with the right stick while the ray is on the menu. The host's status modules feed these
/// (proto/wire.md, STATUS); a page whose module is unavailable isn't offered.
///
/// A layer like the console (ZrLayerCanvas), but an underlay seen through a hole like the panels, so a hand in
/// front of it covers it; in front of the panels by composition depth, and behind the pointer, so the dot shows
/// where the ray is. While the ray is on the menu, panels behind it get no input ([Covers]).
public class ZrHandMenu : MonoBehaviour
{
    public const int CompositionDepth = ZrPointer.CompositionDepth + 1;
    /// Where the menu sits on the left controller, and its width and height in metres: the console goes above it.
    public static readonly Vector3 Position = new Vector3(0, 0.09f, 0.06f);
    public const float Size = 0.24f;
    const int TextureSize = 768;
    const int RowHeight = 48, Padding = 12, FontSize = 30;
    const int MaxRows = (TextureSize - 2 * Padding) / RowHeight;
    // Characters of "app — title" that fit on a row at FontSize.
    const int MaxLabel = 44;
    // List rows scrolled per second at full stick deflection.
    const float RowsPerSecond = 12f;
    // Volume change at full stick deflection, in percent per second, and the fastest the host is asked to follow.
    const float VolumePerSecond = 60f;
    const float VolumeSendSeconds = 0.1f;

    static ZrHandMenu instance;

    ZrLayerCanvas layer;
    ZrDesktop desktop;
    readonly List<Image> rowBackgrounds = new List<Image>();
    readonly List<Text> rowTexts = new List<Text>();
    // What each row does when picked, and every frame the ray is on it; both null for a header.
    readonly List<System.Action> actions = new List<System.Action>();
    readonly List<System.Action> hovers = new List<System.Action>();
    int hovered = -1;
    // The volume while the stick is changing it, ahead of the host's answer; -1 when not.
    float volume = -1;
    float volumeChangedAt, volumeSentAt;
    int volumeSent = -1;

    enum Page { Main, Windows, Window, Apps, Wifi, Bluetooth, Sound, Notifications, Tray, TrayItem, Environment, Link }
    Page page = Page.Main;
    string trayItem; // the tray item's key on the TrayItem page
    int window; // the window's id on the Window page
    float scroll; // first list row shown, in rows

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr hand menu").AddComponent<ZrHandMenu>();

    /// Whether the ray hits the open menu, which then takes it from any panel behind.
    public static bool Covers(Ray ray) => instance != null && ZrInput.HasRay && instance.Hit(ray, out _, out _);

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: hand menu has no OVRCameraRig to attach to");
            enabled = false;
            return;
        }
        desktop = FindFirstObjectByType<ZrDesktop>();

        layer = new ZrLayerCanvas("zr hand menu", 1, TextureSize, TextureSize, CompositionDepth, ZrTheme.Background, rig.leftControllerAnchor,
            ZrPanelTheme.Current.holeShader);
        // Tilted back toward the eyes, like a wrist display.
        layer.Quad.localPosition = Position;
        layer.Quad.localRotation = Quaternion.Euler(45, 0, 0);
        layer.Quad.localScale = new Vector3(Size, Size, 1);
        for (int i = 0; i < MaxRows; i++)
        {
            var row = layer.Add($"row {i}");
            row.anchorMin = row.anchorMax = new Vector2(0, 1);
            row.pivot = new Vector2(0, 1);
            row.anchoredPosition = new Vector2(Padding, -Padding - i * RowHeight);
            row.sizeDelta = new Vector2(TextureSize - 2 * Padding, RowHeight);
            var background = row.gameObject.AddComponent<Image>();
            var label = layer.Add("label", row);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(12, 0);
            label.offsetMax = new Vector2(-12, 0);
            var text = ZrLayerCanvas.Label(label, FontSize);
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            rowBackgrounds.Add(background);
            rowTexts.Add(text);
        }
    }

    void Update()
    {
        // With hands, Meta's left-palm pinch sends Start, as the menu button does on the controller.
        const OVRInput.Controller left = OVRInput.Controller.LTouch | OVRInput.Controller.LHand;
        // Holding the button with the stick sizes the console's text instead.
        if (OVRInput.GetUp(OVRInput.Button.Start, left) && !ZrConsole.SizedThisPress)
            Open(!layer.Visible);
        if (!layer.Visible)
            return;

        var ray = ZrInput.Ray;
        hovered = -1;
        bool on = Hit(ray, out Vector3 point, out int row);
        if (on)
        {
            // The ray on the menu leaves every panel, so the stick (or a hand's middle-pinch scroll, a row a
            // notch) isn't scrolling a window meanwhile.
            scroll -= ZrInput.Stick.y * RowsPerSecond * Time.deltaTime + ZrInput.Scroll / 120f;
        }
        Build();
        if (on)
        {
            ZrPointer.Show(point, layer.Quad.rotation, Vector3.Distance(ray.origin, point));
            if (row >= 0 && row < actions.Count && (actions[row] != null || hovers[row] != null))
                hovered = row;
        }
        if (hovered >= 0)
        {
            hovers[hovered]?.Invoke();
            if (actions[hovered] != null && ZrInput.Pressed)
                actions[hovered]();
        }
        // Here rather than while the stick moves, so the value it stops at is sent too.
        if (volume >= 0 && (int)volume != volumeSent && Time.time - volumeSentAt >= VolumeSendSeconds)
        {
            volumeSent = (int)volume;
            volumeSentAt = Time.time;
            desktop.Act("volume", "set", volumeSent.ToString());
        }
        // The host's volume again once the user has let go of it.
        if (volume >= 0 && Time.time - volumeChangedAt > 1)
            volume = -1;
        layer.Background = ZrTheme.Background;
        for (int i = 0; i < MaxRows; i++)
            rowBackgrounds[i].color = i == hovered ? ZrTheme.Hover : ZrTheme.Background;
    }

    /// Opening always starts on the main page.
    void Open(bool open)
    {
        layer.Visible = open;
        Go(Page.Main);
    }

    void Go(Page to)
    {
        page = to;
        scroll = 0;
    }

    /// The rows, from the current state: rebuilt every frame the menu is open, which is cheap at this size.
    void Build()
    {
        actions.Clear();
        hovers.Clear();
        int n = 0;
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
            if (n >= MaxRows)
                return;
            if (label.Length > MaxLabel)
                label = label.Substring(0, MaxLabel - 1) + "…";
            rowTexts[n].text = label;
            rowTexts[n].color = action != null || hover != null ? ZrTheme.Text : ZrTheme.Dim;
            actions.Add(action);
            hovers.Add(hover);
            n++;
        }
        // A list below a back row, from the scroll position, after `fixedRows` rows that don't scroll.
        void List(string title, int count, System.Action<int> row, System.Action fixedRows = null, int fixedCount = 0, Page back = Page.Main)
        {
            Row($"‹ {title}", () => Go(back));
            fixedRows?.Invoke();
            int visible = MaxRows - 1 - fixedCount;
            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, count - visible));
            int first = (int)scroll;
            int last = Mathf.Min(count, first + visible);
            if (count > visible)
                rowTexts[0].text = $"‹ {title}   {first + 1}–{last} of {count}";
            for (int i = first; i < last; i++)
                row(i);
        }

        if (desktop == null)
        {
            Row($"Console: {(ZrConsole.Shown ? "on" : "off")}", () => ZrConsole.Shown = !ZrConsole.Shown);
            Clear(n);
            return;
        }
        var battery = Module("battery");
        var wifi = Module("wifi");
        var bluetooth = Module("bluetooth");
        var sound = Module("volume");
        var media = Module("media");
        var notifications = Module("notifications");
        var tray = Module("tray");
        switch (page)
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
                Row($"Link: {ZrLink.Short(ZrLink.Current)}  ›", () => Go(Page.Link));
                if (ZrEnvironment.Instance != null)
                    Row($"Environment: {ZrEnvironment.Instance.Current}  ›", () => Go(Page.Environment));
                if (ZrTheme.DesktopTheme != null)
                    Row($"Theme: {(ZrTheme.Omarchy ? ZrTheme.DesktopTheme : "zr")}", () => ZrTheme.Omarchy = !ZrTheme.Omarchy);
                Row($"Console: {(ZrConsole.Shown ? "on" : "off")}", () => ZrConsole.Shown = !ZrConsole.Shown);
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
                });
                break;
            }
            case Page.Link:
            {
                // P7's link monitor (ZrLink): numbers over the last 3 s, then what to try if something is off.
                var l = ZrLink.Current;
                Row("‹ Link", () => Go(Page.Main));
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
                        Open(false);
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
        Clear(n);
    }

    void Clear(int from)
    {
        for (int i = from; i < MaxRows; i++)
            rowTexts[i].text = "";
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

    /// While the ray is on the volume row: the right stick's left and right change the volume, shown at once; Update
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

    /// Where the ray meets the open menu, and the row there (rows count from the top, past the padding).
    bool Hit(Ray ray, out Vector3 point, out int row)
    {
        point = default;
        row = -1;
        if (layer == null || !layer.Visible)
            return false;
        Transform q = layer.Quad;
        if (!new Plane(q.forward, q.position).Raycast(ray, out float distance))
            return false;
        point = ray.GetPoint(distance);
        // Local coordinates divide out the quad's scale, so it spans -0.5..0.5 either way.
        Vector3 p = q.InverseTransformPoint(point);
        if (Mathf.Abs(p.x) > 0.5f || Mathf.Abs(p.y) > 0.5f)
            return false;
        float y = (0.5f - p.y) * TextureSize - Padding;
        row = y >= 0 ? (int)(y / RowHeight) : -1;
        return true;
    }
}
