using System;
using B = ZrPetMind.Behaviour;

/// ZrPetMind against the companions spec's behaviour table (The pet: Needs, Behaviours). `run.sh` builds and runs
/// this; it exits non-zero on any failure.
static class Tests
{
    const float Tick = 0.2f;  // ZrPet thinks five times a second
    static int failed, passed;

    static int Main()
    {
        RestsByDefault();
        FollowsWithHysteresis();
        WatchesWhileWorking();
        GreetsUntilBowed();
        GreetGivesUp();
        ExploresWhenCurious();
        NoExploringWhileWorking();
        PlaysWhileAttended();
        SleepsWhenTired();
        SleepsWhenQuiet();
        AttentionWakes();
        NoFlicker();
        NeedsStayInRange();
        TiredSleepsInsteadOfFollowing();
        FollowEndsAtTheFarthestSpot();
        InvestigatesDesktopEvents();
        InvestigatesOnlyWhenFree();
        Restores();
        ComesWhenBeckoned();
        ComeGivesUp();
        PettedWhileStroked();
        StrokingWakesAndInterrupts();
        PokeMakesPlayful();
        IntentsTakeOver();
        GesturesCutIntents();
        IntentsEnd();
        PersonaScalesTheSlowDrifts();
        FetchesAThrow();
        FetchComesBeforeAllButStrokesAndGreetings();
        AThrowCutsAnIntent();
        FetchGivesUp();
        PlaysWithTheBallAlone();
        AvatarTests.Run();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static ZrPetMind.Senses Near() => new ZrPetMind.Senses { UserDistance = 1 };

    static B Run(ZrPetMind m, ZrPetMind.Senses s, float seconds)
    {
        var b = m.Current;
        for (float t = 0; t < seconds; t += Tick)
        {
            b = m.Think(Tick, s);
            s.Returned = false;
        }
        return b;
    }

    static void RestsByDefault()
    {
        var m = new ZrPetMind();
        Check("rests with nothing going on", Run(m, Near(), 5) == B.Rest);
    }

    static void FollowsWithHysteresis()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.UserDistance = 1.8f;
        Check("stays within FollowFrom", Run(m, s, 2) == B.Rest);
        s.UserDistance = 2.5f;
        Check("follows past FollowFrom", Run(m, s, 0.4f) == B.Follow);
        s.UserDistance = 1.8f;
        Check("keeps following until FollowTo", Run(m, s, 1) == B.Follow);
        s.UserDistance = 1.0f;
        Check("stops at FollowTo", Run(m, s, 0.4f) == B.Rest);
    }

