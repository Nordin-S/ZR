using System;
using UnityEngine;

/// Shows one streamed window on an OVROverlay quad. The native plugin (dev.zr.Stream) owns the socket and the
/// decoder; this only sizes the panel from the stream and hands the overlay's Android surface to the plugin.
[RequireComponent(typeof(OVROverlay))]
public class ZrStream : MonoBehaviour
{
    public string host = "127.0.0.1"; // reached over USB through `adb reverse`
    public int port = 7600;
    public float widthMeters = 1.2f;

    OVROverlay overlay;
    AndroidJavaObject stream;
    bool surfaceGiven;

    void Start()
    {
        overlay = GetComponent<OVROverlay>();
        // The external surface's size is fixed when the layer is created, so the overlay waits for HELLO.
        overlay.enabled = false;
#if UNITY_ANDROID && !UNITY_EDITOR
        stream = new AndroidJavaObject("dev.zr.Stream", host, port);
        stream.Call("start");
#endif
    }

    void Update()
    {
        if (stream == null)
            return;
        if (!overlay.enabled)
        {
            int w = stream.Call<int>("getWidth");
            int h = stream.Call<int>("getHeight");
            if (w == 0)
                return;
            overlay.isExternalSurface = true;
            overlay.externalSurfaceWidth = w;
            overlay.externalSurfaceHeight = h;
            transform.localScale = new Vector3(widthMeters, widthMeters * h / w, 1);
            overlay.enabled = true;
            Debug.Log($"zr: panel {w}x{h}");
        }
        else if (!surfaceGiven && overlay.externalSurfaceObject != IntPtr.Zero)
        {
            // AndroidJavaObject can't wrap a raw jobject argument, so call through JNI directly.
            IntPtr method = AndroidJNIHelper.GetMethodID(stream.GetRawClass(), "setSurface", "(Landroid/view/Surface;)V");
            var args = new jvalue[1];
            args[0].l = overlay.externalSurfaceObject;
            AndroidJNI.CallVoidMethod(stream.GetRawObject(), method, args);
            surfaceGiven = true;
        }
    }

    void OnDestroy()
    {
        stream?.Call("stop");
        stream?.Dispose();
    }
}
