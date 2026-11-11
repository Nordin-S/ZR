using System;
using UnityEngine;

/// A kind of pet as data (companions spec, Kinds are swappable): its clips under the names every kind shares, so the
/// pet's logic asks for "sit" and doesn't know which kind runs. One asset per kind, made by its importer
/// (ZrPetImport for the fox), with what its body needs to move without sliding and to keep out of the way.
[CreateAssetMenu(menuName = "zr/Pet Kind")]
public class ZrPetKind : ScriptableObject
{
    [Serializable]
    public struct Clip
    {
        public string name;
        public AnimationClip clip;
    }

    [Serializable]
    public struct Sound
    {
        public string name;
        public AudioClip clip;
    }

    public Clip[] clips;
    [Tooltip("Its sounds under the shared names: chirp, query, content, sigh")]
    public Sound[] sounds;
    [Tooltip("Metres a second the walk covers at speed 1, so the feet don't slide")]
    public float walkSpeed = 0.409f;
    [Tooltip("Metres a second the trot covers at speed 1")]
    public float trotSpeed = 0.846f;
    [Tooltip("Metres a second the canter (its run) covers at speed 1")]
    public float runSpeed = 2.777f;
    [Tooltip("Its body's radius on the ground, metres, for navigation")]
    public float radius = 0.15f;
    [Tooltip("Its height, metres, for navigation and for keeping out of the user's view of a panel")]
    public float height = 0.5f;
    [Tooltip("Metres from the ball of the front foot to the toes' tip, and of the hind: the toe bones are the rig's last, "
             + "with no bone after them to say where they end")]
    public float frontToes = 0.041f, hindToes = 0.048f;
    [Tooltip("Where it holds a ball (ZrBall) in its mouth, in its head bone's space: just behind the snout's tip and "
             + "under it")]
    public Vector3 mouth = new Vector3(0, 0.115f, -0.025f);

    public AnimationClip Find(string name)
    {
        foreach (var c in clips)
            if (c.name == name)
                return c.clip;
        return null;
    }

    public AudioClip SoundOf(string name)
    {
        if (sounds != null)
            foreach (var s in sounds)
                if (s.name == name)
                    return s.clip;
        return null;
    }
}
