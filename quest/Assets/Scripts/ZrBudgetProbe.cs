using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

/// Dev-only load generator for the Quest 2 performance budget (docs/QUEST-BUDGET.md). Idle unless `dev.sh budget`
/// pushed a `budget` file: then it sets the refresh rate and steps through geometry loads, logging each step so
/// dev.sh can line them up with the runtime's per-second VrApi stats. Measuring on the headset, with panels
/// streaming, is the point: Meta's published Quest 2 numbers disagree with each other by 2-3x.
public class ZrBudgetProbe : MonoBehaviour
{
    public Material lit, simpleLit, unlit;

    // `budget` file: the refresh rate on the first line, then one step per line:
    //   <seconds> <draws> <triangles per draw> <unlit|simple|lit|shadows> <wall|size in m>
    // A size scatters patches that small over the view (2 cm: draw calls with next to no pixels); `wall` tiles them
    // into one wall that covers the view once (shading and triangles without overdraw).
    struct Step
    {
        public float Seconds, Size;
        public int Draws, Tris;
        public string Material;
        public bool Wall;
    }

    readonly List<GameObject> spawned = new List<GameObject>();
    readonly FrameTiming[] timing = new FrameTiming[1];
    Mesh mesh;

    void Start()
    {
        string path = System.IO.Path.Combine(Application.persistentDataPath, "budget");
        if (!System.IO.File.Exists(path))
        {
            Destroy(gameObject);
            return;
        }
        string[] lines = System.IO.File.ReadAllLines(path);
        float hz = float.Parse(lines[0], CultureInfo.InvariantCulture);
        var steps = new List<Step>();
        for (int i = 1; i < lines.Length; i++)
        {
            string[] f = lines[i].Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4)
                continue;
            steps.Add(new Step
            {
                Seconds = float.Parse(f[0], CultureInfo.InvariantCulture),
                Draws = int.Parse(f[1]),
                Tris = int.Parse(f[2]),
                Material = f[3],
                Wall = f.Length > 4 && f[4] == "wall",
                Size = f.Length > 4 && f[4] != "wall" ? float.Parse(f[4], CultureInfo.InvariantCulture) : 0.02f,
            });
        }
        OVRPlugin.systemDisplayFrequency = hz;
        Debug.Log($"zr budget: {steps.Count} steps at {hz} Hz");
        StartCoroutine(Run(steps));
    }

    IEnumerator Run(List<Step> steps)
    {
        // The scene's light has no shadows; the `shadows` step turns them on to price them.
        Light sun = RenderSettings.sun != null ? RenderSettings.sun : FindFirstObjectByType<Light>();
        // Environments bring their own lighting, baked or none; Lit costs are priced under one realtime light, as
        // when the budget was measured.
        if (sun == null)
        {
            sun = new GameObject("budget light").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(50, -30, 0);
        }
        LightShadows original = sun != null ? sun.shadows : LightShadows.None;
        for (int i = 0; i < steps.Count; i++)
        {
            Step s = steps[i];
            Clear();
            bool shadows = s.Material == "shadows";
            if (sun != null)
                sun.shadows = shadows ? LightShadows.Soft : original;
            Spawn(s, shadows);
            Debug.Log($"zr budget: step {i} draws={s.Draws} tris={s.Tris} total={s.Draws * s.Tris} mat={s.Material} {(s.Wall ? "wall" : "size=" + s.Size.ToString(CultureInfo.InvariantCulture))}");
            // Draw calls cost CPU more than GPU, and VrApi only reports GPU time. (Unity reports no render thread time
        // on the Quest: always 0.)
            for (float end = Time.time + s.Seconds; Time.time < end;)
            {
                yield return new WaitForSeconds(1f);
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) == 1)
                    Debug.Log(string.Format(CultureInfo.InvariantCulture, "zr budget: cpu main={0:F2} frame={1:F2}",
                        timing[0].cpuMainThreadFrameTime, timing[0].cpuFrameTime));
            }
        }
        Clear();
        if (sun != null)
            sun.shadows = original;
        Debug.Log("zr budget: done");
    }

    void Spawn(Step s, bool shadows)
    {
        if (s.Draws == 0)
            return;
        Material m = s.Material switch
        {
            "unlit" => unlit,
            "simple" => simpleLit,
            _ => lit,
        };
        mesh = Grid(s.Tris);
        // In front of where the head is at the step's start, so everything gets rasterised (nothing culled); a fixed
        // seed keeps runs comparable.
        Transform head = Camera.main != null ? Camera.main.transform : transform;
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
        Quaternion facing = Quaternion.LookRotation(forward == Vector3.zero ? Vector3.forward : forward);
        var random = new System.Random(1);
        // The wall: 4 m out, ±50° by ±35°, about the Quest 2's field of view.
        const float distance = 4f;
        float width = 2f * distance * Mathf.Tan(50f * Mathf.Deg2Rad), height = 2f * distance * Mathf.Tan(35f * Mathf.Deg2Rad);
        int cols = Mathf.Max(1, Mathf.RoundToInt(Mathf.Sqrt(s.Draws * width / height)));
        int rows = Mathf.CeilToInt((float)s.Draws / cols);
        for (int i = 0; i < s.Draws; i++)
        {
            Vector3 position;
            Quaternion rotation;
            Vector3 scale;
            if (s.Wall)
            {
                float x = ((i % cols) + 0.5f) / cols - 0.5f, y = ((i / cols) + 0.5f) / rows - 0.5f;
                position = head.position + facing * new Vector3(x * width, y * height, distance);
                rotation = facing;
                scale = new Vector3(width / cols, height / rows, 1f);
            }
            else
            {
                float yaw = Mathf.Lerp(-45f, 45f, (float)random.NextDouble());
                float pitch = Mathf.Lerp(-30f, 30f, (float)random.NextDouble());
                Quaternion dir = facing * Quaternion.Euler(pitch, yaw, 0f);
                position = head.position + dir * Vector3.forward * Mathf.Lerp(3f, 6f, (float)random.NextDouble());
                rotation = dir;
                scale = Vector3.one * s.Size;
            }
            var go = new GameObject("budget");
            go.transform.SetPositionAndRotation(position, rotation);
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            r.receiveShadows = shadows;
            spawned.Add(go);
        }
    }

    void Clear()
    {
        foreach (GameObject go in spawned)
            Destroy(go);
        spawned.Clear();
        if (mesh != null)
            Destroy(mesh);
        mesh = null;
    }

    // A flat unit square facing -z (towards the viewer), split into n x n quads: about `tris` triangles.
    static Mesh Grid(int tris)
    {
        int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(tris / 2f)));
        var vertices = new Vector3[(n + 1) * (n + 1)];
        var normals = new Vector3[vertices.Length];
        var uv = new Vector2[vertices.Length];
        for (int y = 0, v = 0; y <= n; y++)
            for (int x = 0; x <= n; x++, v++)
            {
                vertices[v] = new Vector3((float)x / n - 0.5f, (float)y / n - 0.5f, 0f);
                normals[v] = Vector3.back;
                uv[v] = new Vector2((float)x / n, (float)y / n);
            }
        var indices = new int[n * n * 6];
        for (int y = 0, t = 0; y < n; y++)
            for (int x = 0; x < n; x++, t += 6)
            {
                int a = y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                indices[t] = a; indices[t + 1] = c; indices[t + 2] = b;
                indices[t + 3] = b; indices[t + 4] = c; indices[t + 5] = d;
            }
        var mesh = new Mesh { indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.vertices = vertices;
        mesh.normals = normals;
        mesh.uv = uv;
        mesh.triangles = indices;
        return mesh;
    }
}
