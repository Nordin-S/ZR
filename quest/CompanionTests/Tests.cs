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
        s.UserDistance = 1.6f;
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

    static void Check(string what, bool ok, string detail = "")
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
