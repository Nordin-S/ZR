using System;
using System.Collections.Generic;

/// HandGestures against the spec's rules (Hands and Wrist Hub, Pinch ray), and through InputModes the way a panel
/// uses it. `run.sh` builds and runs this; it exits non-zero on any failure.
static class Tests
{
    const float Dt = 1f / 90;
    static int failed, passed;

    static int Main()
    {
        Click();
        SnapOpen();
        Drag();
        Hysteresis();
        NotConfident();
        LostMidDrag();
        LostBriefly();
        ReturnsPinched();
        ReturnsCurled();
        RightClick();
        Scroll();
        Fist();
        FistDoesNotClick();
        SwitchEnds();
        PanelClick();
        PanelLostMidDrag();
        PanelFistEdit();
        Watch();
        WatchNotAtKeyboard();
        WatchDismiss();
        Follow();
        PokePress();
        PokeNoDouble();
        PokeFromBehind();
        PokeSlides();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    /// A pinch closing and opening while the hand drifts 1 degree: one press and release, all at the frozen ray.
    static void Click()
    {
        var h = new Hand();
        h.Run(10, index: 0);
        var steps = h.Ramp(0, 1, 15, drift: 1f / 15);
        steps.AddRange(h.Ramp(1, 0, 15, drift: 1f / 15));
        Check("click: one press", Count(steps, s => s.Clicked) == 1);
        Check("click: frozen from the press until the pinch opens below 0.3", h.FrozenBetween(Hands.PressStrength, Hands.FreezeStrength));
        Check("click: up at the end", (h.Last.Raw & InputModes.Left) == 0);
    }

    /// A pinch that opens from 1 to 0 in one frame: the release still goes at the frozen ray, then it follows.
    static void SnapOpen()
    {
        var h = new Hand();
        h.Run(10, index: 0);
        h.Ramp(0, 1, 15);
        var up = h.Run(1, index: 0)[0];
        Check("snap open: released at the frozen ray", (up.Raw & InputModes.Left) == 0 && up.Freeze);
        Check("snap open: then follows", !h.Run(1, index: 0)[0].Freeze);
    }

    /// After the press, the ray follows again once it has turned 1.5 degrees: a drag.
    static void Drag()
    {
        var h = new Hand();
        h.Ramp(0, 1, 10);
        h.Run(1, index: 1, rayMoved: 1.4f);
        Check("drag: still frozen at 1.4 deg", h.Last.Freeze);
        h.Run(1, index: 1, rayMoved: 1.6f);
        Check("drag: follows past 1.5 deg", !h.Last.Freeze && (h.Last.Raw & InputModes.Left) != 0);
        h.Run(5, index: 1, rayMoved: 0);
        Check("drag: keeps following", !h.Last.Freeze);
    }

    /// Between 0.5 and 0.8 nothing changes: a half pinch doesn't press, a held one doesn't let go.
    static void Hysteresis()
    {
        var h = new Hand();
        for (int i = 0; i < 40; i++)
            h.Run(1, index: i % 2 == 0 ? 0.55f : 0.79f);
        Check("hysteresis: no press below 0.8", Count(h.log, s => s.Clicked) == 0);
        Check("hysteresis: a half pinch doesn't stop the ray", Count(h.log, s => s.Freeze) == 0);
        h.Run(1, index: 0.8f);
        for (int i = 0; i < 40; i++)
            h.Run(1, index: i % 2 == 0 ? 0.51f : 0.75f);
        Check("hysteresis: one press, held above 0.5", Count(h.log, s => s.Clicked) == 1 && (h.Last.Raw & InputModes.Left) != 0);
        h.Run(1, index: 0.5f);
        Check("hysteresis: up at 0.5", (h.Last.Raw & InputModes.Left) == 0);
    }

    static void NotConfident()
    {
        var h = new Hand { confident = false };
        h.Ramp(0, 1, 10);
        Check("low confidence: no press", Count(h.log, s => s.Clicked) == 0 && !h.Last.Confident);
    }

    /// Spec H3: tracking lost mid-drag lets go after 0.15 s, at the last ray, and a pinch on return doesn't resume.
    static void LostMidDrag()
    {
        var h = new Hand();
        h.Ramp(0, 1, 10);
        h.Run(1, index: 1, rayMoved: 3);
        int frames = 0;
        HandStep s;
        do
        {
            s = h.Step(new HandFrame { Tracked = false });
            frames++;
        } while (!s.Release && frames < 100);
        Check($"lost: released after {frames * Dt * 1000:F0} ms", s.Release && frames * Dt >= Hands.LostSeconds && frames * Dt < Hands.LostSeconds + 2 * Dt);
        Check("lost: buttons up, grip off, at the held ray", s.Raw == 0 && !s.Grip && s.Aim && s.Freeze);
        s = h.Step(new HandFrame { Tracked = false });
        Check("lost: then no ray", !s.Aim && !s.Release && s.Raw == 0);
        h.Run(5, index: 1);
        Check("lost: a pinch held on return doesn't press", Count(h.log, x => x.Clicked) == 1 && (h.Last.Raw & InputModes.Left) == 0);
        h.Run(2, index: 0);
        h.Ramp(0, 1, 10);
        Check("lost: a new pinch presses", Count(h.log, x => x.Clicked) == 2);
    }

    /// A few bad frames hold everything as it was.
    static void LostBriefly()
    {
        var h = new Hand();
        h.Ramp(0, 1, 10);
        for (int i = 0; i < 10; i++)
            h.Step(new HandFrame { Tracked = false });
        Check("brief loss: held", (h.Last.Raw & InputModes.Left) != 0 && h.Last.Freeze && !h.Last.Release);
        h.Run(1, index: 1);
        Check("brief loss: still down after", (h.Last.Raw & InputModes.Left) != 0 && Count(h.log, x => x.Release) == 0);
    }

    static void ReturnsPinched()
    {
        var h = new Hand();
        for (int i = 0; i < 20; i++)
            h.Step(new HandFrame { Tracked = false });
        h.Run(10, index: 1);
        Check("returning pinched: no press, no freeze", Count(h.log, x => x.Clicked) == 0 && !h.Last.Freeze);
    }

    /// A hand coming back curled (off a controller): no grip until it has opened, then a fist grips as usual.
    static void ReturnsCurled()
    {
        var h = new Hand();
        for (int i = 0; i < 20; i++)
            h.Step(new HandFrame { Tracked = false });
        h.Run(10, curl: 200);
        Check("returning curled: no grip", Count(h.log, x => x.Grip) == 0);
        h.Run(5, curl: 0);
        h.Run(5, curl: 200);
        Check("returning curled: a fist after it opens grips", h.Last.Grip);
    }

    /// A short middle pinch is a right click: press and release on consecutive frames, the ray frozen for both.
    static void RightClick()
    {
        var h = new Hand();
        h.Run(2, middle: 0);
        h.Run(10, middle: 0.9f);
        h.Run(3, middle: 0);
        var rights = h.log.FindAll(s => (s.Raw & InputModes.Right) != 0);
        int at = h.log.FindIndex(s => (s.Raw & InputModes.Right) != 0);
        Check("right click: one frame down", rights.Count == 1);
        Check("right click: frozen while down and on the release frame", at > 0 && h.log[at].Freeze && h.log[at + 1].Freeze);
        Check("right click: no left", Count(h.log, s => (s.Raw & InputModes.Left) != 0) == 0);
    }

    /// Middle pinch held and moved up 3 cm: two notches, hand up scrolling the content up (wheel down).
    static void Scroll()
    {
        var h = new Hand();
        h.Run(10, middle: 0.9f);
        for (int i = 1; i <= 30; i++)
            h.Run(1, middle: 0.9f, y: i * 0.001f);
        h.Run(2, middle: 0);
        int total = 0;
        foreach (var s in h.log)
            total += s.Scroll;
        Check($"scroll: 2 notches for 3 cm (got {total})", total == Hands.ScrollSign * 240);
        Check("scroll: no right click", Count(h.log, s => (s.Raw & InputModes.Right) != 0) == 0);
    }

    static void Fist()
    {
        var h = new Hand();
        h.Run(5, curl: 200);
        Check("fist: grip", h.Last.Grip);
        h.Run(5, curl: 150);
        Check("fist: held above the open curl", h.Last.Grip);
        h.Run(1, curl: 130);
        Check("fist: open", !h.Last.Grip);
    }

    /// Closing a fist can pinch the index on the way: neither while forming nor while opening is it a click.
    static void FistDoesNotClick()
    {
        var h = new Hand();
        h.Run(3, curl: 130, index: 0.9f);
        h.Run(5, curl: 220, index: 0.9f);
        h.Run(3, curl: 100, index: 0.9f);
        Check("fist: no click while it forms, holds or opens", Count(h.log, s => s.Clicked) == 0);
        h.Run(2, index: 0);
        h.Ramp(0, 1, 10);
        Check("fist: a pinch after it opens clicks", Count(h.log, s => s.Clicked) == 1);
    }

    static void SwitchEnds()
    {
        var h = new Hand();
        h.Ramp(0, 1, 10);
        var s = h.gestures.End();
        Check("switch: release with everything up", s.Release && s.Raw == 0 && !s.Grip);
    }

    /// Through InputModes, as ZrStream drives it: a pinch on the panel clicks the window.
    // Head at the origin looking along +z; a wrist ahead and a little below, its back toward the eyes.
    static readonly System.Numerics.Vector3 Head = System.Numerics.Vector3.Zero, Ahead = System.Numerics.Vector3.UnitZ;
    static readonly System.Numerics.Vector3 Wrist = new System.Numerics.Vector3(0, -0.1f, 0.3f);
    static System.Numerics.Vector3 Back(System.Numerics.Vector3 wrist) => System.Numerics.Vector3.Normalize(Head - wrist);

    /// Held 0.25 s, the menu shows, and says how long the pose had been held.
    static void Watch()
    {
        var w = new WatchPose();
        float t = 0, after = -1;
        bool shownAt20 = false;
        for (int i = 0; i < 45; i++, t += Dt)
        {
            w.Update(true, Head, Ahead, Wrist, Back(Wrist), true, false, t);
            if (w.ShownAfter >= 0) after = w.ShownAfter;
            if (i == 18) shownAt20 = w.Shown;
        }
        Check("watch: not before 0.25 s", !shownAt20);
        Check($"watch: shown after 0.25 s (got {after:F3})", w.Shown && after >= Hands.WatchHoldSeconds && after < Hands.WatchHoldSeconds + 2 * Dt);
        var palm = new WatchPose();
        for (int i = 0; i < 45; i++, t += Dt)
            palm.Update(true, Head, Ahead, Wrist, -Back(Wrist), true, false, t);
        Check("watch: palm toward the eyes (Meta's gesture) doesn't summon", !palm.Shown);
        var low = new WatchPose();
        for (int i = 0; i < 45; i++, t += Dt)
            low.Update(false, Head, Ahead, Wrist, Back(Wrist), true, false, t);
        Check("watch: not without High confidence", !low.Shown);
    }

    /// A hand at the laptop's keyboard, looked down at, faces the eyes too, but isn't a fist. A fist held as low
    /// does summon: the arm needn't come up in front of the face.
    static void WatchNotAtKeyboard()
    {
        var w = new WatchPose();
        var keyboard = new System.Numerics.Vector3(0, -0.38f, 0.3f);
        var down = new System.Numerics.Vector3(0, -0.8f, 0.6f);
        float t = 0;
        for (int i = 0; i < 90; i++, t += Dt)
            w.Update(true, Head, down, keyboard, Back(keyboard), false, false, t);
        Check("watch: not at the laptop's keyboard (no fist)", !w.Shown);
        for (int i = 0; i < 30; i++, t += Dt)
            w.Update(true, Head, down, keyboard, Back(keyboard), true, false, t);
        Check("watch: a fist as low summons", w.Shown);
        for (int i = 0; i < 90; i++, t += Dt)
            w.Update(true, Head, down, keyboard, Back(keyboard), false, false, t);
        Check("watch: once shown, the hand may open", w.Shown);
        w = new WatchPose();
        var far = new System.Numerics.Vector3(0, 0, 0.6f);
        for (int i = 0; i < 90; i++, t += Dt)
            w.Update(true, Head, Ahead, far, Back(far), true, false, t);
        Check("watch: not beyond 0.5 m", !w.Shown);
    }

    /// Broken for 0.4 s it hides; a shorter break or a finger near the menu keeps it.
    static void WatchDismiss()
    {
        var w = new WatchPose();
        float t = 0;
        void Run(int frames, bool pose, bool near)
        {
            for (int i = 0; i < frames; i++, t += Dt)
                w.Update(true, Head, Ahead, Wrist, pose ? Back(Wrist) : -Back(Wrist), true, near, t);
        }
        Run(30, true, false);
        Run(30, false, false);
        Check("dismiss: a 0.33 s break keeps it", w.Shown);
        Run(30, true, false);
        Run(90, false, true);
        Check("dismiss: kept while the finger is near", w.Shown);
        Run(40, false, false);
        Check("dismiss: hidden after 0.4 s broken", !w.Shown);
    }

    /// The menu's follow: jitter at rest shrinks to a fraction, and a moving wrist is caught up with quickly.
    static void Follow()
    {
        var f = new OneEuro(Hands.FollowMinCutoff, Hands.FollowBeta);
        var rng = new Random(1);
        float t = 0, worst = 0;
        for (int i = 0; i < 180; i++, t += Dt)
        {
            var v = f.Filter(new System.Numerics.Vector3((float)(rng.NextDouble() - 0.5) * 0.004f, 0, 0), t);
            if (i > 90) worst = Math.Max(worst, Math.Abs(v.X));
        }
        Check($"follow: 4 mm jitter held under a quarter (got {worst * 1000:F2})", worst < 0.001f);
        float lag = 0;
        for (int i = 0; i < 90; i++, t += Dt)
        {
            float x = i * Dt * 0.5f;
            lag = x - f.Filter(new System.Numerics.Vector3(x, 0, 0), t).X;
        }
        Check($"follow: 0.5 m/s trailed by under 3 cm (got {lag * 100:F1})", lag < 0.03f);
    }

    /// From in front to 8 mm deep presses once; back out to 4 mm releases.
    static void PokePress()
    {
        var p = new Poke();
        int presses = 0;
        foreach (float z in new[] { 0.05f, 0.02f, 0.01f, 0.0f, -0.004f, -0.009f, -0.012f, -0.006f })
            presses += p.Update(true, z, 3) >= 0 ? 1 : 0;
        Check("poke: one press", presses == 1 && p.Down == 3);
        p.Update(true, -0.003f, 3);
        Check("poke: released at 4 mm", p.Down < 0);
        p.Update(true, 0.02f, 2);
        Check("poke: hover within 3 cm", p.Hovered == 2);
        p.Update(true, 0.05f, 2);
        Check("poke: no hover beyond 3 cm", p.Hovered < 0);
    }

    /// Jitter about the press depth after a release, without coming back out in front, doesn't press again.
    static void PokeNoDouble()
    {
        var p = new Poke();
        int presses = 0;
        foreach (float z in new[] { 0.02f, -0.01f, -0.003f, -0.009f, -0.003f, -0.01f, 0.01f, -0.01f })
            presses += p.Update(true, z, 0) >= 0 ? 1 : 0;
        Check($"poke: no double press from jitter (got {presses}, want 2)", presses == 2);
    }

    /// A tip already behind the surface (it came from the side or behind) never presses.
    static void PokeFromBehind()
    {
        var p = new Poke();
        int presses = 0;
        foreach (float z in new[] { -0.05f, -0.03f, -0.01f, -0.02f })
            presses += p.Update(true, z, 1) >= 0 ? 1 : 0;
        Check("poke: none from behind", presses == 0);
    }

    /// A finger that touches row 3 and slides onto row 4 while pushing in presses row 3.
    static void PokeSlides()
    {
        var p = new Poke();
        int pressed = -1;
        foreach (var (z, row) in new[] { (0.02f, 3), (0.004f, 3), (-0.002f, 3), (-0.005f, 4), (-0.009f, 4) })
        {
            int r = p.Update(true, z, row);
            if (r >= 0)
                pressed = r;
        }
        Check($"poke: the row touched, not the one slid onto (got {pressed})", pressed == 3 && p.Touched == 3 && p.Under == 4);
    }

    static void PanelClick()
    {
        var h = new Hand();
        var modes = new InputModes();
        var sent = new List<int>();
        h.onStep = s =>
        {
            var m = modes.Update(onPanel: s.Aim, handle: -1, s.Raw, s.Grip, s.Release, h.time);
            if (m.Buttons >= 0 && (sent.Count == 0 || sent[^1] != m.Buttons))
                sent.Add(m.Buttons);
        };
        h.Run(3, index: 0);
        h.Ramp(0, 1, 10);
        h.Ramp(1, 0, 10);
        Check($"panel click: 0, Left, 0 (got {string.Join(",", sent)})", string.Join(",", sent) == "0,1,0");
    }

    /// Spec H3 through InputModes: button up goes out at the loss, and the panel goes back to Scene.
    static void PanelLostMidDrag()
    {
        var h = new Hand();
        var modes = new InputModes();
        int last = -1;
        h.onStep = s =>
        {
            var m = modes.Update(onPanel: s.Aim, handle: -1, s.Raw, s.Grip, s.Release, h.time);
            if (m.Buttons >= 0)
                last = m.Buttons;
        };
        h.Ramp(0, 1, 10);
        Check("panel loss: dragging", last == InputModes.Left);
        for (int i = 0; i < 20; i++)
            h.Step(new HandFrame { Tracked = false });
        Check("panel loss: button up sent", last == 0);
        Check("panel loss: back in Scene", modes.Current == InputModes.Mode.Scene);
    }

    /// A quick fist on the panel toggles Edit, as a grip tap does; a held fist carries it and goes back.
    static void PanelFistEdit()
    {
        var h = new Hand();
        var modes = new InputModes();
        h.onStep = s => modes.Update(onPanel: s.Aim, handle: -1, s.Raw, s.Grip, s.Release, h.time);
        h.Run(3);
        h.Run(10, curl: 200);
        h.Run(3, curl: 0);
        Check($"panel fist: tap toggles Edit (got {modes.Current})", modes.Current == InputModes.Mode.Edit);
        h.Run(60, curl: 200);
        Check("panel fist: held is a grab", modes.Current == InputModes.Mode.Grab);
        h.Run(3, curl: 0);
        Check($"panel fist: back to Edit after the carry (got {modes.Current})", modes.Current == InputModes.Mode.Edit);
        h.Run(10, curl: 200);
        h.Run(3, curl: 0);
        Check($"panel fist: another tap leaves Edit (got {modes.Current})", modes.Current != InputModes.Mode.Edit);
    }

    /// A tracked hand at 90 Hz.
    class Hand
    {
        public readonly HandGestures gestures = new HandGestures();
        public readonly List<HandStep> log = new List<HandStep>();
        readonly List<float> indexLog = new List<float>();
        public bool confident = true;
        public float time;
        /// Called with each step at its frame's time, as a panel would use it.
        public Action<HandStep> onStep;
        float moved;

        public HandStep Last => log[^1];

        public HandStep Step(HandFrame f)
        {
            time += Dt;
            f.Time = time;
            var s = gestures.Update(f);
            log.Add(s);
            indexLog.Add(f.Index);
            onStep?.Invoke(s);
            return s;
        }

        public List<HandStep> Run(int frames, float index = 0, float middle = 0, float curl = 0, float y = 0, float rayMoved = -1)
        {
            var steps = new List<HandStep>();
            for (int i = 0; i < frames; i++)
            {
                if (rayMoved >= 0)
                    moved = rayMoved;
                var s = Step(new HandFrame
                {
                    Tracked = true, Confident = confident, Index = index, Middle = middle, Curl = curl, Y = y,
                    RayMoved = Last0().Freeze ? moved : 0,
                });
                steps.Add(s);
            }
            return steps;
        }

        /// The index pinch from `from` to `to` over `frames`, the ray drifting `drift` degrees a frame while frozen.
        public List<HandStep> Ramp(float from, float to, int frames, float drift = 0)
        {
            var steps = new List<HandStep>();
            for (int i = 1; i <= frames; i++)
            {
                moved = Last0().Freeze ? moved + drift : 0;
                steps.Add(Step(new HandFrame
                {
                    Tracked = true, Confident = confident, Index = from + (to - from) * i / frames, RayMoved = moved,
                }));
            }
            return steps;
        }

        HandStep Last0() => log.Count > 0 ? log[^1] : default;

        /// Frozen exactly on the frames the index pinch was at least `at`.
        public bool FrozenBetween(float on, float off)
        {
            bool frozen = false;
            for (int i = 0; i < log.Count; i++)
            {
                if (indexLog[i] >= on)
                    frozen = true;
                else if (indexLog[i] < off)
                    frozen = false;
                if (log[i].Freeze != frozen)
                    return false;
            }
            return true;
        }
    }

    static int Count(List<HandStep> steps, Predicate<HandStep> p) => steps.FindAll(p).Count;

    static void Check(string name, bool ok)
    {
        if (ok)
            passed++;
        else
        {
            failed++;
            Console.WriteLine($"FAIL {name}");
        }
    }
}
