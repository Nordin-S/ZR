using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using Zr.Keyboard;

/// The grouped-letter VR keyboard (docs/keyboard-feature/, fitted to zr in ARCHITECTURE.md, VR keyboard): 8 letter
/// pads, function keys and a suggestion bar in front of the user, typed on with both controllers' tips and
/// triggers. Words are predicted here (Zr.Keyboard, tested without Unity) and committed ones go to the window the
/// ray last pointed at (ZrStream.Target) as TEXT and KEY. Left Y opens and closes it; holding Y re-places it.
/// Holding Edit enters Edit mode: grip drags elements, and a panel of sliders tunes the layout (Zr.Keyboard.Layout).
public class ZrKeyboard : MonoBehaviour
{
    const string Pack = "Keyboard/en-v1/";
    // Spec, Interaction.
    const float TipOffset = 0.06f, Hysteresis = 0.015f, CloserBy = 0.02f;
    const float PressAt = 0.7f, RearmBelow = 0.3f, DebounceSeconds = 0.08f;
    const float FlashSeconds = 0.12f, HoldYSeconds = 0.6f, HoldEditSeconds = 0.6f;
    const float RepeatAfter = 0.4f, RepeatEvery = 0.08f, WordsAfter = 1.2f;
    // Keys and suggestion slots are boxes; a tip counts within this of one, and this deep in front or behind.
    const float BoxMargin = 0.01f, BoxDepth = 0.05f;
    // A cluster's ring handle: this far outside its pads, caught within RingReach of its line.
    const float RingMargin = 0.035f, RingReach = 0.015f, RingCorner = 0.04f;
    // Spec, Edit mode: the panel's centre is this far left of the left function column.
    const float PanelLeft = 0.25f, PanelWidth = 0.32f, PanelHeight = 0.6f;
    // The palette that fills one of the user's keys, in the panel's place: 8 tiles a row.
    const int TileColumns = 8;
    const float TilePitch = 0.038f, TileSize = 0.034f;
    // The labels' canvas: metres per canvas unit. Fonts rasterise at their size in units, so this keeps glyphs
    // ~70 px tall for the 2.5 cm cap height.
    const float CanvasScale = 0.0005f;
    // Legacy fonts' cap height is about 0.7 of the font size.
    const float CapHeight = 0.025f / 0.7f / CanvasScale;
    const string LayoutReset = "Keyboard layout was reset to defaults.";
    // Spec, Popup picker: small keys in an arc 5 cm above what opened them, 4 cm apart, gone after 3 s idle. Up
    // to 8, not the spec's 6: its own Punct list has 8 marks.
    const int PopMax = 8;
    const float PopPitch = 0.04f, PopSize = 0.035f, PopAbove = 0.05f, PopSeconds = 3, PopZ = -0.01f;

    static readonly Color LeftTint = new Color(0.12f, 0.42f, 0.95f), RightTint = new Color(1f, 0.45f, 0.12f);
    static readonly Color Neutral = new Color(0.55f, 0.62f, 0.7f), Accent = new Color(1f, 0.97f, 0.85f);
    static readonly Color Warning = new Color(1f, 0.7f, 0.2f), Blocked = new Color(1f, 0.22f, 0.18f);
    static readonly Color PanelTint = new Color(0.08f, 0.1f, 0.14f);
    // The user's own keys, apart from the spec's.
    static readonly Color OwnTint = new Color(0.62f, 0.42f, 0.98f);

    static ZrKeyboard instance;

    /// The keyboard is open and a controller's tip is on one of its elements: that controller's trigger is the
    /// keyboard's this frame, not the panel's behind it.
    public static bool TakesRight => instance != null && instance.open && instance.captured[1] != null;

    /// Open: its X picks a suggestion, so X doesn't talk to iris (ZrListen).
    public static bool Open => instance != null && instance.open;

    /// A word is composing, or the layout is being edited: the sticks, A/X and stick clicks belong to the keyboard,
    /// so panels and locomotion leave them alone.
    public static bool TakesControls => instance != null && instance.open && instance.composer != null
        && (instance.composer.Composing || instance.editing);

    enum Kind { Pad, Key, Slot, Ring, Handle, Plate, Deco, Button, Track, Pop }

    class Element
    {
        public string Id;
        public Kind Kind;
        public string Owner; // the layout element it moves with (slots: the suggestion bar)
        public int Side;
        public Vector2 Center, Size;
        public bool Disc;
        public float Radius; // pads: capture radius
        public Action Press;
        public bool Repeats; // Backspace
        public bool Hold; // Edit: fires only after HoldEditSeconds
        public bool Edit; // shown only in Edit mode
        public bool Panel; // one of the Edit panel's controls, hidden while it asks something
        public int Dialog = -1; // one of the question's answers
        public int Slider = -1; // a panel track: index into Layout.Sliders
        public Func<bool> Lit;
        public Color Tint;
        public Transform Visual;
        public Material Material;
        public Text Label, Small;
        public float FlashUntil;
        public bool Inert; // shown, but nothing to do (yet, or now)
        public bool Hidden;
        public bool Own; // one of the user's keys
        public bool InPalette; // shown only while a key's palette is open
        public Action EditPress; // what the trigger does in Edit mode instead (the user's keys open their palette)

        public bool Catchable => !Hidden && Kind != Kind.Plate && Kind != Kind.Deco;

        /// How far the tip is beyond the element's capture range (negative: inside), in metres.
        public float Beyond(Vector3 p)
        {
            Vector2 d = new Vector2(p.x, p.y) - Center;
            if (Disc)
                return new Vector3(d.x, d.y, p.z).magnitude - Radius;
            Vector2 q = new Vector2(Mathf.Abs(d.x), Mathf.Abs(d.y)) - Size / 2;
            if (Kind == Kind.Ring)
            {
                // Its line only: the pads inside are their own.
                Vector2 qr = q + Vector2.one * RingCorner;
                float sdf = new Vector2(Mathf.Max(qr.x, 0), Mathf.Max(qr.y, 0)).magnitude + Mathf.Min(Mathf.Max(qr.x, qr.y), 0) - RingCorner;
                return Mathf.Max(Mathf.Abs(sdf) - RingReach, Mathf.Abs(p.z) - BoxDepth);
            }
            float flat = new Vector2(Mathf.Max(q.x, 0), Mathf.Max(q.y, 0)).magnitude;
            return Mathf.Max(flat - BoxMargin, Mathf.Abs(p.z) - BoxDepth);
        }

        /// What capture ranks by: the distance to the centre, or for a ring, to its line.
        public float Distance(Vector3 p) => Kind == Kind.Ring ? Beyond(p) + RingReach
            : new Vector3(p.x - Center.x, p.y - Center.y, p.z).magnitude;
    }

    OVRCameraRig rig;
    ZrDesktop desktop;
    Transform visuals;
    Canvas canvas;
    Shader shape;
    Mesh quad;
    Font font;
    readonly List<Element> elements = new List<Element>();
    readonly List<Element> slots = new List<Element>();
    readonly Dictionary<string, Element> byId = new Dictionary<string, Element>();
    readonly Dictionary<string, Element[]> locks = new Dictionary<string, Element[]>();
    readonly Element[] tracks = new Element[Layout.Sliders.Length], knobs = new Element[Layout.Sliders.Length];
    readonly Text[] names = new Text[Layout.Sliders.Length], values = new Text[Layout.Sliders.Length];
    readonly List<Element> answers = new List<Element>();
    // The keyboard's own labels at 100% letter size; the panel's stay as they are, to stay readable.
    readonly List<(Text Text, float Size)> letters = new List<(Text, float)>();
    float letterScale = -1;
    Text previewLine, hintLine, panelTitle, question;
    Element grid, panel, handle;
    // The popup: drawn over everything else, its labels over its keys.
    Canvas popCanvas;
    Element popPlate;
    readonly List<Element> pops = new List<Element>();
    int popCount;
    float popUntil;
    bool PopOpen => popCount > 0;
    bool symbols, shownSymbols;
    readonly List<Element> ownKeys = new List<Element>(), tiles = new List<Element>();
    string paletteKey; // the key whose palette is open
    Text paletteLine;
    readonly Element[] rings = new Element[2];

