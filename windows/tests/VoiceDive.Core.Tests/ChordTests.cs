namespace VoiceDive.Core.Tests;

public class ChordTests
{
    // Replay the same synthetic press (+), repeat (=), lift (-) and modifier (^) events as the
    // Swift suite. Time advances to each deadline so a missing key-up cannot mask a timer bug.
    private static (List<string> Output, List<double> Fired) Play(params (string Event, double At)[] events)
    {
        var chord = new Chord();
        List<string> output = [], held = [];
        List<double> fired = [];
        void Apply(Chord.Verdict verdict, string? e, double at)
        {
            if (verdict.Release) output.AddRange(held);
            if (verdict.Release || verdict.Fire) held.Clear();
            if (verdict.Fire) fired.Add(at);
            if (e == null) return;
            if (verdict.Fate == Chord.Fate.Pass) output.Add(e);
            if (verdict.Fate == Chord.Fate.Keep) held.Add(e);
        }
        void Wait(double until)
        {
            while (chord.Due is double due && due <= until)
            {
                Apply(chord.Tick(due), null, due);
                Assert.True(chord.Due == null || chord.Due > due);
            }
        }
        foreach (var (e, at) in events.OrderBy(p => p.At))
        {
            Wait(at);
            var key = e[^1] switch { 'q' => Chord.Key.Q, '_' => Chord.Key.Space, _ => Chord.Key.Other };
            Apply(e[0] == '-' ? chord.Lift(key, at) : chord.Press(key, at, !e.Contains('^'), e[0] == '='), e, at);
        }
        Wait(double.PositiveInfinity);
        Assert.Empty(held);
        return (output, fired);
    }

    [Fact]
    public void DeliberateChordFiresOnceAndSwallowsRepeats()
    {
        var r = Play(("+q", 1), ("+_", 1.06), ("=_", 1.19), ("-q", 1.3), ("-_", 1.32));
        Assert.Empty(r.Output);
        Assert.Equal(1.18, Assert.Single(r.Fired), 6);
        var tap = Play(("+q", 1), ("+_", 1.4), ("-_", 1.45), ("-q", 1.6));
        Assert.Empty(tap.Output);
        Assert.Equal(1.45, Assert.Single(tap.Fired));
        var early = Play(("+_", 1), ("+q", 1.02), ("-q", 1.08), ("-_", 1.12));
        Assert.Equal(["+_", "-_"], early.Output);
        Assert.Equal(1.08, Assert.Single(early.Fired));
    }

    [Fact]
    public void LostKeyUpRecoversAndDoesNotBlockFollowingPresses()
    {
        Assert.Equal(["+_", "-_", "+q", "-q"],
            Play(("+q", 1), ("+_", 1.05), ("+_", 4), ("-_", 4.1), ("+q", 5), ("-q", 5.1)).Output);
        Assert.Equal(2, Play(("+q", 1), ("+_", 1.05), ("+q", 1.6), ("+_", 1.65), ("-q", 1.9), ("-_", 1.9)).Fired.Count);
    }

    [Fact]
    public void NormalTypingAndModifiersArePassedInOriginalOrder()
    {
        Typing(("+q", 1), ("-q", 1.08), ("+_", 1.15), ("-_", 1.2));
        Typing(("+q", 1), ("+_", 1.09), ("-q", 1.14), ("-_", 1.18));
        Typing(("+_", 1), ("+q", 1.03), ("-_", 1.07), ("-q", 1.12));
        Typing(("+a", 1), ("-a", 1.05), ("+q", 1.2), ("+_", 1.25), ("-_", 1.45), ("-q", 1.5));
        Typing(("+q", 1), ("+u", 1.05), ("-q", 1.1), ("-u", 1.12));
        Typing(("+^q", 1), ("-q", 1.1));
        Typing(("+q", 1), ("+^_", 1.1), ("-_", 1.2), ("-q", 1.3));
        Typing(("+q", 1), ("=q", 1.9), ("=q", 1.95), ("+_", 2), ("-_", 2.1), ("-q", 2.2));
    }

    private static void Typing(params (string Event, double At)[] events)
    {
        var r = Play(events);
        Assert.Empty(r.Fired);
        Assert.Equal(events.Select(e => e.Event), r.Output);
    }

    [Fact]
    public void TenThousandPressesAndFiveThousandRollingPairsDoNotTriggerOrDropKeys()
    {
        var random = new Random(7);
        double at = 1;
        List<(string, double)> events = [];
        for (int i = 0; i < 10_000; i++)
        {
            char key = "qq__au"[random.Next(6)];
            at += random.Next(20) == 0 ? 2 : .13 + .17 * random.NextDouble();
            events.Add(("+" + key, at));
            events.Add(("-" + key, at + .05 + .07 * random.NextDouble()));
        }
        Typing(events.ToArray());
        events.Clear();
        for (int i = 0; i < 5_000; i++)
        {
            var (a, b) = i % 2 == 0 ? ("q", "_") : ("_", "q");
            double gap = .05 + .07 * random.NextDouble(), overlap = .005 + .085 * random.NextDouble();
            events.AddRange([("+" + a, at), ("+" + b, at + gap), ("-" + a, at + gap + overlap),
                ("-" + b, at + gap + overlap + .05)]);
            at += 1.5;
        }
        Typing(events.ToArray());
    }
}
