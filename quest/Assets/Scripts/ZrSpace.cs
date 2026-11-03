using UnityEngine;

/// The Hub's space beyond the sky (2026-11-03, the user's calls): the planet below and ahead as a sphere of its own,
/// turning slowly under drifting clouds (zr/Planet) inside a shell of air (zr/Atmosphere); meteors burning up in that
/// air now and then, and shooting stars across the sky more rarely (zr/Streak). The stars themselves stay still:
/// in space they don't twinkle.
/// The spheres are built here, in the editor too, so `dev.sh look` sees the planet; the streaks only run in play.
[ExecuteAlways]
public class ZrSpace : MonoBehaviour
{
    public Material planet, air, streak;

    // Where the planet is: 60 degrees below straight ahead, its limb 10 degrees under the horizon (as art/hub/sky.py
    // painted it), and close enough that walking the deck moves it a little against the stars.
    static readonly Vector3 PlanetDirection = new Vector3(0, -0.866f, 0.5f);
    const float Radius = 600, AngularRadius = 50, AirScale = 1.035f;
    // Toward the sun: ahead, to the right, just over the planet's limb (the sky's sun, art/hub/sky.py SUN, in Unity).
    public static readonly Vector3 Sun = new Vector3(0.47f, 0.06f, 0.88f).normalized;

    // Meteors: seconds between them, how long one burns, how far it runs (m, on the planet).
    static readonly Vector2 MeteorGap = new Vector2(2, 7), MeteorTime = new Vector2(0.5f, 1.1f), MeteorRun = new Vector2(6, 18);
    // Shooting stars: rarer, longer, across the sky at a fixed distance; how far they run in degrees.
    static readonly Vector2 StarGap = new Vector2(8, 20), StarTime = new Vector2(0.6f, 1.2f), StarRun = new Vector2(8, 18);
    const float StarDistance = 700;

    struct Streak
    {
        public MeshRenderer renderer;
        public Vector3 from, to;
        public float start, duration, trail, width;
        public Color colour;
        public bool active;
    }

    Transform body, shell;
    Mesh sphere, quad;
    Streak[] streaks;
    MaterialPropertyBlock block;
    float nextMeteor, nextStar;

    void OnEnable()
    {
        sphere = Sphere(96, 48);
        body = Part("Planet", sphere, planet);
        shell = Part("Air", sphere, air);
        float distance = Radius / Mathf.Sin(AngularRadius * Mathf.Deg2Rad);
        body.position = shell.position = transform.position + PlanetDirection.normalized * distance;
        // Its axis tilted, so its turning isn't a level slide.
        body.rotation = shell.rotation = Quaternion.Euler(20, 0, 15);
        body.localScale = Vector3.one * Radius;
        shell.localScale = Vector3.one * Radius * AirScale;
        foreach (var m in new[] { planet, air })
            if (m != null)
                m.SetVector("_SunDir", Sun);

        if (!Application.isPlaying)
            return;
        quad = new Mesh { name = "zr streak", hideFlags = HideFlags.DontSave };
        quad.SetVertices(new[] { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero });
        quad.SetUVs(0, new[] { new Vector2(0, -1), new Vector2(0, 1), new Vector2(1, -1), new Vector2(1, 1) });
        quad.SetTriangles(new[] { 0, 1, 3, 0, 3, 2 }, 0);
        // Laid out by the shader anywhere in the sky: never culled.
        quad.bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
        streaks = new Streak[3];
        for (int i = 0; i < streaks.Length; i++)
            streaks[i].renderer = Part("Streak", quad, streak).GetComponent<MeshRenderer>();
        block = new MaterialPropertyBlock();
        nextMeteor = Time.time + Random.Range(MeteorGap.x, MeteorGap.y);
        nextStar = Time.time + Random.Range(StarGap.x, StarGap.y);
    }

    void OnDisable()
    {
        var children = new System.Collections.Generic.List<GameObject>();
        foreach (Transform child in transform)
            children.Add(child.gameObject);
        foreach (var child in children)
            Remove(child);
        Remove(sphere);
        if (quad != null)
            Remove(quad);
    }

    static void Remove(Object o)
    {
        if (Application.isPlaying)
            Destroy(o);
        else
            DestroyImmediate(o);
    }

    Transform Part(string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go.transform;
    }

