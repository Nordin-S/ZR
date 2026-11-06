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

    // A button down when tracking goes is let up after this long without a valid pose.
    public const float LostSeconds = 0.15f;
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
