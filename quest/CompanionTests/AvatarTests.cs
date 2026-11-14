using B = ZrAvatarMind.Behaviour;

/// ZrAvatarMind against the avatar spec's behaviour table (Behaviour) and A8, A9. Run from Tests.Main.
static class AvatarTests
{
    const float Tick = 0.2f;  // ZrAvatar thinks five times a second

    public static void Run()
    {
        StaysInByDefault();
        CalledOutGreetsThenRests();
        SentBackDissolvesAndStaysIn();
        NoSessionNoBody();
        LosingTheSessionSendsHerIn();
        OutOnHerOwnWhenLonelyAndIdle();
        NotOutWhileTheUserWorks();
        WatchesWork();
        BackAfterFiveMinutesOfWork();
        ShortBreaksDontResetWork();
        CallingHerOutResetsTheWorkClock();
        GreetsTheReturningUser();
        ComesWhenBeckoned();
        InvestigatesEventsWhenCurious();
        FollowsWhenHerPlaceGoesBad();
        GiveUps();
        NoFlicker();
        SaysWhy();
        AskedOutAndIn();
        AnIntentBringsHerOutFirst();
        TheUserBeatsAnIntent();
        NoSessionNoAsks();
        PlaysWhenIdleWithTheBallLoose();
        AskedToPlay();
        MovingAsidePausesTheGame();
    }

    static ZrAvatarMind.Senses Here() => new ZrAvatarMind.Senses { Present = true };

    static B Run(ZrAvatarMind m, ZrAvatarMind.Senses s, float seconds)
    {
        var b = m.Current;
        for (float t = 0; t < seconds; t += Tick)
        {
            b = m.Think(Tick, s);
            s.Returned = false;
            s.Quiet += s.Working || s.Attending ? 0 : Tick;
        }
        return b;
    }

    /// Out, whole and greeted: resting.
    static ZrAvatarMind OutAndRested(ZrAvatarMind.Senses s)
    {
        var m = new ZrAvatarMind();
        m.Call(true);
        Run(m, s, Tick);
        m.Finished(B.Out);
        Run(m, s, Tick);
        m.Finished(B.Greet);
        Run(m, s, Tick);
        return m;
    }

    static void StaysInByDefault()
    {
        var m = new ZrAvatarMind();
        Tests.Check("in by default", Run(m, Here(), 10) == B.In);
    }

    static void CalledOutGreetsThenRests()
    {
        var m = new ZrAvatarMind();
        m.Call(true);
        var s = Here();
        Tests.Check("called out, she rezzes", Run(m, s, Tick) == B.Out);
        Tests.Check("rezzing holds until whole", Run(m, s, 5) == B.Out);
        m.Finished(B.Out);
        Tests.Check("whole, she greets", Run(m, s, Tick) == B.Greet, m.Current.ToString());
        m.Finished(B.Greet);
        Tests.Check("greeted, she rests", Run(m, s, 2) == B.Rest, m.Current.ToString());
        Tests.Check("out", m.IsOut);
    }

    static void SentBackDissolvesAndStaysIn()
    {
        var s = Here();
        var m = OutAndRested(s);
        m.Call(false);
        Tests.Check("sent back, she dissolves", Run(m, s, Tick) == B.Leave);
        Tests.Check("dissolving holds", Run(m, s, 3) == B.Leave);
        m.Finished(B.Leave);
        Tests.Check("dissolved, she is in", m.Current == B.In && !m.IsOut);
        s.Quiet = 1000;
        Tests.Check("sent back, she doesn't come out again soon", Run(m, s, 240) == B.In, $"{m.Company:F2}");
        m.Call(false);
        Run(m, s, 1);
        m.Call(true);
        Tests.Check("sent back while in changes nothing, called out she comes", Run(m, s, Tick) == B.Out);
    }

    static void NoSessionNoBody()
    {
        var m = new ZrAvatarMind();
        m.Call(true);
        var s = new ZrAvatarMind.Senses { Present = false, Quiet = 1000, Returned = true };
        m.Company = 1;
        Tests.Check("without her session, no call brings her out", Run(m, s, 5) == B.In);
        s.Present = true;
        Tests.Check("an old call doesn't wait for the session", Run(m, s, Tick) != B.Out || m.Why != "called out by the user");
    }

