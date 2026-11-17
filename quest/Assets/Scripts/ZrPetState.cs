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
    // Where the pet stands in the panels' space as it was sent (ZrDesktop.Space), the space the host keeps the head
    // and panels in, so AI can say where it is from the user (companion_state). Not restored: the world position is.
    public float[] tracking;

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

/// A COMPANION message's fields, whatever its type; a state's own come as ZrPetState. An intent's: what it is
/// (`intent`: go_to, look_at, behave, emote, wait), its `target` (user, event, rail), `behaviour`, `emote` and
/// `seconds` as the intent has them, the event it answers (`event`, of kind `on`, with its `window` if any).
[Serializable]
public class ZrCompanionMessage
{
    // Which companion it is for: 1 (or left out, 0) the pet, 2 iris.
    public int companion;
    public string type, kind, app_id;
    public long id, sent_ns, updated;
    public int window;
    public bool shown;
    public string intent, target, behaviour, emote, on;
    // iris's gesture intent (slice 4); on `say`, what she says (slice 5).
    public string gesture, text;
    // On `heard` (what the user said to iris): why nothing came of it, if not "", and whether her session got it.
    public string error;
    public bool given;
    public int seconds;
    public long @event;
    // On `state` and `persona`: what Claude set (companion_persona).
    public ZrPersona persona;
    // On `plan` (companion_plan): its steps; `seconds` is then the whole plan's.
    public ZrStep[] steps;
}

/// A plan's step: an intent's fields, its target `user`, `rail` or `window` (with `window`, a panel's). iris's add
/// `pet` as a target, `point_at` (a window at `u`, `v`, 0-1 from the panel's top left, or the pet), `gesture` and `say`
/// (`text`).
[Serializable]
public class ZrStep
{
    public string intent, target, behaviour, emote, gesture, text;
    public int window, seconds;
    public float u, v;
}

/// COMPANION_EVENT `plan`: plan `id` started, or how it ended (done, cut, aborted, expired, refused) at step `step`.
[Serializable]
public class ZrPlanReport
{
    public string type, outcome;
    public long id, at;
    public int step;
}

/// The persona values Claude set: the needs' drifts scaled (0, not set, is the default). Its `text` is the small
/// LLM's, on the host.
[Serializable]
public class ZrPersona
{
    public Rates rates;

    [Serializable]
    public class Rates
    {
        public float energy, curiosity, affection, play;
    }
}

/// COMPANION_EVENT `look`: part `part` of `parts` of look `id`'s JPEG, base64 (ZrPetEyes), or its `error`.
[Serializable]
public class ZrLookReport
{
    public string type, jpg, error;
    public long id;
    public int part, parts;
}

/// COMPANION_EVENT `intent`: how the intent `id` ended: done, cut (a gesture, or a newer intent), expired or
/// refused.
[Serializable]
public class ZrIntentReport
{
    public string type, outcome;
    public long id, at;
}

/// COMPANION_EVENT: a behaviour change, or a reaction that isn't one (an ear for a desktop event while busy or
/// asleep), or something it perceived (`perceived`, its `kind`: beckoned, stroked, poked, attended, returned).
/// `event` names the desktop event it answers (0: none); `at` is host time (0 until the clock syncs).
[Serializable]
public class ZrPetReport
{
    public string type, from, to, kind;
    public long at, @event;
}
