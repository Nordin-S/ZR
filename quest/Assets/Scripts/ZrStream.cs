using System;
using UnityEngine;

/// Shows one streamed window on an OVROverlay quad, points at it, and moves and resizes it with the right controller. The native plugin
/// (dev.zr.Stream) owns the socket and the decoder; this sizes the panel from the stream, hands the overlay's
/// Android surface to the plugin, and passes on where the ray hits the panel.
[RequireComponent(typeof(OVROverlay))]
public class ZrStream : MonoBehaviour
{
    public string host = "127.0.0.1"; // ZrDesktop sets it, and the key, when it clones this panel for a window
    [HideInInspector] public string key;
    public int port = 7600;
    [HideInInspector] public int windowId; // set by ZrDesktop when it clones this panel for a window
    // Called when the user has finished moving or resizing the panel, so its pose can be kept for next time.
    public Action<ZrStream> Placed;
    // Panel size per logical window pixel, so text keeps one physical size whatever the window's size or monitor
    // scale. A 1920-wide window comes out 1.2 m wide.
    public float metersPerPixel = 0.000625f;
    // Full thumbstick deflection scrolls this many wheel notches per second.
    public float notchesPerSecond = 12f;
    // While the panel is grabbed, full thumbstick deflection grows or shrinks the window this fast.
    public float resizePixelsPerSecond = 600f;
    // While the panel is grabbed, full left-stick deflection pushes it away or pulls it in this fast, within these
    // distances from the controller.
    public float depthMetersPerSecond = 1.5f;
    public float minDepth = 0.25f, maxDepth = 8f;
    // The window as an underlay, behind the scene, seen through a hole the panel punches in the eye buffer
    // (zr/PanelHole): controllers and the environment's objects then show in front of it where they are nearer.
    // Off: an overlay, over everything in the scene, the way panels were drawn until P8.
    public bool underlay = true;

    OVROverlay overlay;
    GameObject hole;
    /// The hole the panel punches, while it does: where a window is, with nothing of it (ZrPetEyes).
    public Renderer Hole => hole != null && hole.activeInHierarchy ? hole.GetComponent<Renderer>() : null;
    AndroidJavaObject stream;
    long shownSize; // the plugin's packed stream size the overlay was built for
    long shownCrop;
    bool surfaceGiven;

    OVRCameraRig rig;
    Vector2 sentUV = new Vector2(-1, -1);
    int sentButtons;
    readonly InputModes modes = new InputModes();
    // The panel's centre relative to the controller while grabbed; its rotation isn't kept, see Carry.
    Vector3 grabPosition;
    // A handle drag: where the ray first hit the panel's plane, and the window's logical size then.
    Vector3 dragFrom;
    Vector2 dragSize;
    // The sides a handle drag doesn't move stay put: each new size from the host is placed from this point (the
    // panel's side or corner opposite the handle) toward the handle's side, until the panel is moved again.
    bool anchored;
    Vector3 anchor;
    Vector2 anchorSide;
    ZrPanelFrame frame;
    Vector2 scrollCarry; // hi-res wheel units not sent yet
    readonly PanelResize resize = new PanelResize();
    // A smaller window size to ask for, because the decoder couldn't start at the current one; sent once a
    // connection is up (between failed sessions there is none).
    Vector2Int shrinkTo;
    float previewUntil;

    /// The user lets AI see this window (ZrDesktop, from the host); the frame shows a marker while it does.
    public bool AiVisible;

    /// The panel the ray last entered: where the VR keyboard types (ZrKeyboard).
    public static ZrStream Target { get; private set; }

    /// VR keyboard text and keys for this window (proto/wire.md, TEXT and KEY); false if they couldn't be sent.
    public bool TypeText(string text) => stream != null && stream.Call<bool>("text", text);
    public bool PressKey(string combo) => stream != null && stream.Call<bool>("key", combo);

    /// Pointed at, held or being edited: the controller's sticks are this panel's.
    public bool InUse => modes.Current != InputModes.Mode.Scene;
    /// The user works this panel: pointing into it (the companions spec's "working a panel").
    public bool Working => modes.Current == InputModes.Mode.Pointer;

