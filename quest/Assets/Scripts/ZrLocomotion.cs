using UnityEngine;
using UnityEngine.SceneManagement;

/// Moving around an environment that has a ZrWalkArea. The left stick glides the user toward where the right
/// controller points; the right stick pushed forward aims a teleport arc and jumps on release, and left or right
/// snap-turns. The sticks belong to the panels while one is pointed at or held (scroll, resize, push and pull), so
/// this waits until none is. Without a controller the right hand is the stick (HandLocomotion): an upright fist, the
/// thumb pressed down aims the arc and raised jumps, the fist rolled left or right turns.
///
/// It moves the camera rig. The panels stay where they are in the world unless the user has them follow
/// (ZrDesktop.PanelsFollow); either way their poses in the panels' space, which the host keeps, stay valid. The sky is
/// infinitely far, so it and its reflections need nothing.
public class ZrLocomotion : MonoBehaviour
{
    public float glideMetersPerSecond = 2f;
    public float turnDegrees = 45f;
    // Launch speed of the teleport arc: about 6.5 m of reach on flat ground with the controller at 45 degrees.
    public float arcSpeed = 8f;
    public Material arcMaterial;
    public Color arcColor = new Color(0.25f, 0.85f, 1f);
    public Color arcBlockedColor = new Color(0.5f, 0.5f, 0.55f);

    // Stick deflections that start and re-arm a turn or a teleport, so a stick resting slightly off centre does
    // neither, and a single push turns once.
    const float Press = 0.7f, Rest = 0.3f;
    const int ArcPoints = 48;
    const float ArcStepSeconds = 0.04f;
    const int RingPoints = 32;
    const float RingRadius = 0.3f;

