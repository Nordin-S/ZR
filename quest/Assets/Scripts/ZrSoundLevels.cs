using UnityEngine;

/// The headset's own sound, by kind (Sound › Sound in VR, the user's call 2026-11-14: iris's voice was lost under the
/// Hub's ambience, and each kind wants its own level): all of it, the environment's, iris's voice, the companions'
/// sounds (the fox, the ball, iris coming and going) and the menu's ticks. Each a level 0-1 and on or off, the level
/// kept while off; kept on the headset like the hub's size. The laptop's own volume stays the host's (the Sound page).
public static class ZrSoundLevels
{
    public enum Kind { Overall, Environment, Voice, Companions, Menu }

    public static readonly string[] Names = { "Overall", "Environment", "Voice", "Companions", "Menu" };
    /// One press of − or +.
    public const float Step = 0.1f;

    static readonly float[] levels = new float[5];
    static readonly bool[] off = new bool[5];
    static bool loaded, dirty;
    static float changedAt;

    /// What the kind plays at: its level, or 0 while off. Overall is applied to everything (AudioListener).
    public static float Of(Kind k)
    {
        Load();
        return off[(int)k] ? 0 : levels[(int)k];
    }

    public static float Level(Kind k)
    {
        Load();
        return levels[(int)k];
    }

    public static bool Off(Kind k)
    {
        Load();
        return off[(int)k];
    }

    /// To `level` (rounded to a percent); setting a level turns it on.
    public static void Set(Kind k, float level)
    {
        Load();
        level = Mathf.Clamp01(Mathf.Round(level * 100) / 100);
        if (Mathf.Approximately(levels[(int)k], level) && !off[(int)k])
            return;
        levels[(int)k] = level;
        off[(int)k] = false;
        Changed();
    }

    /// One step down or up from where it is.
    public static void Nudge(Kind k, int direction) => Set(k, Level(k) + direction * Step);

    public static void Toggle(Kind k)
    {
        Load();
        off[(int)k] = !off[(int)k];
        Changed();
    }

    static void Changed()
    {
        for (int i = 0; i < levels.Length; i++)
        {
            PlayerPrefs.SetFloat(Key((Kind)i), levels[i]);
            PlayerPrefs.SetInt(Key((Kind)i) + ".off", off[i] ? 1 : 0);
        }
        AudioListener.volume = Of(Kind.Overall);
        dirty = true;
        changedAt = Time.unscaledTime;
    }

    /// Written out once the stick has rested half a second, not every frame it moves (the menu calls this).
    public static void Flush()
    {
        if (!dirty || Time.unscaledTime - changedAt < 0.5f)
            return;
        dirty = false;
        PlayerPrefs.Save();
    }

    static string Key(Kind k) => "zr.sound." + k.ToString().ToLowerInvariant();

    static void Load()
    {
        if (loaded)
            return;
        loaded = true;
        for (int i = 0; i < levels.Length; i++)
        {
            levels[i] = PlayerPrefs.GetFloat(Key((Kind)i), 1);
            off[i] = PlayerPrefs.GetInt(Key((Kind)i) + ".off", 0) != 0;
        }
        AudioListener.volume = Of(Kind.Overall);
    }

    /// Once the first scene is up: the overall level holds from the start, before anything asks for a level.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Apply() => Load();
}