    void Start()
    {
        overlay = GetComponent<OVROverlay>();
        // Behind the debug console, the headset's pointer and the hand menu, which stay overlays; as an underlay it
        // is in front of passthrough, which OVRPassthroughLayer puts at the back of the underlays.
        overlay.compositionDepth = ZrHandMenu.CompositionDepth + 1;
        var holeShader = ZrPanelTheme.Current.holeShader;
        if (underlay && holeShader == null)
            Debug.LogWarning("zr: panel theme has no hole shader; panels stay overlays");
        underlay &= holeShader != null;
        overlay.currentOverlayType = underlay ? OVROverlay.OverlayType.Underlay : OVROverlay.OverlayType.Overlay;
        if (underlay)
        {
            // The panel's own quad (-0.5..0.5, scaled to the panel), where the overlay shows the window.
            hole = new GameObject("hole");
            hole.transform.SetParent(transform, false);
            hole.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            var r = hole.AddComponent<MeshRenderer>();
            r.sharedMaterial = new Material(holeShader);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            hole.SetActive(false);
        }
        frame = gameObject.AddComponent<ZrPanelFrame>();
        // The external surface's size is fixed when the layer is created, so the overlay waits for HELLO.
        overlay.enabled = false;
        rig = FindFirstObjectByType<OVRCameraRig>();
#if UNITY_ANDROID && !UNITY_EDITOR
        stream = new AndroidJavaObject("dev.zr.Stream", host, port, windowId, key);
        stream.Call("start");
#endif
    }

    void Update()
    {
        if (stream == null)
            return;
        string error;
        while ((error = stream.Call<string>("takeError")) != null)
            Debug.LogWarning($"zr: window {windowId}: {error}");
        ShrinkIfDecoderFull();
        long size = stream.Call<long>("getSize");
        if (size == 0)
            return;
        if (size != shownSize)
        {
            if (overlay.enabled)
            {
                // The plugin released its decoder before publishing the new size, so the old surface can go.
                overlay.enabled = false;
                // OVROverlay only fetches the layer's surface while this is zero, and keeps it across a disable.
                overlay.externalSurfaceObject = IntPtr.Zero;
                surfaceGiven = false;
                shownCrop = 0;
                return; // recreate next frame, once the old layer is gone
            }
            int w = (int)((size >> 48) & 0xffff), h = (int)((size >> 32) & 0xffff);
            int logicalW = (int)((size >> 16) & 0xffff), logicalH = (int)(size & 0xffff);
            overlay.isExternalSurface = true;
            overlay.externalSurfaceWidth = w;
            overlay.externalSurfaceHeight = h;
            // Height from the buffer's aspect, so pixels stay square even where logical size was rounded.
            float widthMeters = logicalW * metersPerPixel;
            float heightMeters = widthMeters * h / w;
            transform.localScale = new Vector3(widthMeters, heightMeters, 1);
            frame.SetSize(widthMeters, heightMeters);
            if (anchored)
            {
                transform.position = anchor + transform.right * (anchorSide.x * widthMeters / 2)
                    + transform.up * (anchorSide.y * heightMeters / 2);
                Placed?.Invoke(this);
            }
            overlay.enabled = true;
            shownSize = size;
            Debug.Log($"zr: panel {w}x{h} px, logical {logicalW}x{logicalH}, {widthMeters:F2} m wide");
        }
        else if (surfaceGiven && stream.Call<bool>("needsSurface"))
        {
            // The plugin dropped the surface after a failed session; rebuild the layer as for a new size.
            shownSize = 0;
            return;
        }
        else if (!surfaceGiven && overlay.externalSurfaceObject != IntPtr.Zero)
        {
            // AndroidJavaObject can't wrap a raw jobject argument, so call through JNI directly.
            IntPtr method = AndroidJNIHelper.GetMethodID(stream.GetRawClass(), "setSurface", "(Landroid/view/Surface;J)V");
            var args = new jvalue[2];
            args[0].l = overlay.externalSurfaceObject;
            args[1].j = shownSize;
            AndroidJNI.CallVoidMethod(stream.GetRawObject(), method, args);
            surfaceGiven = true;
        }

        long crop = stream.Call<long>("getCrop");
        if (crop != 0 && crop != shownCrop && size == shownSize && overlay.enabled)
        {
            float bufW = (crop >> 48) & 0xffff, bufH = (crop >> 32) & 0xffff;
            float picW = (crop >> 16) & 0xffff, picH = crop & 0xffff;
            // The picture is the buffer's top-left corner; the decoder's alignment padding is right and below.
            // Rect y runs bottom-up, so the top rows start at 1 - height.
            var src = new Rect(0, 1 - picH / bufH, picW / bufW, picH / bufH);
            var dest = new Rect(0, 0, 1, 1);
            overlay.overrideTextureRectMatrix = true;
            overlay.SetSrcDestRects(src, src, dest, dest);
            shownCrop = crop;
            Debug.Log($"zr: crop {picW}x{picH} of {bufW}x{bufH}");
        }

        if (overlay.enabled && size == shownSize)
            Point();
    }

