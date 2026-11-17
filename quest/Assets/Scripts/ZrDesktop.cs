using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// One panel per window the host shows; windows it only lists get none, but the hand menu offers them all. The host's window list arrives through the native plugin
/// (dev.zr.Windows); each window gets a clone of the template panel, which then streams it on its own connection.
/// The host also keeps where panels were left (PLACE / PLACED): poses go both ways in the panels' space (Space), which
/// stays put across runs while the world positions of the rig don't.
public class ZrDesktop : MonoBehaviour
{
    // Over USB through `adb reverse`; a `host` file in the app's files folder (dev.sh pushes it) names the host's
    // Wi-Fi address instead.
    public string host = "127.0.0.1";
    public int port = 7600;
    // Disabled at start and cloned per window; its pose is where the first window appears.
    public ZrStream template;
    // Further windows go left and right of the first, around the user, this far apart.
    public float spacingDegrees = 40f;

    AndroidJavaObject windows;
    OVRCameraRig rig;
    readonly Dictionary<int, ZrStream> panels = new Dictionary<int, ZrStream>();
    readonly Dictionary<int, int> slots = new Dictionary<int, int>(); // window id → slot

    public struct Window
    {
        public string App, Title;
        public bool Shown;
        // The user lets AI see this window (proto/wire.md, AI); the host keeps it, off until turned on here.
        public bool Ai;
    }

    /// Every window the host offers, by id: the hand menu's list.
    public readonly SortedDictionary<int, Window> Windows = new SortedDictionary<int, Window>();

    /// The launcher's apps from the host, by name: (desktop entry id, name).
    public readonly List<(string Id, string Name)> Apps = new List<(string, string)>();

    /// Status modules by name (battery, wifi, ...): their state as the host sent it (proto/wire.md, STATUS).
    public readonly Dictionary<string, string> Status = new Dictionary<string, string>();

    /// The desktop plays media (its sound is the laptop's): the media module's first player is Playing.
    public bool MediaPlaying
    {
        get
        {
            if (!Status.TryGetValue("media", out var media) || media == "")
                return false;
            var fields = media.Split('\n')[0].Split('\t');
            return fields.Length > 1 && fields[1] == "Playing";
        }
    }

    /// The panels shown, for what the pet keeps out of the way of (ZrPet).
    public IEnumerable<ZrStream> Panels => panels.Values;

    /// A window's panel, if it is shown.
    public ZrStream PanelOf(int id) => panels.TryGetValue(id, out var p) ? p : null;

    /// COMPANION from the host (proto/wire.md): each companion's saved state on each connection, then desktop events,
    /// as JSON.
    public event System.Action<string> Companion;

    /// Each companion's state as the host last sent it (by id: 1 the pet, 2 iris), for one whose environment loads
    /// after the connection began.
    public string CompanionState(int companion) => companionStates.TryGetValue(companion, out var s) ? s : null;
    readonly Dictionary<int, string> companionStates = new Dictionary<int, string>();

    /// VOICE from the host (proto/wire.md): a piece of iris's voice, its payload as sent (id, step, last, PCM).
    public event System.Action<byte[]> Voice;

    /// COMPANION_EVENT to the host: false while there's no connection (the pet keeps its state on the headset then).
    public bool SendCompanion(string json) => windows != null && windows.Call<bool>("companion", json);

    /// HEAR to the host: a piece of what the user says to iris (ZrListen); false without a connection.
    public bool SendHear(int utterance, bool last, byte[] pcm)
    {
        if (windows == null)
            return false;
        var b = new sbyte[pcm.Length];
        System.Buffer.BlockCopy(pcm, 0, b, 0, pcm.Length);
        return windows.Call<bool>("hear", utterance, last, b);
    }

    /// Whether the host is connected now (false off the headset).
    public bool Connected => windows != null && windows.Call<bool>("connected");

