using System;

/// Every hand-tracking threshold in one place, so tuning on the headset is one file (spec: Hands and Wrist Hub, Data
/// model). Constants, not settings, until a user needs one.
public static class Hands
{
    // Index pinch is the trigger. The gap between press and release stops a half-pinch from chattering.
    public const float PressStrength = 0.8f, ReleaseStrength = 0.5f;
    // The ray stays where it was from the press until the pinch opens below FreezeStrength, so the release lands
    // where the press did. It used to freeze from FreezeStrength on the way in, as the spec says, but measured on
    // the headset (2026-11-05) the ray turned only 0.02 deg (p95 0.19) between 0.3 and the press, while 36 of 117
    // freezes were half-pinches that stopped the dot mid-aim: the user felt the freeze, and it bought nothing.
    public const float FreezeStrength = 0.3f;
    // After the press, the cursor follows again once the ray has turned this far from where it froze, so a click
    // stays a click instead of becoming a tiny drag.
    public const float FollowDegrees = 1.5f;

    // Middle pinch: shorter than this with less travel is a right click; otherwise it scrolls.
    public const float TapSeconds = 0.3f, TapTravel = 0.02f;
    // Vertical hand travel per wheel notch (120 units on the wire).
    public const float MetresPerNotch = 0.015f;
    // Hand up scrolls the content up, like dragging a page on a touch screen: wheel down on the wire, whose positive
    // is up. -1 would make it follow the stick instead.
    public const int ScrollSign = -1;

    // Fist: middle, ring and little finger each bent at least this much in all (degrees summed over their three
    // joints). A straight finger is ~0-30, a curled one 200+.
    public const float FistCurl = 180f, FistOpenCurl = 140f;
    // Fingers curling this far are a fist on its way: a pinch that closes meanwhile isn't a click.
    public const float FistFormingCurl = 120f;

    // Moving with the right hand (HandLocomotion; the user's ask, 2026-11-11, after Meta's hand locomotion): held as
    // round a controller's stick. An upright fist (middle, ring and little finger curled at least MoveCurl; loosened
    // by MoveLoosen once ready, so a stick held a while doesn't slip), the thumb on top and raised (its tip at least
    // ThumbLift from the index finger's middle joint), rolled at most MoveUpright, the knuckles ahead: held
    // MovePoseSeconds, it is ready. The thumb pressed down onto the index finger (within ThumbPress) aims a teleport
    // arc; raised again past ThumbLift, it jumps. Rolled so the thumb points left or right past TurnRoll degrees, it
    // turns once, and again only after coming back within TurnRearm. A pose broken MoveBreakSeconds (tracking, the
    // fist opening, the hand turned away) cancels it all. First guesses: ZrLocomotion logs what it measures.
    public const float MoveCurl = 150f, MoveLoosen = 30f, MoveUpright = 30f, MovePoseSeconds = 0.2f;
    public const float ThumbPress = 0.025f, ThumbLift = 0.04f, TurnRoll = 40f, TurnRearm = 20f, MoveBreakSeconds = 0.2f;

    // The phone sign (talking to iris, the user's call 2026-11-14): thumb and little finger out, the three between
    // curled, the hand by the head, as a phone held to the ear. Curled: each of index, middle and ring bent at least
    // PhoneCurl over its joints (a fist is FistCurl); out: the little finger bent at most PhoneStraight and the thumb's
    // tip PhoneThumb from the index knuckle; by the head: the palm within PhoneNear of the eyes. Held PhoneHold to
    // start, broken PhoneBreak to end, so a tracking blip doesn't cut a sentence. First guesses, logged as it starts;
    // the user's own sign came in at 25 cm, so PhoneNear went from 0.25 to 0.30 (2026-11-14).
    public const float PhoneCurl = 110f, PhoneStraight = 70f, PhoneThumb = 0.06f, PhoneNear = 0.30f;
    public const float PhoneHold = 0.2f, PhoneBreak = 0.35f;

    // A button down when tracking goes is let up after this long without a valid pose.
    public const float LostSeconds = 0.15f;

