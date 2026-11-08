using System;
using System.IO;
using UnityEngine;

/// The pet's saved state (companions spec, Persistence) as zr-host keeps it (proto/wire.md, COMPANION and
/// COMPANION_EVENT): sent every few seconds and on change, and kept on the headset too
/// (persistentDataPath/companions/pet.json) for when the host isn't there. The newer one wins.
[Serializable]
public class ZrPetState
{
    public string type = "state";
    public string kind, name;
    public long updated;  // unix ms; 0 from a host with nothing saved
    public Body state = new Body();

    [Serializable]
    public class Body
    {
        public float energy, curiosity, affection, play;
        public string behaviour;
        // Where it was, in that environment's world space (each has its own deck).
        public string environment;
        public float x, z, yaw;
    }

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static string FilePath => Path.Combine(Application.persistentDataPath, "companions", "pet.json");

    /// The headset's copy, or null if there's none (or it can't be read).
    public static ZrPetState Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;
            var s = JsonUtility.FromJson<ZrPetState>(File.ReadAllText(FilePath));
            return s != null && s.updated > 0 && !string.IsNullOrEmpty(s.kind) ? s : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"zr: pet state {FilePath}: {e.Message}");
            return null;
        }
    }

    /// Written whole to a new file first, so a crash mid-write leaves the last good copy.
    public void Keep()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string temp = FilePath + ".new";
            File.WriteAllText(temp, JsonUtility.ToJson(this));
            if (File.Exists(FilePath))
                File.Delete(FilePath);
            File.Move(temp, FilePath);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"zr: pet state not kept: {e.Message}");
        }
    }
}

/// A COMPANION message's fields, whatever its type; a state's own come as ZrPetState.
[Serializable]
public class ZrCompanionMessage
{
    public string type, kind, app_id;
    public long id, sent_ns, updated;
    public int window;
    public bool shown;
}

/// COMPANION_EVENT: a behaviour change, or a reaction that isn't one (an ear for a desktop event while busy or
/// asleep). `event` names the desktop event it answers (0: none); `at` is host time (0 until the clock syncs).
[Serializable]
public class ZrPetReport
{
    public string type, from, to;
    public long at, @event;
}
