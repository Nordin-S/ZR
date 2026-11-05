using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Zr.Keyboard;

/// The spec's automated tests (Acceptance criteria) against the supplied lexicon and blocklist. `run.sh` builds
/// and runs this; it exits non-zero on any failure.
static class Tests
{
    static string dir;
    static LanguagePack pack;
    static List<(string, double)> lexicon;
    static int failed, passed;

    static int Main(string[] args)
    {
        dir = Path.Combine(args[0], "en-v1");
        var sw = Stopwatch.StartNew();
        pack = LanguagePack.Parse(File.ReadAllText(Path.Combine(dir, "pack.json")));
        lexicon = pack.Curate(File.ReadAllText(Path.Combine(dir, pack.LexiconFile)),
            File.ReadAllText(Path.Combine(dir, pack.BlocklistFile)));
        double curated = sw.Elapsed.TotalMilliseconds;
        var p = new Predictor(pack, lexicon);
        Console.WriteLine($"load + trie: {sw.Elapsed.TotalMilliseconds:F0} ms (laptop; curate {curated:F0}, trie {sw.Elapsed.TotalMilliseconds - curated:F0}), {p.WordCount} words");
        for (int round = 0; round < 3; round++)
        {
            var w = Stopwatch.StartNew();
            var l2 = pack.Curate(File.ReadAllText(Path.Combine(dir, pack.LexiconFile)), File.ReadAllText(Path.Combine(dir, pack.BlocklistFile)));
            double c2 = w.Elapsed.TotalMilliseconds;
            new Predictor(pack, l2);
            Console.WriteLine($"warm: curate {c2:F0} ms, trie {w.Elapsed.TotalMilliseconds - c2:F0} ms");
        }

        Prediction(1, "R1 L1 R2", "the", "the, i've, they, their, there");
        Prediction(2, "R1 L1", "is", "is, the, that, this, they");
        Prediction(3, "L1 R3 L3 R2", "some", "some, home, something, someone, sometimes");
        Prediction(4, "L3 R1 R2 L1 R1", "right", "right, might, rights, mighty, righteous");
        Prediction(5, "L2 R4 L4", "can", "can, law, fan, can't, land");
        Prediction(6, "R3 R3 L4 R1", "don't", "don't, doping");

        Check("7: R1 L1 R2, Backspace", () =>
        {
            var q = Fresh();
            Press(q, "R1 L1 R2");
            q.Back();
            return Same(q.Preview(), "is") ?? Same(string.Join(", ", q.Candidates()), "is, the, that, this, they");
        });
        Check("8: commit law 4 times, then L2 R4 L4", () =>
        {
            var c = new Composer(Fresh());
            for (int i = 0; i < 4; i++)
            {
                Press(c, "L2 R4 L4");
                if (!c.Pick(c.Candidates().IndexOf("law")))
                    return "law not offered";
            }
            Press(c, "L2 R4 L4");
            var got = c.Candidates();
            return Same(c.Predictor.Preview(), "law") ?? (got[0] == "law" && got[1] == "can" ? null : string.Join(", ", got));
        });
        Check("9: no match", () =>
        {
            var q = Fresh();
            Press(q, "R4 R4 R4 R4 R4 R4 R4 R4");
            return q.NoMatch && q.Preview() == null && q.Candidates().Count == 0 ? null
                : $"no match {q.NoMatch}, preview {q.Preview()}, {q.Candidates().Count} candidates";
        });
        Check("9: presses after no match still count, Backspace returns", () =>
        {
            var q = Fresh();
            Press(q, "R1 L1 R2 R4 R4 R4 R4 R4 R4 R4");
            for (int i = 0; i < 7; i++)
                q.Back();
            return Same(q.Preview(), "the");
        });

        Text(10, c => { Press(c, "R1 L1 R2"); c.Space(); }, "The ");
        Text(11, c => { c.CapsTap(0); c.CapsTap(0.2); Press(c, "R1 L1 R2"); c.Space(); }, "THE ");
        Text(12, c => { Press(c, "R1 L1 R2"); c.Punctuation('.'); }, "The. ");
        Text(14, c => c.Symbol("2"), "2");
        Check("13: Spell z y x, Space; then L3 R4 L2 offers zyx", () =>
        {
            var c = new Composer(Fresh());
            c.StartField();
            c.SpellToggle();
            foreach (char l in "zyx") c.SpellLetter(l);
            if (c.Preview() != "Zyx") return $"preview {c.Preview()}";
            c.Space();
            if (c.Spelling) return "still spelling";
            string typed = string.Concat(c.Out.Select(o => o.Text));
            if (typed != "Zyx ") return $"typed \"{typed}\"";
            Press(c, "L3 R4 L2");
            return c.Candidates().Contains("zyx") ? null : string.Join(", ", c.Candidates());
        });
        Text("Spell keeps the preview's letters to fix the end", c =>
        {
            Press(c, "R1 L1 R2"); c.SpellToggle();
            c.Backspace(); c.SpellLetter('y'); c.Space();
        }, "Thy ");
        Text("Spell: Backspace and Esc edit the spelled word, pads do nothing", c =>
        {
            c.SpellToggle(); c.SpellLetter('q'); c.Escape();
            c.SpellLetter('o'); c.SpellLetter('k'); c.SpellLetter('x'); c.Backspace(); c.Pad("R1");
            c.Punctuation('!');
        }, "Ok! ");
        Text("Spell off commits what was spelled; Enter leaves Spell", c =>
        {
            c.Prose = false;
            c.SpellToggle(); c.SpellLetter('z'); c.SpellToggle();
            c.SpellToggle(); c.SpellLetter('q'); c.Enter();
            Press(c, "R1 L1 R2"); c.Pick(0);
        }, "zq\nthe");
        Text("caps tap is Shift for one word", c =>
        {
            c.AutoCapitalize = false;
            c.CapsTap(0);
            Press(c, "R1 L1 R2"); c.Space();
            Press(c, "R1 L1 R2"); c.Space();
        }, "The the ");
        Text("sentence start after a period, i is I", c =>
        {
            Press(c, "R1 L1 R2"); c.Punctuation('.');
            Press(c, "R1"); c.Space();
            Press(c, "R1 L1"); c.Space();
        }, "The. I is ");
        Text("double space period", c => { Press(c, "R1 L1 R2"); c.Space(); c.Space(); Press(c, "R1 L1 R2"); c.Space(); }, "The. The ");
        Text("terminal: no auto-capital or auto-space, Space types one", c =>
        {
            c.Prose = false;
            Press(c, "R1 L1 R2"); c.Pick(0);
            c.Space(); c.Space();
            Press(c, "R1 L1 R2"); c.Punctuation('.');
        }, "the  the.");
        Text("Enter commits without a space and starts a field", c =>
        {
            Press(c, "R1 L1"); c.Pick(0);
            Press(c, "R1 L1 R2"); c.Enter();
            Press(c, "R1 L1 R2"); c.Space();
        }, "Is the\nThe ");
        Text("Esc clears the word, then sends Escape; Backspace edits the field", c =>
        {
            Press(c, "R1 L1 R2"); c.Escape();
            Press(c, "R1 L1"); c.Space(); c.Backspace(); c.Backspace(); c.Escape();
        }, "I<escape>");
        Text("thumbstick highlight commits its word", c => { Press(c, "R1 L1 R2"); c.MoveHighlight(1); c.MoveHighlight(1); c.PickHighlighted(); }, "They ");

        Check("pack missing a letter is refused", () => Refused(File.ReadAllText(Path.Combine(dir, "pack.json")).Replace("\"cflux\"", "\"cflu\""), "'x' is on no pad"));
        Check("letter on two pads is refused", () => Refused(File.ReadAllText(Path.Combine(dir, "pack.json")).Replace("\"it\"", "\"itx\""), "'x' is on both"));
        Check("personal word joins the lexicon", () =>
        {
            var q = Fresh();
            q.Learn("zyx");
            Press(q, "L3 R4 L2");
            return q.Candidates().Contains("zyx") ? null : string.Join(", ", q.Candidates());
        });

        Check("learned words: saved and loaded, personal words and ranking kept", () =>
        {
            var c = new Composer(Fresh());
            c.SpellToggle(); foreach (char l in "zyx") c.SpellLetter(l); c.Space();
            for (int i = 0; i < 4; i++) { Press(c, "L2 R4 L4"); c.Pick(c.Candidates().IndexOf("law")); }
            string json = c.Predictor.LearnedJson();
            if (json.Contains("\"the\"")) return "saved a word never committed";
            var q = Fresh();
            if (q.LoadLearned(json) != 2) return "loaded:\n" + json;
            Press(q, "L2 R4 L4");
            var bar = q.Candidates();
            q.Clear(); Press(q, "L3 R4 L2");
            return bar[0] == "law" && q.Candidates().Contains("zyx") ? null : string.Join(", ", bar) + " / " + string.Join(", ", q.Candidates());
        });
        Check("learned words: a bad file is refused, odd entries skipped", () =>
        {
            var q = Fresh();
            try { q.LoadLearned("[1, 2]"); return "took a list"; } catch (FormatException) { }
            int n = q.LoadLearned("{ \"words\": { \"law\": 3, \"\u00e9t\u00e9\": 2, \"can\": -1, \"fan\": \"x\" } }");
            return n == 1 && q.Revision == 1 ? null : $"took {n}";
        });

        LayoutTests();

        var timing = Fresh();
        var rng = new Random(1);
        var times = new List<double>();
        for (int i = 0; i < 5000; i++)
        {
            if (timing.Presses >= 8 || rng.Next(4) == 0)
                timing.Clear();
            var t = Stopwatch.StartNew();
            timing.Press(pack.Pads[rng.Next(8)].Id);
            timing.Candidates();
            timing.Preview();
            times.Add(t.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"press + candidates + preview (laptop): p50 {times[times.Count / 2]:F3} ms, p95 {times[times.Count * 95 / 100]:F3} ms");

        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static Predictor Fresh() => new Predictor(pack, lexicon);

    // Spec, Edit mode: the parts that are the layout model's, without the headset.
    static void LayoutTests()
    {
        string defaults = File.ReadAllText(Path.Combine(dir, "layout_defaults.json"));
        Layout L() => new Layout(pack, defaults);
        string Near(Layout l, string id, double x, double y)
        {
            var p = l.Position(id);
            return Math.Abs(p.X - x) <= 0.001 && Math.Abs(p.Y - y) <= 0.001 ? null : $"{id} at {p}, want ({x:F3}, {y:F3})";
        }

        Check("layout: defaults are the spec's spots and conflict-free", () =>
        {
            var l = L();
            return Near(l, "L1", -0.32, 0.07) ?? Near(l, "R1", 0.16, 0.07) ?? Near(l, "R4", 0.32, -0.07)
                ?? Near(l, "esc", -0.46, 0.12) ?? Near(l, "enter", 0.46, -0.09) ?? Near(l, Layout.Bar, 0, 0.21)
                ?? (l.Conflict() is string c ? $"{c} in conflict" : null);
        });
        // At the default pad size any 5 cm move of L1 breaks the spec's own clearance (0.13 m between pad
        // centres), so the spec's test is run with the smallest pads.
        Check("layout: drag L1 5 cm right, save, load: same spot", () =>
        {
            var l = L();
            l.SetParam("padCaptureRadius", 0.04);
            l.BeginDrag("L1"); l.DragBy(0.05, 0.002); l.EndDrag();
            var again = L();
            return again.Load(l.ToJson()) ? Near(again, "L1", -0.27, 0.07) : "profile refused";
        });
        Check("layout: Mirror, drag L2 3 cm left moves R1 3 cm right", () =>
        {
            var l = L();
            l.BeginDrag("L2"); l.DragBy(-0.03, 0); l.EndDrag();
            return Near(l, "L2", -0.19, 0.07) ?? Near(l, "R1", 0.19, 0.07);
        });
        Check("layout: Mirror off moves only the one", () =>
        {
            var l = L();
            l.Mirror = false;
            l.BeginDrag("L2"); l.DragBy(-0.03, 0); l.EndDrag();
            return Near(l, "R1", 0.16, 0.07);
        });
        Check("layout: drag onto a neighbour is red, back to its last valid spot on release", () =>
        {
            var l = L();
            l.BeginDrag("L1");
            l.DragBy(0.01, 0);
            l.DragBy(0.15, 0);
            if (!l.DragBlocked)
                return "not blocked on top of L2";
            l.EndDrag();
            return Near(l, "L1", -0.31, 0.07);
        });
        Check("layout: spacing after a drag keeps the offset", () =>
        {
            var l = L();
            l.BeginDrag("L1"); l.DragBy(0, 0.02); l.EndDrag();
            l.SetParam("padSpacingX", 0.20);
            return Near(l, "L1", -0.36, 0.09);
        });
        Check("layout: Snap puts a drag on the 1 cm grid", () =>
        {
            var l = L();
            l.BeginDrag("R2"); l.DragBy(0.0137, -0.0042); l.EndDrag();
            return Near(l, "R2", 0.33, 0.07);
        });
        Check("layout: a slider stops where an overlap would begin", () =>
        {
            var l = L();
            double got = l.SetParam("padSpacingX", 0.10);
            return Math.Abs(got - 0.13) < 1e-6 && l.Conflict() == null ? null : $"took {got}";
        });
        Check("layout: smaller pads let spacing go closer", () =>
        {
            var l = L();
            l.SetParam("padCaptureRadius", 0.04);
            double got = l.SetParam("padSpacingX", 0.10);
            return Math.Abs(got - 0.10) < 1e-6 ? null : $"took {got}";
        });
        Check("layout: cluster drag moves its pads and keys, mirrored", () =>
        {
            var l = L();
            l.BeginDragCluster(-1); l.DragBy(0.02, -0.01); l.EndDrag();
            return Near(l, "L3", -0.30, -0.08) ?? Near(l, "esc", -0.44, 0.11) ?? Near(l, "R4", 0.30, -0.08) ?? Near(l, "enter", 0.44, -0.10);
        });
        Check("layout: Reset is the defaults file, and Undo brings back the layout before it", () =>
        {
            var l = L();
            l.Step(() => l.SetParam("clusterGap", 0.40));
            l.BeginDrag("R3"); l.DragBy(0, -0.03); l.EndDrag();
            l.Mirror = false;
            var before = l.Current;
            l.Step(l.Reset);
            if (!l.Current.Same(l.Defaults) || !l.Mirror)
                return "reset isn't the defaults";
            l.Undo();
            return l.Current.Same(before) ? Near(l, "R3", 0.20, -0.10) : "undo didn't restore";
        });
        Check("layout: Undo and Redo step through drags and sliders", () =>
        {
            var l = L();
            l.BeginDrag("L4"); l.DragBy(0, -0.02); l.EndDrag();
            l.Step(() => l.SetParam("padSpacingY", 0.20));
            l.Undo();
            if (Math.Abs(l.Param("padSpacingY") - 0.14) > 1e-9) return "slider not undone";
            l.Undo();
            if (Near(l, "L4", -0.16, -0.07) is string a) return a;
            l.Redo(); l.Redo();
            return Near(l, "L4", -0.16, -0.12);
        });
        Check("layout: Cancel restores the layout from entry", () =>
        {
            var l = L();
            var entry = l.Current;
            l.BeginDrag("L4"); l.DragBy(0.02, 0); l.EndDrag();
            l.Step(() => l.SetParam("anchorPitchDeg", 35));
            l.Restore(entry);
            return l.Current.Same(entry) && l.Current.Same(l.Defaults) ? null : "not restored";
        });
        Check("layout: corrupt or unknown profile is refused, defaults kept", () =>
        {
            var l = L();
            bool a = l.Load("{ not json"), b = l.Load(defaults.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 9"));
            return !a && !b && l.Current.Same(l.Defaults) ? null : $"loaded: {a}, {b}";
        });
        Check("layout: a profile from before the size sliders gets them at 100%", () =>
        {
            var l = L();
            string old = defaults.Replace(",\n    \"keyboardScale\": 1.0,\n    \"labelScale\": 1.0", "").Replace("\"anchorPitchDeg\": 20", "\"anchorPitchDeg\": 30");
            return l.Load(old) && l.Param("keyboardScale") == 1 && l.Param("labelScale") == 1 && l.Param("anchorPitchDeg") == 30 ? null
                : $"{l.Param("keyboardScale")}, {l.Param("labelScale")}, {l.Param("anchorPitchDeg")}";
        });
        Check("layout: size snaps to 5% and stops at the reach bound", () =>
        {
            var l = L();
            double a = l.SetParam("labelScale", 1.23);
            l.SetParam("clusterGap", 0.50);
            l.SetParam("functionColumnOffset", 0.25);
            double b = l.SetParam("keyboardScale", 1.4);
            // Esc now sits at (-0.66, 0.12), 0.671 m out; 0.75 m of reach allows 111%, so 110% on the grid.
            return Math.Abs(a - 1.25) < 1e-9 && Math.Abs(b - 1.10) < 1e-6 ? null : $"letters {a}, keyboard {b}";
        });
        Check("layout: vertical suggestions, best on top, saved, and between the hands", () =>
        {
            var l = L();
            if (!l.SetVertical(true)) return "refused at the default spot";
            var top = l.SlotOffset(0);
            if (Math.Abs(top.X) > 1e-9 || Math.Abs(top.Y - 0.12) > 1e-9) return $"slot 0 at {top}";
            l.BeginDrag(Layout.Bar); l.DragBy(0, -0.21); l.EndDrag();
            if (l.DragBlocked || Near(l, Layout.Bar, 0, 0) is string e) return "not between the hands: " + l.Position(Layout.Bar);
            var again = L();
            return again.Load(l.ToJson()) && again.Vertical ? Near(again, Layout.Bar, 0, 0) : "not saved";
        });
        Check("layout: a column that would overlap is refused", () =>
        {
            var l = L();
            l.BeginDrag(Layout.Bar); l.DragBy(0.40, 0); l.EndDrag();
            if (l.Conflict() != null) return "row already in conflict";
            return !l.SetVertical(true) && !l.Vertical ? null : "accepted on top of R2";
        });
        Check("layout: another pack's profile keeps sliders, drops pads this one lacks", () =>
        {
            var l = L();
            string other = defaults.Replace("\"en-v1\"", "\"sv-v1\"").Replace("\"manualOffsets\": {}", "\"manualOffsets\": { \"L1\": [0.01, 0, 0], \"L9\": [0.02, 0, 0] }")
                .Replace("\"clusterGap\": 0.32", "\"clusterGap\": 0.4");
            return l.Load(other) && Math.Abs(l.Param("clusterGap") - 0.4) < 1e-9 && l.Current.Offsets.Count == 1 ? Near(l, "L1", -0.35, 0.07) : "wrong";
        });

        // The user's own keys (2026-11-05).
        Check("own keys: a new key goes next to the right column, clear of everything", () =>
        {
            var l = L();
            string id = l.AddCustom();
            if (id == null) return "no key";
            var p = l.Position(id);
            return l.Conflict() is string c ? $"{c} in conflict" : p.X > 0.5 && p.X < 0.6 ? null : $"at {p}";
        });
        Check("own keys: six at most, each clear, undo takes one back", () =>
        {
            var l = L();
            for (int i = 0; i < Layout.MaxCustom; i++)
                l.Step(() => l.AddCustom());
            if (l.AddCustom() != null) return "a seventh";
            if (l.Conflict() is string c) return $"{c} in conflict";
            l.Undo();
            return l.CustomIds.Count() == Layout.MaxCustom - 1 ? null : $"{l.CustomIds.Count()} keys";
        });
        Check("own keys: tokens toggle, eight at most, unknown ones refused on load", () =>
        {
            var l = L();
            string id = l.AddCustom();
            foreach (var t in new[] { "{", "}", "tab", "{" }) l.ToggleToken(id, t);
            if (string.Join(" ", l.Tokens(id)) != "} tab") return string.Join(" ", l.Tokens(id));
            foreach (var t in Palette.Tokens().Take(10)) l.ToggleToken(id, t);
            if (l.Tokens(id).Count != Layout.MaxTokens) return $"{l.Tokens(id).Count} tokens";
            var again = L();
            string json = l.ToJson().Replace("\"tab\"", "\"rm -rf\"");
            return again.Load(json) && !again.Tokens(id).Contains("rm -rf") && again.Tokens(id).Count == Layout.MaxTokens - 1 ? null
                : "kept " + string.Join(" ", again.Tokens(id));
        });
        Check("own keys: save and load keep the key, its spot and its symbols (quotes too)", () =>
        {
            var l = L();
            string id = l.AddCustom();
            foreach (var t in new[] { "\"", "\\", "ctrl+c" }) l.ToggleToken(id, t);
            l.BeginDrag(id); l.DragBy(0, -0.1); l.EndDrag();
            var p = l.Position(id);
            var again = L();
            return again.Load(l.ToJson()) && again.Current.Same(l.Current) ? Near(again, id, p.X, p.Y) : "differs:\n" + l.ToJson();
        });
        Check("own keys: Reset keeps them, moving one only if a default element covers it", () =>
        {
            var l = L();
            string a = l.AddCustom(), b = l.AddCustom();
            l.ToggleToken(a, "|"); l.ToggleToken(b, "~");
            var pa = l.Position(a);
            // b where Esc is by default, after Esc moved out of the way.
            l.BeginDrag("esc"); l.DragBy(0, 0.2); l.EndDrag();
            l.BeginDrag(b); l.DragBy(-0.46 - l.Position(b).X, 0.12 - l.Position(b).Y); l.EndDrag();
            if (Near(l, b, -0.46, 0.12) is string moved) return "setup: " + moved;
            l.Step(l.Reset);
            if (l.CustomIds.Count() != 2 || l.Tokens(b)[0] != "~") return "keys lost";
            if (l.Conflict() is string c) return $"{c} in conflict";
            if (Near(l, "esc", -0.46, 0.12) is string e) return e;
            if (Near(l, a, pa.X, pa.Y) is string ka) return ka;
            l.Undo();
            return Near(l, b, -0.46, 0.12);
        });
        Check("own keys: a symbol types as it is, a command commits the preview's letters first", () =>
        {
            var c = new Composer(Fresh());
            c.StartField();
            c.Prose = false;
            Press(c, "R3 R3"); c.Command("tab");
            c.Symbol("|");
            return string.Join(" ", c.Out) == "text do key tab text |" ? null : string.Join(" ", c.Out);
        });
    }

    static void Press(Predictor p, string seq) { foreach (var pad in seq.Split(' ')) p.Press(pad); }
    static void Press(Composer c, string seq) { foreach (var pad in seq.Split(' ')) c.Pad(pad); }

    static void Prediction(int n, string seq, string preview, string bar) => Check($"{n}: {seq}", () =>
    {
        var p = Fresh();
        Press(p, seq);
        return Same(p.Preview(), preview) ?? Same(string.Join(", ", p.Candidates()), bar);
    });

    static void Text(object name, Action<Composer> steps, string expected) => Check(name is int n ? $"{n}: text" : (string)name, () =>
    {
        var c = new Composer(Fresh());
        c.StartField();
        steps(c);
        var field = new System.Text.StringBuilder();
        foreach (var o in c.Out)
        {
            if (o.Text != null) field.Append(o.Text);
            else if (o.Key == "BackSpace") { if (field.Length > 0) field.Length--; }
            else if (o.Key == "Return") field.Append('\n');
            else field.Append($"<{o.Key.ToLowerInvariant()}>");
        }
        return Same(field.ToString(), expected);
    });

    static string Refused(string json, string why)
    {
        try { LanguagePack.Parse(json); return "loaded"; }
        catch (FormatException e) { return e.Message.Contains(why) ? null : e.Message; }
    }

    static string Same(string got, string want) => got == want ? null : $"got \"{got}\", want \"{want}\"";

    static void Check(string name, Func<string> test)
    {
        string problem;
        try { problem = test(); }
        catch (Exception e) { problem = e.ToString(); }
        if (problem == null) { passed++; Console.WriteLine($"ok   {name}"); }
        else { failed++; Console.WriteLine($"FAIL {name}: {problem}"); }
    }
}