    // Palm pose (spec: Wrist hub, Summon and dismiss, changed): the left hand open with its palm up, the wrist near
    // where the head looks, at arm's length, held a moment; the hub shows over the palm. It replaced the spec's
    // watch pose (the user's call, 2026-11-06): over the back of the wrist, the right hand poking the hub covered
    // the left from the headset's cameras and the hub shook. A hand at the laptop's keyboard faces down, so it
    // needs nothing more to keep it out. Summoning takes the hand open (curl at most PalmOpenCurl); once shown,
    // the palm up alone keeps it.
    // Measured from how the user holds it (2026-11-06, the hub where they want it): the wrist 55-56 cm from the
    // eyes, 55 deg below the horizon and 66-68 deg off gaze, the head near level, the palm 29-32 deg from up. The
    // first limits (0.5 m, 50 deg) left the hub closing every few seconds. Once shown, the gaze may go further.
    public const float PalmUpDegrees = 45f, PalmOpenCurl = 60f, PalmGazeDegrees = 75f, PalmKeepGazeDegrees = 90f;
    public const float PalmNear = 0.2f, PalmFar = 0.65f, PalmBelowDegrees = 70f;
    public const float PalmHoldSeconds = 0.25f, PalmBreakSeconds = 0.4f;
    // While the right fingertip is this close, a broken pose doesn't dismiss: poking often turns the hand.
    public const float PalmKeepNear = 0.10f;

    // Poke (spec: Wrist hub, Poke), metres from a button's front surface: hover in front, press this deep after
    // coming from in front, release on coming back out to this depth.
    public const float PokeHover = 0.03f, PokePress = 0.008f, PokeRelease = 0.004f;
    // The menu stops following the wrist while the fingertip is this near its surface: a target that moves away
    // from the finger can't be hit.
    public const float PokeHoldStill = 0.06f;
    // How the menu follows the wrist (OneEuro): steady at rest (Hz), quicker the faster the wrist moves (per m/s).
    // Exponential smoothing either shook with tracking jitter or lagged behind the arm.
    public const float FollowMinCutoff = 0.8f, FollowBeta = 6f;
    // Flicking the hub's list (spec: Layout, list panel): a fingertip in front of it, within PokeHover but not
    // touching it, moving up or down this fast (m/s) starts scrolling; from then the list follows the finger.
    // Slower drift is a finger lining up a poke.
    public const float FlickSpeed = 0.25f, FlickClear = 0.005f;
}

/// Scrolling a list by flicking a fingertip up or down in front of it (spec: Wrist hub, Layout). The list follows
/// the finger once it has moved fast enough, like a touch screen, until the finger leaves the space in front.
public class Flick
{
    bool had, moving;
    float last;

    /// One frame: the fingertip's distance in front of the list's surface (null when it isn't over the list), and
    /// its height. Returns how far the list moves (metres, up positive).
    public float Update(float? front, float y, float dt)
    {
        bool over = front is float f && f >= Hands.FlickClear && f <= Hands.PokeHover;
        if (!over)
        {
            had = moving = false;
            return 0;
        }
        float d = had ? y - last : 0;
        bool was = had;
        (had, last) = (true, y);
        if (!was || dt <= 0)
            return 0;
        if (!moving && Math.Abs(d) / dt >= Hands.FlickSpeed)
            moving = true;
        return moving ? d : 0;
    }
}

/// The phone sign by the head, held: talking to iris (Hands.Phone*). Plain C# so it runs without Unity (HandsTests/).
public class PhoneSign
{
    /// Talking, by the sign.
    public bool On { get; private set; }

    float holdingSince = -1, brokenSince = -1;

    /// One frame for one hand: its three middle fingers' bends (index, middle, ring), the little finger's, how far
    /// the thumb tip is from the index knuckle (m), and the palm from the eyes (m); `tracked` false for no hand.
    public static bool Pose(bool tracked, float index, float middle, float ring, float little, float thumb, float head) =>
        tracked && index >= Hands.PhoneCurl && middle >= Hands.PhoneCurl && ring >= Hands.PhoneCurl
        && little <= Hands.PhoneStraight && thumb >= Hands.PhoneThumb && head <= Hands.PhoneNear;

    public bool Update(bool pose, float time)
    {
        if (pose)
        {
            brokenSince = -1;
            if (holdingSince < 0)
                holdingSince = time;
            if (!On && time - holdingSince >= Hands.PhoneHold)
                On = true;
        }
        else
        {
            holdingSince = -1;
            if (On)
            {
                if (brokenSince < 0)
                    brokenSince = time;
                if (time - brokenSince >= Hands.PhoneBreak)
                    On = false;
            }
        }
        return On;
    }
}