    /// Now in host time (proto/wire.md, Clock sync, on the window-list connection), 0 until synced or off the headset.
    public long HostNow() => windows != null ? windows.Call<long>("hostNow") : 0;

    Transform group;
    bool follow;

    /// The panels' space, which every pose the host hears or sends is in (the head, the panels, the fox and iris):
    /// the rig's tracking space as it was when the environment started (Anchor). By default it stays there in the
    /// world as the user glides, teleports or turns, so windows stay where they were put; with PanelsFollow it travels
    /// with the rig as tracking space does. Off the headset or without a rig, the world.
    public Transform Space
    {
        get
        {
            if (group == null && rig != null)
            {
                group = new GameObject("zr panels").transform;
                // Made under the rig first: it then lives in the rig's scene, which an environment change doesn't
                // unload, and starts where tracking space is.
                group.SetParent(rig.trackingSpace, false);
                if (template != null)
                    template.transform.SetParent(group, true);
                if (!follow)
                    group.SetParent(null, true);
            }
            return group;
        }
    }

    /// Whether the panels travel with the user (glide, teleport, snap turn) or stay put in the world, the default
    /// (the user's call, 2026-11-17: panels attached to the user was the only way before). Switching moves no panel.
    public bool PanelsFollow
    {
        get => follow;
        set
        {
            follow = value;
            if (Space != null)
                Space.SetParent(value ? rig.trackingSpace : null, true);
            Debug.Log($"zr: panels {(value ? "follow the user" : "stay in the world")}");
        }
    }

    /// Put the panels' space where tracking space is now, which brings every panel round the user as they were laid
    /// out: when an environment starts (ZrLocomotion), as each starts where the app did.
    public void Anchor()
    {
        if (Space == null)
            return;
        Space.SetPositionAndRotation(rig.trackingSpace.position, rig.trackingSpace.rotation);
    }

    /// Whether any panel is pointed at, held or being edited (ZrStream.InUse).
    public bool PanelInUse
    {
        get
        {
            foreach (var panel in panels.Values)
                if (panel.InUse)
                    return true;
            return false;
        }
    }

    /// Act on a status module (proto/wire.md, ACTION); the new state follows from the host.
    /// The link monitor's numbers (Stream.kt: Link.summary); null off the headset or without a pairing key.
    public string LinkSummary() => windows?.Call<string>("link");

    public void Act(string module, string action, string arg = "")
    {
        Sent(windows?.Call<bool>("action", module, action, arg), $"{module} {action} {arg}");
    }

    /// Ask the host to start an app; its window opens on a panel.
    public void Launch(string id)
    {
        Sent(windows?.Call<bool>("launch", id), $"launch {id}");
    }

    /// Ask the host to show a window on a panel, or take it off; the panel follows the host's answer.
    public void Show(int id, bool shown)
    {
        Sent(windows?.Call<bool>("show", id, shown), $"window {id}: {(shown ? "show" : "hide")}");
    }

    /// Let AI see a window, or stop it; the window's marker follows the host's answer.
    public void SetAi(int id, bool visible)
    {
        Sent(windows?.Call<bool>("ai", id, visible), $"window {id}: {(visible ? "visible to AI" : "hidden from AI")}");
    }

    /// The user's actions answer only when the host does, so one that couldn't be sent is said so, in yellow on the
    /// console, instead of seeming to be ignored.
    static void Sent(bool? sent, string what)
    {
        if (sent == true)
            Debug.Log($"zr: {what} asked");
        else
            Debug.LogWarning($"zr: {what} not sent: no connection to the host");
    }

    // How often the host hears where the head and the panels are (proto/wire.md, VIEW), for AI's questions about them.
    const float ViewSeconds = 1f;
    float viewSentAt;

    // The pairing key (proto/wire.md, Security), pushed over USB by `dev.sh pair`; nothing connects without it.
    string key;

