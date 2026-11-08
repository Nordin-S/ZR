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

    public Clip[] clips;
    [Tooltip("Metres a second the walk covers at speed 1, so the feet don't slide")]
    public float walkSpeed = 0.409f;
    [Tooltip("Metres a second the trot covers at speed 1")]
    public float trotSpeed = 0.846f;
    [Tooltip("Its body's radius on the ground, metres, for navigation")]
    public float radius = 0.15f;
    [Tooltip("Its height, metres, for navigation and for keeping out of the user's view of a panel")]
    public float height = 0.5f;
    [Tooltip("Metres from the wrist to the front toes' tip, and from the hock to the hind toes' tip: the paw bones are the "
             + "rig's last, with no bone after them to say where they end")]
    public float frontPaw = 0.057f, hindPaw = 0.146f;

    public AnimationClip Find(string name)
    {
        foreach (var c in clips)
            if (c.name == name)
                return c.clip;
        return null;
    }
}