    static void LosingTheSessionSendsHerIn()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Present = false;
        Tests.Check("session gone: she leaves at once (A8)", Run(m, s, Tick) == B.Leave && m.Why == "her session is gone");
        m.Finished(B.Leave);
        Tests.Check("and stays in", Run(m, s, 30) == B.In);
        var r = new ZrAvatarMind();
        r.Call(true);
        var t = Here();
        Run(r, t, Tick);
        t.Present = false;
        Tests.Check("session gone while rezzing: she leaves", Run(r, t, Tick) == B.Leave);
    }

    static void OutOnHerOwnWhenLonelyAndIdle()
    {
        var m = new ZrAvatarMind { Company = 0 };
        var s = Here();
        Tests.Check("not out while company is met", Run(m, s, 200) == B.In);
        var b = Run(m, s, 400);
        Tests.Check("lonely and the user idle: out on her own (A9)", b == B.Out, $"{m.Company:F2} {b}");
        Tests.Check("says why", m.Why.StartsWith("lonely"), m.Why);
    }

    static void NotOutWhileTheUserWorks()
    {
        var m = new ZrAvatarMind { Company = 1 };
        var s = Here();
        s.Working = true;
        Tests.Check("not out on her own while the user works", Run(m, s, 120) == B.In);
    }

    static void WatchesWork()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Working = true;
        Tests.Check("watches the user work", Run(m, s, 1) == B.Watch);
        s.Working = false;
        Tests.Check("rests when they stop", Run(m, s, 1) == B.Rest);
    }

    static void BackAfterFiveMinutesOfWork()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Working = true;
        Tests.Check("still watching after 4 min of work", Run(m, s, 240) == B.Watch);
        var b = Run(m, s, 65);
        Tests.Check("back on her own after 5 min of work (A9)", b == B.Leave, b.ToString());
        Tests.Check("says why", m.Why.Contains("worked"), m.Why);
    }

    static void ShortBreaksDontResetWork()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Working = true;
        Run(m, s, 200);
        s.Working = false;
        Run(m, s, 20);
        s.Working = true;
        Tests.Check("a 20 s break doesn't restart the stretch", Run(m, s, 110) == B.Leave);
        var n = OutAndRested(Here());
        var t = Here();
        t.Working = true;
        Run(n, t, 200);
        t.Working = false;
        Run(n, t, 40);
        t.Working = true;
        Tests.Check("a 40 s break does", Run(n, t, 110) == B.Watch);
    }

    static void CallingHerOutResetsTheWorkClock()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Working = true;
        Run(m, s, 305);
        m.Finished(B.Leave);
        Tests.Check("in after the work", m.Current == B.In);
        m.Call(true);
        Run(m, s, Tick);
        m.Finished(B.Out);
        Run(m, s, Tick);
        m.Finished(B.Greet);
        Tests.Check("called out mid-work, she stays a while", Run(m, s, 60) == B.Watch, m.Current.ToString());
    }

    static void GreetsTheReturningUser()
    {
        var m = new ZrAvatarMind();
        var s = Here();
        s.Returned = true;
        Tests.Check("the user back: out", Run(m, s, Tick) == B.Out);
        m.Finished(B.Out);
        Tests.Check("then a greeting", Run(m, s, Tick) == B.Greet);
        var o = OutAndRested(Here());
        var t = Here();
        t.Returned = true;
        Tests.Check("out already, she greets", Run(o, t, Tick) == B.Greet);
    }

    static void ComesWhenBeckoned()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.Beckoned = true;
        Tests.Check("a hand held out: she comes", Run(m, s, Tick) == B.Come);
        s.Beckoned = false;
        Tests.Check("coming holds after the hand goes", Run(m, s, 3) == B.Come);
        m.Finished(B.Come);
        Tests.Check("there, she rests", Run(m, s, 1) == B.Rest);
        var n = new ZrAvatarMind();
        var t = Here();
        t.Beckoned = true;
        Tests.Check("in, a hand held out brings her out", Run(n, t, Tick) == B.Out);
    }

    static void InvestigatesEventsWhenCurious()
    {
        var s = Here();
        var m = OutAndRested(s);
        m.Notice();
        Tests.Check("a desktop event: she looks", Run(m, s, Tick) == B.Investigate);
        m.Finished(B.Investigate);
        Tests.Check("done, she rests", Run(m, s, Tick) == B.Rest);
        var n = OutAndRested(Here());
        n.Curiosity = 0;
        n.Notice();
        Tests.Check("an event makes her curious enough", Run(n, Here(), Tick) == B.Investigate);
        var w = OutAndRested(Here());
        var t = Here();
        t.Working = true;
        Run(w, t, 1);
        w.Notice();
        Tests.Check("investigating beats watching", Run(w, t, Tick) == B.Investigate);
        var i = new ZrAvatarMind();
        i.Notice();
        Tests.Check("in, an event doesn't bring her out", Run(i, Here(), 2) == B.In);
    }

    static void FollowsWhenHerPlaceGoesBad()
    {
        var s = Here();
        var m = OutAndRested(s);
        s.PlaceBad = true;
        Tests.Check("place gone bad: a new one", Run(m, s, Tick) == B.Follow);
        s.PlaceBad = false;
        m.Finished(B.Follow);
        Tests.Check("there, she rests", Run(m, s, 1) == B.Rest);
        var w = OutAndRested(Here());
        var t = Here();
        t.Working = true;
        Tests.Check("watching", Run(w, t, 1) == B.Watch);
        t.PlaceBad = true;
        Tests.Check("watching, her place gone bad: a new one", Run(w, t, Tick) == B.Follow, w.Current.ToString());
    }

    static void GiveUps()
    {
        var s = Here();
        var m = OutAndRested(s);
        var t = Here();
        t.Returned = true;
        Run(m, t, Tick);
        Tests.Check("greeting", m.Current == B.Greet);
        Tests.Check("a greeting that never ends gives up", Run(m, s, ZrAvatarMind.GreetGiveUp + 1) == B.Rest);
        m.Notice();
        Run(m, s, Tick);
        Tests.Check("an investigation that never ends gives up", Run(m, s, ZrAvatarMind.InvestigateGiveUp + 1) == B.Rest);
        s.PlaceBad = true;
        Run(m, s, Tick);
        s.PlaceBad = false;
        Tests.Check("a new place never reached gives up", Run(m, s, ZrAvatarMind.FollowGiveUp + 1) == B.Rest);
    }

    static void NoFlicker()
    {
        var r = OutAndRested(Here());
        var q = Here();
        int c = 0;
        var l = r.Current;
        for (int i = 0; i < 100; i++)
        {
            var b = r.Think(Tick, q);
            if (b != l)
                c++;
            l = b;
        }
        Tests.Check("nothing happening, she doesn't change", c == 0, c.ToString());
    }

    static void AskedOutAndIn()
    {
        var m = new ZrAvatarMind();
        var s = Here();
        m.Ask(B.Out);
        Tests.Check("asked out, she comes", Run(m, s, Tick) == B.Out && m.Why == "asked out", m.Why);
        m.Finished(B.Out);
        m.Finished(B.Greet);
        Run(m, s, Tick);
        m.Ask(B.Leave);
        Tests.Check("asked in, she goes", Run(m, s, Tick) == B.Leave && m.Why == "asked in", m.Why);
        m.Finished(B.Leave);
        s.Quiet = 1000;
        Tests.Check("asked in, she stays in a while", Run(m, s, 240) == B.In, $"{m.Company:F2}");
        var w = OutAndRested(Here());
        var t = Here();
        t.Working = true;
        Run(w, t, 1);
        w.Ask(B.Leave);
        Tests.Check("asked in beats watching", Run(w, t, Tick) == B.Leave);
    }

    static void AnIntentBringsHerOutFirst()
    {
        var m = new ZrAvatarMind();
        var s = Here();
        m.Ask(B.Intent);
        Tests.Check("a step while in: out first", Run(m, s, Tick) == B.Out);
        m.Finished(B.Out);
        Tests.Check("then her greeting", Run(m, s, Tick) == B.Greet);
        m.Finished(B.Greet);
        Tests.Check("then the step", Run(m, s, Tick) == B.Intent, m.Current.ToString());
        Tests.Check("the step holds", Run(m, s, 20) == B.Intent);
        m.Finished(B.Intent);
        Tests.Check("done, she rests", Run(m, s, Tick) == B.Rest);
        var w = OutAndRested(Here());
        var t = Here();
        t.Working = true;
        Run(w, t, 1);
        w.Ask(B.Intent);
        Tests.Check("a step beats watching", Run(w, t, Tick) == B.Intent);
        w.Drop();
        Tests.Check("dropped, she watches again", Run(w, t, Tick) == B.Watch);
    }

    static void TheUserBeatsAnIntent()
    {
        var s = Here();
        var m = OutAndRested(s);
        m.Ask(B.Intent);
        Run(m, s, Tick);
        s.Beckoned = true;
        Tests.Check("a hand held out beats a step", Run(m, s, Tick) == B.Come);
        var n = OutAndRested(Here());
        n.Ask(B.Intent);
        Run(n, Here(), Tick);
        n.Call(false);
        Tests.Check("sent back beats a step", Run(n, Here(), Tick) == B.Leave);
    }

    static void NoSessionNoAsks()
    {
        var m = new ZrAvatarMind();
        m.Ask(B.Out);
        Run(m, new ZrAvatarMind.Senses(), 1);
        Tests.Check("without her session an ask is dropped", Run(m, Here(), Tick) == B.In);
    }

    static void SaysWhy()
    {
        var m = new ZrAvatarMind();
        m.Call(true);
        Run(m, Here(), Tick);
        Tests.Check("why she came out", m.Why == "called out by the user", m.Why);
        var s = Here();
        var o = OutAndRested(s);
        o.Call(false);
        Run(o, s, Tick);
        Tests.Check("why she went in", o.Why == "sent back by the user", o.Why);
    }

    static void PlaysWhenIdleWithTheBallLoose()
    {
        var s = Here();
        var m = OutAndRested(s);
        Tests.Check("no game without the ball loose", Run(m, s, 30) == B.Rest, m.Current.ToString());
        s.BallFree = true;
        s.Quiet = ZrAvatarMind.PlayQuiet;
        Tests.Check("the ball loose, the user idle: she plays", Run(m, s, Tick) == B.Play, m.Current.ToString());
        Tests.Check("says why", m.Why.Contains("ball loose"), m.Why);
        s.Working = true;
        s.Quiet = 0;
        Tests.Check("the user's work ends the game", Run(m, s, Tick) == B.Watch, m.Current.ToString());
        s.Working = false;
        s.Quiet = ZrAvatarMind.PlayQuiet;
        Tests.Check("not again soon", Run(m, s, 60) != B.Play, m.Current.ToString());
        s.Quiet = ZrAvatarMind.PlayQuiet;
        Tests.Check("again after a while", Run(m, s, ZrAvatarMind.PlayEvery) == B.Play, m.Current.ToString());
        m.Finished(B.Play);
        Tests.Check("the game over, she rests", m.Current == B.Rest, m.Current.ToString());
        var w = OutAndRested(Here());
        var busy = Here();
        busy.BallFree = true;
        busy.Quiet = ZrAvatarMind.PlayQuiet;
        busy.Working = true;
        Tests.Check("not while the user works", Run(w, busy, 30) == B.Watch, w.Current.ToString());
    }

    static void AskedToPlay()
    {
        var m = new ZrAvatarMind();
        m.Ask(B.Play);
        Tests.Check("asked to play in the core, she comes out first", Run(m, Here(), Tick) == B.Out, m.Current.ToString());
        m.Finished(B.Out);
        Run(m, Here(), Tick);
        m.Finished(B.Greet);
        Tests.Check("then plays, even with the ball not loose", Run(m, Here(), Tick) == B.Play, m.Current.ToString());
        Tests.Check("asked", m.Why == "asked to play", m.Why);
    }

    static void MovingAsidePausesTheGame()
    {
        var m = new ZrAvatarMind();
        m.Ask(B.Play);
        Run(m, Here(), Tick);
        m.Finished(B.Out);
        Run(m, Here(), Tick);
        m.Finished(B.Greet);
        Run(m, Here(), Tick);
        var s = Here();
        s.PlaceBad = true;
        Tests.Check("in the user's way mid-game, she moves", Run(m, s, Tick) == B.Follow, m.Current.ToString());
        Tests.Check("the game paused, not over", m.InGame);
        m.Finished(B.Follow);
        Tests.Check("moved, the game goes on", Run(m, Here(), Tick) == B.Play, m.Current.ToString());
        m.Finished(B.Play);
        Tests.Check("over, no game", !m.InGame && Run(m, Here(), 5) == B.Rest, m.Current.ToString());
    }
}