    void Point()
    {
        float distance = 0;
        if (rig == null)
            return;
        // The right controller or the right hand's pinch ray, whichever drives the right side now.
        Pose aim = ZrInput.Aim;
        var ray = ZrInput.Ray;

        bool onPlane = ZrInput.HasRay && new Plane(transform.forward, transform.position).Raycast(ray, out distance);
        Vector2 uv = sentUV;
        bool onPanel = false;
        if (onPlane)
        {
            // Local coordinates divide out the panel's scale, so the quad spans -0.5..0.5 either way.
            Vector3 p = transform.InverseTransformPoint(ray.GetPoint(distance));
            uv = new Vector2(p.x + 0.5f, 0.5f - p.y);
            // The open hand menu is in front of every panel and takes the ray from them.
            // So does the keyboard while the right tip is on one of its keys: a press there isn't a click behind it.
            // And the hand menu while a fingertip is poking it: the pointing hand's curled fingers aren't a fist.
            // And the ball (ZrBall) while the right hand holds it or reaches for it: its grip isn't the panel's.
            onPanel = uv.x >= 0 && uv.x <= 1 && uv.y >= 0 && uv.y <= 1 && !ZrHandMenu.Covers(ray) && !ZrHandMenu.TakesRight && !ZrKeyboard.TakesRight && !ZrBall.TakesRight;
        }

        // H1: the spec's 24 px target is ~1.5 cm at 1 m; how far the panel really is.
        if (ZrInput.Pressed && onPanel)
            Debug.Log($"zr: press {Vector3.Distance(rig.centerEyeAnchor.position, ray.GetPoint(distance)):F2} m from the eyes");
        int raw = ZrInput.Buttons;
        // While a word is composing, A and the stick click commit the keyboard's suggestion instead.
        if (ZrKeyboard.TakesControls)
            raw &= InputModes.Left;
        int handle = modes.Current == InputModes.Mode.Edit && !modes.Dragging ? frame.HandleAt(ray) : -1;
        var step = modes.Update(onPanel, handle, raw, ZrInput.Grip, ZrInput.Release, Time.time);

        if (step.Buttons >= 0 && (uv != sentUV || step.Buttons != sentButtons))
        {
            stream.Call("pointer", uv.x, uv.y, step.Buttons);
            sentUV = uv;
            sentButtons = step.Buttons;
        }

        if (step.GrabStarted)
        {
            Quaternion inverse = Quaternion.Inverse(aim.rotation);
            grabPosition = inverse * (transform.position - aim.position);
            anchored = false;
            resize.Begin(LogicalW, LogicalH);
            Debug.Log($"zr: window {windowId} grabbed; right stick resizes, left stick pushes and pulls");
        }
        if (modes.Current == InputModes.Mode.Pointer)
            Target = this;
        if (modes.Current == InputModes.Mode.Pointer && onPanel)
            ZrPointer.Show(ray.GetPoint(distance), transform.rotation, distance);
        frame.Current = modes.Current switch
        {
            InputModes.Mode.Grab or InputModes.Mode.Edit => ZrPanelFrame.State.Edit,
            InputModes.Mode.Pointer => ZrPanelFrame.State.Active,
            _ => ZrPanelFrame.State.Inactive,
        };
        frame.ShowHandles(modes.Current == InputModes.Mode.Edit, modes.Dragging ? modes.DragHandle : handle);
        bool resizing = modes.Current == InputModes.Mode.Grab || (modes.Dragging && modes.DragHandle >= 0);
        if (!resizing && Time.time > previewUntil)
            frame.EndPreview();
        if (step.DragStarted)
            StartDrag(aim, ray);
        if (modes.Current == InputModes.Mode.Grab)
        {
            Carry(aim);
            // The panel itself changes size only when the host's HELLO for the new window size arrives, so it
            // always shows what the app actually drew.
            Vector2 s = ZrInput.Stick * (resizePixelsPerSecond * Time.deltaTime);
            resize.Update(s.x, s.y);
            Preview();
            ZrConsole.Status($"window {windowId}", $"window {windowId}: grabbed, logical {LogicalSize()}, asked {resize}");
        }
        else if (modes.Current == InputModes.Mode.Edit)
        {
            if (modes.Dragging)
                Drag(aim, ray);
            string what = modes.Dragging ? (modes.DragHandle >= 0 ? $"dragging handle {modes.DragHandle}" : "moving") : $"handle {handle}";
            ZrConsole.Status($"window {windowId}", $"window {windowId}: edit, {what}, logical {LogicalSize()}, asked {resize}");
        }
        else
        {
            ZrConsole.Status($"window {windowId}", onPanel ? $"window {windowId}: {modes.Current} at ({uv.x:F2}, {uv.y:F2}), logical {LogicalSize()}" : null);
        }
        if (step.GrabEnded || step.DragEnded)
        {
            if (resize.Flush() is (int fw, int fh))
            {
                SendResize(fw, fh);
                // The preview stays until the host's new size arrives, or for this long if it never does
                // (the window refused the size, or isn't on zr-0).
                previewUntil = Time.time + 3f;
            }
            Placed?.Invoke(this);
            Debug.Log($"zr: window {windowId} released, now {modes.Current}");
        }

        if (modes.Current != InputModes.Mode.Pointer || !onPanel || ZrKeyboard.TakesControls)
        {
            scrollCarry = Vector2.zero;
            return;
        }
        scrollCarry += ZrInput.Stick * (notchesPerSecond * 120f * Time.deltaTime);
        scrollCarry.y += ZrInput.Scroll;
        int vertical = (int)scrollCarry.y, horizontal = (int)scrollCarry.x;
        if (vertical != 0 || horizontal != 0)
        {
            stream.Call("scroll", vertical, horizontal);
            scrollCarry -= new Vector2(horizontal, vertical);
        }
    }

