using System;

/// The pet's behaviour layer (companions spec, Needs and Behaviours): four needs that drift with time and with what
/// the pet does, a utility score per behaviour from the needs and what it senses, the highest winning, and the one
/// running kept unless another beats it by Margin, so it doesn't flicker. Plain C# with no Unity, so it's tested on
/// its own (quest/CompanionTests); ZrPet senses, carries out the behaviour, and calls Think about five times a second.
/// Investigate follows a desktop event from zr-host (Notice); moving aside is a reflex in ZrPet. Gestures at the pet
/// (a hand held out low to it, a finger stroking its back, the ray on it with a pinch) are attention too: a hand held
/// out calls it over (Come), stroking holds it there content (Petted), a poke on it makes it playful. An intent from
/// above (the small LLM, slice 2; Claude's plans later) takes over for a while (Intend): a step of its own (Intent:
/// go to, look at, an emote, wait) or one of its behaviours. Any gesture at it cuts an intent short: the user first.
/// The ball (ZrBall): the user throwing it is a game they started, so the pet fetches it (Fetch: after it, back to
/// the user with it, dropped at their feet) over all but a stroke or a greeting, until ZrPet says it's done or it gives
/// up; playful enough and on its own, with the ball lying loose, it plays with that (Play; ZrPet bats it about).
public class ZrPetMind
{
    public enum Behaviour { Rest, Follow, Watch, Greet, Explore, Play, Sleep, Investigate, Come, Petted, Intent, Fetch }

    // Rates per second, tuned on the headset (spec: constants in one file).
    public const float EnergyActive = 1f / 600, EnergyStill = 1f / 2400, EnergyAsleep = 1f / 240;
    public const float CuriosityQuiet = 1f / 300, CuriosityExploring = 1f / 40;
    public const float AffectionAttended = 1f / 20, AffectionAlone = 1f / 3600, AffectionStroked = 1f / 8;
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
    // A hand held out calls it for this long after it was last seen held out; coming gives up after the second. A
    // poke on it adds this much play. Petted lingers this long after the last stroke.
    public const float BeckonFor = 2, ComeGiveUp = 10, PokePlay = 0.25f, PettedLinger = 2;
    // A challenger must beat the running behaviour by this much.
    public const float Margin = 0.1f;
    // Tired, sleep beats following (0.8) by the margin: a tired pet lies down rather than trail the user forever.
    public const float SleepTired = 0.92f;
    // An intent is an instruction, so it needs no margin: it takes over from what scores less (investigating the
    // event it answers, 0.88; asleep, 0.92 at most), not from what the user started (Come 0.93, Greet 0.95, Petted
    // 0.99); a gesture cuts it short anyway. It lasts at most IntentMost seconds.
    public const float IntentScore = 0.925f, IntentMost = 15;
    // Fetching a throw is the user's game: over coming (0.93) and an intent, under a greeting (0.95) and a stroke
    // (0.99). It gives up after FetchGiveUp seconds (a ball it can't reach); a throw adds ThrowPlay to play, and
    // fetching spends play at FetchPlaying of playing's rate.
    public const float FetchScore = 0.94f, FetchGiveUp = 25, ThrowPlay = 0.15f, FetchPlaying = 0.5f;
    // On its own with the ball lying loose, it plays with it once this playful, until play falls to the second.
    public const float PlayAlone = 0.7f, PlayAloneUntil = 0.3f;