    OVRCameraRig rig;
    ZrDesktop desktop;
    ZrWalkArea area;
    Vector3 startPosition;
    Quaternion startRotation;
    bool turnArmed = true;
    bool aiming;
    bool targetValid;
    Vector3 target;
    LineRenderer arc, ring;
    readonly Vector3[] arcPoints = new Vector3[ArcPoints];
    readonly HandLocomotion handMove = new HandLocomotion();
    bool handReady;
    float handLogAt;

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        if (rig == null)
        {
            Debug.LogWarning("zr: locomotion has no OVRCameraRig to move");
            enabled = false;
            return;
        }
        startPosition = rig.transform.position;
        startRotation = rig.transform.rotation;
        arc = Line("zr teleport arc", ArcPoints, false);
        ring = Line("zr teleport target", RingPoints, true);
        SceneManager.activeSceneChanged += EnvironmentChanged;
        EnvironmentChanged(default, SceneManager.GetActiveScene());
    }

    void OnDestroy() => SceneManager.activeSceneChanged -= EnvironmentChanged;

    // Each environment starts where the user stood when the app started; an offset from the last one means nothing in
    // the next.
    void EnvironmentChanged(Scene from, Scene to)
    {
        rig.transform.SetPositionAndRotation(startPosition, startRotation);
        area = null;
        if (to.IsValid())
            foreach (var root in to.GetRootGameObjects())
                if (area == null && root.GetComponentInChildren<ZrWalkArea>() is ZrWalkArea a && a.user)
                    area = a;
        // Where the app started is the room's centre, and the Hub's centre is its core: arriving there put the user on
        // the core's platform, where the pet can't come (the user's call, 2026-11-10). From inside the core, onto the
        // middle of the deck straight ahead, so the user faces out with the core behind.
        if (area != null && area.inner > 0 && area.Distance(rig.centerEyeAnchor.position) < area.inner)
        {
            Vector3 ahead = Vector3.ProjectOnPlane(rig.centerEyeAnchor.forward, Vector3.up);
            if (ahead.sqrMagnitude < 1e-4f)
                ahead = Vector3.ProjectOnPlane(rig.transform.forward, Vector3.up);
            Vector3 c = area.transform.position;
            MoveHeadTo(new Vector3(c.x, 0, c.z) + ahead.normalized * ((area.inner + area.radius) / 2));
            Debug.Log($"zr: arrived on the deck, {area.Distance(rig.centerEyeAnchor.position):F2} m from the centre");
        }
        // The panels come along to the new start, laid out round the user as they were.
        if (desktop != null)
            desktop.Anchor();
        aiming = false;
        ShowArc(false);
    }

    void Update()
    {
        // A composing word on the VR keyboard has the sticks for its suggestions.
        if (area == null || (desktop != null && desktop.PanelInUse) || ZrKeyboard.TakesControls)
        {
            aiming = false;
            ShowArc(false);
            return;
        }
        if (ZrInput.IsHand)
        {
            ByHand();
            return;
        }
        const OVRInput.Controller left = OVRInput.Controller.LTouch, right = OVRInput.Controller.RTouch;
        Transform aim = rig.rightControllerAnchor;

        // Held menu button + left stick sizes the debug console's text instead.
        if (!OVRInput.Get(OVRInput.Button.Start, left))
            Glide(OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, left), aim);

        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, right);
        // The open hand menu takes the ray, so the stick shouldn't throw an arc through it.
        if (!aiming && ZrHandMenu.Covers(new Ray(aim.position, aim.forward)))
            stick = Vector2.zero;
        if (aiming)
        {
            if (stick.magnitude < Rest)
            {
                aiming = false;
                if (targetValid)
                    MoveHeadTo(target);
            }
        }
        else if (stick.y > Press && Mathf.Abs(stick.x) < stick.y)
        {
            aiming = true;
        }
        else if (Mathf.Abs(stick.x) > Press && turnArmed)
        {
            turnArmed = false;
            rig.transform.RotateAround(rig.centerEyeAnchor.position, Vector3.up, Mathf.Sign(stick.x) * turnDegrees);
        }
        if (Mathf.Abs(stick.x) < Rest)
            turnArmed = true;

        if (aiming)
            Aim(aim.position, aim.forward);
        ShowArc(aiming);
    }

    // The right hand as the stick: turning, aiming and jumping as the controller's right stick does.
    void ByHand()
    {
        bool tracked = ZrInput.RightMove(out var f, out var aim);
        var step = handMove.Update(f);
        // While the hand is anywhere near the pose, what it measured, once a second, to tune the thresholds.
        if (tracked && f.Curl >= Hands.MoveCurl - Hands.MoveLoosen && Time.time >= handLogAt)
        {
            handLogAt = Time.time + 1;
            Debug.Log($"zr: hand move: curl {f.Curl:F0}, roll {f.Roll:F0} deg, thumb {f.Thumb * 100:F1} cm, ahead {f.Ahead}, " +
                      $"ready {step.Ready}, aiming {step.Aiming}");
        }
        if (step.Ready != handReady)
            Debug.Log($"zr: hand move {(step.Ready ? "ready" : "off")}");
        handReady = step.Ready;
        Vector3 head = rig.centerEyeAnchor.position;
        if (step.Turn != 0)
        {
            rig.transform.RotateAround(head, Vector3.up, step.Turn * turnDegrees);
            ZrInput.Tick();
            Debug.Log($"zr: hand turn {(step.Turn < 0 ? "left" : "right")} (roll {f.Roll:F0} deg)");
        }
        if (step.Aiming)
            Aim(aim.position, aim.forward);
        else if (aiming && step.Jump)
        {
            Debug.Log(targetValid ? $"zr: hand teleport {Vector3.Distance(new Vector3(head.x, target.y, head.z), target):F1} m"
                                  : "zr: hand teleport off the walk area, not taken");
            if (targetValid)
                MoveHeadTo(target);
        }
        aiming = step.Aiming;
        ShowArc(aiming);
    }

    void Glide(Vector2 stick, Transform aim)
    {
        if (stick.sqrMagnitude < 0.01f)
            return;
        Vector3 forward = Vector3.ProjectOnPlane(aim.forward, Vector3.up);
        // A controller pointing straight up or down has no heading; the head's is the next best guess.
        if (forward.sqrMagnitude < 0.05f)
            forward = Vector3.ProjectOnPlane(rig.centerEyeAnchor.forward, Vector3.up);
        forward.Normalize();
        Vector3 sideways = Vector3.Cross(Vector3.up, forward);
        Vector3 head = rig.centerEyeAnchor.position;
        Vector3 to = head + (forward * stick.y + sideways * stick.x) * (glideMetersPerSecond * Time.deltaTime);
        // Gliding stops at the edges, but never pulls back a user who walked past one in the room: that would yank the
        // world around them.
        float d = area.Distance(head);
        MoveHeadTo(area.Clamp(to, Mathf.Max(area.radius, d), Mathf.Min(area.inner, d)));
    }

    void MoveHeadTo(Vector3 p)
    {
        Vector3 head = rig.centerEyeAnchor.position;
        rig.transform.position += new Vector3(p.x - head.x, 0, p.z - head.z);
    }

    /// A ballistic arc from the controller (or the hand) to the floor; the target is valid only inside the walk area.
    void Aim(Vector3 p, Vector3 forward)
    {
        Vector3 v = forward * arcSpeed;
        int n = 0;
        targetValid = false;
        arcPoints[n++] = p;
        while (n < ArcPoints)
        {
            Vector3 next = p + v * ArcStepSeconds;
            v += Physics.gravity * ArcStepSeconds;
            if (next.y <= area.Floor)
            {
                target = Vector3.Lerp(p, next, (p.y - area.Floor) / Mathf.Max(p.y - next.y, 1e-4f));
                targetValid = area.Contains(target);
                arcPoints[n++] = target;
                break;
            }
            arcPoints[n++] = p = next;
        }
        arc.positionCount = n;
        arc.SetPositions(arcPoints);
        Color c = targetValid ? arcColor : arcBlockedColor;
        arc.startColor = arc.endColor = c;
        ring.startColor = ring.endColor = c;
        for (int i = 0; i < RingPoints; i++)
        {
            float a = i * Mathf.PI * 2 / RingPoints;
            ring.SetPosition(i, target + new Vector3(Mathf.Cos(a), 0.01f, Mathf.Sin(a)) * RingRadius);
        }
    }

    void ShowArc(bool on)
    {
        if (arc == null)
            return;
        arc.enabled = on;
        ring.enabled = on && targetValid;
    }

    LineRenderer Line(string name, int points, bool loop)
    {
        var line = new GameObject(name).AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.sharedMaterial = arcMaterial;
        line.positionCount = points;
        line.loop = loop;
        line.widthMultiplier = 0.015f;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.enabled = false;
        return line;
    }
}
