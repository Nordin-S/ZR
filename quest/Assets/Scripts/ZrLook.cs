using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// Dev-only look capture (`dev.sh look`): renders an environment from fixed viewpoints on the headset itself, so what
/// is judged against the reference is what the Quest's GPU, shader variants, texture compression and URP asset make
/// of it. The OS's screenshot comes back black for the app, and a fixed pose (not wherever the head happens to be)
/// is what makes captures comparable across changes, with the editor's and Blender's renders of the same views.
/// Idle unless dev.sh pushed a `look` file; it checks once a second, so no restart is needed.
public class ZrLook : MonoBehaviour
{
    /// The Quest 2's sharpness near the centre of the view at render scale 1 (1584 px over about 96 degrees), so
    /// a capture aliases and blurs the way the headset does, whatever its field of view.
    public const float PixelsPerDegree = 16.5f;
    public const float Aspect = 16f / 9f;

    public struct View
    {
        public string Name;
        public Vector3 Position;
        public float Yaw, Pitch, Fov;
        /// Where the head is now, instead of a fixed pose (`eye`).
        public bool Head;
    }

    /// One view per line: `<name> <x> <y> <z> <yaw> <pitch> <vertical fov>` in the environment's world (metres,
    /// degrees, yaw 0 along +z), or `eye` alone for the head's own pose; `#` comments.
    public static List<View> Parse(IEnumerable<string> lines)
    {
        var views = new List<View>();
        foreach (string raw in lines)
        {
            string line = raw.Split('#')[0].Trim();
            if (line == "")
                continue;
            string[] f = line.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 1 && f[0] == "eye")
            {
                views.Add(new View { Name = "eye", Head = true });
                continue;
            }
            if (f.Length < 7)
                continue;
            float F(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
            views.Add(new View
            {
                Name = f[0],
                Position = new Vector3(F(1), F(2), F(3)),
                Yaw = F(4),
                Pitch = F(5),
                Fov = F(6),
            });
        }
        return views;
    }

    /// Renders the view into a PNG at the headset's sharpness times `scale`, with the current render pipeline's MSAA
    /// (or none when supersampling, which already anti-aliases).
    public static byte[] Render(View v, int scale)
    {
        int height = Mathf.RoundToInt(v.Fov * PixelsPerDegree) * scale;
        int width = Mathf.RoundToInt(height * Aspect);
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        int msaa = scale == 1 && urp != null ? urp.msaaSampleCount : 1;
        return Render(v, width, height, msaa, ~0, t => t.EncodeToPNG());
    }

    /// Renders the view at that size, seeing only the layers in `mask`, encoded by `encode`; null if the readback
    /// failed.
    public static byte[] Render(View v, int width, int height, int msaa, int mask, System.Func<Texture2D, byte[]> encode)
    {
        // 8-bit sRGB like the eye buffer: with HDR off, the Quest's URP draws straight into it.
        var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        {
            antiAliasing = msaa,
        };
        var go = new GameObject("zr look camera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = go.AddComponent<Camera>();
        cam.enabled = false;
        cam.stereoTargetEye = StereoTargetEyeMask.None;
        cam.targetTexture = rt;
        cam.allowMSAA = msaa > 1;
        cam.fieldOfView = v.Fov;
        cam.aspect = Aspect;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 1000f;
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.cullingMask = mask;
        go.transform.SetPositionAndRotation(v.Position, Quaternion.Euler(v.Pitch, v.Yaw, 0));
        var request = new RenderPipeline.StandardRequest { destination = rt };
        bool submitted = RenderPipeline.SupportsRenderRequest(cam, request);
        if (submitted)
            RenderPipeline.SubmitRenderRequest(cam, request);
        else
            cam.Render();
        // Resolved into a plain texture and read back through AsyncGPUReadback: ReadPixels of a multisampled target
        // comes back black on the Quest's Vulkan.
        var resolved = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(rt, resolved);
        var readback = AsyncGPUReadback.Request(resolved, 0, TextureFormat.RGBA32);
        readback.WaitForCompletion();
        byte[] png = null;
        if (!readback.hasError)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.SetPixelData(readback.GetData<byte>(), 0);
            png = encode(tex);
            DestroyImmediate(tex);
        }
        Debug.Log($"zr look: {v.Name} {width}x{height} msaa {msaa} via {(submitted ? "render request" : "Camera.Render")}" +
            $" on {SystemInfo.graphicsDeviceType}{(readback.hasError ? ", readback failed" : "")}");
        DestroyImmediate(go);
        rt.Release();
        resolved.Release();
        DestroyImmediate(rt);
        DestroyImmediate(resolved);
        return png;
    }

    string request, folder;

    void Start()
    {
        request = Path.Combine(Application.persistentDataPath, "look");
        folder = Path.Combine(Application.persistentDataPath, "looks");
        StartCoroutine(Watch());
    }

    IEnumerator Watch()
    {
        var wait = new WaitForSeconds(1f);
        while (true)
        {
            yield return wait;
            if (File.Exists(request))
                yield return Capture();
        }
    }

    // The request: `environment <name>` on its first line, then the views.
    IEnumerator Capture()
    {
        string[] lines = File.ReadAllLines(request);
        File.Delete(request);
        string environment = lines.Length > 0 && lines[0].StartsWith("environment ") ? lines[0].Substring(12).Trim() : null;
        var env = ZrEnvironment.Instance;
        if (environment != null && env != null && env.Current != environment)
        {
            env.Pick(environment);
            // Loading, then a few frames for the lightmaps and the probe to be bound.
            for (float end = Time.time + 20; env.Current != environment && Time.time < end;)
                yield return null;
            yield return new WaitForSeconds(2f);
        }
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        Scene scene = SceneManager.GetActiveScene();
        var views = Parse(lines);
        // At the end of a frame, after the eyes were drawn, so hiding the app's own things (hands, controllers,
        // menus) for the capture never shows in the headset. Not for `eye` alone: that is the user's own view, the
        // wrist hub and hands in it (spec W6).
        yield return new WaitForEndOfFrame();
        var hidden = new List<Renderer>();
        bool own = views.TrueForAll(v => v.Head);
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            if (!own && r.enabled && r.gameObject.scene != scene)
            {
                r.enabled = false;
                hidden.Add(r);
            }
        try
        {
            foreach (View v0 in views)
            {
                View v = v0;
                if (v.Head)
                {
                    Camera head = Camera.main;
                    if (head == null)
                        continue;
                    v.Position = head.transform.position;
                    Vector3 e = head.transform.rotation.eulerAngles;
                    v.Pitch = e.x;
                    v.Yaw = e.y;
                    v.Fov = 70f;
                }
                byte[] png = Render(v, 1);
                if (png != null)
                    File.WriteAllBytes(Path.Combine(folder, v.Name + ".png"), png);
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "zr look: {0} at {1:F2} {2:F2} {3:F2} yaw {4:F1} pitch {5:F1}",
                    v.Name, v.Position.x, v.Position.y, v.Position.z, v.Yaw, v.Pitch));
            }
        }
        finally
        {
            foreach (var r in hidden)
                r.enabled = true;
        }
        File.WriteAllText(Path.Combine(folder, "done"), scene.name);
        Debug.Log($"zr look: done, {views.Count} views of {scene.name}");
    }
}
