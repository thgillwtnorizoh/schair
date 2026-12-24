namespace Ohno.CircleGame.Gameplay;

public enum HealthResult { Great, Ok, Meh, Miss, PartHit, PartMiss, TickHit, SpinnerTurn, SpinnerBonus, TailMiss, Nothing, NothingHit }

/// <summary>lazer's health (0 to 1) for the mod "oh lazer". It drains just fast enough that a perfect play comes down to a level set
/// by HP. Only a result can fail the player, never the drain alone.</summary>
public sealed class LazerHealth
{
    private readonly double hp, first, last, rate;
    private readonly List<(double Start, double End)> pauses = [];
    private int combo = 2; // combo: 2 = only 300s so far, 1 = a 100 or a lost part, 0 = worse

    public double Value { get; private set; } = 1;

    public LazerHealth(double hp, IReadOnlyList<PlayObject> objects, IReadOnlyList<HealthBreak> breaks, bool headCounts)
    {
        this.hp = hp; first = objects[0].Start; last = objects[^1].End;
        foreach (var b in breaks)
        {
            double from = objects.Where(o => o.End <= b.Start).Select(o => (double)o.End).DefaultIfEmpty(first).Max();
            double to = objects.Where(o => o.Start >= b.End).Select(o => (double)o.Start).DefaultIfEmpty(last).Min();
            if (to > from) pauses.Add((from, to));
        }
        var gains = new List<(double Time, double Amount)>();
        foreach (var o in objects)
        {
            if (o.Slider is { } slider)
            {
                gains.Add((o.Start, amount(headCounts ? HealthResult.Great : HealthResult.PartHit)));
                foreach (var c in slider.Checkpoints.OrderBy(c => c.Definition.Time)) gains.Add((Math.Clamp(c.Definition.Time, o.Start, Math.Max(o.Start, o.End)), amount(c.Definition.Kind == SliderCheckpointKind.Interior ? HealthResult.TickHit : HealthResult.PartHit)));
                if (!headCounts) gains.Add((o.End, amount(HealthResult.Great)));
            }
            else gains.Add((o.End, amount(HealthResult.Great)));
        }
        rate = drainRate(gains.ToArray(), breaks);
    }

    private double drainRate((double Time, double Amount)[] gains, IReadOnlyList<HealthBreak> breaks)
    {
        if (gains.Length <= 1) return 0;
        double target = Math.Clamp(range(0.99, 0.9, 0.4), 0, 1), result = 1;
        int adjustment = 1;
        while (adjustment > 0)
        {
            double health = 1, lowest = 1; int pause = 0;
            for (int i = 0; i < gains.Length; i++)
            {
                double time = gains[i].Time, before = i > 0 ? gains[i - 1].Time : first;
                while (pause < breaks.Count && breaks[pause].End <= time) { before = time; pause++; }
                health -= (time - before) * result; // lazer goes note by note: where notes overlap, time runs back and health comes back
                lowest = Math.Min(lowest, health);
                health = Math.Min(1, health + gains[i].Amount);
                if (lowest < 0) break;
            }
            if (Math.Abs(lowest - target) <= 0.01) break;
            adjustment = unchecked(adjustment * 2); // the overflow ends the search
            result += 1.0 / adjustment * Math.Sign(lowest - target);
        }
        return result;
    }

    private double range(double easy, double middle, double hard) => hp > 5 ? middle + (hard - middle) * (hp - 5) / 5 : middle + (middle - easy) * (hp - 5) / 5;

    private double amount(HealthResult r) => r switch
    {
        HealthResult.Great => 0.03, HealthResult.Ok => 0.011, HealthResult.Meh => 0.002,
        HealthResult.Miss => range(-0.03, -0.125, -0.2), HealthResult.PartMiss => range(-0.02, -0.075, -0.14),
        HealthResult.PartHit => 0.02, HealthResult.TickHit => 0.015,
        HealthResult.SpinnerTurn => 0.0085, HealthResult.SpinnerBonus => 0.01, _ => 0,
    };

    /// <summary>A result of a note; true if it leaves the player without health. <paramref name="opens"/>: the last result of a note that
    /// starts a combo (as in lazer, what its slider parts lost before is forgotten then); <paramref name="closes"/>: a hit that ends one.</summary>
    public bool Apply(bool opens, HealthResult r, bool closes)
    {
        if (opens) combo = 2;
        combo = Math.Min(combo, r switch { HealthResult.Ok or HealthResult.PartMiss or HealthResult.TailMiss => 1, HealthResult.Meh or HealthResult.Miss => 0, _ => 2 });
        Value = Math.Clamp(Value + amount(r) + (closes ? combo switch { 2 => 0.07, 1 => 0.05, _ => 0.03 } : 0), 0, 1);
        return Value <= 0 && r is not (HealthResult.SpinnerTurn or HealthResult.SpinnerBonus or HealthResult.NothingHit);
    }

    public void Drain(double from, double to)
    {
        from = Math.Clamp(from, first, last); to = Math.Clamp(to, first, last);
        if (to <= from) return;
        double time = to - from;
        foreach (var (start, end) in pauses) time -= Math.Max(0, Math.Min(to, end) - Math.Max(from, start));
        Value = Math.Clamp(Value - rate * Math.Max(0, time), 0, 1);
    }

    public void Empty() => Value = 0;
    public void Refill() => Value = 1;
}
