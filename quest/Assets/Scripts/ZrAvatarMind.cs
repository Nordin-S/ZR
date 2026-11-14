using System;

/// iris's own mind (avatar spec, Behaviour; slice 2): two needs that drift, a utility score per behaviour from the needs
/// and what she senses, the highest winning, and the one running kept unless another beats it by Margin, as the fox's
/// (ZrPetMind). Plain C#, tested on its own (quest/CompanionTests); ZrAvatar senses, carries out the behaviour, says when
/// one with an end of its own is done (Finished), and calls Think about five times a second.
///
/// In or out is the frame round the rest: from In only Out can win (called by the user, greeting them back, a hand held
/// out to her, or lonely while the user idles), and Out holds until she is whole; out, the rest compete, and only Leave
/// takes her back in (sent back, five minutes of the user's work, or her session gone), held until she has dissolved.
/// Out always ends in a greeting. Her session gone (zr-host stopped, or herdr's `iris` ended) beats everything: she is
/// light, and without iris there is nobody to show (A8). Each change says what made it win (Why), for the log (A9).
///
/// Slice 3, the stack for two: the small LLM and Claude ask her (Ask) to come out, go in, or take a step (Intent: go
/// to, look at, wait), which ZrAvatar carries out and ends (Finished). Asked, she ranks below what the user started
/// with her (a call, a hand held out, a greeting) and above what she would do by herself, as the fox's intents do.
///
/// Play (avatar spec, Play): a game of fetch with the fox, on her own while the user idles with the ball loose and the
/// fox about, at most every PlayEvery; or asked (Claude's plan, behave play). Below watching: the user's work ends it.
/// Moving out of the user's way (Follow) only pauses a game: it goes on after (InGame); anything else ends it.
public class ZrAvatarMind
{
    public enum Behaviour { In, Out, Rest, Follow, Watch, Greet, Investigate, Come, Leave, Intent, Play }

    // Rates per second, tuned on the headset. Company, her want of it: grows in the core or out unattended (from 0 to
    // OutCompany in about 8 minutes), met while the user attends to her or she greets them.
    public const float CompanyAlone = 1f / 700, CompanyAttended = 1f / 20;
    // Curiosity: rises over quiet and with each desktop event, spent looking into one.
    public const float CuriosityQuiet = 1f / 400, CuriosityEvent = 0.15f, InvestigateCuriosity = 0.25f, Curious = 0.15f;
    // Out on her own: this much company wanted, the user idle (no panel worked, nothing new) this long.
    public const float OutCompany = 0.7f, OutQuiet = 30;
    // Back on her own after this long of the user's work (seconds; spec: 5 min); breaks shorter than WorkBreak don't
    // end the stretch.
    public const float WorkLong = 300, WorkBreak = 30;
    // A greeting, an investigation, a call to come and a new place give up after these if never finished (seconds); a
    // desktop event is worth looking into this long after it came.
    public const float GreetGiveUp = 10, InvestigateGiveUp = 12, ComeGiveUp = 10, FollowGiveUp = 10, NoticeFor = 5;
    // A hand held out calls her for this long after it was last seen held out.
    public const float BeckonFor = 2;
    // Play on her own: the user idle this long (s), and this long since her last game.
    public const float PlayQuiet = 20, PlayEvery = 180;
    public const float Margin = 0.1f;

    public float Company = 0.5f, Curiosity = 0.3f;
    public Behaviour Current { get; private set; } = Behaviour.In;
    public float Since { get; private set; }
    /// What made the current behaviour win, as it won.
    public string Why { get; private set; } = "the start";

    /// What she senses this tick.
    public struct Senses
    {
        public bool Present;    // zr-host connected and her session (herdr's `iris`) up
        public bool Working;    // a panel in Pointer mode
        public bool Attending;  // the user has looked at her for a second or more
        public bool Returned;   // the user came back (the headset on after a pause, or the app started), this tick
        public float Quiet;     // seconds since the user last attended, worked a panel, or anything new happened
        public bool Beckoned;   // a hand held out toward her, still for a moment
        public bool PlaceBad;   // her place broke the rules: too near or far from the user, or in their way
        public bool BallFree;   // the ball loose on the deck, nobody holding it, the fox about to fetch it
    }

    bool greeting, coming, calledOut, sentBack, askedOut, askedIn, intending, askedPlay;
    float beckoned, noticed, worked, breakFor, sincePlay = PlayEvery;

