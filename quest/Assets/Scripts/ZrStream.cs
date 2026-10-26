using System;
using UnityEngine;

/// Shows one streamed window on an OVROverlay quad, points at it and moves it with the right controller. The native plugin
/// (dev.zr.Stream) owns the socket and the decoder; this sizes the panel from the stream, hands the overlay's
/// Android surface to the plugin, and passes on where the ray hits the panel.
[RequireComponent(typeof(OVROverlay))]
public class ZrStream : MonoBehaviour
{
    public string host = "127.0.0.1"; // reached over USB through `adb reverse`
    public int port = 7600;
    [HideInInspector] public int windowId; // set by ZrDesktop when it clones this panel for a window
    // Panel size per logical window pixel, so text keeps one physical size whatever the window's size or monitor
    // scale. A 1920-wide window comes out 1.2 m wide.
    public float metersPerPixel = 0.000625f;
    // Full thumbstick deflection scrolls this many wheel notches per second.
    public float notchesPerSecond = 12f;

    OVROverlay overlay;
    AndroidJavaObject stream;
    long shownSize; // the plugin's packed stream size the overlay was built for
    long shownCrop;
    bool surfaceGiven;

    OVRCameraRig rig;
    Vector2 sentUV = new Vector2(-1, -1);
    int sentButtons;
    readonly InputModes modes = new InputModes();
    // The panel's pose relative to the controller while grabbed.
    Vector3 grabPosition;
    Quaternion grabRotation;
    Vector2 scrollCarry; // hi-res wheel units not sent yet

    void Start()
    {
        overlay = GetComponent<OVROverlay>();
        // The external surface's size is fixed when the layer is created, so the overlay waits for HELLO.
        overlay.enabled = false;
        rig = FindFirstObjectByType<OVRCameraRig>();
#if UNITY_ANDROID && !UNITY_EDITOR
        stream = new AndroidJavaObject("dev.zr.Stream", host, port, windowId);
        stream.Call("start");
#endif
    }

    void Update()
    {
        if (stream == null)
            return;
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
            transform.localScale = new Vector3(widthMeters, widthMeters * h / w, 1);
            overlay.enabled = true;
            shownSize = size;
            Debug.Log($"zr: panel {w}x{h} px, logical {logicalW}x{logicalH}, {widthMeters:F2} m wide");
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
        if (rig == null)
            return;
        const OVRInput.Controller hand = OVRInput.Controller.RTouch;
        Transform aim = rig.rightControllerAnchor;
        var ray = new Ray(aim.position, aim.forward);

        bool onPlane = new Plane(transform.forward, transform.position).Raycast(ray, out float distance);
        Vector2 uv = sentUV;
        bool onPanel = false;
        if (onPlane)
        {
            // Local coordinates divide out the panel's scale, so the quad spans -0.5..0.5 either way.
            Vector3 p = transform.InverseTransformPoint(ray.GetPoint(distance));
            uv = new Vector2(p.x + 0.5f, 0.5f - p.y);
            onPanel = uv.x >= 0 && uv.x <= 1 && uv.y >= 0 && uv.y <= 1;
        }

        int raw = (OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, hand) ? InputModes.Left : 0)
                | (OVRInput.Get(OVRInput.Button.One, hand) ? InputModes.Right : 0)
                | (OVRInput.Get(OVRInput.Button.PrimaryThumbstick, hand) ? InputModes.Middle : 0);
        var step = modes.Update(onPanel, raw,
            grip: OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, hand),
            release: OVRInput.Get(OVRInput.Button.Two, hand));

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
            grabRotation = inverse * transform.rotation;
        }
        if (modes.Current == InputModes.Mode.Grab)
            transform.SetPositionAndRotation(aim.position + aim.rotation * grabPosition, aim.rotation * grabRotation);

        if (modes.Current != InputModes.Mode.Pointer || !onPanel)
        {
            scrollCarry = Vector2.zero;
            return;
        }
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, hand);
        // A dead zone, so resting a thumb on the stick or clicking it doesn't scroll.
        if (stick.magnitude < 0.2f)
            stick = Vector2.zero;
        scrollCarry += stick * (notchesPerSecond * 120f * Time.deltaTime);
        int vertical = (int)scrollCarry.y, horizontal = (int)scrollCarry.x;
        if (vertical != 0 || horizontal != 0)
        {
            stream.Call("scroll", vertical, horizontal);
            scrollCarry -= new Vector2(horizontal, vertical);
        }
    }

    void OnDestroy()
    {
        stream?.Call("stop");
        stream?.Dispose();
    }
}