    Layout layout;
    string profilePath;
    // Learned words (spec: Persistence rules): written at most every WordsEvery seconds and on close.
    const float WordsEvery = 10;
    string wordsPath, lexiconText, blocklistText;
    int wordsSaved;
    float wordsSavedAt = float.NegativeInfinity;
    bool forgetting; // a rebuild without learned words is under way: nothing is saved until it's in
    string notice;
    float noticeUntil;
    Task<Predictor> loading;
    Composer composer;
    LanguagePack pack;

    bool open;
    readonly Element[] captured = new Element[2];
    readonly bool[] armed = { true, true }, gripArmed = { true, true };
    readonly float[] lastPress = { -1, -1 };
    readonly float[] heldSince = new float[2];
    readonly float[] nextRepeat = new float[2];
    readonly Element[] repeating = new Element[2]; // Backspace, while its trigger stays down
    readonly Element[] holding = new Element[2]; // Edit, until its hold is long enough
    OVRInput.Controller pressing; // the controller whose press is being handled
    readonly bool[] stickArmed = { true, true };
    float yDownAt;
    bool yHoldDone;
    ZrStream target;
    readonly List<double> pressMs = new List<double>();
    // Where the head was when the keyboard was placed: distance, height and tilt are measured from it.
    Vector3 headAt, headForward = Vector3.forward;

    // Edit mode.
    bool editing, testTyping, asking;
    int answerCount;
    Layout.State entry;
    float panelX;
    int dragHand = -1, slideHand = -1, slider;
    bool movingKeyboard;
    Vector3 dragFrom; // the tip where the drag began: keyboard-local, or world for the handle
    Vector3 keyboardFrom;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr keyboard").AddComponent<ZrKeyboard>();

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        shape = Resources.Load<Shader>("Keyboard/ZrKeyShape");
        if (rig == null || shape == null)
        {
            Debug.LogWarning("zr: keyboard off: " + (rig == null ? "no camera rig" : "no key shader"));
            enabled = false;
            return;
        }
        // In tracking space, so moving through an environment brings it along; still fixed while the head turns.
        transform.SetParent(rig.trackingSpace, false);
        quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        try
        {
            pack = LanguagePack.Parse(Resources.Load<TextAsset>(Pack + "pack").text);
            layout = new Layout(pack, Resources.Load<TextAsset>(Pack + "layout_defaults").text);
        }
        catch (Exception e)
        {
            // A broken pack is refused with what is wrong with it (spec: Robustness); the rest of zr goes on.
            Debug.LogError($"zr: keyboard off: {e.Message}");
            enabled = false;
            return;
        }
        LoadProfile();
        // Resources only load on Unity's thread; curating 30k words and building the trie don't need it.
        lexiconText = Resources.Load<TextAsset>(Pack + Path.GetFileNameWithoutExtension(pack.LexiconFile)).text;
        blocklistText = Resources.Load<TextAsset>(Pack + Path.GetFileNameWithoutExtension(pack.BlocklistFile)).text;
        wordsPath = Path.Combine(Application.persistentDataPath, "keyboard", "words.json");
        StartLoading(true);