    void StartDrag(Pose aim, Ray ray)
    {
        if (modes.DragHandle < 0)
        {
            grabPosition = Quaternion.Inverse(aim.rotation) * (transform.position - aim.position);
            anchored = false;
            Debug.Log($"zr: window {windowId} moving");
            return;
        }
        Vector2 side = ZrPanelFrame.HandleSides[modes.DragHandle];
        dragFrom = new Plane(transform.forward, transform.position).Raycast(ray, out float d)
            ? ray.GetPoint(d)
            : transform.position;
        dragSize = new Vector2(LogicalW, LogicalH);
        Vector3 half = transform.localScale / 2;
        anchor = transform.position - transform.right * (side.x * half.x) - transform.up * (side.y * half.y);
        anchorSide = side;
        anchored = true;
        resize.Begin(LogicalW, LogicalH);
        Debug.Log($"zr: window {windowId} resizing from handle {modes.DragHandle}");
    }

    /// The frame at the size being dragged to, anchored like the panel will be when that size arrives.
    void Preview()
    {
        var (lw, lh) = resize.Wanted;
        if (lw == LogicalW && lh == LogicalH)
        {
            frame.EndPreview();
            return;
        }
        float w = lw * metersPerPixel, h = lh * metersPerPixel;
        Vector2 offset = Vector2.zero;
        if (anchored)
        {
            Vector3 centre = anchor + transform.right * (anchorSide.x * w / 2) + transform.up * (anchorSide.y * h / 2);
            Vector3 d = centre - transform.position;
            offset = new Vector2(Vector3.Dot(d, transform.right), Vector3.Dot(d, transform.up));
        }
        frame.Preview(w, h, offset);
    }

    /// A handle drag: the window's sides on the handle's side follow the ray across the panel's plane. The panel
    /// takes the new size when the host's HELLO for it arrives, placed from the anchor (Update).
    void Drag(Pose aim, Ray ray)
    {
        if (modes.DragHandle < 0)
        {
            Carry(aim);
            return;
        }
        if (!new Plane(transform.forward, transform.position).Raycast(ray, out float d))
            return;
        Vector3 moved = ray.GetPoint(d) - dragFrom;
        float w = dragSize.x + anchorSide.x * Vector3.Dot(moved, transform.right) / metersPerPixel;
        float h = dragSize.y + anchorSide.y * Vector3.Dot(moved, transform.up) / metersPerPixel;
        resize.Target(w, h);
        Preview();
    }

    /// The panel follows the controller, at a distance the left stick changes, and stays upright facing the user's
    /// head: following the controller's rotation would tilt and roll it with every turn of the wrist.
    void Carry(Pose aim)
    {
        const OVRInput.Controller left = OVRInput.Controller.LTouch;
        // Held menu button + left stick sizes the debug console's text instead.
        if (!OVRInput.Get(OVRInput.Button.Start, left))
        {
            float d = grabPosition.magnitude + Stick(left).y * depthMetersPerSecond * Time.deltaTime;
            grabPosition = grabPosition.normalized * Mathf.Clamp(d, minDepth, maxDepth);
        }
        Vector3 position = aim.position + aim.rotation * grabPosition;
        Vector3 away = position - rig.centerEyeAnchor.position;
        // The quad shows its face to a viewer looking along its forward axis, so forward points away from the head.
        transform.SetPositionAndRotation(position, away.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(away, Vector3.up) : transform.rotation);
    }