    // The persona's scales on the needs' slow drifts (companion_persona, 0.5-2 times): how fast it tires, grows curious,
    // gets lonely and grows playful by itself, its character. What the user does to it keeps its own rates.
    public float EnergyScale = 1, CuriosityScale = 1, AffectionScale = 1, PlayScale = 1;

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
        public bool Beckoned;       // a hand held out low toward it, still for a moment
        public bool Stroked;        // a finger stroking along its back
        public bool Poked;          // the ray on it with a pinch, this tick
        public bool Thrown;         // the user threw the ball, this tick
        public bool BallLoose;      // the ball lies (or rolls) free where it can get it, nobody holding it
    }

    bool greeting;
    float sinceAttended = float.MaxValue;
    float noticed;  // seconds a desktop event stays worth investigating
    float beckoned, sinceStroked = float.MaxValue, fetchFor;
    bool coming, fetching;
    Behaviour intended;
    float intendLeft;
    bool timed;

    /// Whether an intent is still on, and how the last one ended: "done", "cut" (a gesture at it) or "expired"
    /// (its time ran out first); null until one ends, then read once by EndedIntent.
    public bool Intending => intendLeft > 0;
    string ended;

    /// From above: do `b` (Intent: the step ZrPet holds) for at most `seconds`. A timed one (a behaviour, a look, a
    /// wait) is done when they are up; an untimed step (go to, an emote) ends itself, and runs out of time otherwise.
    public void Intend(Behaviour b, float seconds, bool timed)
    {
        intended = b;
        this.timed = timed;
        intendLeft = Math.Min(Math.Max(seconds, 0.5f), IntentMost);
        ended = null;
    }

    /// How the last intent ended, once.
    public string EndedIntent()
    {
        var e = ended;
        ended = null;
        return e;
    }

    void EndIntent(string how)
    {
        if (intendLeft > 0)
            ended = how;
        intendLeft = 0;
    }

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
        Current = b == Behaviour.Greet || b == Behaviour.Investigate || b == Behaviour.Come || b == Behaviour.Petted ||
                  b == Behaviour.Intent || b == Behaviour.Fetch ? Behaviour.Rest : b;
        Since = 0;
    }

    /// Advances the needs by dt and picks the behaviour.
    public Behaviour Think(float dt, Senses s)
    {
        if (s.Returned)
            greeting = true;
        // Every gesture at it is attention, and the user's over whatever it was told.
        s.Attending |= s.Beckoned || s.Stroked || s.Poked || s.Thrown;
        if (s.Thrown)
        {
            fetching = true;
            fetchFor = 0;
            Play = Clamp(Play + ThrowPlay);
        }
        if (s.Beckoned || s.Stroked || s.Poked || s.Thrown)
            EndIntent("cut");
        // Only while it is at it: a greeting it won't cut doesn't use up the time, so "done" means it was done.
        else if (intendLeft > 0 && Current == intended)
        {
            intendLeft -= dt;
            if (intendLeft <= 0)
                ended = timed ? "done" : "expired";
        }
        if (s.Beckoned)
        {
            beckoned = BeckonFor;
            coming = true;
        }
        else
            beckoned -= dt;
        if (s.Poked)
            Play = Clamp(Play + PokePlay);
        sinceStroked = s.Stroked ? 0 : sinceStroked + dt;
        sinceAttended = s.Attending ? 0 : sinceAttended + dt;
        Drift(dt, s);
        Since += dt;
        if (Current == Behaviour.Greet && Since > GreetGiveUp)
            greeting = false;
        if (Current == Behaviour.Come && Since > ComeGiveUp)
            coming = false;
        // From the last throw: a throw while it fetches starts it afresh.
        if (Current == Behaviour.Fetch && (fetchFor += dt) > FetchGiveUp)
            fetching = false;
        noticed = Current == Behaviour.Investigate ? (Since > InvestigateGiveUp ? 0 : noticed) : noticed - dt;

        var best = Current;
        float current = Score(Current, s), top = current;
        foreach (Behaviour b in Enum.GetValues(typeof(Behaviour)))
        {
            float v = Score(b, s);
            bool told = b == intended && intendLeft > 0;
            if (b != Current && v > top && (v > current + Margin || current <= 0 || told))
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
        if (b == Behaviour.Come)
            coming = false;
        if (b == Behaviour.Fetch)
            fetching = false;
        if (b == Behaviour.Intent)
            EndIntent("done");
        if (b == Behaviour.Investigate && Current == Behaviour.Investigate)
        {
            noticed = 0;
            Curiosity = Clamp(Curiosity - InvestigateCuriosity);
        }
    }

    /// The persona's scales; 0 (not set) is the default, and each is held to 0.5-2 whatever comes.
    public void Scale(float energy, float curiosity, float affection, float play)
    {
        static float Held(float v) => v <= 0 ? 1 : v < 0.5f ? 0.5f : v > 2 ? 2 : v;
        EnergyScale = Held(energy);
        CuriosityScale = Held(curiosity);
        AffectionScale = Held(affection);
        PlayScale = Held(play);
    }

    void Drift(float dt, Senses s)
    {
        bool asleep = Current == Behaviour.Sleep;
        bool playing = Current == Behaviour.Play || Current == Behaviour.Fetch;
        float tiring = (s.Moving || playing ? EnergyActive : EnergyStill) * EnergyScale;
        Energy += dt * (asleep ? EnergyAsleep : -tiring);
        Curiosity += dt * (Current == Behaviour.Explore ? -CuriosityExploring : asleep ? 0 : CuriosityQuiet * CuriosityScale);
        Affection += dt * (s.Stroked ? AffectionStroked : s.Attending ? AffectionAttended : -AffectionAlone * AffectionScale);
        Play += dt * (Current == Behaviour.Play ? -PlayPlaying : Current == Behaviour.Fetch ? -PlayPlaying * FetchPlaying
            : asleep ? 0 : PlayRise * PlayScale);
        Energy = Clamp(Energy);
        Curiosity = Clamp(Curiosity);
        Affection = Clamp(Affection);
        Play = Clamp(Play);
    }

    /// 0 means it can't run now.
    public float Score(Behaviour b, Senses s)
    {
        if (intendLeft > 0 && b == intended)
            return IntentScore;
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
                if (s.Working || s.Stroked || s.Beckoned)
                    return 0;
                if (attended && Play > (Current == Behaviour.Play ? 0.1f : Playful))
                    return 0.6f + 0.3f * Play;
                // Alone, with the ball to bat about: a little under exploring when curious too, over resting.
                return s.BallLoose && Play > (Current == Behaviour.Play ? PlayAloneUntil : PlayAlone) ? 0.45f + 0.3f * Play : 0;
            case Behaviour.Fetch:
                // A stroke pauses it, as it does coming; it fetches on after.
                return fetching && !s.Stroked ? FetchScore : 0;
            case Behaviour.Sleep:
                // Attention wakes it; asleep it stays down until rested, or while the room stays idle: else, rested
                // in an idle room, it fell asleep and woke on every other think.
                if (s.Attending)
                    return 0;
                bool idle = s.Quiet > QuietSleep && !s.Working;
                if (Current == Behaviour.Sleep)
                    return Energy < Rested || idle ? 0.9f : 0;
                return Energy < Tired ? SleepTired : idle ? 0.85f : 0;
            case Behaviour.Come:
                // Called by a hand held out: it comes until it's there (ZrPet says so), or the hand has gone a while.
                return coming && !s.Stroked && (beckoned > 0 || Current == Behaviour.Come) ? 0.93f : 0;
            case Behaviour.Petted:
                // Beats all but a greeting by the margin (coming and play give way to a stroke, as play does to a call),
                // and a stroke wakes it.
                return sinceStroked <= (Current == Behaviour.Petted ? PettedLinger : 0) ? 0.99f : 0;
            case Behaviour.Investigate:
                // Beats resting, watching and exploring; not following, greeting or playing, and asleep it stays down.
                return noticed > 0 && Current != Behaviour.Sleep ? 0.88f : 0;
        }
        return 0;
    }

    static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
