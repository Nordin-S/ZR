using UnityEngine;

/// The Hub's sound (art/hub/audio.py makes the clips): a Blade Runner-like ambience all around, and sounds placed on
/// the platform: a hum under each ceiling machine, the beam's buzz, a ping each time the map's sweep comes round,
/// wind at each rail, and now and then a ship passing in the distance. It ducks while the desktop plays media, whose
/// sound comes from the laptop, not the headset.
public class ZrHubSound : MonoBehaviour
{
    public AudioClip ambience, machine, beam, ping, wind, ship;
    // The floor's map: its sweep paces the ping (zr/HoloMap, _SweepSpeed).
    public Material map;
    [Range(0, 1)] public float duck = 0.35f;

    // Where things are (art/hub/platform.py), as distances from the centre to the middle of a side: the machines hang
    // over the inner row of the roof, the rails run along the plinth. The sides face 30° + 60° k, which the import's
    // turn keeps.
    const float MachineAt = 4.0f, MachineHeight = 6.9f, RailAt = 7.8f, RailHeight = 1.0f;
    // Ships: how far off they pass, how high, how fast, and how long between them.
    const float ShipNear = 60, ShipFar = 140, ShipSpeed = 45, ShipLength = 500;
    static readonly Vector2 ShipGap = new Vector2(25, 70), ShipHeight = new Vector2(10, 45);

    AudioSource[] sources;
    float[] levels;
    AudioSource pinger, flyer;
    ZrDesktop desktop;
    float gain = 1, turn;
    float nextShip;
    Vector3 shipFrom, shipTo;
    float shipStart;

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        var list = new System.Collections.Generic.List<AudioSource>();
        list.Add(Add("Ambience", ambience, Vector3.zero, 0.5f, 0, 0));
        for (int k = 0; k < 6; k++)
        {
            Vector3 side = Side(k);
            list.Add(Add("Machine", machine, side * MachineAt + Vector3.up * MachineHeight, 0.3f, 2, 9));
            list.Add(Add("Rail wind", wind, side * RailAt + Vector3.up * RailHeight, 0.45f, 1, 5));
        }
        list.Add(Add("Beam", beam, Vector3.up * 1.6f, 0.25f, 1, 7));
        pinger = Add("Ping", ping, Vector3.zero, 0.35f, 4, 16, false);
        list.Add(pinger);
        flyer = Add("Ship", ship, Vector3.zero, 1f, 25, 500, false);
        // Ships move, so they keep the pitch shift of passing; the rest stand still, and with Doppler a teleport
        // would bend all of them for a frame.
        flyer.dopplerLevel = 1;
        flyer.rolloffMode = AudioRolloffMode.Logarithmic;
        flyer.loop = true;
        list.Add(flyer);
        sources = list.ToArray();
        levels = new float[sources.Length];
        for (int i = 0; i < sources.Length; i++)
            levels[i] = sources[i].volume;
        nextShip = Time.time + Random.Range(ShipGap.x / 2, ShipGap.y / 2);
        turn = Turn();
    }

    static Vector3 Side(int k)
    {
        float a = (30 + 60 * k) * Mathf.Deg2Rad;
        return new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
    }

    /// A source at `at` (local); `far` 0 makes it the same in both ears wherever the user stands. Loops start at a
    /// random point and slightly off pitch, so the copies don't sound as one.
    AudioSource Add(string name, AudioClip clip, Vector3 at, float volume, float near, float far, bool loop = true)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = at;
        var s = go.AddComponent<AudioSource>();
        s.clip = clip;
        s.volume = volume;
        s.loop = loop;
        s.playOnAwake = false;
        s.dopplerLevel = 0;
        if (far > 0)
        {
            s.spatialBlend = 1;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = near;
            s.maxDistance = far;
        }
        if (loop)
        {
            s.pitch = Random.Range(0.97f, 1.03f);
            s.time = Random.Range(0, clip.length);
            s.Play();
        }
        return s;
    }

    /// The sweep's turns so far, as zr/HoloMap draws them: _Time is the time since the level loaded.
    float Turn() => Time.timeSinceLevelLoad * (map != null ? map.GetFloat("_SweepSpeed") : 0.08f);

    void Update()
    {
        bool playing = false;
        if (desktop != null && desktop.Status.TryGetValue("media", out var media) && media != "")
        {
            var fields = media.Split('\n')[0].Split('\t');
            playing = fields.Length > 1 && fields[1] == "Playing";
        }
        gain = Mathf.MoveTowards(gain, playing ? duck : 1, Time.deltaTime / 1.5f);
        for (int i = 0; i < sources.Length; i++)
            sources[i].volume = levels[i] * gain;

        float now = Turn();
        if (Mathf.Floor(now) != Mathf.Floor(turn))
            pinger.Play();
        turn = now;

        if (flyer.isPlaying)
        {
            float f = (Time.time - shipStart) * ShipSpeed / ShipLength;
            flyer.transform.localPosition = Vector3.Lerp(shipFrom, shipTo, f);
            if (f >= 1)
            {
                flyer.Stop();
                nextShip = Time.time + Random.Range(ShipGap.x, ShipGap.y);
            }
        }
        else if (Time.time >= nextShip)
        {
            // A straight pass, crossing in front at a random bearing and distance.
            float a = Random.Range(0, 2 * Mathf.PI);
            var toward = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            var along = Vector3.Cross(toward, Vector3.up) * (Random.value < 0.5f ? 1 : -1);
            Vector3 closest = toward * Random.Range(ShipNear, ShipFar) + Vector3.up * Random.Range(ShipHeight.x, ShipHeight.y);
            shipFrom = closest - along * ShipLength / 2;
            shipTo = closest + along * ShipLength / 2;
            shipStart = Time.time;
            flyer.transform.localPosition = shipFrom;
            flyer.time = Random.Range(0, ship.length);
            flyer.Play();
        }
    }
}