    /// A decoder that dies before its first frame is, on the Quest 2, the hardware decoder out of capacity with
    /// other panels decoding: retrying at the same size fails forever, so the window shrinks until it fits.
    void ShrinkIfDecoderFull()
    {
        long failed = stream.Call<long>("takeStartFailure");
        if (failed != 0)
        {
            int w = (int)((failed >> 16) & 0xffff), h = (int)(failed & 0xffff);
            var smaller = new Vector2Int(Mathf.Max(PanelResize.MinWidth, w * 9 / 10), Mathf.Max(PanelResize.MinHeight, h * 9 / 10));
            if (smaller.x == w && smaller.y == h)
                Debug.LogWarning($"zr: window {windowId}: decoder couldn't start at {w}x{h}, already the smallest size");
            else
            {
                shrinkTo = smaller;
                Debug.LogWarning($"zr: window {windowId}: decoder couldn't start at {w}x{h} (decoder full?); shrinking to {smaller.x}x{smaller.y}");
            }
        }
        if (shrinkTo != Vector2Int.zero && stream.Call<bool>("resize", shrinkTo.x, shrinkTo.y))
            shrinkTo = Vector2Int.zero;
    }

    void SendResize(int w, int h)
    {
        bool sent = stream.Call<bool>("resize", w, h);
        Debug.Log(sent ? $"zr: window {windowId}: RESIZE {w}x{h} sent" : $"zr: window {windowId}: RESIZE {w}x{h} not sent, no connection");
    }

    // Only while the layer is there: a hole with no window behind it shows black.
    void LateUpdate()
    {
        frame.AiVisible = AiVisible;
        if (hole != null && hole.activeSelf != overlay.enabled)
            hole.SetActive(overlay.enabled);
    }

    int LogicalW => (int)((shownSize >> 16) & 0xffff);
    int LogicalH => (int)(shownSize & 0xffff);
    string LogicalSize() => $"{LogicalW}x{LogicalH}";

    void OnDisable()
    {
        ZrConsole.Status($"window {windowId}", null);
    }

    /// With a dead zone, so resting a thumb on the stick or clicking it doesn't scroll or resize.
    static Vector2 Stick(OVRInput.Controller hand)
    {
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, hand);
        return stick.magnitude < 0.2f ? Vector2.zero : stick;
    }

    void OnDestroy()
    {
        if (Target == this)
            Target = null;
        stream?.Call("stop");
        stream?.Dispose();
    }
}

/// The window size the user is dragging a panel to, in layout px: by the stick while grabbed, or by an Edit-mode
/// handle. Plain C# so it runs without Unity or the headset. The size goes out once, when the gesture ends, and the
/// frame previews it meanwhile: each new size costs a window resize on the host and a decoder rebuild here, and at
/// ten a second during a drag the Quest's decoder started refusing new instances.
public class PanelResize
{
    // The minimum keeps a panel big enough to grab again. The maximum is zr-0's size in layout px (zr0.rs on the
    // host), so the stick doesn't build up size the host would cut off anyway.
    public const int MinWidth = 320, MinHeight = 200, MaxWidth = 3072, MaxHeight = 1728;

    float w, h;
    int sentW, sentH;

    public void Begin(int logicalW, int logicalH)
    {
        w = sentW = logicalW;
        h = sentH = logicalH;
    }

    /// `dw`, `dh`: px to grow by this frame (right and up on the stick grow the window).
    public void Update(float dw, float dh) => Target(w + dw, h + dh);

    /// The size wanted now, e.g. from a dragged handle.
    public void Target(float targetW, float targetH)
    {
        // A window already outside the limits isn't pulled inside them just by grabbing it.
        w = Math.Clamp(targetW, Math.Min(MinWidth, w), Math.Max(MaxWidth, w));
        h = Math.Clamp(targetH, Math.Min(MinHeight, h), Math.Max(MaxHeight, h));
    }

    /// The size wanted now, rounded: what the frame previews and Flush sends.
    public (int, int) Wanted => ((int)Math.Round(w), (int)Math.Round(h));

    public override string ToString() => $"{Wanted.Item1}x{Wanted.Item2}";

    /// The size to send at the end of the gesture, if it differs from the last one sent.
    public (int, int)? Flush()
    {
        var (rw, rh) = Wanted;
        if (rw == sentW && rh == sentH)
            return null;
        sentW = rw;
        sentH = rh;
        return (rw, rh);
    }
}