    void Awake()
    {
        template.gameObject.SetActive(false);
        string dir = Application.persistentDataPath;
        key = Read(System.IO.Path.Combine(dir, "pair.key"));
        string configured = Read(System.IO.Path.Combine(dir, "host"));
        if (!string.IsNullOrEmpty(configured))
            host = configured;
        if (key == null)
            Debug.LogWarning($"zr: no pairing key in {dir} (run ./dev.sh pair on the host); not connecting");
        Debug.Log($"zr: host {host}:{port}");
    }

    static string Read(string path)
    {
        try
        {
            return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path).Trim() : null;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"zr: {path}: {e.Message}");
            return null;
        }
    }

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        // The Quest 2's highest rate that fits the environment budget (docs/QUEST-BUDGET.md); the default is 72.
        OVRPlugin.systemDisplayFrequency = 90f;
#if UNITY_ANDROID && !UNITY_EDITOR
        if (key == null)
            return;
        windows = new AndroidJavaObject("dev.zr.Windows", host, port, key);
        windows.Call("start");
#endif
    }

    void Update()
    {
        if (windows == null)
            return;
        string e;
        while ((e = windows.Call<string>("poll")) != null)
            Apply(e);
        sbyte[] v;
        while ((v = windows.Call<sbyte[]>("voice")) != null)
        {
            var b = new byte[v.Length];
            System.Buffer.BlockCopy(v, 0, b, 0, v.Length);
            Voice?.Invoke(b);
        }
        if (Time.time - viewSentAt >= ViewSeconds)
        {
            viewSentAt = Time.time;
            SendView();
        }
    }

    /// The head and every panel in the panels' space, the space the host keeps poses in.
    void SendView()
    {
        if (rig == null)
            return;
        Transform space = Space, eye = rig.centerEyeAnchor;
        Vector3 hp = space.InverseTransformPoint(eye.position);
        Quaternion hq = Quaternion.Inverse(space.rotation) * eye.rotation;
        var head = new[] { hp.x, hp.y, hp.z, hq.x, hq.y, hq.z, hq.w };
        var ids = new int[panels.Count];
        var poses = new float[panels.Count * 9];
        int i = 0;
        foreach (var (id, panel) in panels)
        {
            Vector3 p = space.InverseTransformPoint(panel.transform.position);
            Quaternion q = Quaternion.Inverse(space.rotation) * panel.transform.rotation;
            Vector3 size = panel.transform.localScale;
            ids[i] = id;
            new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w, size.x, size.y }.CopyTo(poses, i * 9);
            i++;
        }
        windows.Call<bool>("view", head, ids, poses);
    }

    void Apply(string e)
    {
        string[] f = e.Split('\t');
        switch (f[0])
        {
            case "place":
                Place(int.Parse(f[1]), f);
                break;
            case "reset":
                foreach (var id in new List<int>(panels.Keys))
                    Close(id);
                Windows.Clear();
                Status.Clear();
                break;
            case "open":
            case "list":
            {
                int id = int.Parse(f[1]);
                bool shown = f[0] == "open", ai = f[2] == "1";
                // A title may hold tabs; everything after the app_id is the title.
                string title = string.Join("\t", f, 4, f.Length - 4);
                Windows[id] = new Window { App = f[3], Title = title, Shown = shown, Ai = ai };
                if (shown)
                    Open(id, f[3], title, ai);
                else
                    // No longer shown (or never was): its stream ends on the host, and its panel goes.
                    Close(id);
                break;
            }
            case "status":
            {
                // The state keeps its own tabs and newlines.
                string[] g = e.Split(new[] { '\t' }, 3);
                Status[g[1]] = g.Length > 2 ? g[2] : "";
                break;
            }
            case "apps":
                Apps.Clear();
                break;
            case "app":
                // A name may hold tabs; everything after the id is the name.
                Apps.Add((f[1], string.Join("\t", f, 2, f.Length - 2)));
                break;
            case "close":
                Windows.Remove(int.Parse(f[1]));
                Close(int.Parse(f[1]));
                break;
            case "companion":
            {
                string json = e.Substring(f[0].Length + 1);
                if (json.Contains("\"type\":\"state\""))
                    companionStates[json.Contains("\"companion\":2") ? 2 : 1] = json;
                Companion?.Invoke(json);
                break;
            }
        }
    }

    void Open(int id, string app, string title, bool ai)
    {
        if (!panels.TryGetValue(id, out var panel))
        {
            int slot = Slots.Free(slots.Values);
            slots[id] = slot;
            panel = Instantiate(template, Space != null ? Space : template.transform.parent);
            panel.windowId = id;
            panel.host = host;
            panel.key = key;
            panel.Placed = Placed;
            // Swing the template's pose around a vertical axis through the user. Placed from where the user is now, as
            // the template is from where they started: a new window opens in front of them, even after a teleport.
            var swing = Quaternion.Euler(0, Slots.Yaw(slot, spacingDegrees), 0);
            Transform t = template.transform, user = rig != null ? rig.trackingSpace : null;
            Vector3 pivot = user != null ? user.position : Vector3.zero;
            Vector3 at = user != null ? user.TransformPoint(t.localPosition) : t.position;
            Quaternion facing = user != null ? user.rotation * t.localRotation : t.rotation;
            panel.transform.SetPositionAndRotation(pivot + swing * (at - pivot), swing * facing);
            panels[id] = panel;
            panel.gameObject.SetActive(true);
            Debug.Log($"zr: window {id} opened in slot {slot}");
        }
        panel.name = $"{id} {app}: {title}";
        panel.AiVisible = ai;
    }

    /// Where this window's panel goes: where it was left last time (the host sends it right after the window's
    /// WINDOW), or where AI moved it. Reported back as PLACED either way, so the host keeps it as a move of the user's.
    void Place(int id, string[] f)
    {
        if (!panels.TryGetValue(id, out var panel))
            return;
        float F(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
        var position = new Vector3(F(2), F(3), F(4));
        var rotation = new Quaternion(F(5), F(6), F(7), F(8));
        Transform space = Space;
        if (space != null)
            panel.transform.SetPositionAndRotation(space.TransformPoint(position), space.rotation * rotation);
        else
            panel.transform.SetPositionAndRotation(position, rotation);
        Placed(panel);
        Debug.Log($"zr: window {id} placed");
    }

    void Placed(ZrStream panel)
    {
        Transform space = Space;
        Vector3 p = space != null ? space.InverseTransformPoint(panel.transform.position) : panel.transform.position;
        Quaternion q = space != null ? Quaternion.Inverse(space.rotation) * panel.transform.rotation : panel.transform.rotation;
        windows?.Call<bool>("placed", panel.windowId, p.x, p.y, p.z, q.x, q.y, q.z, q.w);
    }

    void Close(int id)
    {
        if (!panels.TryGetValue(id, out var panel))
            return;
        Destroy(panel.gameObject);
        panels.Remove(id);
        slots.Remove(id);
        Debug.Log($"zr: window {id} closed");
    }

    void OnDestroy()
    {
        windows?.Call("stop");
        windows?.Dispose();
        // Gone, not just disposed: the fox and iris, destroyed after this as the app quits, save last through
        // SendCompanion, and a disposed object's call threw (ZrPet.OnDestroy, 2026-11-17).
        windows = null;
    }
}

/// Where new panels go: slot 0 in front, then alternating right and left. A closed window's slot is reused, and
/// the others keep theirs, so panels never jump when something closes.
public static class Slots
{
    public static int Free(IEnumerable<int> taken)
    {
        var used = new HashSet<int>(taken);
        int slot = 0;
        while (used.Contains(slot))
            slot++;
        return slot;
    }

    /// Positive yaw turns right (Unity's y axis points up, so rotation is clockwise seen from above).
    public static float Yaw(int slot, float spacing)
    {
        int step = (slot + 1) / 2;
        return (slot % 2 == 1 ? step : -step) * spacing;
    }
}
