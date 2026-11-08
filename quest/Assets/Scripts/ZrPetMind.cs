using System;

/// The pet's behaviour layer (companions spec, Needs and Behaviours): four needs that drift with time and with what
/// the pet does, a utility score per behaviour from the needs and what it senses, the highest winning, and the one
/// running kept unless another beats it by Margin, so it doesn't flicker. Plain C# with no Unity, so it's tested on
/// its own (quest/CompanionTests); ZrPet senses, carries out the behaviour, and calls Think about five times a second.
/// Investigate follows a desktop event from zr-host (Notice); moving aside is a reflex in ZrPet.
public class ZrPetMind
{
    public enum Behaviour { Rest, Follow, Watch, Greet, Explore, Play, Sleep, Investigate }

    // Rates per second, tuned on the headset (spec: constants in one file).
    public const float EnergyActive = 1f / 600, EnergyStill = 1f / 2400, EnergyAsleep = 1f / 240;
    public const float CuriosityQuiet = 1f / 300, CuriosityExploring = 1f / 40;
    public const float AffectionAttended = 1f / 20, AffectionAlone = 1f / 3600;
    public const float PlayRise = 1f / 600, PlayPlaying = 1f / 25;

    // Follow starts once the user is this far (metres, from the pet) and stops once back within the second: past the
    // farthest spot it settles at by them (ZrPet SpotFar, 1.4), or it could settle there still following, for good.
    public const float FollowFrom = 2f, FollowTo = 1.6f;
    // Asleep below this energy, awake again above the second.
    public const float Tired = 0.2f, Rested = 0.95f;
    // Asleep after the room has been quiet this long (seconds): no attention, no panel worked, nothing new.
    public const float QuietSleep = 600;
    public const float Curious = 0.55f, Playful = 0.5f;
    // A greeting that never finishes (no way to the user) gives up after this long.
    public const float GreetGiveUp = 15;
    // Attention keeps play going this long after the user looks away.
    public const float PlayAttention = 3;
    // A desktop event is worth looking into for this long after it came (seconds), unless something else is going on;
    // investigating gives up after the second, and each one leaves it this much less curious.
    public const float NoticeFor = 5, InvestigateGiveUp = 12, InvestigateCuriosity = 0.1f;
    // A challenger must beat the running behaviour by this much.
    public const float Margin = 0.1f;
    // Tired, sleep beats following (0.8) by the margin: a tired pet lies down rather than trail the user forever.
    public const float SleepTired = 0.92f;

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
    float noticed;  // seconds a desktop event stays worth investigating

    /// A desktop event (a window opened, a notification): investigated if nothing more pressing is on, else only an
    /// ear for it. Asleep it doesn't wake.
    public void Notice() => noticed = NoticeFor;

    /// The needs and behaviour as they were saved (zr-host, or the headset's own copy). What ends by itself (a
    /// greeting, an investigation) comes back as rest.
    public void Restore(float energy, float curiosity, float affection, float play, Behaviour b)
    {
        Energy = Clamp(energy);
        Curiosity = Clamp(curiosity);
        Affection = Clamp(affection);
        Play = Clamp(play);
        Current = b == Behaviour.Greet || b == Behaviour.Investigate ? Behaviour.Rest : b;
        Since = 0;
    }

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
        noticed = Current == Behaviour.Investigate ? (Since > InvestigateGiveUp ? 0 : noticed) : noticed - dt;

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
        if (b == Behaviour.Investigate && Current == Behaviour.Investigate)
        {
            noticed = 0;
            Curiosity = Clamp(Curiosity - InvestigateCuriosity);
        }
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
                return Energy < Tired ? SleepTired : s.Quiet > QuietSleep && !s.Working ? 0.85f : 0;
            case Behaviour.Investigate:
                // Beats resting, watching and exploring; not following, greeting or playing, and asleep it stays down.
                return noticed > 0 && Current != Behaviour.Sleep ? 0.88f : 0;
        }
        return 0;
    }

    static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