/// The palm pose that summons the hub over the left palm, and its dismissal (spec: Wrist hub, Summon and dismiss,
/// changed to the palm). Plain C# on vectors so it runs without Unity (HandsTests/); y is up.
public class PalmPose
{
    /// The hub is shown, by the pose.
    public bool Shown { get; private set; }
    /// Set on the frame it is shown: how long since the pose began (spec W1 counts from there).
    public float ShownAfter { get; private set; } = -1;

    float holdingSince = -1, brokenSince = -1;

    /// One frame. `back` is the back of the hand's outward normal, `open` the hand is open, `fingerNear` the right
    /// fingertip is near the hub.
    public bool Update(bool confident, System.Numerics.Vector3 head, System.Numerics.Vector3 headForward,
        System.Numerics.Vector3 wrist, System.Numerics.Vector3 back, bool open, bool fingerNear, float time)
    {
        ShownAfter = -1;
        bool pose = confident && Why(head, headForward, wrist, back, Shown) == null;
        // To summon, open all along; to stay, the pose alone.
        bool summoning = pose && open;
        if (pose && (Shown || summoning))
        {
            brokenSince = -1;
            if (holdingSince < 0)
                holdingSince = time;
            if (!Shown && time - holdingSince >= Hands.PalmHoldSeconds)
            {
                Shown = true;
                ShownAfter = time - holdingSince;
            }
        }
        else
        {
            holdingSince = -1;
            if (Shown && !fingerNear && !pose)
            {
                if (brokenSince < 0)
                    brokenSince = time;
                if (time - brokenSince >= Hands.PalmBreakSeconds)
                    Shown = false;
            }
            else
                brokenSince = -1;
        }
        return Shown;
    }

    /// Closed some other way (the menu button): the pose must be made afresh to show it again.
    public void Hide()
    {
        Shown = false;
        holdingSince = brokenSince = -1;
    }

    /// Null if the pose holds, else which part of it doesn't (for the log). `shown`: the hub is up, and the gaze
    /// may have gone to it.
    public static string Why(System.Numerics.Vector3 head, System.Numerics.Vector3 headForward,
        System.Numerics.Vector3 wrist, System.Numerics.Vector3 back, bool shown)
    {
        var toWrist = wrist - head;
        float distance = toWrist.Length();
        if (distance < Hands.PalmNear || distance > Hands.PalmFar)
            return $"wrist {distance:F2} m from the head";
        var dir = toWrist / distance;
        double below = Math.Asin(Math.Clamp(dir.Y, -1, 1)) * 180 / Math.PI;
        if (below < -Hands.PalmBelowDegrees)
            return $"wrist {below:F0} deg from the horizon";
        double gaze = Degrees(dir, headForward);
        if (gaze > (shown ? Hands.PalmKeepGazeDegrees : Hands.PalmGazeDegrees))
            return $"wrist {gaze:F0} deg off gaze";
        // The palm, opposite the back of the hand, faces up.
        double up = Degrees(-back, System.Numerics.Vector3.UnitY);
        return up <= Hands.PalmUpDegrees ? null : $"palm {up:F0} deg from up";
    }

    static double Degrees(System.Numerics.Vector3 a, System.Numerics.Vector3 b)
    {
        float d = System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(a), System.Numerics.Vector3.Normalize(b));
        return Math.Acos(Math.Clamp(d, -1, 1)) * 180 / Math.PI;
    }
}

/// One fingertip poking a column of buttons (spec: Wrist hub, Poke). `front` is the tip's distance in front of the
/// buttons' surface (negative: pushed through), `button` the one under it (-1: none).
public class Poke
{
    /// Within hover range in front of this button, or holding it down.
    public int Hovered { get; private set; } = -1;
    /// Held down, and how deep (for drawing it sunk).
    public int Down { get; private set; } = -1;
    public float Depth { get; private set; }

    // The tip has been in front of the surface since the last press: only then can it press, so a tip that comes
    // in from the side or behind, or jitters around the press depth, doesn't.
    bool armed;
    // Last frame's depth: a press crosses PokePress going deeper, not a tip already behind the surface.
    float last = float.MaxValue;
    /// The button under the tip where it crossed the surface on its way to the last press, and the one under it at
    /// the press: they differ when the finger slid while pushing in.
    public int Touched { get; private set; } = -1;
    public int Under { get; private set; } = -1;
    // The button under the tip where it crossed the surface: what a press counts, not the button under it 8 mm in.
    // A finger coming in at an angle slid onto the next 2.4 cm row on the way (W3, 2026-11-06: 4 misses of 50,
    // all one row off).
    int touched = -1;

