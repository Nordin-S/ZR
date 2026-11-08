using System;

/// The pet's behaviour layer (companions spec, Needs and Behaviours): four needs that drift with time and with what
/// the pet does, a utility score per behaviour from the needs and what it senses, the highest winning, and the one
/// running kept unless another beats it by Margin, so it doesn't flicker. Plain C# with no Unity, so it's tested on
/// its own (quest/CompanionTests); ZrPet senses, carries out the behaviour, and calls Think about five times a second.
/// Investigate comes with desktop events from zr-host (slice 1's next step); moving aside is a reflex in ZrPet.
public class ZrPetMind
{
    public enum Behaviour { Rest, Follow, Watch, Greet, Explore, Play, Sleep }

    // Rates per second, tuned on the headset (spec: constants in one file).
    public const float EnergyActive = 1f / 600, EnergyStill = 1f / 2400, EnergyAsleep = 1f / 240;
    public const float CuriosityQuiet = 1f / 300, CuriosityExploring = 1f / 40;
    public const float AffectionAttended = 1f / 20, AffectionAlone = 1f / 3600;
    public const float PlayRise = 1f / 600, PlayPlaying = 1f / 25;

    // Follow starts once the user is this far (metres, from the pet) and stops once back within the second.
    public const float FollowFrom = 2f, FollowTo = 1.3f;
    // Asleep below this energy, awake again above the second.
    public const float Tired = 0.2f, Rested = 0.95f;
    // Asleep after the room has been quiet this long (seconds): no attention, no panel worked, nothing new.
    public const float QuietSleep = 600;
    public const float Curious = 0.55f, Playful = 0.5f;
    // A greeting that never finishes (no way to the user) gives up after this long.
    public const float GreetGiveUp = 15;
    // Attention keeps play going this long after the user looks away.
    public const float PlayAttention = 3;
    // A challenger must beat the running behaviour by this much.
    public const float Margin = 0.1f;

    public float Energy = 0.8f, Curiosity = 0.3f, Affection = 0.5f, Play = 0.3f;
    public Behaviour Current { get; private set; } = Behaviour.Rest;
    public float Since { get; private set; }

    /// What the pet senses this tick.
    public struct Senses
    {
        public float UserDistance;  // horizontal, metres
        public bool Working;        // a panel in Pointer mode
        public bool Attending;      // the user has looked at the pet for a second or more
        public bool Moving;         // the pet is walking
        public bool Returned;       // the user came back: the headset put on again after a pause, or 10+ min away
        public float Quiet;         // seconds since the user last attended, worked a panel, or anything new happened
    }

    bool greeting;
    float sinceAttended = float.MaxValue;

    /// Advances the needs by dt and picks the behaviour.
    public Behaviour Think(float dt, Senses s)
    {
        if (s.Returned)
            greeting = true;
        sinceAttended = s.Attending ? 0 : sinceAttended + dt;
        Drift(dt, s);
        Since += dt;
        if (Current == Behaviour.Greet && Since > GreetGiveUp)
            greeting = false;

        var best = Current;
        float current = Score(Current, s), top = current;
        foreach (Behaviour b in Enum.GetValues(typeof(Behaviour)))
        {
            float v = Score(b, s);
            if (b != Current && v > top && (v > current + Margin || current <= 0))
            {
                best = b;
                top = v;
            }
        }
        if (best != Current)
        {
            Current = best;
            Since = 0;
        }
        return Current;
    }

    /// A behaviour with an end of its own (the greeting's bow) says it is done.
    public void Finished(Behaviour b)
    {
        if (b == Behaviour.Greet)
            greeting = false;
    }

    void Drift(float dt, Senses s)
    {
        bool asleep = Current == Behaviour.Sleep;
        Energy += dt * (asleep ? EnergyAsleep : s.Moving || Current == Behaviour.Play ? -EnergyActive : -EnergyStill);
        Curiosity += dt * (Current == Behaviour.Explore ? -CuriosityExploring : asleep ? 0 : CuriosityQuiet);
        Affection += dt * (s.Attending ? AffectionAttended : -AffectionAlone);
        Play += dt * (Current == Behaviour.Play ? -PlayPlaying : asleep ? 0 : PlayRise);
        Energy = Clamp(Energy);
        Curiosity = Clamp(Curiosity);
        Affection = Clamp(Affection);
        Play = Clamp(Play);
    }

    /// 0 means it can't run now.
    public float Score(Behaviour b, Senses s)
    {
        switch (b)
        {
            case Behaviour.Rest:
                return 0.3f;
            case Behaviour.Follow:
                return s.UserDistance > (Current == Behaviour.Follow ? FollowTo : FollowFrom) ? 0.8f : 0;
            case Behaviour.Watch:
                return s.Working ? 0.7f : 0;
            case Behaviour.Greet:
                return greeting ? 0.95f : 0;
            case Behaviour.Explore:
                // Wandering off stops once curiosity is spent, a little below where it starts.
                float from = Current == Behaviour.Explore ? Curious - 0.25f : Curious;
                return !s.Working && Curiosity > from ? 0.4f + 0.35f * (Curiosity - Curious + 0.25f) / 0.7f : 0;
            case Behaviour.Play:
                bool attended = s.Attending || (Current == Behaviour.Play && sinceAttended < PlayAttention);
                return attended && !s.Working && Play > (Current == Behaviour.Play ? 0.1f : Playful) ? 0.6f + 0.3f * Play : 0;
            case Behaviour.Sleep:
                // Attention wakes it; asleep it stays down until rested.
                if (s.Attending)
                    return 0;
                if (Current == Behaviour.Sleep)
                    return Energy < Rested ? 0.9f : 0;
                return Energy < Tired ? 0.9f : s.Quiet > QuietSleep && !s.Working ? 0.85f : 0;
        }
        return 0;
    }

    static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