    static void WatchesWhileWorking()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.Working = true;
        Check("watches the user work", Run(m, s, 1) == B.Watch);
        s.Working = false;
        Check("rests when work stops", Run(m, s, 1) == B.Rest);
    }

    static void GreetsUntilBowed()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.Returned = true;
        Check("greets the returning user", Run(m, s, 0.4f) == B.Greet);
        Check("keeps greeting until the bow", Run(m, Near(), 5) == B.Greet);
        m.Finished(B.Greet);
        Check("rests after the bow", Run(m, Near(), 0.4f) == B.Rest);
    }

    static void GreetGivesUp()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.Returned = true;
        Run(m, s, 0.4f);
        Check("a greeting that can't finish ends", Run(m, Near(), ZrPetMind.GreetGiveUp + 1) == B.Rest);
    }

    static void ExploresWhenCurious()
    {
        var m = new ZrPetMind { Curiosity = 0.9f };
        Check("explores when curious", Run(m, Near(), 0.4f) == B.Explore);
        var b = Run(m, Near(), 60);
        Check("stops exploring once curiosity is spent", b == B.Rest && m.Curiosity < ZrPetMind.Curious, $"{b} {m.Curiosity:F2}");
        bool again = false;
        for (float t = 0; t < 300 && !again; t += Tick)
            again = m.Think(Tick, Near()) == B.Explore;
        Check("curiosity rises again over a quiet stretch", again, $"{m.Curiosity:F2}");
    }

    static void NoExploringWhileWorking()
    {
        var m = new ZrPetMind { Curiosity = 0.95f };
        var s = Near();
        s.Working = true;
        Check("stays to watch, however curious", Run(m, s, 2) == B.Watch);
    }

    static void PlaysWhileAttended()
    {
        var m = new ZrPetMind { Play = 0.9f };
        var s = Near();
        s.Attending = true;
        Check("plays when playful and attended", Run(m, s, 0.4f) == B.Play);
        s.Attending = false;
        Check("keeps playing just after a glance away", Run(m, s, ZrPetMind.PlayAttention - 1) == B.Play);
        Check("stops once attention is gone", Run(m, s, 2) == B.Rest);
        Check("play falls while playing", m.Play < 0.9f, $"{m.Play:F2}");
    }

    static void SleepsWhenTired()
    {
        var m = new ZrPetMind { Energy = 0.15f };
        Check("sleeps when tired", Run(m, Near(), 0.4f) == B.Sleep);
        Check("stays asleep while resting", Run(m, Near(), 60) == B.Sleep);
        float slept = 0;
        while (m.Think(Tick, Near()) == B.Sleep && slept < 600)
            slept += Tick;
        Check("wakes once rested", m.Energy >= ZrPetMind.Rested && slept < 600, $"{m.Energy:F2} after {slept:F0} s");
    }

    static void SleepsWhenQuiet()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.Quiet = ZrPetMind.QuietSleep + 1;
        Check("sleeps when the room is quiet", Run(m, s, 0.4f) == B.Sleep);
        var r = new ZrPetMind { Energy = 1 };
        Check("rested, it sleeps in a quiet room too", Run(r, s, 0.4f) == B.Sleep);
        int woke = 0;
        for (float t = 0; t < 30; t += Tick)
            woke += r.Think(Tick, s) != B.Sleep ? 1 : 0;
        Check("and sleeps on while it stays quiet", woke == 0);
    }

    static void AttentionWakes()
    {
        var m = new ZrPetMind { Energy = 0.15f };
        Run(m, Near(), 1);
        var s = Near();
        s.Attending = true;
        Check("wakes when attended", Run(m, s, 0.4f) != B.Sleep);
    }

    static void NoFlicker()
    {
        // Curiosity crossing Curious back and forth by a hair shouldn't switch every tick.
        var m = new ZrPetMind { Curiosity = ZrPetMind.Curious + 0.01f };
        int switches = 0;
        var last = m.Current;
        for (int i = 0; i < 200; i++)
        {
            m.Curiosity = ZrPetMind.Curious + (i % 2 == 0 ? 0.01f : -0.01f);
            var b = m.Think(Tick, Near());
            if (b != last)
                switches++;
            last = b;
        }
        Check("no flicker at a threshold", switches <= 1, $"{switches} switches");
    }

    static void NeedsStayInRange()
    {
        var m = new ZrPetMind { Energy = 0.99f, Curiosity = 0.01f, Affection = 0.99f, Play = 0.01f };
        var s = Near();
        s.Attending = true;
        Run(m, s, 600);
        bool ok = m.Energy is >= 0 and <= 1 && m.Curiosity is >= 0 and <= 1 && m.Affection is >= 0 and <= 1 &&
                  m.Play is >= 0 and <= 1;
        Check("needs stay within 0-1", ok, $"{m.Energy:F2} {m.Curiosity:F2} {m.Affection:F2} {m.Play:F2}");
    }

    static void TiredSleepsInsteadOfFollowing()
    {
        // The log's case: a tired pet that kept following never lay down.
        var m = new ZrPetMind { Energy = 0.5f };
        var s = Near();
        s.UserDistance = 2.5f;
        Check("follows while rested", Run(m, s, 0.4f) == B.Follow);
        m.Energy = ZrPetMind.Tired - 0.05f;
        Check("tired, sleeps rather than follow", Run(m, s, 0.4f) == B.Sleep);
    }

    static void FollowEndsAtTheFarthestSpot()
    {
        var m = new ZrPetMind();
        var s = Near();
        s.UserDistance = 2.5f;
        Run(m, s, 0.4f);
        s.UserDistance = 1.4f;  // ZrPet SpotFar: settled at its spot by the user
        Check("settled at the farthest spot, done following", Run(m, s, 0.4f) == B.Rest);
    }

    static void InvestigatesDesktopEvents()
    {
        var m = new ZrPetMind();
        Run(m, Near(), 1);
        m.Notice();
        Check("investigates a desktop event at once", m.Think(Tick, Near()) == B.Investigate);
        float c = m.Curiosity;
        m.Finished(B.Investigate);
        Check("rests once it has looked", m.Think(Tick, Near()) == B.Rest);
        Check("less curious after", m.Curiosity < c, $"{m.Curiosity:F2} from {c:F2}");
        m.Notice();
        Check("an investigation that never ends gives up",
              Run(m, Near(), ZrPetMind.InvestigateGiveUp + 1) == B.Rest);
        m.Notice();
        Run(m, Near(), 0.2f);
        var w = Near();
        w.Working = true;
        m.Finished(B.Investigate);
        Check("back to watching the user work", Run(m, w, 0.4f) == B.Watch);
        m.Notice();
        Check("investigates while the user works too (turning only, ZrPet)", m.Think(Tick, w) == B.Investigate);
    }

    static void InvestigatesOnlyWhenFree()
    {
        var m = new ZrPetMind { Energy = 0.15f };
        Run(m, Near(), 1);
        m.Notice();
        Check("asleep, it doesn't get up", Run(m, Near(), 1) == B.Sleep);

        m = new ZrPetMind();
        var s = Near();
        s.UserDistance = 2.5f;
        Run(m, s, 0.4f);
        m.Notice();
        Check("following, it keeps following", Run(m, s, ZrPetMind.NoticeFor + 1) == B.Follow);
        s.UserDistance = 1;
        Check("an old event isn't looked into later", Run(m, s, 0.4f) == B.Rest);
    }

    static void Restores()
    {
        var m = new ZrPetMind();
        m.Restore(0.42f, 0.13f, 0.77f, 0.31f, B.Sleep);
        Check("needs come back", m.Energy == 0.42f && m.Curiosity == 0.13f && m.Affection == 0.77f && m.Play == 0.31f);
        Check("asleep, it sleeps on", m.Current == B.Sleep && m.Think(Tick, Near()) == B.Sleep);
        m.Restore(0.8f, 0.3f, 0.5f, 0.3f, B.Investigate);
        Check("what ends by itself comes back as rest", m.Current == B.Rest);
        m.Restore(0.8f, 0.3f, 0.5f, 0.3f, B.Petted);
        Check("petted comes back as rest", m.Current == B.Rest);
    }

    static void ComesWhenBeckoned()
    {
        var m = new ZrPetMind();
        var s = new ZrPetMind.Senses { UserDistance = 2.5f, Beckoned = true };
        Check("a hand held out calls it, past following", Run(m, s, 0.4f) == B.Come);
        s.Beckoned = false;
        Check("keeps coming once the hand is lowered", Run(m, s, 3) == B.Come);
        m.Finished(B.Come);
        Check("there, it follows on as usual", Run(m, s, 0.4f) == B.Follow);
        Check("coming is attention", m.Affection > 0.5f);

        // The headset sends a call once, as the hand has been held out long enough: one think has to do.
        var p = new ZrPetMind();
        var t = Near();
        t.Attending = true;
        p.Play = 1;
        Run(p, t, 1);
        bool playing = p.Current == B.Play;
        t.Beckoned = true;
        Run(p, t, Tick);
        t.Beckoned = false;
        Check("called once, mid-play, it comes", playing && Run(p, t, 1) == B.Come);
        var q = new ZrPetMind();
        q.Energy = 0.05f;
        var u = Near();
        Run(q, u, 30);
        bool asleep = q.Current == B.Sleep;
        u.Beckoned = true;
        Run(q, u, Tick);
        u.Beckoned = false;
        Check("called once, asleep, it wakes and comes", asleep && Run(q, u, 1) == B.Come);
    }

    static void ComeGivesUp()
    {
        var m = new ZrPetMind();
        var s = new ZrPetMind.Senses { UserDistance = 1, Beckoned = true };
        Run(m, s, 0.4f);
        s.Beckoned = false;
        Check("a call it can't answer ends", Run(m, s, ZrPetMind.ComeGiveUp + 1) == B.Rest);
    }

    static void PettedWhileStroked()
    {
        var m = new ZrPetMind();
        var s = new ZrPetMind.Senses { UserDistance = 0.8f, Stroked = true };
        Check("stroked, it stays to be petted", Run(m, s, 0.4f) == B.Petted);
        float a = m.Affection;
        Run(m, s, 4);
        Check("stroking raises affection fast", m.Affection - a > 4 * ZrPetMind.AffectionAttended);
        s.Stroked = false;
        Check("lingers a moment after the last stroke", Run(m, s, ZrPetMind.PettedLinger - 0.5f) == B.Petted);
        Check("then goes back to rest", Run(m, s, 1) == B.Rest);
    }

    static void StrokingWakesAndInterrupts()
    {
        var m = new ZrPetMind { Energy = 0.1f };
        Run(m, Near(), 1);
        var s = new ZrPetMind.Senses { UserDistance = 0.8f, Stroked = true };
        Check("a stroke wakes it", Run(m, s, 0.4f) == B.Petted);
        m = new ZrPetMind();
        var c = new ZrPetMind.Senses { UserDistance = 2.5f, Beckoned = true };
        Run(m, c, 0.4f);
        Check("stroked on the way, it stops for it", Run(m, s, 0.4f) == B.Petted);
        m = new ZrPetMind { Play = 1 };
        var p = new ZrPetMind.Senses { UserDistance = 1, Attending = true };
        Run(m, p, 0.4f);
        Check("stroked mid-play, it stops for it", Run(m, s, 0.4f) == B.Petted);
        m = new ZrPetMind { Play = 1 };
        Run(m, p, 0.4f);
        Check("called mid-play, it comes", Run(m, c, 0.4f) == B.Come);
        m = new ZrPetMind();
        Run(m, Near(), 1);
        m.Notice();
        Run(m, Near(), 0.4f);
        Check("stroked while investigating, it stops for it", Run(m, s, 0.4f) == B.Petted);
    }

    static void PokeMakesPlayful()
    {
        var m = new ZrPetMind();
        float before = m.Play;
        var s = new ZrPetMind.Senses { UserDistance = 1, Poked = true };
        m.Think(Tick, s);
        Check("a poke adds play", m.Play >= before + ZrPetMind.PokePlay - 0.01f);
        m.Think(Tick, s);
        Check("poked again, it plays", m.Current == B.Play, $"{m.Current} play {m.Play}");
    }

    static void IntentsTakeOver()
    {
        var m = new ZrPetMind();
        m.Notice();
        Check("investigates the event first", Run(m, Near(), 0.4f) == B.Investigate);
        m.Intend(B.Intent, 5, false);
        Check("the intent answering it takes over", Run(m, Near(), 0.4f) == B.Intent);
        var far = Near();
        far.UserDistance = 3;
        Check("and holds while the user walks off", Run(m, far, 2) == B.Intent);
        var w = new ZrPetMind();
        w.Restore(0.1f, 0.3f, 0.5f, 0.3f, B.Sleep);
        w.Intend(B.Play, 4, true);
        Check("told to play, it gets up and plays", Run(w, Near(), 0.4f) == B.Play);
        Check("told to play, it is still playing near the end", Run(w, Near(), 3) == B.Play);
        var g = new ZrPetMind();
        Run(g, Near(), 1);
        var back = Near();
        back.Returned = true;
        Run(g, back, 0.2f);
        g.Intend(B.Intent, 2, true);
        Check("a greeting isn't cut by an intent", Run(g, Near(), 3) == B.Greet);
        Check("and the intent's time waits for it", g.Intending && g.EndedIntent() == null);
    }

    static void GesturesCutIntents()
    {
        var m = new ZrPetMind();
        m.Intend(B.Intent, 10, false);
        Run(m, Near(), 1);
        var c = Near();
        c.Beckoned = true;
        Check("called mid-intent, it comes", Run(m, c, 0.2f) == B.Come);
        Check("the intent was cut", m.EndedIntent() == "cut" && !m.Intending);
        Check("read once", m.EndedIntent() == null);
        var p = new ZrPetMind();
        p.Intend(B.Intent, 10, false);
        Run(p, Near(), 1);
        var s = Near();
        s.Stroked = true;
        Check("stroked mid-intent, it is petted", Run(p, s, 0.4f) == B.Petted && p.EndedIntent() == "cut");
    }

    static void FetchesAThrow()
    {
        var m = new ZrPetMind();
        float play = m.Play;
        var t = Near();
        t.Thrown = true;
        Check("a throw sends it after the ball", Run(m, t, 0.2f) == B.Fetch);
        Check("a throw adds play", m.Play >= play + ZrPetMind.ThrowPlay - 0.01f);
        Check("it fetches on with no more throws", Run(m, Near(), 10) == B.Fetch);
        m.Finished(B.Fetch);
        Check("brought back, it's done", Run(m, Near(), 0.4f) != B.Fetch);
    }

    static void FetchComesBeforeAllButStrokesAndGreetings()
    {
        var t = Near();
        t.Thrown = true;
        var asleep = new ZrPetMind { Energy = 0.1f };
        Run(asleep, Near(), 1);
        Check("a throw wakes it to fetch", Run(asleep, t, 0.2f) == B.Fetch, $"{asleep.Current}");
        var exploring = new ZrPetMind { Curiosity = 1 };
        Run(exploring, Near(), 1);
        Check("exploring, it fetches", Run(exploring, t, 0.2f) == B.Fetch);
        var far = new ZrPetMind();
        var f = t;
        f.UserDistance = 5;
        Check("far from the user, it fetches rather than follows", Run(far, f, 0.2f) == B.Fetch);
        var s = Near();
        s.Stroked = true;
        Check("stroked while fetching, it's petted", Run(far, s, 0.2f) == B.Petted);
        var after = Near();
        after.UserDistance = 5;
        Check("and fetches on after the stroke", Run(far, after, ZrPetMind.PettedLinger + 0.4f) == B.Fetch, $"{far.Current}");
        var greeted = new ZrPetMind();
        var g = t;
        g.Returned = true;
        Check("the user just back, the greeting first", Run(greeted, g, 0.2f) == B.Greet);
    }

    static void AThrowCutsAnIntent()
    {
        var m = new ZrPetMind();
        m.Intend(B.Intent, 10, false);
        Run(m, Near(), 1);
        var t = Near();
        t.Thrown = true;
        Check("a throw mid-intent, it fetches", Run(m, t, 0.2f) == B.Fetch);
        Check("the intent was cut", m.EndedIntent() == "cut");
    }

    static void FetchGivesUp()
    {
        var m = new ZrPetMind();
        var t = Near();
        t.Thrown = true;
        Run(m, t, 0.2f);
        Check("a ball it can't get, it gives up", Run(m, Near(), ZrPetMind.FetchGiveUp + 1) != B.Fetch);
        var again = new ZrPetMind();
        Run(again, t, 0.2f);
        Run(again, Near(), ZrPetMind.FetchGiveUp - 5);
        Run(again, t, 0.2f);
        Check("thrown again, it fetches afresh", Run(again, Near(), 10) == B.Fetch, $"{again.Current}");
    }

    static void PlaysWithTheBallAlone()
    {
        var m = new ZrPetMind { Play = 0.9f, Curiosity = 0 };
        Check("playful but no ball and nobody there, it rests", Run(m, Near(), 1) == B.Rest);
        var s = Near();
        s.BallLoose = true;
        Check("with the ball lying loose, it plays with it", Run(m, s, 0.4f) == B.Play);
        Check("until play runs low", Run(m, s, 30) != B.Play && m.Play <= ZrPetMind.PlayAloneUntil + 0.05f, $"{m.Current} {m.Play:F2}");
        var w = new ZrPetMind { Play = 0.9f, Curiosity = 0 };
        var busy = s;
        busy.Working = true;
        Check("not while the user works", Run(w, busy, 1) == B.Watch);
    }

    static void IntentsEnd()
    {
        var m = new ZrPetMind();
        m.Intend(B.Intent, 3, false);
        Run(m, Near(), 1);
        m.Finished(B.Intent);
        Check("a step done says so", m.EndedIntent() == "done" && Run(m, Near(), 0.4f) == B.Rest);
        var t = new ZrPetMind();
        t.Intend(B.Intent, 2, false);
        Check("a step past its time expires", Run(t, Near(), 2.6f) == B.Rest && t.EndedIntent() == "expired");
        var b = new ZrPetMind();
        b.Intend(B.Explore, 2, true);
        Run(b, Near(), 2.6f);
        Check("a behaviour told is done at its time", b.EndedIntent() == "done");
        var w = new ZrPetMind();
        w.Intend(B.Intent, 2, true);
        Check("a look or a wait is done at its time", Run(w, Near(), 2.6f) == B.Rest && w.EndedIntent() == "done");
        w.Intend(B.Intent, 2, true);
        Check("the next step takes over in the same think", w.Think(0, Near()) == B.Intent);
        var l = new ZrPetMind();
        l.Intend(B.Intent, 60, false);
        Check("an intent lasts at most IntentMost", Run(l, Near(), ZrPetMind.IntentMost + 0.5f) == B.Rest);
        var r = new ZrPetMind();
        r.Restore(0.5f, 0.3f, 0.5f, 0.3f, B.Intent);
        Check("restored mid-intent, it rests", r.Current == B.Rest);
    }

    static void PersonaScalesTheSlowDrifts()
    {
        ZrPetMind Lonely(float scale)
        {
            var m = new ZrPetMind { Affection = 0.5f };
            m.Scale(0, 0, scale, 0);
            Run(m, Near(), 60);
            return m;
        }
        float plain = 0.5f - Lonely(0).Affection, twice = 0.5f - Lonely(2).Affection;
        Check("an unset scale is the default", Math.Abs(plain - 60f / 3600) < 1e-4);
        Check("affection 2 gets lonely twice as fast", Math.Abs(twice - 2 * plain) < 1e-4);
        Check("a scale past the bounds is held to them", Math.Abs(0.5f - Lonely(9).Affection - twice) < 1e-4);
        var stroked = new ZrPetMind { Affection = 0.2f };
        stroked.Scale(0, 0, 0.5f, 0);
        var s = Near();
        s.Stroked = true;
        stroked.Think(1, s);
        Check("stroking keeps its own rate", Math.Abs(stroked.Affection - (0.2f + 1f / 8)) < 1e-4);
    }

    internal static void Check(string what, bool ok, string detail = "")
    {
        if (ok)
            passed++;
        else
        {
            failed++;
            Console.WriteLine($"FAIL {what} {detail}");
        }
    }
}
