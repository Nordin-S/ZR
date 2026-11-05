using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Zr.Keyboard
{
    /// Where the keyboard's elements are (spec: Default layout, Edit mode, Data model): each element's position is
    /// its parametric spot, from the slider values, plus the offset the user dragged it by. Edit mode's rules live
    /// here (no overlaps, the reach bound, Mirror, Snap, Undo) so they are tested without a headset; the layout
    /// profile is this as JSON. Positions are keyboard-local metres, +x right, +y up, in the keyboard's plane.
    public class Layout
    {
        public const int SchemaVersion = 1;
        public const double Grid = 0.01, AngleGrid = 5, RatioGrid = 0.05, Clearance = 0.01, Reach = 0.75;
        public const int UndoSteps = 50;
        /// The user's own keys: few enough that clearance stays easy, each up to a popup's worth.
        public const int MaxCustom = 6, MaxTokens = 8;
        // Function keys (spec: Default layout) and the suggestion slots.
        public const double KeyWidth = 0.07, KeyHeight = 0.05, KeyPitch = 0.06;
        public const double SlotWidth = 0.12, SlotHeight = 0.05, SlotPitch = 0.13, SlotRowPitch = 0.06;
        public const string Bar = "suggestionBar";
        public static readonly string[] LeftKeys = { "esc", "caps", "sym", "spell", "edit" };
        public static readonly string[] RightKeys = { "backspace", "punct", "space", "enter" };

        public struct Slider
        {
            public string Name, Label;
            public double Min, Max;
            public bool Angle;
            /// A ratio (shown as a percentage), on a 5% grid with Snap.
            public bool Ratio;
        }

        /// The Edit panel's sliders, in its order (spec: Panel sliders). The first two aren't the spec's: the
        /// user asked for them (2026-11-05). Keyboard size scales everything, the panel too; letter size only the
        /// keyboard's labels.
        public static readonly Slider[] Sliders =
        {
            new Slider { Name = "keyboardScale", Label = "Keyboard size", Min = 0.6, Max = 1.4, Ratio = true },
            new Slider { Name = "labelScale", Label = "Letter size", Min = 0.6, Max = 1.6, Ratio = true },
            new Slider { Name = "padSpacingX", Label = "Pad spacing, across", Min = 0.10, Max = 0.30 },
            new Slider { Name = "padSpacingY", Label = "Pad spacing, up", Min = 0.10, Max = 0.30 },
            new Slider { Name = "clusterGap", Label = "Gap between hands", Min = 0.20, Max = 0.60 },
            new Slider { Name = "padCaptureRadius", Label = "Pad size", Min = 0.04, Max = 0.10 },
            new Slider { Name = "functionColumnOffset", Label = "Function keys out", Min = 0.08, Max = 0.25 },
            new Slider { Name = "suggestionBarHeight", Label = "Suggestions up", Min = 0.10, Max = 0.35 },
            new Slider { Name = "anchorDistance", Label = "Distance", Min = 0.25, Max = 0.70 },
            new Slider { Name = "anchorHeight", Label = "Height", Min = -0.60, Max = 0.10 },
            new Slider { Name = "anchorPitchDeg", Label = "Tilt", Min = 0, Max = 60, Angle = true },
        };

        public struct V
        {
            public double X, Y;
            public V(double x, double y) { X = x; Y = y; }
            public static V operator +(V a, V b) => new V(a.X + b.X, a.Y + b.Y);
            public static V operator -(V a, V b) => new V(a.X - b.X, a.Y - b.Y);
            public double Length => Math.Sqrt(X * X + Y * Y);
            public override string ToString() => $"({X:F3}, {Y:F3})";
        }

        public class Item
        {
            public string Id;
            public int Side; // -1 left, +1 right, 0 the suggestion bar
            public bool Pad;
            public string Slot; // pads: outerTop, innerTop, outerBottom, innerBottom
            public int Row; // function keys: index in their column
            /// One of the user's own keys: placed where they put it, not parametrically, and only there while the
            /// state has it.
            public bool Custom;
        }

        public class CustomKey
        {
            public string Id;
            /// Palette tokens, in the order the popup shows them.
            public List<string> Tokens;
            public CustomKey Copy() => new CustomKey { Id = Id, Tokens = new List<string>(Tokens) };
        }

        /// Everything Undo, Cancel and Reset put back.
        public class State
        {
            public Dictionary<string, double> Params;
            public Dictionary<string, V> Offsets;
            public bool Mirror, Snap;
            /// The suggestions in a column, best on top, rather than a row (the user's, 2026-11-05).
            public bool Vertical;
            public List<CustomKey> Keys = new List<CustomKey>();

            public State Copy() => new State
            {
                Params = new Dictionary<string, double>(Params),
                Offsets = new Dictionary<string, V>(Offsets),
                Mirror = Mirror,
                Snap = Snap,
                Vertical = Vertical,
                Keys = Keys.Select(k => k.Copy()).ToList(),
            };

            public bool Same(State o) =>
                Mirror == o.Mirror && Snap == o.Snap && Vertical == o.Vertical
                && Keys.Count == o.Keys.Count && Enumerable.Range(0, Keys.Count).All(i => Keys[i].Id == o.Keys[i].Id && Keys[i].Tokens.SequenceEqual(o.Keys[i].Tokens))
                && Params.Count == o.Params.Count && Params.All(kv => o.Params.TryGetValue(kv.Key, out var v) && Math.Abs(v - kv.Value) < 1e-9)
                && Offsets.Where(kv => kv.Value.Length > 1e-9).All(kv => o.Offsets.TryGetValue(kv.Key, out var v) && (v - kv.Value).Length < 1e-9)
                && o.Offsets.Where(kv => kv.Value.Length > 1e-9).All(kv => Offsets.ContainsKey(kv.Key));
        }

        public readonly List<Item> Items = new List<Item>();
        readonly Dictionary<string, Item> byId = new Dictionary<string, Item>();
        readonly string packId;
        readonly State defaults;
        State state;
        readonly List<State> undo = new List<State>(), redo = new List<State>();
        State stepStart;

        public bool Mirror { get => state.Mirror; set => state.Mirror = value; }
        public bool Snap { get => state.Snap; set => state.Snap = value; }
        public bool Vertical => state.Vertical;

        /// Turns the suggestions into a column or back into a row, about the bar's centre. Refused (false) when
        /// that shape would overlap something where the bar is.
        public bool SetVertical(bool on)
        {
            bool was = state.Vertical, fine = Conflict() == null;
            state.Vertical = on;
            // As with sliders: a layout already in conflict isn't held to it.
            if (Conflict() == null || !fine)
                return true;
            state.Vertical = was;
            return false;
        }
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        public Layout(LanguagePack pack, string defaultsJson)
        {
            packId = pack.Id;
            foreach (var p in pack.Pads)
                AddItem(new Item { Id = p.Id, Side = p.Hand == "left" ? -1 : 1, Pad = true, Slot = p.Slot });
            for (int i = 0; i < LeftKeys.Length; i++)
                AddItem(new Item { Id = LeftKeys[i], Side = -1, Row = i });
            for (int i = 0; i < RightKeys.Length; i++)
                AddItem(new Item { Id = RightKeys[i], Side = 1, Row = i });
            AddItem(new Item { Id = Bar, Side = 0 });
            for (int i = 1; i <= MaxCustom; i++)
                AddItem(new Item { Id = "key" + i, Custom = true });

            defaults = Read(defaultsJson, out _) ?? throw new FormatException("layout defaults: unreadable");
            foreach (var s in Sliders)
                if (!defaults.Params.ContainsKey(s.Name))
                    throw new FormatException($"layout defaults: no {s.Name}");
            state = defaults.Copy();
        }

        void AddItem(Item i)
        {
            Items.Add(i);
            byId[i.Id] = i;
        }

        public Item Find(string id) => byId[id];
        public double Param(string name) => state.Params[name];
        public State Current => state.Copy();
        public State Defaults => defaults.Copy();

        public void Restore(State s) => state = s.Copy();

        /// A stored profile in place of the defaults. False, keeping the defaults, if it is unreadable or of an
        /// unknown schema: the caller tells the user once (spec: Persistence rules).
        public bool Load(string profileJson)
        {
            State s;
            try { s = Read(profileJson, out _); }
            catch (Exception) { return false; }
            if (s == null)
                return false;
            // Missing sliders take the defaults; values outside a slider's range are pulled into it.
            foreach (var sl in Sliders)
                s.Params[sl.Name] = s.Params.TryGetValue(sl.Name, out var v) ? Math.Max(sl.Min, Math.Min(sl.Max, v)) : defaults.Params[sl.Name];
            // A profile from another pack keeps its sliders; offsets of pads this pack doesn't have are dropped
            // (and of anything else not on this keyboard).
            s.Keys.RemoveAll(k => !byId.TryGetValue(k.Id, out var it) || !it.Custom);
            if (s.Keys.Count > MaxCustom)
                s.Keys.RemoveRange(MaxCustom, s.Keys.Count - MaxCustom);
            foreach (var id in s.Offsets.Keys.ToList())
                if (!byId.TryGetValue(id, out var it) || (it.Custom && !s.Keys.Any(k => k.Id == id)))
                    s.Offsets.Remove(id);
            state = s;
            undo.Clear();
            redo.Clear();
            return true;
        }

        static State Read(string json, out string pack)
        {
            pack = null;
            if (!(KeyboardJson.Parse(json) is Dictionary<string, object> o))
                return null;
            if (!o.TryGetValue("schemaVersion", out var version) || !(version is double d) || d != SchemaVersion)
                return null;
            pack = o.TryGetValue("languagePack", out var lp) ? lp as string : null;
            var s = new State { Params = new Dictionary<string, double>(), Offsets = new Dictionary<string, V>(), Mirror = true, Snap = true };
            if (o.TryGetValue("params", out var ps) && ps is Dictionary<string, object> pd)
                foreach (var kv in pd)
                    if (kv.Value is double v)
                        s.Params[kv.Key] = v;
            if (o.TryGetValue("manualOffsets", out var os) && os is Dictionary<string, object> od)
                foreach (var kv in od)
                    // [x, y, z]: z is kept at 0, since elements are dragged within the keyboard's plane.
                    if (kv.Value is List<object> a && a.Count >= 2 && a[0] is double x && a[1] is double y)
                        s.Offsets[kv.Key] = new V(x, y);
            if (o.TryGetValue("mirror", out var m) && m is bool mb)
                s.Mirror = mb;
            if (o.TryGetValue("snap", out var sn) && sn is bool sb)
                s.Snap = sb;
            if (o.TryGetValue("suggestionsVertical", out var vt) && vt is bool vb)
                s.Vertical = vb;
            // Tokens zr doesn't know (a later palette's, or hand edits) are dropped, and with them an emptied key.
            if (o.TryGetValue("customKeys", out var ck) && ck is List<object> cl)
                foreach (var x in cl)
                    if (x is Dictionary<string, object> kd && kd.TryGetValue("id", out var kid) && kid is string ks
                        && kd.TryGetValue("items", out var ki) && ki is List<object> il)
                    {
                        var tokens = il.OfType<string>().Where(Palette.IsToken).Distinct().Take(MaxTokens).ToList();
                        if (tokens.Count > 0 && !s.Keys.Any(k => k.Id == ks))
                            s.Keys.Add(new CustomKey { Id = ks, Tokens = tokens });
                    }
            return s;
        }

        public string ToJson()
        {
            string N(double v) => Math.Round(v, 5).ToString("R", CultureInfo.InvariantCulture);
            var b = new StringBuilder();
            b.Append("{\n  \"schemaVersion\": ").Append(SchemaVersion).Append(",\n");
            b.Append("  \"languagePack\": ").Append(KeyboardJson.Quote(packId)).Append(",\n  \"params\": {");
            bool first = true;
            foreach (var s in Sliders)
            {
                b.Append(first ? "\n" : ",\n").Append("    ").Append(KeyboardJson.Quote(s.Name)).Append(": ").Append(N(state.Params[s.Name]));
                first = false;
            }
            b.Append("\n  },\n  \"manualOffsets\": {");
            first = true;
            foreach (var kv in state.Offsets)
            {
                if (kv.Value.Length < 1e-9)
                    continue;
                b.Append(first ? "\n" : ",\n").Append("    ").Append(KeyboardJson.Quote(kv.Key))
                    .Append(": [").Append(N(kv.Value.X)).Append(", ").Append(N(kv.Value.Y)).Append(", 0]");
                first = false;
            }
            b.Append(first ? "},\n" : "\n  },\n");
            b.Append("  \"suggestionsVertical\": ").Append(state.Vertical ? "true" : "false").Append(",\n");
            b.Append("  \"customKeys\": [");
            for (int i = 0; i < state.Keys.Count; i++)
            {
                var k = state.Keys[i];
                b.Append(i == 0 ? "\n" : ",\n").Append("    { \"id\": ").Append(KeyboardJson.Quote(k.Id)).Append(", \"items\": [")
                    .Append(string.Join(", ", k.Tokens.Select(KeyboardJson.Quote))).Append("] }");
            }
            b.Append(state.Keys.Count == 0 ? "],\n" : "\n  ],\n");
            b.Append("  \"mirror\": ").Append(state.Mirror ? "true" : "false").Append(",\n");
            b.Append("  \"snap\": ").Append(state.Snap ? "true" : "false").Append("\n}\n");
            return b.ToString();
        }

        // Geometry.

        public double PadRadius => state.Params["padCaptureRadius"];
        public double Column => state.Params["clusterGap"] / 2 + state.Params["padSpacingX"] + state.Params["functionColumnOffset"];

        public V Parametric(string id)
        {
            var i = byId[id];
            var p = state.Params;
            // The user's keys are where they put them: their offset is their position.
            if (i.Custom)
                return default;
            if (i.Pad)
            {
                bool outer = i.Slot.StartsWith("outer"), top = i.Slot.EndsWith("Top");
                return new V(i.Side * (p["clusterGap"] / 2 + (outer ? p["padSpacingX"] : 0)), (top ? 1 : -1) * p["padSpacingY"] / 2);
            }
            if (i.Side == 0)
                return new V(0, p["suggestionBarHeight"]);
            int count = i.Side < 0 ? LeftKeys.Length : RightKeys.Length;
            return new V(i.Side * Column, ((count - 1) / 2.0 - i.Row) * KeyPitch);
        }

        public V Offset(string id) => state.Offsets.TryGetValue(id, out var v) ? v : default;
        public V Position(string id) => Parametric(id) + Offset(id);

        /// Box elements' size; pads are discs of PadRadius.
        public V Size(Item i) => i.Side != 0 || i.Custom ? new V(KeyWidth, KeyHeight)
            : state.Vertical ? new V(SlotWidth, Predictor.Slots * SlotRowPitch - (SlotRowPitch - SlotHeight))
            : new V(Predictor.Slots * SlotPitch - (SlotPitch - SlotWidth), SlotHeight);

        /// Suggestion slot `i` (0 the best) from the bar's centre: left to right in a row, top down in a column.
        public V SlotOffset(int i) => state.Vertical
            ? new V(0, ((Predictor.Slots - 1) / 2.0 - i) * SlotRowPitch)
            : new V((i - (Predictor.Slots - 1) / 2.0) * SlotPitch, 0);

        /// Whether two elements' targets are at least Clearance apart: discs by their capture radius, boxes by
        /// their drawn edges.
        bool Clear(Item a, Item b)
        {
            V pa = Position(a.Id), pb = Position(b.Id);
            const double eps = 1e-6;
            if (a.Pad && b.Pad)
                return (pa - pb).Length >= 2 * PadRadius + Clearance - eps;
            if (a.Pad || b.Pad)
            {
                var (disc, box, pd, pbx) = a.Pad ? (a, b, pa, pb) : (b, a, pb, pa);
                V half = Size(box);
                double dx = Math.Max(Math.Abs(pd.X - pbx.X) - half.X / 2, 0), dy = Math.Max(Math.Abs(pd.Y - pbx.Y) - half.Y / 2, 0);
                return Math.Sqrt(dx * dx + dy * dy) >= PadRadius + Clearance - eps;
            }
            V sa = Size(a), sb = Size(b);
            double gx = Math.Abs(pa.X - pb.X) - (sa.X + sb.X) / 2, gy = Math.Abs(pa.Y - pb.Y) - (sa.Y + sb.Y) / 2;
            return Math.Max(gx, gy) >= Clearance - eps;
        }

        /// An element in conflict: overlapping another, or out of reach. Null if none.
        public string Conflict(IEnumerable<string> among = null)
        {
            foreach (var id in among ?? Live.Select(i => i.Id))
                if (Conflicts(id))
                    return id;
            return null;
        }

        public bool Conflicts(string id)
        {
            var a = byId[id];
            if (a.Custom && !IsLive(id))
                return false;
            // The reach bound is in the room, so a bigger keyboard reaches less far in its own metres.
            if (Position(id).Length * state.Params["keyboardScale"] > Reach)
                return true;
            foreach (var b in Live)
                if (b != a && !Clear(a, b))
                    return true;
            return false;
        }

        // The user's keys.

        /// Everything on the keyboard now: the fixed elements and the user's keys that exist.
        public IEnumerable<Item> Live => Items.Where(i => !i.Custom || IsLive(i.Id));
        public bool IsLive(string id) => state.Keys.Any(k => k.Id == id);
        public IEnumerable<string> CustomIds => state.Keys.Select(k => k.Id);
        public IReadOnlyList<string> Tokens(string id) => state.Keys.First(k => k.Id == id).Tokens;

        /// A new, empty key at the free spot nearest a third column right of the right-hand keys; null when there
        /// are MaxCustom already or no room within reach.
        public string AddCustom()
        {
            if (state.Keys.Count >= MaxCustom)
                return null;
            string id = Items.First(i => i.Custom && !IsLive(i.Id)).Id;
            state.Keys.Add(new CustomKey { Id = id, Tokens = new List<string>() });
            if (Place(id))
                return id;
            RemoveCustom(id);
            return null;
        }

        public void RemoveCustom(string id)
        {
            state.Keys.RemoveAll(k => k.Id == id);
            state.Offsets.Remove(id);
        }

        /// Adds the token at the end, or takes it out if the key has it; false when the key is full.
        public bool ToggleToken(string id, string token)
        {
            var tokens = state.Keys.First(k => k.Id == id).Tokens;
            if (tokens.Remove(token))
                return true;
            if (tokens.Count >= MaxTokens)
                return false;
            tokens.Add(token);
            return true;
        }

        // The nearest grid point to the preferred spot where the key is clear of everything and within reach.
        bool Place(string id)
        {
            V want = new V(Column + KeyWidth + Clearance + Grid, (RightKeys.Length - 1) / 2.0 * KeyPitch);
            var spots = new List<V>();
            for (int x = -60; x <= 60; x++)
                for (int y = -40; y <= 40; y++)
                    spots.Add(new V(x * Grid, y * Grid));
            spots.Sort((a, b) => (a - want).Length.CompareTo((b - want).Length));
            V was = Offset(id);
            foreach (var at in spots)
            {
                state.Offsets[id] = at;
                if (!Conflicts(id))
                    return true;
            }
            state.Offsets[id] = was;
            return false;
        }

        // After the fixed elements move back (Reset, Clear moves), the user's keys stay where they are unless
        // something now covers them; those go to the nearest free spot.
        void Settle()
        {
            foreach (var id in CustomIds.ToList())
                if (Conflicts(id))
                    Place(id);
        }

        // Undo steps: everything between Begin and End is one.

        public void Begin() => stepStart = state.Copy();

        public void End()
        {
            if (stepStart == null)
                return;
            if (!stepStart.Same(state))
            {
                undo.Add(stepStart);
                if (undo.Count > UndoSteps)
                    undo.RemoveAt(0);
                redo.Clear();
            }
            stepStart = null;
        }

        public void Step(Action change)
        {
            Begin();
            change();
            End();
        }

        public void Undo()
        {
            if (undo.Count == 0)
                return;
            redo.Add(state);
            state = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
        }

        public void Redo()
        {
            if (redo.Count == 0)
                return;
            undo.Add(state);
            state = redo[redo.Count - 1];
            redo.RemoveAt(redo.Count - 1);
        }

        public void ForgetHistory()
        {
            undo.Clear();
            redo.Clear();
            stepStart = null;
        }

        /// Clear manual offsets keeps the sliders; Reset puts back the defaults file, Mirror and Snap included.
        /// Both keep the user's keys (the user's call): those are theirs, as learned words are.
        public void ClearOffsets()
        {
            foreach (var id in state.Offsets.Keys.ToList())
                if (!byId[id].Custom)
                    state.Offsets.Remove(id);
            Settle();
        }

        public void Reset()
        {
            var keys = state.Keys.Select(k => k.Copy()).ToList();
            var at = keys.ToDictionary(k => k.Id, k => Offset(k.Id));
            state = defaults.Copy();
            foreach (var k in keys)
            {
                state.Keys.Add(k);
                state.Offsets[k.Id] = at[k.Id];
            }
            Settle();
        }

        /// A slider moved: the value, kept in range, on the grid with Snap, and short of where an overlap would
        /// begin. Returns the value taken.
        public double SetParam(string name, double value)
        {
            var s = Sliders.First(x => x.Name == name);
            value = Math.Max(s.Min, Math.Min(s.Max, value));
            double grid = s.Angle ? AngleGrid : s.Ratio ? RatioGrid : Grid;
            if (state.Snap)
                value = Math.Round(value / grid) * grid;
            double was = state.Params[name];
            state.Params[name] = value;
            if (Conflict() == null || !Valid(name, was))
                return value;
            // Back toward the last good value: on the grid with Snap, else to within a tenth of a millimetre.
            if (state.Snap)
            {
                double step = Math.Sign(was - value) * grid;
                while (Math.Abs(value - was) > grid / 2)
                {
                    value = Math.Round((value + step) / grid) * grid;
                    state.Params[name] = value;
                    if (Conflict() == null)
                        return value;
                }
                state.Params[name] = was;
                return was;
            }
            double good = was, bad = value;
            while (Math.Abs(good - bad) > 1e-4)
            {
                double mid = (good + bad) / 2;
                state.Params[name] = mid;
                if (Conflict() == null) good = mid; else bad = mid;
            }
            state.Params[name] = good;
            return good;
        }

        // Whether the layout was free of conflicts with this parameter at `value`; if it wasn't, a slider can't
        // make things worse by being refused, so it isn't.
        bool Valid(string name, double value)
        {
            double now = state.Params[name];
            state.Params[name] = value;
            bool ok = Conflict() == null;
            state.Params[name] = now;
            return ok;
        }

        // Dragging (spec: Direct manipulation).

        struct Moved
        {
            public string Id;
            public V Start;
            public bool Mirrored;
        }

        readonly List<Moved> moving = new List<Moved>();
        V anchorStart;
        Dictionary<string, V> lastValid;

        public bool Dragging => moving.Count > 0;
        /// Elements being moved, mirrored counterparts included.
        public IEnumerable<string> DragSet => moving.Select(m => m.Id);
        /// The dragged elements are in conflict where they are now: drawn red, and put back on release.
        public bool DragBlocked { get; private set; }

        /// The pad on the other hand in the mirrored slot (L1↔R2, L2↔R1, L3↔R4, L4↔R3). Function keys and the bar
        /// have none: the columns differ in length and the bar is centred.
        public string Counterpart(string id)
        {
            var i = byId[id];
            if (!i.Pad)
                return null;
            return Items.FirstOrDefault(o => o.Pad && o.Side == -i.Side && o.Slot == i.Slot)?.Id;
        }

        /// Start dragging one element (and its counterpart with Mirror on).
        public void BeginDrag(string id)
        {
            var ids = new List<string> { id };
            string twin = state.Mirror ? Counterpart(id) : null;
            StartMoving(ids, twin == null ? new List<string>() : new List<string> { twin }, id);
        }

        /// Start dragging a hand's cluster: its four pads and its function column (and the other one mirrored).
        public void BeginDragCluster(int side)
        {
            List<string> Of(int s) => Items.Where(i => i.Side == s).Select(i => i.Id).ToList();
            var own = Of(side);
            StartMoving(own, state.Mirror ? Of(-side) : new List<string>(), own[0]);
        }

        void StartMoving(List<string> ids, List<string> mirrored, string anchor)
        {
            Begin();
            moving.Clear();
            foreach (var id in ids)
                moving.Add(new Moved { Id = id, Start = Offset(id) });
            foreach (var id in mirrored)
                moving.Add(new Moved { Id = id, Start = Offset(id), Mirrored = true });
            anchorStart = Position(anchor);
            lastValid = Snapshot();
            DragBlocked = false;
        }

        Dictionary<string, V> Snapshot() => moving.ToDictionary(m => m.Id, m => Offset(m.Id));

        /// The tip has moved by (dx, dy) since the drag began.
        public void DragBy(double dx, double dy)
        {
            if (!Dragging)
                return;
            V to = anchorStart + new V(dx, dy);
            if (state.Snap)
                to = new V(Math.Round(to.X / Grid) * Grid, Math.Round(to.Y / Grid) * Grid);
            V e = to - anchorStart;
            foreach (var m in moving)
                state.Offsets[m.Id] = m.Start + (m.Mirrored ? new V(-e.X, e.Y) : e);
            DragBlocked = Conflict(DragSet) != null;
            if (!DragBlocked)
                lastValid = Snapshot();
        }

        /// Release: dropped where it is if that's allowed, else back to its last allowed spot.
        public void EndDrag()
        {
            if (!Dragging)
                return;
            if (DragBlocked)
                foreach (var kv in lastValid)
                    state.Offsets[kv.Key] = kv.Value;
            moving.Clear();
            DragBlocked = false;
            End();
        }
    }
}
