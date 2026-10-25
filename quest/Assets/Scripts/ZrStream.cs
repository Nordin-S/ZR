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
    int shownSize; // the plugin's packed stream size the overlay was built for
    long shownCrop;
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
        int size = stream.Call<int>("getSize");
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
            int w = size >> 16, h = size & 0xffff;
            overlay.isExternalSurface = true;
            overlay.externalSurfaceWidth = w;
            overlay.externalSurfaceHeight = h;
            transform.localScale = new Vector3(widthMeters, widthMeters * h / w, 1);
            overlay.enabled = true;
            shownSize = size;
            Debug.Log($"zr: panel {w}x{h}");
        }
        else if (!surfaceGiven && overlay.externalSurfaceObject != IntPtr.Zero)
        {
            // AndroidJavaObject can't wrap a raw jobject argument, so call through JNI directly.
            IntPtr method = AndroidJNIHelper.GetMethodID(stream.GetRawClass(), "setSurface", "(Landroid/view/Surface;I)V");
            var args = new jvalue[2];
            args[0].l = overlay.externalSurfaceObject;
            args[1].i = shownSize;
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
    }

    void OnDestroy()
    {
        stream?.Call("stop");
        stream?.Dispose();
    }
}
