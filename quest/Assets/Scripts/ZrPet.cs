using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

/// The pet (companions spec, The pet). For now its body only: in the Hub beside the user, showing its kind's clips
/// in turn, so its look and motion can be judged on the headset before behaviours drive it (P9 slice 1). Clips are
/// played through a playable graph rather than an animator controller, so the logic picks them by name and
/// crossfades from whatever plays.
public class ZrPet : MonoBehaviour
{
    public ZrPetKind kind;
    [Tooltip("Seconds to crossfade from one clip to the next")]
    public float fade = 0.4f;
    [Tooltip("Seconds each looping clip shows for in the showcase")]
    public float hold = 6;

    PlayableGraph graph;
    AnimationMixerPlayable mixer;
    readonly AnimationClipPlayable[] slots = new AnimationClipPlayable[2];
    int active = -1, previous = -1;
    float blend = 1;
    int showing = -1;
    float next;

    void Start()
    {
        var animator = GetComponentInChildren<Animator>();
        if (kind == null || animator == null || kind.clips.Length == 0)
        {
            Debug.LogWarning("zr: pet has no kind, clips or animator");
            enabled = false;
            return;
        }
        animator.applyRootMotion = false;
        graph = PlayableGraph.Create("zr pet");
        graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        mixer = AnimationMixerPlayable.Create(graph, 2);
        AnimationPlayableOutput.Create(graph, "pet", animator).SetSourcePlayable(mixer);
        graph.Play();
    }

    /// Crossfades to the clip of that name from what plays now.
    public void Play(string name)
    {
        var clip = kind.Find(name);
        if (clip == null)
        {
            Debug.LogWarning($"zr: pet has no clip {name}");
            return;
        }
        int slot = active < 0 ? 0 : 1 - active;
        if (slots[slot].IsValid())
        {
            graph.Disconnect(mixer, slot);
            slots[slot].Destroy();
        }
        slots[slot] = AnimationClipPlayable.Create(graph, clip);
        graph.Connect(slots[slot], 0, mixer, slot);
        previous = active;
        active = slot;
        blend = previous < 0 ? 1 : 0;
        Weigh();
    }

    void Weigh()
    {
        mixer.SetInputWeight(active, blend);
        if (previous >= 0)
            mixer.SetInputWeight(previous, 1 - blend);
    }

    void Update()
    {
        if (active >= 0 && blend < 1)
        {
            blend = Mathf.Min(1, blend + Time.deltaTime / fade);
            Weigh();
        }
        if (Time.time < next)
            return;
        showing = (showing + 1) % kind.clips.Length;
        var c = kind.clips[showing];
        Play(c.name);
        next = Time.time + (c.clip.isLooping ? hold : c.clip.length + 1);
        Debug.Log($"zr: pet shows {c.name}");
    }

    void OnDestroy()
    {
        if (graph.IsValid())
            graph.Destroy();
    }
}