        Build();
        Relayout();
        visuals.gameObject.SetActive(false);
    }

    void StartLoading(bool learned)
    {
        var loaded = pack;
        string lexicon = lexiconText, blocklist = blocklistText, path = wordsPath;
        loading = Task.Run(() =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var p = new Predictor(loaded, loaded.Curate(lexicon, blocklist));
            Debug.Log($"zr: keyboard lexicon: {p.WordCount} words, trie in {watch.Elapsed.TotalMilliseconds:F0} ms");
            if (learned && File.Exists(path))
            {
                // Counts only: the words are a record of what the user typed.
                try { Debug.Log($"zr: keyboard: {p.LoadLearned(File.ReadAllText(path))} learned words"); }
                catch (Exception e)
                {
                    // Kept aside rather than overwritten by the next save, in case it can be recovered.
                    Debug.LogWarning($"zr: keyboard learned words unreadable ({e.GetType().Name}); kept as words.json.bad");
                    try { File.Copy(path, path + ".bad", true); } catch (Exception) { }
                }
            }
            return p;
        });
    }

    // The file is written off Unity's thread so a save mid-typing costs no frame, except when pausing, when
    // the app may be suspended before a task gets to run.
    static readonly object wordsLock = new object();

    void SaveWords(bool now = false, bool wait = false)
    {
        if (composer == null || forgetting || composer.Predictor.Revision == wordsSaved)
            return;
        if (!now && Time.time - wordsSavedAt < WordsEvery)
            return;
        wordsSaved = composer.Predictor.Revision;
        wordsSavedAt = Time.time;
        string json = composer.Predictor.LearnedJson(), path = wordsPath;
        void Write()
        {
            lock (wordsLock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    // Whole or not at all: a crash mid-write leaves the last file.
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, json);
                    if (File.Exists(path))
                        File.Replace(tmp, path, null);
                    else
                        File.Move(tmp, path);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"zr: keyboard learned words not saved: {e.Message}");
                }
            }
        }
        if (wait)
            Write();
        else
            Task.Run(Write);
    }

    // Spec: "Clear learned words", apart from layout Reset. The trie is rebuilt without them, off Unity's thread.
    void ForgetWords()
    {
        forgetting = true;
        try { lock (wordsLock) File.Delete(wordsPath); }
        catch (Exception e) { Debug.LogWarning($"zr: keyboard learned words not deleted: {e.Message}"); }
        StartLoading(false);
        Notice("Learned words forgotten");
    }

    void OnApplicationPause(bool paused)
    {
        if (paused)
            SaveWords(true, true);
    }

    void OnApplicationQuit() => SaveWords(true, true);

    // The user's layout profile (spec: Data model), written only by Edit mode's Save.
    void LoadProfile()
    {
        profilePath = Path.Combine(Application.persistentDataPath, "keyboard", "layout.json");
        if (!File.Exists(profilePath))
            return;
        string text = null;
        try { text = File.ReadAllText(profilePath); }
        catch (Exception e) { Debug.LogWarning($"zr: keyboard layout unreadable: {e.Message}"); }
        if (text != null && layout.Load(text))
            return;
        // Shown once, at the next open; the bad file stays until a Save replaces it.
        Debug.LogWarning($"zr: keyboard: {profilePath} refused; using the default layout");
        notice = LayoutReset;
    }

    void SaveProfile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath));
            File.WriteAllText(profilePath, layout.ToJson());
            Debug.Log("zr: keyboard layout saved");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"zr: keyboard layout not saved: {e.Message}");
            Notice("Layout not saved: " + e.Message);
        }
    }

    void Notice(string text)
    {
        notice = text;
        noticeUntil = Time.time + 5;
    }

    void Build()
    {
        visuals = new GameObject("visuals").transform;
        visuals.SetParent(transform, false);
        var canvasObject = new GameObject("labels", typeof(RectTransform));
        canvasObject.transform.SetParent(visuals, false);
        canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        // Drawn after the key shapes at the same depth, so labels are never sorted behind their pad.
        canvas.sortingOrder = 1;
        canvasObject.transform.localScale = Vector3.one * CanvasScale;
        var popObject = new GameObject("popup labels", typeof(RectTransform));
        popObject.transform.SetParent(visuals, false);
        popCanvas = popObject.AddComponent<Canvas>();
        popCanvas.renderMode = RenderMode.WorldSpace;
        popCanvas.sortingOrder = 3;
        popObject.transform.localScale = Vector3.one * CanvasScale;

        grid = Add(new Element { Id = "grid", Kind = Kind.Plate, Edit = true, Tint = Neutral }, null, 0);

        foreach (var p in pack.Pads)
        {
            string id = p.Id;
            var e = Add(new Element
            {
                Id = id,
                Kind = Kind.Pad,
                Owner = id,
                Side = p.Hand == "left" ? -1 : 1,
                Disc = true,
                Tint = p.Hand == "left" ? LeftTint : RightTint,
            }, p.Letters.ToUpperInvariant(), CapHeight);
            e.Press = () => PadPressed(e, p);
            // Pad IDs are for Edit mode only (spec: Letter groups); letters are locked there, shown by a lock.
            e.Small = Label(id + " id", Vector2.zero, new Vector2(0.05f, 0.02f), CapHeight * 0.4f);
            e.Small.text = id;
            locks[id] = new[]
            {
                Add(new Element { Id = id + " lock", Kind = Kind.Deco, Edit = true, Size = new Vector2(0.012f, 0.009f), Tint = Color.white }, null, 0),
                Add(new Element { Id = id + " shackle", Kind = Kind.Deco, Edit = true, Disc = true, Size = new Vector2(0.009f, 0.009f), Tint = Color.white }, null, 0),
            };
        }

        foreach (var e in elements)
            if (e.Kind == Kind.Pad)
                letters.Add((e.Small, e.Small.fontSize));

        Key("esc", "Esc", -1, () =>
        {
            if (PopOpen) ClosePopup();
            else if (editing) EditEscape();
            else composer.Escape();
        });
        Key("caps", "Caps", -1, () => composer.CapsTap(Time.timeAsDouble)).Lit = () => composer.CapsState != Composer.Caps.Off;
        // Symbols and Spell are two ways of using the pads, so one turns the other off.
        Key("sym", "Sym", -1, () =>
        {
            if (composer.Spelling)
                composer.SpellToggle();
            symbols = !symbols;
        }).Lit = () => symbols;
        Key("spell", "Spell", -1, () =>
        {
            symbols = false;
            composer.SpellToggle();
        }).Lit = () => composer.Spelling;
        Key("edit", "Edit", -1, EnterEdit).Hold = true;
        Key("backspace", "Bksp", 1, () => composer.Backspace()).Repeats = true;
        Key("punct", "Punct", 1, () =>
        {
            composer.CommitWord();
            OpenPopup(byId["punct"], Chars(pack.Punctuation), i => composer.Punctuation(pack.Punctuation[i]));
        });
        Key("space", "Space", 1, () => composer.Space());
        Key("enter", "Enter", 1, () => composer.Enter());
        for (int i = 1; i <= Layout.MaxCustom; i++)
        {
            string id = "key" + i;
            var k = Key(id, "", 0, null);
            k.Own = true;
            k.Inert = false;
            k.Hidden = true;
            k.Tint = OwnTint;
            k.Press = () => UseOwn(k);
            k.EditPress = () => OpenPalette(id);
            ownKeys.Add(k);
        }

        for (int i = 0; i < Predictor.Slots; i++)
        {
            int slot = i;
            var s = Add(new Element
            {
                Id = $"slot{i}",
                Kind = Kind.Slot,
                Owner = Layout.Bar,
                Size = new Vector2((float)Layout.SlotWidth, (float)Layout.SlotHeight),
                Tint = Neutral,
                Press = () => Committed(composer.Pick(slot)),
                Lit = () => slot == composer.Highlight && composer.Composing,
            }, "", CapHeight * 0.6f);
            slots.Add(s);
        }
        previewLine = Line("preview", CapHeight * 0.75f);
        hintLine = Line("hint", CapHeight * 0.5f);
        foreach (var e in elements)
            if (e.Label != null)
                letters.Add((e.Label, e.Label.fontSize));
        letters.Add((previewLine, previewLine.fontSize));
        letters.Add((hintLine, hintLine.fontSize));

        for (int h = 0; h < 2; h++)
            rings[h] = Add(new Element { Id = h == 0 ? "ringL" : "ringR", Kind = Kind.Ring, Side = h == 0 ? -1 : 1, Edit = true, Tint = h == 0 ? LeftTint : RightTint }, null, 0);
        handle = Add(new Element { Id = "handle", Kind = Kind.Handle, Edit = true, Size = new Vector2(0.24f, 0.03f), Tint = Neutral }, "move", CapHeight * 0.4f);

        popPlate = Add(new Element { Id = "popup", Kind = Kind.Deco, Tint = PanelTint, Hidden = true }, null, 0);
        for (int i = 0; i < PopMax; i++)
        {
            var pop = Add(new Element { Id = $"pop{i}", Kind = Kind.Pop, Size = Vector2.one * PopSize, Tint = Neutral, Hidden = true }, "", CapHeight * 0.55f);
            pops.Add(pop);
            letters.Add((pop.Label, pop.Label.fontSize));
        }

        BuildPanel();
    }

    // Spec: a pad types its group, gives its symbols in the symbol layer (one directly, more by popup), or in
    // Spell mode offers its letters.
    void PadPressed(Element e, LanguagePack.Pad p)
    {
        if (symbols)
        {
            if (!pack.SymbolLayer.TryGetValue(p.Id, out var set) || set.Length == 0)
                return;
            if (set.Length == 1)
                composer.Symbol(set);
            else
                OpenPopup(e, Chars(set), i => composer.Symbol(set[i].ToString()));
        }
        else if (composer.Spelling)
            OpenPopup(e, Chars(p.Letters.ToUpperInvariant()), i => composer.SpellLetter(p.Letters[i]));
        else
            Typed(() => composer.Pad(p.Id));
    }

    static List<string> Chars(string s)
    {
        var l = new List<string>(s.Length);
        foreach (char c in s)
            l.Add(c.ToString());
        return l;
    }

    // One of the user's keys: a single symbol or command goes at once, more open the popup.
    void UseOwn(Element k)
    {
        if (!layout.IsLive(k.Owner))
            return;
        var tokens = new List<string>(layout.Tokens(k.Owner));
        if (tokens.Count == 1)
            Use(tokens[0]);
        else if (tokens.Count > 1)
            OpenPopup(k, tokens.ConvertAll(Palette.Label), i => Use(tokens[i]));
    }

    void Use(string token)
    {
        if (Palette.IsCommand(token))
            composer.Command(token);
        else
            composer.Symbol(token);
    }

    static string OwnLabel(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
            return "+";
        var parts = new List<string>();
        for (int i = 0; i < tokens.Count && i < 4; i++)
            parts.Add(Palette.Label(tokens[i]));
        return string.Join(" ", parts) + (tokens.Count > 4 ? " …" : "");
    }

    void OpenPopup(Element at, IList<string> items, Action<int> pick)
    {
        popCount = Mathf.Min(items.Count, PopMax);
        float mid = (popCount - 1) / 2f;
        Vector2 o = at.Center + new Vector2(0, at.Size.y / 2 + PopAbove);
        for (int i = 0; i < pops.Count; i++)
        {
            var e = pops[i];
            e.Hidden = i >= popCount;
            if (e.Hidden)
                continue;
            int index = i;
            // The ends dip a centimetre, an arc rather than a shelf.
            float k = mid > 0 ? (i - mid) / mid : 0;
            e.Center = o + new Vector2((i - mid) * PopPitch, -0.01f * k * k);
            e.Label.text = items[i];
            e.Press = () =>
            {
                ClosePopup();
                pick(index);
            };
            e.Visual.localScale = new Vector3(PopSize, PopSize, 1);
            Shape(e);
        }
        popPlate.Center = o + new Vector2(0, -0.005f);
        popPlate.Size = new Vector2(popCount * PopPitch + 0.01f, PopSize + 0.03f);
        popPlate.Hidden = false;
        Shape(popPlate);
        popUntil = Time.time + PopSeconds;
    }

    void ClosePopup()
    {
        popCount = 0;
        foreach (var e in pops)
            e.Hidden = true;
        popPlate.Hidden = true;
    }

    Element Key(string id, string label, int side, Action press) => Add(new Element
    {
        Id = id,
        Kind = Kind.Key,
        Owner = id,
        Side = side,
        Size = new Vector2((float)Layout.KeyWidth, (float)Layout.KeyHeight),
        Tint = Neutral,
        Press = press,
        Inert = press == null,
    }, label, CapHeight * 0.45f);

    // Spec, Edit mode: the panel of sliders, toggles and buttons. Placed when Edit mode opens.
    void BuildPanel()
    {
        panel = Add(new Element { Id = "panel", Kind = Kind.Plate, Edit = true, Size = new Vector2(PanelWidth, PanelHeight), Tint = PanelTint }, null, 0);
        panelTitle = Label("panel title", Vector2.zero, new Vector2(PanelWidth, 0.03f), CapHeight * 0.45f);
        panelTitle.text = "Edit layout: grip moves, trigger sets";
        for (int i = 0; i < Layout.Sliders.Length; i++)
        {
            var s = Layout.Sliders[i];
            names[i] = Label(s.Name, Vector2.zero, new Vector2(0.15f, 0.03f), CapHeight * 0.36f);
            names[i].text = s.Label;
            names[i].alignment = TextAnchor.MiddleLeft;
            tracks[i] = Add(new Element { Id = "track " + s.Name, Kind = Kind.Track, Edit = true, Panel = true, Slider = i, Size = new Vector2(0.1f, 0.022f), Tint = Neutral }, null, 0);
            knobs[i] = Add(new Element { Id = "knob " + s.Name, Kind = Kind.Deco, Edit = true, Panel = true, Disc = true, Size = new Vector2(0.018f, 0.018f), Tint = Accent }, null, 0);
            values[i] = Label("value " + s.Name, Vector2.zero, new Vector2(0.05f, 0.03f), CapHeight * 0.36f);
        }
        Button("mirror", "Mirror", () => layout.Step(() => layout.Mirror = !layout.Mirror)).Lit = () => layout.Mirror;
        Button("snap", "Snap", () => layout.Step(() => layout.Snap = !layout.Snap)).Lit = () => layout.Snap;
        Button("vertical", "Vertical words", () =>
        {
            bool ok = true;
            layout.Step(() => ok = layout.SetVertical(!layout.Vertical));
            if (!ok)
                Notice("No room for a column here: move the bar first");
        }).Lit = () => layout.Vertical;
        Button("test", "Test typing", () => { testTyping = !testTyping; composer.Discard(); ClosePopup(); }).Lit = () => testTyping;
        Button("clear", "Clear moves", () => layout.Step(layout.ClearOffsets));
        Button("undo", "Undo", layout.Undo);
        Button("redo", "Redo", layout.Redo);
        Button("reset", "Reset", () => Ask("Reset layout to the recommended defaults?",
            ("Reset", () => layout.Step(layout.Reset)), ("Keep", null)));
        Button("cancel", "Cancel", CancelEdit);
        Button("save", "Save", SaveEdit);
        Button("add", "Add key", AddOwnKey);
        Button("forget", "Forget words", () => Ask("Forget the words the keyboard learned? The layout stays.",
            ("Forget", ForgetWords), ("Keep", null)));

        paletteLine = Label("palette line", Vector2.zero, new Vector2(PanelWidth - 0.02f, 0.03f), CapHeight * 0.4f);
        foreach (var t in Palette.Tokens())
        {
            string token = t;
            var tile = Add(new Element { Id = "tile " + token, Kind = Kind.Button, Edit = true, InPalette = true, Size = Vector2.one * TileSize, Tint = Neutral, Press = () => ToggleToken(token) },
                Palette.Label(token), CapHeight * 0.4f);
            tile.Lit = () => paletteKey != null && layout.IsLive(paletteKey) && Contains(layout.Tokens(paletteKey), token);
            tiles.Add(tile);
        }
        Add(new Element { Id = "delete key", Kind = Kind.Button, Edit = true, InPalette = true, Size = new Vector2(0.1f, 0.03f), Tint = Neutral, Press = DeleteOwnKey }, "Delete key", CapHeight * 0.34f);
        Add(new Element { Id = "done", Kind = Kind.Button, Edit = true, InPalette = true, Size = new Vector2(0.1f, 0.03f), Tint = Neutral, Press = ClosePalette }, "Done", CapHeight * 0.34f);

        question = Label("question", Vector2.zero, new Vector2(PanelWidth - 0.02f, 0.06f), CapHeight * 0.45f);
        for (int i = 0; i < 3; i++)
            answers.Add(Add(new Element { Id = $"answer{i}", Kind = Kind.Button, Edit = true, Dialog = i, Size = new Vector2(0.09f, 0.035f), Tint = Neutral }, "", CapHeight * 0.4f));
    }

    Element Button(string id, string label, Action press) => Add(new Element
    {
        Id = id,
        Kind = Kind.Button,
        Edit = true,
        Panel = true,
        Tint = Neutral,
        Press = press,
    }, label, CapHeight * 0.34f);

    Element Add(Element e, string label, float fontSize)
    {
        var go = new GameObject(e.Id);
        go.transform.SetParent(visuals, false);
        go.AddComponent<MeshFilter>().sharedMesh = quad;
        var r = go.AddComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        e.Material = new Material(shape);
        // Plates under everything, decorations over their element: one plane, so ordered by queue.
        e.Material.renderQueue = e.Kind == Kind.Plate ? 2990 : e.Kind == Kind.Deco ? 3001 : 3000;
        // Over the keyboard's labels (canvas order 1), under its own (3).
        bool pop = e.Kind == Kind.Pop || e.Id == "popup";
        if (pop)
        {
            r.sortingOrder = 2;
            e.Material.renderQueue = e.Kind == Kind.Pop ? 3002 : 3001;
        }
        if (e.Id == "grid")
            e.Material.SetFloat("_Grid", (float)Layout.Grid);
        r.sharedMaterial = e.Material;
        e.Visual = go.transform;
        if (label != null)
        {
            e.Label = Label(e.Id, e.Center, e.Size, fontSize, pop ? popCanvas : canvas);
            e.Label.text = label;
            // The spec's cap height, smaller only where a label is wider than its pad (CFLUX, BEGJQ).
            e.Label.resizeTextForBestFit = true;
            e.Label.resizeTextMaxSize = Mathf.RoundToInt(fontSize);
            e.Label.resizeTextMinSize = Mathf.RoundToInt(fontSize * 0.5f);
        }
        elements.Add(e);
        byId[e.Id] = e;
        return e;
    }

    Text Line(string name, float fontSize)
    {
        var t = Label(name, Vector2.zero, new Vector2(0.64f, 0.06f), fontSize);
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        return t;
    }

    Text Label(string name, Vector2 center, Vector2 size, float fontSize, Canvas on = null)
    {
        var go = new GameObject(name, typeof(RectTransform));
        ((RectTransform)go.transform).SetParent((on ?? canvas).transform, false);
        var t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = Mathf.RoundToInt(fontSize);
        t.alignment = TextAnchor.MiddleCenter;
        t.color = Color.white;
        t.raycastTarget = false;
        Put(t, center, size * 1.4f);
        return t;
    }

    static void Put(Text t, Vector2 center, Vector2 size, float z = 0)
    {
        var rect = (RectTransform)t.transform;
        // A hair in front of the shapes (toward the user is -z).
        rect.localPosition = new Vector3(center.x, center.y, z - 0.002f) / CanvasScale;
        rect.sizeDelta = size / CanvasScale;
    }

    static Vector2 V(Layout.V v) => new Vector2((float)v.X, (float)v.Y);

    // Everything where the layout says, after any change to it.
    void Relayout()
    {
        float scale = (float)layout.Param("labelScale");
        if (scale != letterScale)
        {
            letterScale = scale;
            foreach (var (t, size) in letters)
            {
                t.fontSize = Mathf.RoundToInt(size * scale);
                // Best fit still shrinks a label that would leave its pad.
                t.resizeTextMaxSize = t.fontSize;
                t.resizeTextMinSize = Mathf.RoundToInt(t.fontSize * 0.5f);
            }
        }
        float radius = (float)layout.PadRadius;
        Vector2 bar = V(layout.Position(Layout.Bar));
        Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
        foreach (var e in elements)
        {
            if (e.Owner == null)
                continue;
            if (e.Own)
            {
                e.Hidden = !layout.IsLive(e.Owner);
                if (e.Hidden)
                    continue;
                e.Label.text = OwnLabel(layout.Tokens(e.Owner));
            }
            e.Center = e.Kind == Kind.Slot
                ? bar + V(layout.SlotOffset(slots.IndexOf(e)))
                : V(layout.Position(e.Owner));
            if (e.Kind == Kind.Pad)
            {
                // Spec: visual radius = 0.8 × capture.
                e.Radius = radius;
                e.Size = Vector2.one * (2 * 0.8f * radius);
                Put(e.Small, e.Center + new Vector2(0, -0.42f * e.Size.y), new Vector2(0.05f, 0.02f));
                var l = locks[e.Id];
                Vector2 at = e.Center + new Vector2(0.36f, 0.3f) * e.Size.x;
                l[0].Center = at;
                l[1].Center = at + new Vector2(0, 0.0055f);
                Shape(l[0]);
                Shape(l[1]);
            }
            Shape(e);
            min = Vector2.Min(min, e.Center - e.Size / 2);
            max = Vector2.Max(max, e.Center + e.Size / 2);
        }
        // The preview sits just above the bar, row or column.
        float barTop = layout.Vertical ? (float)layout.SlotOffset(0).Y + (float)Layout.SlotHeight / 2 : (float)Layout.SlotHeight / 2;
        Put(previewLine, bar + new Vector2(0, barTop + 0.04f), new Vector2(0.64f, 0.06f) * 1.4f);
        // Hints and notices just below it, clear of the slots that Edit mode keeps out.
        Put(hintLine, bar - new Vector2(0, barTop + 0.03f), new Vector2(0.64f, 0.06f) * 1.4f);

        // Edit handles: a ring around each cluster's pads, a bar below them, and the grid behind it all.
        float bottom = float.MaxValue;
        for (int h = 0; h < 2; h++)
        {
            Vector2 lo = Vector2.positiveInfinity, hi = Vector2.negativeInfinity;
            foreach (var e in elements)
                if (e.Kind == Kind.Pad && e.Side == rings[h].Side)
                {
                    lo = Vector2.Min(lo, e.Center - Vector2.one * radius);
                    hi = Vector2.Max(hi, e.Center + Vector2.one * radius);
                }
            rings[h].Center = (lo + hi) / 2;
            rings[h].Size = hi - lo + Vector2.one * 2 * RingMargin;
            Shape(rings[h]);
            bottom = Mathf.Min(bottom, lo.y - RingMargin);
        }
        handle.Center = new Vector2((rings[0].Center.x + rings[1].Center.x) / 2, bottom - 0.04f);
        Shape(handle);
        min = Vector2.Min(min, handle.Center - handle.Size / 2);
        grid.Center = (min + max) / 2;
        grid.Size = max - min + Vector2.one * 0.06f;
        Shape(grid);
    }

    void Shape(Element e)
    {
        float z = e.Kind == Kind.Pop || e == popPlate ? PopZ : e.Kind == Kind.Plate ? 0.004f : e.Kind == Kind.Deco ? -0.001f : 0;
        e.Visual.localPosition = new Vector3(e.Center.x, e.Center.y, z);
        e.Material.SetVector("_Size", e.Size);
        e.Material.SetFloat("_Radius", e.Disc ? e.Size.x / 2 : e.Kind == Kind.Ring ? RingCorner
            : e.Kind == Kind.Deco ? 0.002f : Mathf.Min(0.012f, e.Size.y / 2));
        if (e.Label != null)
            Put(e.Label, e.Center, e.Size * 0.88f, z);
    }

    // The panel, 0.25 m left of the left function column where it was when Edit mode opened, so the column
    // moving under a slider doesn't move the slider being dragged.
    void PlacePanel()
    {
        panelX = (float)(-layout.Column - PanelLeft);
        Vector2 o = new Vector2(panelX, 0);
        panel.Center = o;
        Shape(panel);
        Put(panelTitle, o + new Vector2(0, 0.252f), new Vector2(PanelWidth, 0.04f));
        for (int i = 0; i < Layout.Sliders.Length; i++)
        {
            float y = 0.21f - i * 0.036f;
            Put(names[i], o + new Vector2(-0.075f, y), new Vector2(0.15f, 0.04f));
            tracks[i].Center = o + new Vector2(0.055f, y);
            Shape(tracks[i]);
            Put(values[i], o + new Vector2(0.135f, y), new Vector2(0.05f, 0.04f));
        }
        string[] row1 = { "mirror", "snap", "vertical", "test", "clear" }, row2 = { "undo", "redo", "reset", "cancel", "save" };
        for (int i = 0; i < row1.Length; i++)
        {
            var b = byId[row1[i]];
            b.Center = o + new Vector2((i - 2) * 0.06f, -0.205f);
            b.Size = new Vector2(0.055f, 0.03f);
            Shape(b);
        }
        for (int i = 0; i < row2.Length; i++)
        {
            var b = byId[row2[i]];
            b.Center = o + new Vector2((i - 2) * 0.06f, -0.245f);
            b.Size = new Vector2(0.055f, 0.03f);
            Shape(b);
        }
        string[] row3 = { "add", "forget" };
        for (int i = 0; i < row3.Length; i++)
        {
            var b = byId[row3[i]];
            b.Center = o + new Vector2((i - 0.5f) * 0.12f, -0.28f);
            b.Size = new Vector2(0.1f, 0.03f);
            Shape(b);
        }
        Put(question, o + new Vector2(0, 0.05f), new Vector2(PanelWidth - 0.02f, 0.08f));

        Put(paletteLine, o + new Vector2(0, 0.215f), new Vector2(PanelWidth - 0.02f, 0.04f));
        for (int i = 0; i < tiles.Count; i++)
        {
            int col = i % TileColumns, row = i / TileColumns;
            tiles[i].Center = o + new Vector2((col - (TileColumns - 1) / 2f) * TilePitch, 0.17f - row * (TilePitch + 0.004f));
            Shape(tiles[i]);
        }
        var del = byId["delete key"];
        del.Center = o + new Vector2(-0.07f, -0.2f);
        Shape(del);
        var done = byId["done"];
        done.Center = o + new Vector2(0.07f, -0.2f);
        Shape(done);
    }

    static bool Contains(IReadOnlyList<string> list, string s)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == s)
                return true;
        return false;
    }

    // The user's keys in Edit mode: added next to the right column, filled from the palette, gone if left empty.

    void AddOwnKey()
    {
        string id = null;
        layout.Step(() => id = layout.AddCustom());
        if (id == null)
            Notice(layout.CustomIds.Count() >= Layout.MaxCustom ? $"{Layout.MaxCustom} keys at most" : "No free spot for a key: make room first");
        else
            OpenPalette(id);
    }

    void OpenPalette(string id)
    {
        if (paletteKey != null && paletteKey != id)
            ClosePalette();
        paletteKey = id;
    }

    void ClosePalette()
    {
        string id = paletteKey;
        paletteKey = null;
        if (id != null && layout.IsLive(id) && layout.Tokens(id).Count == 0)
            layout.Step(() => layout.RemoveCustom(id));
    }

    void DeleteOwnKey()
    {
        string id = paletteKey;
        paletteKey = null;
        if (id != null)
            layout.Step(() => layout.RemoveCustom(id));
    }

    void ToggleToken(string token)
    {
        if (paletteKey == null || !layout.IsLive(paletteKey))
            return;
        bool ok = true;
        layout.Step(() => ok = layout.ToggleToken(paletteKey, token));
        if (!ok)
            Notice($"A key holds {Layout.MaxTokens} at most: tap one to take it out");
    }

    void Update()
    {
        if (loading != null && loading.IsCompleted)
        {
            if (loading.IsFaulted)
            {
                Debug.LogError($"zr: keyboard off: lexicon: {loading.Exception?.GetBaseException().Message}");
                enabled = false;
                return;
            }
            // At start, or after Forget words: the field's habits carry over to the new engine.
            bool prose = composer?.Prose ?? true;
            composer = new Composer(loading.Result) { Prose = prose };
            wordsSaved = composer.Predictor.Revision;
            forgetting = false;
            loading = null;
        }
        SaveWords();
        OpenClose();
        if (!open || composer == null)
            return;

        Retarget();
        if (PopOpen && Time.time >= popUntil)
            ClosePopup();
        for (int h = 0; h < 2; h++)
            Hand(h);
        if (composer.Composing && (!editing || testTyping))
            Suggestions();
        if (editing)
        {
            Edit();
            Relayout();
        }
        Send();
        Draw();
    }

    // Spec, Keyboard placement at open; Y instead of the menu button (ARCHITECTURE.md, VR keyboard).
    void OpenClose()
    {
        const OVRInput.Controller left = OVRInput.Controller.LTouch;
        if (OVRInput.GetDown(OVRInput.Button.Two, left))
        {
            yDownAt = Time.time;
            yHoldDone = false;
        }
        if (OVRInput.Get(OVRInput.Button.Two, left) && !yHoldDone && Time.time - yDownAt >= HoldYSeconds)
        {
            yHoldDone = true;
            Place();
            SetOpen(true);
        }
        if (OVRInput.GetUp(OVRInput.Button.Two, left) && !yHoldDone)
        {
            // Closing mid-edit would keep or lose the changes silently; it asks, as Esc does.
            if (editing)
            {
                EditEscape();
                return;
            }
            if (!open)
                Place();
            SetOpen(!open);
        }
    }

    void SetOpen(bool on)
    {
        if (on == open || (on && composer == null))
            return;
        open = on;
        visuals.gameObject.SetActive(on);
        captured[0] = captured[1] = null;
        if (on)
        {
            target = null; // so Retarget starts a fresh field
            if (notice != null && noticeUntil == 0)
                noticeUntil = Time.time + 6;
        }
        else
        {
            composer.Discard();
            SaveWords(true);
            ClosePopup();
            symbols = false;
            ZrConsole.Status("keyboard", null);
        }
    }

    void Place()
    {
        Transform head = rig.centerEyeAnchor;
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (forward.sqrMagnitude < 1e-4f)
            forward = Vector3.ProjectOnPlane(head.up, Vector3.up);
        headAt = head.position;
        headForward = forward.normalized;
        Pose();
    }

    void Pose()
    {
        // Keyboard size scales the whole thing, panel included. While its own slider is held the size waits for
        // the release, or the panel would grow away from under the tip dragging it.
        if (!(slideHand >= 0 && Layout.Sliders[slider].Name == "keyboardScale"))
            transform.localScale = Vector3.one * (float)layout.Param("keyboardScale");
        transform.position = headAt + headForward * (float)layout.Param("anchorDistance") + Vector3.up * (float)layout.Param("anchorHeight");
        // +x right, +y up, +z away from the user; pitching about x tips the top away, so the face looks up at them.
        transform.rotation = Quaternion.LookRotation(headForward, Vector3.up) * Quaternion.Euler((float)layout.Param("anchorPitchDeg"), 0, 0);
    }

    // The window the ray last pointed at gets the text. A new one starts a new field, with prose habits only
    // outside terminals.
    void Retarget()
    {
        var now = ZrStream.Target;
        if (now == target)
            return;
        target = now;
        composer.StartField();
        composer.Prose = !IsTerminal(App(target));
    }

    string App(ZrStream s) =>
        s != null && desktop != null && desktop.Windows.TryGetValue(s.windowId, out var w) ? w.App : null;

    static readonly string[] Terminals = { "kitty", "alacritty", "foot", "ghostty", "wezterm", "konsole", "xterm", "terminal" };

    static bool IsTerminal(string app)
    {
        if (string.IsNullOrEmpty(app))
            return false;
        app = app.ToLowerInvariant();
        foreach (var t in Terminals)
            if (app.Contains(t))
                return true;
        return false;
    }

    Vector3 Tip(int h)
    {
        Transform anchor = h == 0 ? rig.leftControllerAnchor : rig.rightControllerAnchor;
        return anchor.position + anchor.forward * TipOffset;
    }

    static OVRInput.Controller Controller(int h) => h == 0 ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;

    void Hand(int h)
    {
        var controller = Controller(h);
        Vector3 tip = transform.InverseTransformPoint(Tip(h));

        Element before = captured[h];
        // What a hand drags or slides stays its own until released, wherever the tip goes.
        if (dragHand != h && slideHand != h)
            captured[h] = Capture(tip, before);
        if (captured[h] != null && captured[h] != before)
        {
            Pulse(controller, 0.1f, 0.01f);
            if (captured[h].Kind == Kind.Pop)
                popUntil = Time.time + PopSeconds;
        }

        float trigger = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller);
        if (armed[h] && trigger >= PressAt)
        {
            armed[h] = false;
            var e = captured[h];
            // Spec: a press outside the popup only closes it.
            if (PopOpen && (e == null || (e.Kind != Kind.Pop && e.Id != "esc")))
                ClosePopup();
            else if (e != null && Pressable(e) && Time.time - lastPress[h] >= DebounceSeconds)
            {
                lastPress[h] = Time.time;
                heldSince[h] = Time.time;
                nextRepeat[h] = Time.time + RepeatAfter;
                repeating[h] = e.Repeats ? e : null;
                pressing = controller;
                if (e.Slider >= 0)
                {
                    slideHand = h;
                    slider = e.Slider;
                    layout.Begin();
                    Pulse(controller, 0.3f, 0.015f);
                }
                else if (e.Hold)
                    holding[h] = e;
                else
                    Fire(e, controller);
            }
        }
        else if (!armed[h] && trigger < RearmBelow)
        {
            armed[h] = true;
            repeating[h] = null;
            // Spec: a short tap of Edit does nothing; say what does.
            if (holding[h] != null)
                Notice("Hold Edit to change the layout");
            holding[h] = null;
            if (slideHand == h)
            {
                slideHand = -1;
                layout.End();
                Pose();
            }
        }
        if (holding[h] != null && captured[h] != holding[h])
            holding[h] = null;
        if (holding[h] != null && Time.time - heldSince[h] >= HoldEditSeconds)
        {
            var e = holding[h];
            holding[h] = null;
            Fire(e, controller);
        }
        // Backspace held: characters every 80 ms after 0.4 s, whole words after 1.2 s. Moving off it stops that.
        if (repeating[h] != null && captured[h] != repeating[h])
            repeating[h] = null;
        if (repeating[h] != null && Time.time >= nextRepeat[h])
        {
            nextRepeat[h] = Time.time + RepeatEvery;
            if (Time.time - heldSince[h] >= WordsAfter && !composer.Composing)
                composer.DeleteWord();
            else
                composer.Backspace();
        }
    }

    void Fire(Element e, OVRInput.Controller controller)
    {
        e.FlashUntil = Time.time + FlashSeconds;
        Pulse(controller, 0.6f, 0.025f);
        if (editing && !testTyping && e.EditPress != null)
            e.EditPress();
        else
            e.Press();
    }

    // Spec, Edit mode: typing is off while editing unless Test typing is on; Esc is the way out either way. A
    // question on the panel takes every press until answered.
    bool Pressable(Element e)
    {
        if (e.Inert || (e.Press == null && e.Slider < 0 && e.EditPress == null))
            return false;
        if (!editing)
            return !e.Edit;
        if (asking)
            return e.Dialog >= 0 || e.Id == "esc";
        if (e.Edit || (e.EditPress != null && !testTyping))
            return true;
        return e.Id == "esc" || (testTyping && e.Id != "edit");
    }

    // Spec, Capture: the nearest element in range, kept until the tip is clearly off it or another is clearly
    // nearer, so the target doesn't flicker on a border.
    Element Capture(Vector3 tip, Element current)
    {
        Element best = null;
        float bestDistance = float.MaxValue;
        foreach (var e in elements)
        {
            if (!e.Catchable || e.Beyond(tip) > 0 || (PopOpen && e.Kind != Kind.Pop && e.Id != "esc"))
                continue;
            float d = e.Distance(tip);
            if (d < bestDistance)
            {
                best = e;
                bestDistance = d;
            }
        }
        if (current == null || !current.Catchable || current.Beyond(tip) > Hysteresis
            || (PopOpen && current.Kind != Kind.Pop && current.Id != "esc"))
            return best;
        if (best != null && best != current && bestDistance < current.Distance(tip) - CloserBy)
            return best;
        return current;
    }

    // While composing: either stick moves the highlight along the bar (left/right for a row, up/down for a
    // column, down being the next word), A/X or a stick click commits it.
    void Suggestions()
    {
        for (int h = 0; h < 2; h++)
        {
            var c = Controller(h);
            Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, c);
            float x = layout.Vertical ? -stick.y : stick.x;
            if (stickArmed[h] && Mathf.Abs(x) > 0.6f)
            {
                stickArmed[h] = false;
                composer.MoveHighlight(x > 0 ? 1 : -1);
            }
            else if (Mathf.Abs(x) < 0.3f)
            {
                stickArmed[h] = true;
            }
            if (OVRInput.GetDown(OVRInput.Button.One, c) || OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick, c))
            {
                if (composer.PickHighlighted())
                    Pulse(c, 0.4f, 0.02f);
            }
        }
    }

    // Edit mode.

    void EnterEdit()
    {
        if (editing)
            return;
        editing = true;
        testTyping = asking = false;
        paletteKey = null;
        entry = layout.Current;
        layout.ForgetHistory();
        composer.Discard();
        ClosePopup();
        symbols = false;
        PlacePanel();
        Debug.Log("zr: keyboard: edit mode");
    }

    void LeaveEdit()
    {
        if (layout.Dragging)
            layout.EndDrag();
        editing = asking = testTyping = movingKeyboard = false;
        paletteKey = null;
        dragHand = slideHand = -1;
        layout.ForgetHistory();
        composer.Discard();
        ClosePopup();
        symbols = false;
        Relayout();
        Pose();
    }

    void SaveEdit()
    {
        ClosePalette();
        SaveProfile();
        LeaveEdit();
    }

    void CancelEdit()
    {
        layout.Restore(entry);
        LeaveEdit();
    }

    void EditEscape()
    {
        if (asking)
        {
            asking = false;
            return;
        }
        if (paletteKey != null)
        {
            ClosePalette();
            return;
        }
        if (testTyping && composer.Composing)
        {
            composer.Escape();
            return;
        }
        if (layout.Current.Same(entry))
        {
            LeaveEdit();
            return;
        }
        Ask("Save layout changes?", ("Save", SaveEdit), ("Discard", CancelEdit), ("Keep editing", null));
    }

    // A question on the panel, in place of its controls until answered.
    void Ask(string text, params (string Label, Action Then)[] options)
    {
        asking = true;
        question.text = text;
        answerCount = options.Length;
        for (int i = 0; i < options.Length; i++)
        {
            var b = answers[i];
            var then = options[i].Then;
            b.Label.text = options[i].Label;
            b.Press = () => { asking = false; then?.Invoke(); };
            b.Center = new Vector2(panelX + (i - (options.Length - 1) / 2f) * 0.1f, -0.02f);
            Shape(b);
        }
    }

    // Grip drags: an element (with its mirror twin), a cluster by its ring, or the whole keyboard by its handle.
    // A slider follows the tip while its trigger is held.
    void Edit()
    {
        for (int h = 0; h < 2; h++)
        {
            float grip = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, Controller(h));
            var e = captured[h];
            if (gripArmed[h] && grip >= PressAt)
            {
                gripArmed[h] = false;
                if (dragHand < 0 && slideHand != h && e != null && !asking && Movable(e))
                {
                    dragHand = h;
                    if (e.Kind == Kind.Handle)
                    {
                        movingKeyboard = true;
                        dragFrom = Tip(h);
                        keyboardFrom = transform.position;
                        layout.Begin();
                    }
                    else
                    {
                        dragFrom = transform.InverseTransformPoint(Tip(h));
                        if (e.Kind == Kind.Ring)
                            layout.BeginDragCluster(e.Side);
                        else
                            layout.BeginDrag(e.Owner);
                    }
                    Pulse(Controller(h), 0.4f, 0.02f);
                }
            }
            else if (!gripArmed[h] && grip < RearmBelow)
            {
                gripArmed[h] = true;
                if (dragHand == h)
                {
                    // Dropped in an overlap: it goes back, with a longer buzz to say so.
                    if (layout.DragBlocked)
                        Pulse(Controller(h), 0.8f, 0.06f);
                    if (movingKeyboard)
                        layout.End();
                    else
                        layout.EndDrag();
                    dragHand = -1;
                    movingKeyboard = false;
                }
            }
        }

        if (dragHand >= 0 && movingKeyboard)
        {
            // Spec: moving the keyboard changes its distance and height from the head.
            Vector3 d = keyboardFrom + (Tip(dragHand) - dragFrom) - headAt;
            layout.SetParam("anchorDistance", Vector3.Dot(d, headForward));
            layout.SetParam("anchorHeight", d.y);
            Pose();
        }
        else if (dragHand >= 0)
        {
            Vector3 d = transform.InverseTransformPoint(Tip(dragHand)) - dragFrom;
            layout.DragBy(d.x, d.y);
        }

        if (slideHand >= 0)
        {
            var s = Layout.Sliders[slider];
            var track = tracks[slider];
            float x = transform.InverseTransformPoint(Tip(slideHand)).x;
            float t = Mathf.Clamp01((x - (track.Center.x - track.Size.x / 2)) / track.Size.x);
            layout.SetParam(s.Name, s.Min + t * (s.Max - s.Min));
            Pose();
        }
    }

    static bool Movable(Element e) => e.Kind == Kind.Pad || e.Kind == Kind.Key || e.Kind == Kind.Slot
        || e.Kind == Kind.Ring || e.Kind == Kind.Handle;

    void Typed(Action press)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        press();
        composer.Candidates();
        composer.Preview();
        pressMs.Add(watch.Elapsed.TotalMilliseconds);
        // Spec budget: under 2 ms per press on the headset. Logged so a session's numbers can be read back.
        if (pressMs.Count == 50)
        {
            pressMs.Sort();
            Debug.Log($"zr: keyboard prediction per press: p50 {pressMs[25]:F3} ms, p95 {pressMs[47]:F3} ms, max {pressMs[49]:F3} ms (50 presses)");
            pressMs.Clear();
        }
    }

    void Committed(bool picked)
    {
        if (picked)
            Pulse(pressing, 0.4f, 0.02f);
    }

    void Send()
    {
        if (composer.Out.Count == 0)
            return;
        // Test typing tries the layout, not the window.
        if (editing)
        {
            composer.Out.Clear();
            return;
        }
        int sent = 0;
        foreach (var o in composer.Out)
        {
            bool ok = target != null && (o.Text != null ? target.TypeText(o.Text) : target.PressKey(o.Key));
            if (ok)
                sent++;
        }
        // Never logs the text: it is what the user typed.
        if (sent < composer.Out.Count)
            Debug.LogWarning(target == null
                ? "zr: keyboard: no window to type into; point at one first"
                : $"zr: keyboard: {composer.Out.Count - sent} of {composer.Out.Count} not sent: no connection to window {target.windowId}");
        composer.Out.Clear();
    }

    void Draw()
    {
        var candidates = composer.Candidates();
        bool composing = composer.Composing, noMatch = composer.Predictor.NoMatch;
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            bool word = composing && i < candidates.Count;
            // In Edit mode the bar stays out, to be grabbed.
            s.Hidden = !word && !editing;
            s.Label.text = word ? composer.Cased(candidates[i]) : "";
        }
        string preview = composer.Preview();
        if (composing)
        {
            previewLine.text = preview ?? new string('•', composer.Predictor.Presses);
            previewLine.color = preview == null ? Warning : Color.white;
        }
        else
        {
            previewLine.text = editing && !testTyping ? (paletteKey != null ? "Trigger on one of your keys fills it; grip moves it"
                    : "Grip moves a pad, a key, the bar, a ring or the handle; trigger on your key fills it")
                : composer.Spelling ? "Spell: a pad offers its letters, Space adds the word"
                : symbols ? "Symbols: Sym again for letters"
                : editing ? "Test typing: nothing is sent"
                : target == null ? "Point at a window to type into it" : $"→ {App(target)}";
            previewLine.color = new Color(1, 1, 1, 0.6f);
        }
        bool showNotice = notice != null && Time.time < noticeUntil;
        hintLine.text = noMatch ? "No word matches — Backspace" : showNotice && !composing ? notice : "";
        hintLine.color = Warning;
        if (notice == LayoutReset && noticeUntil > 0 && Time.time >= noticeUntil)
            notice = null; // once
        if (symbols != shownSymbols)
        {
            shownSymbols = symbols;
            foreach (var p in pack.Pads)
                byId[p.Id].Label.text = symbols && pack.SymbolLayer.TryGetValue(p.Id, out var set)
                    ? string.Join(" ", set.ToCharArray()) : p.Letters.ToUpperInvariant();
        }
        byId["caps"].Label.text = composer.CapsState switch
        {
            Composer.Caps.Shift => "Shift",
            Composer.Caps.Lock => "CAPS",
            _ => "Caps",
        };

        // The panel's state; a question replaces its controls.
        byId["undo"].Inert = !layout.CanUndo;
        byId["redo"].Inert = !layout.CanRedo;
        bool filling = editing && !asking && paletteKey != null && layout.IsLive(paletteKey);
        if (paletteKey != null && !filling && !asking)
            paletteKey = null; // undone or deleted under it
        bool controls = editing && !asking && !filling;
        panelTitle.enabled = controls || filling;
        panelTitle.text = filling ? "Your key: tap to add, tap again to take out" : "Edit layout: grip moves, trigger sets";
        paletteLine.enabled = filling;
        if (filling)
        {
            var tokens = layout.Tokens(paletteKey);
            paletteLine.text = tokens.Count == 0 ? "Empty: one item types at once, more open a popup"
                : string.Join("  ", ((List<string>)tokens).ConvertAll(Palette.Label));
        }
        question.enabled = editing && asking;
        for (int i = 0; i < Layout.Sliders.Length; i++)
        {
            var s = Layout.Sliders[i];
            double v = layout.Param(s.Name);
            float t = (float)((v - s.Min) / (s.Max - s.Min));
            knobs[i].Center = tracks[i].Center + new Vector2((t - 0.5f) * tracks[i].Size.x, 0);
            Shape(knobs[i]);
            values[i].text = s.Angle ? $"{v:F0}°" : s.Ratio ? $"{v * 100:F0}%" : $"{v * 100:F0} cm";
            values[i].enabled = names[i].enabled = controls;
        }
        var blocked = new HashSet<string>();
        if (layout.DragBlocked)
            foreach (var id in layout.DragSet)
                blocked.Add(id);

        foreach (var e in elements)
        {
            if (e.Edit)
                e.Hidden = !editing || (e.Panel && (asking || filling)) || (e.InPalette && !filling)
                    || (e.Dialog >= 0 && (!asking || e.Dialog >= answerCount));
            e.Visual.gameObject.SetActive(!e.Hidden);
            if (e.Label != null)
                e.Label.enabled = !e.Hidden;
            if (e.Small != null)
                e.Small.enabled = editing && !e.Hidden;
            if (e.Hidden)
                continue;

            bool hover = e == captured[0] || e == captured[1];
            bool flash = Time.time < e.FlashUntil;
            bool lit = e.Lit != null && e.Lit();
            bool dragged = dragHand >= 0 && captured[dragHand] == e;
            bool red = layout.DragBlocked && (e.Owner != null && blocked.Contains(e.Owner) || dragged);
            bool grabbable = editing && Movable(e);
            bool springs = e.Kind == Kind.Pad || e.Kind == Kind.Key || e.Kind == Kind.Slot || e.Kind == Kind.Button || e.Kind == Kind.Pop;
            float scale = !springs ? 1 : flash ? 0.92f : hover ? 1.08f : 1f;
            Vector3 want = new Vector3(e.Size.x * scale, e.Size.y * scale, 1);
            e.Visual.localScale = springs ? Vector3.Lerp(e.Visual.localScale, want, 1 - Mathf.Exp(-Time.deltaTime / 0.03f)) : want;

            Color fill, outline;
            float width;
            switch (e.Kind)
            {
                case Kind.Plate:
                    fill = e.Tint;
                    fill.a = e == grid ? 0.1f : 0.85f;
                    outline = new Color(1, 1, 1, e == grid ? 0.14f : 0.25f);
                    width = e == grid ? 0 : 0.002f;
                    break;
                case Kind.Ring:
                    fill = Color.clear;
                    outline = red ? Blocked : Color.Lerp(e.Tint, Color.white, hover ? 0.6f : 0.2f);
                    outline.a = hover ? 1 : 0.6f;
                    width = hover ? 0.008f : 0.005f;
                    break;
                case Kind.Deco:
                    bool ring = e.Id.EndsWith("shackle");
                    fill = ring ? Color.clear : e.Tint * new Color(1, 1, 1, 0.9f);
                    outline = e.Tint;
                    width = ring ? 0.0015f : 0.001f;
                    break;
                default:
                    fill = red ? Blocked * 0.7f : flash ? Accent : e.Tint * (lit ? 0.8f : 0.5f);
                    // Solid enough to read against a busy environment, still showing what's behind; pads at 60% in
                    // Edit mode (spec), so the grid shows through.
                    fill.a = e.Inert ? 0.3f : editing && e.Kind == Kind.Pad ? 0.6f : 0.78f;
                    outline = red ? Blocked : Color.Lerp(e.Tint, Color.white, hover ? (grabbable ? 0.9f : 0.6f) : grabbable ? 0.45f : 0.1f);
                    outline.a = e.Inert ? 0.3f : hover || grabbable ? 1f : 0.7f;
                    width = hover ? 0.004f : grabbable ? 0.003f : 0.002f;
                    break;
            }
            e.Material.SetColor("_Fill", fill);
            e.Material.SetColor("_Outline", outline);
            e.Material.SetFloat("_OutlineWidth", width);
            if (e.Label != null)
                e.Label.color = new Color(1, 1, 1, e.Inert ? 0.35f : 1);
        }
        ZrConsole.Status("keyboard", $"keyboard: → {App(target) ?? "no window"}, {(composer.Prose ? "prose" : "terminal")}, "
            + $"{composer.Predictor.Presses} presses, caps {composer.CapsState}{(symbols ? ", symbols" : "")}{(composer.Spelling ? ", spell" : "")}{(editing ? ", editing" : "")}");
    }

    void Pulse(OVRInput.Controller c, float amplitude, float seconds) => StartCoroutine(Vibrate(c, amplitude, seconds));

    static IEnumerator Vibrate(OVRInput.Controller c, float amplitude, float seconds)
    {
        OVRInput.SetControllerVibration(1, amplitude, c);
        yield return new WaitForSecondsRealtime(seconds);
        OVRInput.SetControllerVibration(0, 0, c);
    }
}
