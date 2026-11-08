using System;
using UnityEngine;

/// A kind of pet as data (companions spec, Kinds are swappable): its clips under the names every kind shares, so the
/// pet's logic asks for "sit" and doesn't know which kind runs. One asset per kind, made by its importer
/// (ZrPetImport for the fox); the rest of what a kind carries comes with the code that needs it.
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

    public AnimationClip Find(string name)
    {
        foreach (var c in clips)
            if (c.name == name)
                return c.clip;
        return null;
    }
}
