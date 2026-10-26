/// What the controller does to the panel, decided on the headset alone, so switching never waits on the host
/// (ARCHITECTURE.md, input modes). Plain C# so it runs without Unity or the headset.
///
/// - Scene: the ray is free; grip on the panel grabs it.
/// - Pointer: the ray is the window's cursor; entered when the ray reaches the panel.
/// - Grab: the panel follows the controller while grip is held.
///
/// Release (B) leaves Pointer for Scene and keeps the ray out of the window until it has left the panel, so
/// the user can look around a panel without dragging its cursor along.
public class InputModes
{
    public enum Mode { Scene, Pointer, Grab }

    public const int Left = 1, Right = 2, Middle = 4;

    public struct Step
    {
        /// Window buttons to send with the ray's position, or -1 to send nothing this frame.
        public int Buttons;
        public bool GrabStarted, GrabEnded;
    }

    public Mode Current { get; private set; } = Mode.Scene;

    int held;     // window buttons the host has been told are down
    int lastRaw;  // controller buttons last frame, to see new presses
    bool lastGrip;
    bool lastRelease;
    bool suppressed;

    /// `raw` is the controller's window buttons (Left | Right | Middle) as currently pressed.
    public Step Update(bool onPanel, int raw, bool grip, bool release)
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
                Current = Mode.Scene;
                step.GrabEnded = true;
            }
            return step;
        }

        if (gripPressed && onPanel)
        {
            LeavePointer(ref step);
            Current = Mode.Grab;
            step.GrabStarted = true;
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

    void LeavePointer(ref Step step)
    {
        if (Current == Mode.Pointer && held != 0)
            step.Buttons = 0;
        held = 0;
        Current = Mode.Scene;
    }
}