    /// A unit sphere mapped as art/hub/sky.py renders the planet's maps: u = 0.5 - longitude / 2 pi, v by latitude.
    static Mesh Sphere(int around, int rows)
    {
        var verts = new Vector3[(around + 1) * (rows + 1)];
        var uvs = new Vector2[verts.Length];
        var tris = new int[around * rows * 6];
        for (int j = 0, k = 0; j <= rows; j++)
            for (int i = 0; i <= around; i++, k++)
            {
                float u = (float)i / around, v = (float)j / rows;
                float lat = (v - 0.5f) * Mathf.PI, lon = (0.5f - u) * 2 * Mathf.PI;
                verts[k] = new Vector3(Mathf.Cos(lat) * Mathf.Cos(lon), Mathf.Sin(lat), Mathf.Cos(lat) * Mathf.Sin(lon));
                uvs[k] = new Vector2(u, v);
            }
        for (int j = 0, t = 0; j < rows; j++)
            for (int i = 0; i < around; i++)
            {
                int a = j * (around + 1) + i, b = a + around + 1;
                // Facing out.
                tris[t++] = a; tris[t++] = a + 1; tris[t++] = b;
                tris[t++] = a + 1; tris[t++] = b + 1; tris[t++] = b;
            }
        var mesh = new Mesh { name = "zr planet", hideFlags = HideFlags.DontSave, vertices = verts, uv = uvs, triangles = tris };
        mesh.normals = verts;
        mesh.RecalculateBounds();
        return mesh;
    }

    void Update()
    {
        if (!Application.isPlaying || streaks == null)
            return;
        var cam = Camera.main;
        Vector3 eye = cam != null ? cam.transform.position : transform.position + Vector3.up * 1.6f;
        if (Time.time >= nextMeteor)
        {
            Meteor(eye);
            nextMeteor = Time.time + Random.Range(MeteorGap.x, MeteorGap.y);
        }
        if (Time.time >= nextStar)
        {
            ShootingStar(eye);
            nextStar = Time.time + Random.Range(StarGap.x, StarGap.y);
        }
        for (int i = 0; i < streaks.Length; i++)
            Draw(ref streaks[i]);
    }

    int Free()
    {
        for (int i = 0; i < streaks.Length; i++)
            if (!streaks[i].active)
                return i;
        return -1;
    }

    /// Somewhere on the side of the planet facing the deck, not at its limb, in its upper air, along it.
    void Meteor(Vector3 eye)
    {
        int i = Free();
        if (i < 0)
            return;
        Vector3 centre = body.position, toEye = (eye - centre).normalized, d;
        do
            d = (toEye + Random.insideUnitSphere * 0.9f).normalized;
        while (Vector3.Dot(d, toEye) < 0.4f);
        Vector3 at = centre + d * Radius * 1.012f;
        Vector3 along = Vector3.ProjectOnPlane(Random.onUnitSphere, d).normalized * Random.Range(MeteorRun.x, MeteorRun.y);
        // Most burn amber-white; some green, as real ones do.
        var colour = Random.value < 0.2f ? new Color(0.55f, 1f, 0.65f) : new Color(1f, 0.75f, 0.45f);
        Launch(i, at, at + along, Random.Range(MeteorTime.x, MeteorTime.y), 0.55f, 0.8f, colour);
    }

    /// Across the sky above the planet, at a fixed distance.
    void ShootingStar(Vector3 eye)
    {
        int i = Free();
        if (i < 0)
            return;
        Vector3 d;
        do
            d = Random.onUnitSphere;
        while (d.y < 0.15f || Vector3.Dot(d, PlanetDirection.normalized) > 0.3f);
        Vector3 axis = Vector3.Cross(d, Random.onUnitSphere).normalized;
        Vector3 end = Quaternion.AngleAxis(Random.Range(StarRun.x, StarRun.y), axis) * d;
        Launch(i, eye + d * StarDistance, eye + end * StarDistance, Random.Range(StarTime.x, StarTime.y), 0.4f, 1.6f,
            new Color(0.75f, 0.88f, 1f));
    }

    void Launch(int i, Vector3 from, Vector3 to, float duration, float trail, float width, Color colour)
    {
        ref var s = ref streaks[i];
        s.from = from;
        s.to = to;
        s.start = Time.time;
        s.duration = duration;
        s.trail = trail;
        s.width = width;
        s.colour = colour;
        s.active = true;
    }

    void Draw(ref Streak s)
    {
        float f = s.active ? (Time.time - s.start) / s.duration : 1;
        if (f >= 1)
        {
            s.active = false;
            s.renderer.enabled = false;
            return;
        }
        Vector3 head = Vector3.Lerp(s.from, s.to, f);
        // The trail grows behind the head as it starts, then keeps its length.
        Vector3 tail = head - (s.to - s.from) * s.trail * Mathf.Min(1, f * 3);
        // Up quickly, a flare toward the end as it breaks up, then gone.
        float bright = Mathf.Sin(Mathf.PI * f) * (1 + 0.8f * Mathf.Exp(-Mathf.Pow((f - 0.75f) / 0.08f, 2)));
        block.SetVector("_Head", head);
        block.SetVector("_Tail", tail);
        block.SetFloat("_Width", s.width);
        block.SetColor("_Color", s.colour);
        block.SetFloat("_Fade", Mathf.Clamp01(bright));
        s.renderer.SetPropertyBlock(block);
        s.renderer.enabled = true;
    }
}
