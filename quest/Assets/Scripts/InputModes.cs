/// What the controller does to the panel, decided on the headset alone, so switching never waits on the host
/// (ARCHITECTURE.md, input modes). Plain C# so it runs without Unity or the headset.
///
/// - Scene: the ray is free; grip on the panel grabs it.
/// - Pointer: the ray is the window's cursor; entered when the ray reaches the panel.
/// - Grab: the panel follows the controller while grip is held.
/// - Edit: the panel's handles are out. Trigger on a handle drags it (resizing the window), trigger on the
///   window drags the panel; trigger anywhere else, or B, leaves.
///
/// A short tap of grip toggles Edit; holding grip carries the panel and then returns to where it was grabbed
/// from. Release (B) leaves Pointer for Scene and keeps the ray out of the window until it has left the panel, so
/// the user can look around a panel without dragging its cursor along.
public class InputModes
{
    public enum Mode { Scene, Pointer, Grab, Edit }

    public const int Left = 1, Right = 2, Middle = 4;
    /// Grip released sooner than this after its press is a tap.
    public const float TapSeconds = 0.25f;

    public struct Step
    {
        /// Window buttons to send with the ray's position, or -1 to send nothing this frame.
        public int Buttons;
        public bool GrabStarted, GrabEnded;
        public bool DragStarted, DragEnded;
    }

    public Mode Current { get; private set; } = Mode.Scene;
    /// In Edit mode, whether trigger is dragging something, and what: a handle's index, or -1 for the panel.
    public bool Dragging { get; private set; }
    public int DragHandle { get; private set; } = -1;

    int held;     // window buttons the host has been told are down
    int lastRaw;  // controller buttons last frame, to see new presses
    bool lastGrip;
    bool lastRelease;
    bool suppressed;
    float gripPressedAt;
    bool editBeforeGrab;

    /// `handle` is the Edit-mode handle under the ray, or -1. `raw` is the controller's window buttons
    /// (Left | Right | Middle) as currently pressed; Left is the trigger. `time` in seconds, for telling taps.
    public Step Update(bool onPanel, int handle, int raw, bool grip, bool release, float time)
    {
        var step = new Step { Buttons = -1 };
        bool gripPressed = grip && !lastGrip, releasePressed = release && !lastRelease;
        int newPresses = raw & ~lastRaw;
        lastGrip = grip;
        lastRelease = release;
        lastRaw = raw;

        if (Current == Mode.Grab)
        {
            if (!grip)
            {
                step.GrabEnded = true;
                bool tap = time - gripPressedAt < TapSeconds;
                // A tap toggles Edit; after a hold the panel goes back to the mode it was grabbed from.
                Current = tap != editBeforeGrab ? Mode.Edit : Mode.Scene;
                // Leaving Edit with the ray on the panel shouldn't drop straight into its window.
                if (tap && editBeforeGrab)
                    suppressed = true;
            }
            return step;
        }

        if (gripPressed && (onPanel || (Current == Mode.Edit && handle >= 0)))
        {
            editBeforeGrab = Current == Mode.Edit;
            if (Dragging)
                EndDrag(ref step);
            LeavePointer(ref step);
            Current = Mode.Grab;
            gripPressedAt = time;
            step.GrabStarted = true;
            return step;
        }

        if (Current == Mode.Edit)
        {
            if (Dragging)
            {
                if ((raw & Left) == 0)
                    EndDrag(ref step);
                return step;
            }
            if (releasePressed)
            {
                Current = Mode.Scene;
                suppressed = true;
            }
            else if ((newPresses & Left) != 0)
            {
                if (handle >= 0 || onPanel)
                {
                    Dragging = true;
                    DragHandle = handle;
                    step.DragStarted = true;
                }
                else
                {
                    Current = Mode.Scene;
                }
            }
            return step;
        }

        if (releasePressed && Current == Mode.Pointer)
        {
            LeavePointer(ref step);
            suppressed = true;
            return step;
        }

        if (!onPanel)
            suppressed = false;
        if (Current == Mode.Scene && onPanel && !suppressed)
            Current = Mode.Pointer;
        if (Current != Mode.Pointer)
            return step;

        // A press counts only if it starts on the panel; once held it follows the ray off the edge, so a drag
        // can end outside (the host clamps it to the window).
        int before = held;
        held = raw & (held | (onPanel ? newPresses : 0));
        // Off the panel only a drag in progress is sent, including the release that ends it.
        if (onPanel || held != 0 || before != 0)
            step.Buttons = held;
        if (!onPanel && held == 0)
            Current = Mode.Scene;
        return step;
    }

    void EndDrag(ref Step step)
    {
        Dragging = false;
        DragHandle = -1;
        step.DragEnded = true;
    }

    void LeavePointer(ref Step step)
    {
        if (Current == Mode.Pointer && held != 0)
            step.Buttons = 0;
        held = 0;
        Current = Mode.Scene;
    }
}
