namespace VoiceDive.Core;

/// <summary>Sequencing only. Times are monotonic seconds and no typed characters are retained.</summary>
public sealed class Chord
{
    public enum Key { Q, Space, Other }
    public enum Fate { Pass, Keep, Drop }
    public readonly record struct Verdict(Fate Fate = Fate.Pass, bool Release = false, bool Fire = false);
    public const double Together = .12, Typing = .45, Patience = .8, Slip = .04;
    private double? q, both, space, fired;
    private double typed = double.NegativeInfinity;
    private bool calm, given;
    private readonly HashSet<Key> down = [];
    public double? Due => both + Together ?? q + Patience;

    public Verdict Press(Key key, double at, bool plain = true, bool again = false)
    {
        if (fired is { } f)
        {
            if (key == Key.Other) return new();
            if (again || (at - f < 1.5 && !(key == Key.Q && down.Contains(Key.Q)))) return new(Fate.Drop);
            fired = null;
            down.Clear();
            given = false;
        }
        if (key == Key.Other || !plain)
        {
            if (plain) typed = at;
            return HandOn();
        }
        if (again)
        {
            if (q != null) return new(Fate.Drop);
            typed = at;
            return new();
        }
        if (key == Key.Q)
        {
            if (q != null) { typed = at; return HandOn(); }
            var slipped = calm && space is { } s && at - s < Slip;
            if (!slipped && at - typed <= Typing) { typed = at; return new(); }
            q = at;
            given = slipped;
            both = slipped ? at : null;
            return new(Fate.Keep);
        }
        if (q != null) { both = at; return new(Fate.Keep); }
        calm = at - typed > Typing;
        space = typed = at;
        return new();
    }

    public Verdict Lift(Key key, double at)
    {
        if (fired != null && key != Key.Other)
        {
            down.Remove(key);
            if (down.Count == 0) fired = null;
            if (key == Key.Space && given) { given = false; return new(); }
            return new(Fate.Drop);
        }
        if (key == Key.Space) space = null;
        if (q == null || key == Key.Other) return new();
        if (both is { } start && (at >= start + Together || (key == Key.Q) == given))
        {
            var verdict = Fire(at);
            down.Remove(key);
            if (key == Key.Space && given) { given = false; return new(Fate.Pass, Fire:true); }
            return verdict;
        }
        typed = at;
        return HandOn();
    }

    public Verdict Tick(double at)
    {
        if (both is { } b && at >= b + Together) return Fire(at);
        if (both == null && q is { } start && at >= start + Patience) { typed = at; return HandOn(); }
        return new();
    }

    private Verdict Fire(double at)
    {
        q = both = space = null;
        fired = at;
        down.Add(Key.Q);
        down.Add(Key.Space);
        return new(Fate.Drop, Fire:true);
    }

    private Verdict HandOn()
    {
        bool release = q != null;
        q = both = null;
        given = false;
        return new(Release:release);
    }
}