    /// One frame; returns the button pressed this frame, or -1.
    public int Update(bool hasTip, float front, int button)
    {
        Hovered = -1;
        Depth = 0;
        float before = last;
        last = hasTip ? front : float.MaxValue;
        if (!hasTip)
        {
            armed = false;
            Down = -1;
            touched = -1;
            return -1;
        }
        if (Down >= 0)
        {
            if (front >= -Hands.PokeRelease)
                Down = -1;
            else
            {
                Hovered = Down;
                Depth = -front;
                return -1;
            }
        }
        if (front > 0)
        {
            armed = true;
            touched = -1;
            if (front <= Hands.PokeHover)
                Hovered = button;
            return -1;
        }
        if (armed && touched < 0 && before > 0)
            touched = button;
        if (front <= -Hands.PokePress && before > -Hands.PokePress && armed)
        {
            armed = false;
            int pressed = touched >= 0 ? touched : button;
            Touched = touched;
            Under = button;
            touched = -1;
            if (pressed < 0)
                return -1;
            Down = Hovered = pressed;
            Depth = -front;
            return pressed;
        }
        return -1;
    }
}

/// One frame of one tracked hand, as the headset reads it.
public struct HandFrame
{
    /// Tracked, with a valid pointer pose (the aim ray).
    public bool Tracked;
    /// Tracking confidence High. Gestures start only then; one in progress carries on through Low.
    public bool Confident;
    /// Pinch strengths 0-1.
    public float Index, Middle;
    /// The least curl of middle, ring and little finger, in degrees (Hands.FistCurl).
    public float Curl;
    /// The hand's position in metres (any fixed frame; only differences are used). Y is up.
    public float X, Y, Z;
    /// While the ray is frozen: degrees between the ray now and where it froze.
    public float RayMoved;
    public float Time;
}

/// What a hand does this frame, in the terms the controller already uses (InputModes.Update), plus the ray.
public struct HandStep
{
    /// Window buttons as currently pressed (InputModes.Left | Right | Middle).
    public int Raw;
    public bool Grip, Release;
    /// The ray is usable: tracked, or briefly lost and held where it was. Without it nothing is pointed at.
    public bool Aim;
    /// Keep the ray where it was when this turned on (pinch drift, and tracking briefly lost).
    public bool Freeze;
    /// The ray is worth showing: tracked with High confidence.
    public bool Confident;
    /// Wheel units (1/120 notch) to scroll this frame; positive is up, as on the wire.
    public int Scroll;
    /// How far the index pinch has closed toward a press, 0-1, for the ring round the dot.
    public float Pinch;
    /// Index pinch pressed this frame (for the click's tick).
    public bool Clicked;
}

/// Turns hand frames into buttons, grip and release (spec: Hands, Pinch ray). Plain C# so it runs without Unity or
/// the headset (HandsTests/).
///
/// - Index pinch is Left. The ray freezes as the pinch starts closing and follows again only once it turns
///   Hands.FollowDegrees after the press.
/// - Middle pinch: a tap is a Right click; held and moved it scrolls. The ray stays frozen meanwhile, so the click
///   or the scroll goes where the user pointed.
/// - A fist is grip.
/// - Tracking lost for Hands.LostSeconds is a release, with every button up, at the ray where it was last seen. A
///   pinch still closed when tracking comes back doesn't press until it has opened.
public class HandGestures
{
    bool indexDown, middleDown, fist;
    // Pinches already closed when they couldn't press (tracking returning, a fist opening): not a press until open.
    // The same for a fist once tracking returns: a hand coming off a controller is still curled round it (H4: it
    // grabbed the panel 0.3 s after the controller was put down).
    bool indexLatched, middleLatched, fistLatched;
    bool indexFrozen, freezeArmed = true;
    float middleAt, middleX, middleY, middleZ;
    bool scrolling;
    int scrollSent;
    bool rightPulse;
    float lostAt = -1;
    bool released;

