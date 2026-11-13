using UnityEngine;

/// iris's body in the Hub (avatar spec, The body and Behaviour; slice 1): in the core until called out, then standing
/// at her place by the user, waving to them as she is whole and then in her idle, until sent back. Out, she rezzes up
/// from the feet (zr/Avatar _Rez); in, she dissolves down and her renderer and Animator stop, so in she costs nothing.
///
/// Called by hand for now (her own mind, the small LLM and Claude call her too from slices 2 and 3): both hands' index
/// fingers and thumbs touching in a triangle, held toward the core for a moment, call her out and send her back (the
/// user's gesture, 2026-11-13, after the fox's beckon aimed at the core proved hard to hit); or the wrist hub's iris
/// tile (Toggle). A soft sound as she rezzes and as she dissolves (art/avatar/audio.py), from where she stands.
///
/// Her place: 1.5 m from the user, 45 degrees to the side they face (the right first, the left if the right is off the
/// deck), turned to them; kept on the deck and off the core's ledge (ZrWalkArea). She takes it as she comes out and
/// keeps it: walking to a new one comes with motion (slice 4).
public class ZrAvatar : MonoBehaviour
{
    // The triangle: index tips within Touch m of each other and thumb tips too, the index tips Apex to ApexMax m above
    // the thumbs, its middle Reach m or more in front of the eyes and within Degrees of the core, for Hold s. Then the
    // hands must part (index tips Part m apart) before it counts again.
    const float Touch = 0.035f, Apex = 0.03f, ApexMax = 0.18f, Reach = 0.2f, Degrees = 40, Hold = 0.35f, Part = 0.08f;
    // Her place from the user, and how far it stays off the deck's edges (metres).
    const float PlaceDistance = 1.5f, PlaceAngle = 45, PlaceMargin = 0.4f;
    // Seconds to rez out and to dissolve back in.
    const float RezOut = 1.4f, RezIn = 1f;

    static readonly int RezId = Shader.PropertyToID("_Rez"), FeetId = Shader.PropertyToID("_Feet");

    public bool Out { get; private set; }
    public AudioClip rez, derez;

    OVRCameraRig rig;
    ZrWalkArea area;
    Animator animator;
    SkinnedMeshRenderer skin;
    MaterialPropertyBlock block;
    AudioSource sound;
    float drawn;
    float triangleFor;
    bool triangleArmed = true;

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        area = FindFirstObjectByType<ZrWalkArea>();
        animator = GetComponentInChildren<Animator>();
        skin = GetComponentInChildren<SkinnedMeshRenderer>();
        block = new MaterialPropertyBlock();
        // From her chest, where she builds up from and sinks into.
        var voice = new GameObject("Sound").transform;
        voice.SetParent(transform, false);
        voice.localPosition = Vector3.up * 1.2f;
        sound = voice.gameObject.AddComponent<AudioSource>();
        sound.playOnAwake = false;
        sound.spatialBlend = 1;
        sound.rolloffMode = AudioRolloffMode.Linear;
        sound.minDistance = 1;
        sound.maxDistance = 10;
        sound.dopplerLevel = 0;
        Apply();
    }

    /// The wrist hub's tile: out if in, in if out.
    public void Toggle() => Call(!Out, "the tile");

    void Call(bool @out, string by)
    {
        if (@out == Out)
            return;
        if (@out && rig != null)
            Place(rig.centerEyeAnchor);
        Out = @out;
        var clip = Out ? rez : derez;
        if (clip != null)
        {
            // One cuts the other short: called back mid-rez, she doesn't finish the bell.
            sound.Stop();
            sound.clip = clip;
            sound.volume = 0.8f;
            sound.Play();
        }
        Debug.Log($"zr: iris {(Out ? "out" : "in")} ({by})");
    }

    void Place(Transform eye)
    {
        Vector3 user = eye.position, forward = eye.forward;
        user.y = transform.position.y;
        forward.y = 0;
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        Vector3 at = user + Quaternion.Euler(0, PlaceAngle, 0) * forward * PlaceDistance;
        if (area != null)
        {
            float outer = area.radius - PlaceMargin, inner = area.inner > 0 ? area.inner + PlaceMargin : 0;
            var clamped = area.Clamp(at, outer, inner);
            // Off the deck to the right (pushed back over 0.3 m): the left.
            if ((clamped - at).sqrMagnitude > 0.09f)
                clamped = area.Clamp(user + Quaternion.Euler(0, -PlaceAngle, 0) * forward * PlaceDistance, outer, inner);
            at = clamped;
        }
        at.y = transform.position.y;
        var toUser = user - at;
        transform.SetPositionAndRotation(at, toUser.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(toUser) : transform.rotation);
    }

    void Update()
    {
        if (rig != null)
            Triangle(rig.centerEyeAnchor.position);
        float target = Out ? 1 : 0;
        if (drawn != target)
        {
            drawn = Mathf.MoveTowards(drawn, target, Time.deltaTime / (Out ? RezOut : RezIn));
            Apply();
            // Whole: she greets the user with a wave (spec, Greet), then her idle (the clip hands back by itself).
            if (drawn == 1 && animator != null)
                animator.CrossFadeInFixedTime("wave", 0.4f);
        }
    }

    void Apply()
    {
        bool shown = drawn > 0;
        if (skin != null)
        {
            skin.enabled = shown;
            skin.GetPropertyBlock(block);
            block.SetFloat(RezId, drawn);
            block.SetFloat(FeetId, transform.position.y);
            skin.SetPropertyBlock(block);
        }
        if (animator != null)
            animator.enabled = shown;
    }

    void Triangle(Vector3 eye)
    {
        if (!ZrInput.Tips(true, out var leftIndex, out var leftThumb) || !ZrInput.Tips(false, out var rightIndex, out var rightThumb))
        {
            triangleFor = 0;
            triangleArmed = true;
            return;
        }
        float indexGap = Vector3.Distance(leftIndex, rightIndex);
        if (indexGap > Part)
            triangleArmed = true;
        Vector3 apex = (leftIndex + rightIndex) / 2, foot = (leftThumb + rightThumb) / 2, middle = (apex + foot) / 2;
        float rise = apex.y - foot.y;
        Vector3 core = area != null ? area.transform.position : Vector3.zero;
        Vector3 toCore = core - eye, toward = middle - eye;
        toCore.y = toward.y = 0;
        bool made = indexGap <= Touch && Vector3.Distance(leftThumb, rightThumb) <= Touch && rise >= Apex && rise <= ApexMax &&
                    toward.magnitude >= Reach && Vector3.Angle(toward, toCore) <= Degrees;
        triangleFor = made ? triangleFor + Time.deltaTime : 0;
        if (triangleArmed && triangleFor >= Hold)
        {
            triangleArmed = false;
            Call(!Out, "the triangle");
        }
    }
}