    /// A game of fetch going: playing, or paused while she moves out of the user's way.
    public bool InGame { get; private set; }

    /// The user's call (the triangle, the wrist hub's tile): out, or back in. Out without her session, she stays in.
    public void Call(bool @out)
    {
        calledOut = @out && !IsOut;
        sentBack = !@out && IsOut;
    }

    /// Asked by the small LLM or Claude: Out to come out, Leave to go in, Intent for a step of theirs. Without her
    /// session it is dropped, as a call is.
    public void Ask(Behaviour b)
    {
        askedOut = b == Behaviour.Out && !IsOut;
        askedIn = b == Behaviour.Leave && IsOut;
        intending = b == Behaviour.Intent;
        askedPlay = b == Behaviour.Play;
    }

    /// What she was asked, dropped (a step cut, expired or given up on).
    public void Drop() => askedOut = askedIn = intending = askedPlay = false;

    /// Whether she is out of the core or on her way out (her body drawn, or being drawn).
    public bool IsOut => Current != Behaviour.In && Current != Behaviour.Leave;

    /// A desktop event (a window opened, a notification).
    public void Notice()
    {
        noticed = NoticeFor;
        Curiosity = Clamp(Curiosity + CuriosityEvent);
    }

    /// A behaviour with an end of its own says it is done: whole (Out), dissolved (Leave), the wave over (Greet), at
    /// her new place (Follow, Come), the look over (Investigate).
    public void Finished(Behaviour b)
    {
        if (b != Current)
            return;
        switch (b)
        {
            case Behaviour.Out:
                calledOut = askedOut = false;
                // Whoever brought her out, she says hello.
                greeting = true;
                Switch(Behaviour.Rest, "out");
                break;
            case Behaviour.Leave:
                sentBack = askedIn = false;
                Switch(Behaviour.In, "dissolved");
                break;
            case Behaviour.Greet:
                greeting = false;
                break;
            case Behaviour.Come:
                coming = false;
                break;
            case Behaviour.Intent:
                intending = false;
                break;
            case Behaviour.Investigate:
                noticed = 0;
                Curiosity = Clamp(Curiosity - InvestigateCuriosity);
                break;
            case Behaviour.Play:
                askedPlay = false;
                InGame = false;
                break;
        }
        if (b == Behaviour.Follow && InGame)
            Switch(Behaviour.Play, "back to the game");
        else if (b != Behaviour.Out && b != Behaviour.Leave)
            Switch(Behaviour.Rest, $"{Name(b)} done");
    }

    /// Advances the needs by dt and picks the behaviour.
    public Behaviour Think(float dt, Senses s)
    {
        if (s.Returned)
            greeting = true;
        if (s.Beckoned)
        {
            beckoned = BeckonFor;
            coming = true;
            s.Attending = true;
        }
        else
            beckoned -= dt;
        // The user's work: a stretch, broken only by a pause longer than WorkBreak. Calling her out starts it afresh,
        // or five minutes of work would send her straight back.
        breakFor = s.Working ? 0 : breakFor + dt;
        worked = calledOut || breakFor > WorkBreak ? 0 : s.Working ? worked + dt : worked;
        // Company is her want of it: it grows alone and is met by the user's attention or her greeting them.
        bool together = s.Attending || Current == Behaviour.Greet;
        Company = Clamp(Company + dt * (together ? -CompanyAttended : CompanyAlone));
        Curiosity = Clamp(Curiosity + dt * CuriosityQuiet);
        Since += dt;
        sincePlay = InGame ? 0 : sincePlay + dt;
        noticed = Current == Behaviour.Investigate ? (Since > InvestigateGiveUp ? 0 : noticed) : noticed - dt;
        if (Current == Behaviour.Greet && Since > GreetGiveUp)
            greeting = false;
        if (Current == Behaviour.Come && Since > ComeGiveUp)
            coming = false;
        if (!s.Present)
        {
            calledOut = coming = greeting = askedPlay = false;
            Drop();
            noticed = 0;
        }
        if (sentBack || askedIn)
        {
            // Sent back, she doesn't come straight out again by herself.
            Company = 0;
            coming = greeting = false;
        }

        var best = Current;
        float current = Score(Current, s), top = current;
        foreach (Behaviour b in Enum.GetValues(typeof(Behaviour)))
        {
            float v = Score(b, s);
            if (b != Current && v > top && (v > current + Margin || current <= 0 || v >= 1))
            {
                best = b;
                top = v;
            }
        }
        if (best != Current)
            Switch(best, Reason(best, s));
        return Current;
    }