    public HandStep Update(HandFrame f)
    {
        var step = new HandStep();
        if (!f.Tracked)
            return Lost(f.Time);
        lostAt = -1;
        released = false;
        step.Aim = true;
        step.Confident = f.Confident;

        // A right click is a press and a release one frame apart, both at the frozen ray.
        bool rightUp = rightPulse;
        if (rightPulse)
        {
            rightPulse = false;
            MiddleUp();
        }

        bool forming = f.Curl >= Hands.FistFormingCurl;
        if (fistLatched && f.Curl <= Hands.FistOpenCurl)
            fistLatched = false;
        if (fist ? f.Curl <= Hands.FistOpenCurl : f.Curl >= Hands.FistCurl && f.Confident && !fistLatched && !indexDown && !middleDown)
        {
            fist = !fist;
            if (!fist)
            {
                // The index and middle fingers pass by the thumb as the fist opens.
                indexLatched = f.Index > Hands.ReleaseStrength;
                middleLatched = f.Middle > Hands.ReleaseStrength;
            }
        }

        if (indexLatched && f.Index <= Hands.ReleaseStrength)
            indexLatched = false;
        if (middleLatched && f.Middle <= Hands.ReleaseStrength)
            middleLatched = false;

        // Index pinch, the trigger.
        bool wasFrozen = indexFrozen;
        if (f.Index < Hands.FreezeStrength)
        {
            freezeArmed = true;
            indexFrozen = false;
        }
        else if (freezeArmed && f.Index >= Hands.PressStrength && !indexLatched && !fist && !middleDown)
        {
            freezeArmed = false;
            indexFrozen = true;
        }
        // A pinch that opens fast passes 0.5 and 0.3 in one frame. The release still goes at the frozen ray, or
        // the window gets a press here and a release there: a drag (measured, 43 of 82 releases on the headset).
        bool leftUp = false;
        if (indexDown)
        {
            if (f.Index <= Hands.ReleaseStrength)
            {
                indexDown = false;
                leftUp = wasFrozen;
            }
            else if (indexFrozen && f.RayMoved >= Hands.FollowDegrees)
                indexFrozen = false;
        }
        else if (f.Index >= Hands.PressStrength && f.Confident && !indexLatched && !fist && !forming && !middleDown)
        {
            indexDown = true;
            step.Clicked = true;
        }

        // Middle pinch: right click or scroll.
        if (middleDown && !rightPulse)
        {
            float travel = Distance(f.X - middleX, f.Y - middleY, f.Z - middleZ);
            if (!scrolling && (f.Time - middleAt >= Hands.TapSeconds || travel >= Hands.TapTravel))
                scrolling = true;
            if (f.Middle <= Hands.ReleaseStrength)
            {
                if (scrolling)
                    MiddleUp();
                else
                    rightPulse = true;
            }
            else if (scrolling)
            {
                int total = (int)(Hands.ScrollSign * (f.Y - middleY) / Hands.MetresPerNotch * 120f);
                step.Scroll = total - scrollSent;
                scrollSent = total;
            }
        }
        else if (!middleDown && f.Middle >= Hands.PressStrength && f.Confident && !middleLatched && !fist && !forming
                 && !indexDown && f.Index < Hands.FreezeStrength)
        {
            middleDown = true;
            middleAt = f.Time;
            (middleX, middleY, middleZ) = (f.X, f.Y, f.Z);
            scrolling = false;
            scrollSent = 0;
        }

        step.Raw = (indexDown ? InputModes.Left : 0) | (rightPulse ? InputModes.Right : 0);
        step.Grip = fist;
        step.Freeze = indexFrozen || leftUp || middleDown || rightUp;
        step.Pinch = indexDown ? 1 : Math.Clamp((f.Index - Hands.FreezeStrength) / (Hands.PressStrength - Hands.FreezeStrength), 0, 1);
        if (indexLatched || fist)
            step.Pinch = 0;
        return step;
    }

    /// The hand stopped driving input (tracking lost, or a controller took over): let everything go at once, as a
    /// release. The next pinches must open before they press.
    public HandStep End()
    {
        Reset();
        indexLatched = middleLatched = fistLatched = true;
        released = true;
        return new HandStep { Release = true, Aim = true, Freeze = true };
    }

    HandStep Lost(float time)
    {
        if (released)
            return new HandStep();
        if (lostAt < 0)
            lostAt = time;
        if (time - lostAt < Hands.LostSeconds)
        {
            // Briefly lost: hold everything where it was, so a bad frame neither lets go nor moves anything.
            return new HandStep
            {
                Raw = (indexDown ? InputModes.Left : 0) | (rightPulse ? InputModes.Right : 0),
                Grip = fist,
                Aim = true,
                Freeze = true,
            };
        }
        return End();
    }