    void Switch(Behaviour b, string why)
    {
        // Asked, the game starts; from there it is a game like her own.
        if (b == Behaviour.Play)
        {
            InGame = true;
            askedPlay = false;
        }
        else if (b != Behaviour.Follow)
            InGame = false;
        Current = b;
        Since = 0;
        Why = why;
    }

    /// 0 means it can't run now; 1 is the user's or her session's say, which needs no margin.
    public float Score(Behaviour b, Senses s)
    {
        bool @in = Current == Behaviour.In, leaving = Current == Behaviour.Leave, rezzing = Current == Behaviour.Out;
        bool whole = !@in && !leaving && !rezzing;
        switch (b)
        {
            case Behaviour.In:
                return @in ? 0.3f : 0;
            case Behaviour.Out:
                if (rezzing)
                    return s.Present ? 1 : 0;
                if (!@in || !s.Present)
                    return 0;
                if (calledOut)
                    return 1;
                if (greeting)
                    return 0.95f;
                if (coming && beckoned > 0)
                    return 0.93f;
                // Asked out, or asked a step: any step brings her out first.
                if (askedOut || intending || askedPlay)
                    return 0.9f;
                return Company >= OutCompany && s.Quiet >= OutQuiet && !s.Working ? 0.6f : 0;
            case Behaviour.Leave:
                if (leaving)
                    return 1;
                if (@in)
                    return 0;
                if (!s.Present || sentBack)
                    return 1;
                if (askedIn)
                    return 0.9f;
                return whole && worked >= WorkLong ? 0.85f : 0;
        }
        if (!whole)
            return 0;
        switch (b)
        {
            case Behaviour.Rest:
                return 0.3f;
            case Behaviour.Watch:
                return s.Working ? 0.7f : 0;
            case Behaviour.Greet:
                return greeting ? 0.95f : 0;
            case Behaviour.Come:
                // The user's say, as a call is: it needs no margin over a step she was asked.
                return coming && (beckoned > 0 || Current == Behaviour.Come) ? 1 : 0;
            case Behaviour.Follow:
                // Above Watch by more than Margin: at 0.8 it never beat watching, and she stood in the user's way.
                return s.PlaceBad || Current == Behaviour.Follow && Since < FollowGiveUp ? 0.85f : 0;
            case Behaviour.Investigate:
                return noticed > 0 && Curiosity >= Curious ? 0.88f : 0;
            case Behaviour.Intent:
                return intending ? 0.9f : 0;
            case Behaviour.Play:
                if (askedPlay)
                    return 0.9f;
                if (Current == Behaviour.Play || InGame)
                    return 0.5f;
                return !s.Working && s.BallFree && s.Quiet >= PlayQuiet && sincePlay >= PlayEvery ? 0.5f : 0;
        }
        return 0;
    }

    string Reason(Behaviour b, Senses s)
    {
        switch (b)
        {
            case Behaviour.Out:
                return calledOut ? "called out by the user" : greeting ? "the user is back" : coming ? "a hand held out to her"
                    : askedOut || intending || askedPlay ? "asked out" : $"lonely (company {Company:F2}), the user idle {s.Quiet:F0} s";
            case Behaviour.Leave:
                return !s.Present ? "her session is gone" : sentBack ? "sent back by the user" : askedIn ? "asked in"
                    : $"the user has worked {worked / 60:F0} min";
            case Behaviour.Intent:
                return "asked";
            case Behaviour.Play:
                return askedPlay ? "asked to play" : $"the ball loose and the fox about, the user idle {s.Quiet:F0} s";
            case Behaviour.Rest:
                return "nothing else on";
            case Behaviour.Watch:
                return "the user works a panel";
            case Behaviour.Greet:
                return "hello";
            case Behaviour.Come:
                return "a hand held out to her";
            case Behaviour.Follow:
                return "her place has gone bad";
            case Behaviour.Investigate:
                return $"a desktop event (curiosity {Curiosity:F2})";
        }
        return "";
    }

    static string Name(Behaviour b) => b.ToString().ToLowerInvariant();

    static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