    void MiddleUp()
    {
        middleDown = false;
        scrolling = false;
        scrollSent = 0;
    }

    void Reset()
    {
        indexDown = middleDown = fist = false;
        indexFrozen = false;
        freezeArmed = true;
        scrolling = false;
        scrollSent = 0;
        rightPulse = false;
    }

    static float Distance(float x, float y, float z) => (float)Math.Sqrt(x * x + y * y + z * z);
}

/// The One Euro filter (Casiez et al., CHI 2012) for a position: a low-pass whose cutoff rises with speed, so it
/// is steady when held and quick when moved. Speed is smoothed at DerivativeCutoff.
public class OneEuro
{
    readonly float minCutoff, beta;
    const float DerivativeCutoff = 1f;
    System.Numerics.Vector3 value;
    float speed, last;
    bool started;

    public OneEuro(float minCutoff, float beta) => (this.minCutoff, this.beta) = (minCutoff, beta);

    /// Start again from the next value (the menu just opened).
    public void Reset() => started = false;

    public System.Numerics.Vector3 Filter(System.Numerics.Vector3 v, float time)
    {
        if (!started || time <= last)
        {
            started = true;
            (value, speed, last) = (v, 0, time);
            return value;
        }
        float dt = time - last;
        last = time;
        speed += Alpha(DerivativeCutoff, dt) * ((v - value).Length() / dt - speed);
        value += Alpha(minCutoff + beta * speed, dt) * (v - value);
        return value;
    }

    static float Alpha(float cutoff, float dt) => 1f / (1f + 1f / (2f * (float)Math.PI * cutoff * dt));
}

/// The right hand's pose for moving, each frame (HandLocomotion).
public struct MoveFrame
{
    public bool Tracked;
    /// The least curl of middle, ring and little finger, in degrees (Hands.FistCurl).
    public float Curl;
    /// Degrees the fist is rolled from upright: positive with the thumb to the left (palm turning down).
    public float Roll;
    /// The knuckles point ahead, the way the head looks, not up, down or back.
    public bool Ahead;
    /// Metres from the thumb's tip to the index finger's middle joint.
    public float Thumb;
    public float Time;
}

/// What moving with the hand does this frame: ready (the pose held), aiming the arc, jumping to it, turning (-1 left,
/// 1 right).
public struct MoveStep
{
    public bool Ready, Aiming, Jump;
    public int Turn;
}

/// The right hand held as round a controller's stick moves the user: the thumb pressed down aims a teleport and
/// raised jumps; the fist rolled left or right turns (Hands.MoveCurl and the rest). Plain C# (HandsTests/).
public class HandLocomotion
{
    bool ready, aiming, turnArmed = true;
    float poseSince = -1, brokenSince = -1;

    public MoveStep Update(MoveFrame f)
    {
        bool fist = f.Tracked && f.Ahead && f.Curl >= (ready ? Hands.MoveCurl - Hands.MoveLoosen : Hands.MoveCurl);
        if (!fist)
        {
            if (brokenSince < 0)
                brokenSince = f.Time;
            if (f.Time - brokenSince >= Hands.MoveBreakSeconds)
            {
                ready = aiming = false;
                turnArmed = true;
                poseSince = -1;
            }
            return new MoveStep { Ready = ready, Aiming = aiming };
        }
        brokenSince = -1;
        var step = new MoveStep();
        float roll = Math.Abs(f.Roll);
        if (!ready)
        {
            // Upright with the thumb raised, held a moment: a fist made with the thumb already down never aims.
            if (roll > Hands.MoveUpright || f.Thumb < Hands.ThumbLift)
                poseSince = -1;
            else if (poseSince < 0)
                poseSince = f.Time;
            else if (f.Time - poseSince >= Hands.MovePoseSeconds)
                ready = true;
        }
        else if (aiming)
        {
            if (f.Thumb >= Hands.ThumbLift)
            {
                aiming = false;
                step.Jump = true;
            }
        }
        else if (!turnArmed)
            turnArmed = roll <= Hands.TurnRearm;
        else if (roll >= Hands.TurnRoll)
        {
            step.Turn = f.Roll > 0 ? -1 : 1;
            turnArmed = false;
        }
        else if (roll <= Hands.MoveUpright && f.Thumb <= Hands.ThumbPress)
            aiming = true;
        step.Ready = ready;
        step.Aiming = aiming;
        return step;
    }
}
