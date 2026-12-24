using System.Runtime.CompilerServices;
using osu.Framework.Bindables;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;
using Ohno.CircleGame.Gameplay;

namespace Ohno.Ruleset;

// lazer's setting "Score display mode". Classic: stable's own score. Standardised: half for combo, half for accuracy, 1,000,000 at
// most before spinner bonus and mods. lazer converts only its own rulesets, so every schair score keeps both: LegacyTotalScore is
// stable's, TotalScoreWithoutMods the standardised one, and TotalScore is whichever the setting asks for.
public static class ScoreModes
{
    public static readonly Bindable<ScoringMode> Mode = new();
    private static OsuConfigManager? followed;

    public static void Follow(OsuConfigManager? config)
    {
        if (config == null || followed == config) return;
        if (followed != null) Mode.UnbindBindings();
        followed = config; config.BindWith(OsuSetting.ScoreDisplayMode, Mode);
    }

    public static long Shown(long stable, long standard, double factor) =>
        Mode.Value == ScoringMode.Classic ? Math.Max(0, stable) : (long)Math.Round(Math.Max(0, standard) * factor);

    public static double Factor(IEnumerable<Mod> mods) => new StableFactors(new ScoreMultiplierContext(new BeatmapDifficulty())).CalculateFor(mods);

    // ---- the standardised score, without mods

    public static long Standard(ScoreLedger l, int most, int notes) =>
        standard(l.ComboRoots, most, l.AccuracyFraction, l.TotalWholeResults, notes, l.SpinnerTurns, l.SpinnerBonuses);

    // For a score whose single hits are not known: the longest combo, and the rest of the hits shared out between the misses.
    public static long Guess(int combo, int misses, int most, double accuracy, int judged, int notes)
    {
        int parts = Math.Max(1, misses), rest = Math.Max(0, most - combo - misses), each = Math.Min(rest / parts, combo);
        return standard(full(combo) + parts * full(each), most, accuracy, judged, notes, 0, 0);
    }

    // Every step of a combo weighs the square root of the combo it reaches, as in lazer.
    private static long standard(double roots, int most, double accuracy, int judged, int notes, int turns, int bonuses)
    {
        double all = full(most), combo = all <= 0 ? 0 : Math.Min(1, roots / all), done = notes <= 0 ? 0 : Math.Min(1, judged / (double)notes);
        if (most > 0 && roots > 0 && all - roots < 1e-6 * all) combo = 1;
        return (long)Math.Round(500000 * accuracy * combo + 500000 * Math.Pow(accuracy, 5) * done + 10.0 * turns + 50.0 * bonuses);
    }

    private static (int Count, double Sum) known;
    private static readonly object gate = new();
    private static double full(int count)
    {
        lock (gate)
        {
            if (known.Count == count) return known.Sum;
            double sum = 0;
            for (int i = 1; i <= count; i++) sum += Math.Sqrt(i);
            known = (count, sum); return sum;
        }
    }

    // ---- the longest combo there is

    // Stable takes at most one point of a slider per frame, in order, and only pays for a point that comes after the ball was caught.
    // A broken slider can have thousands of points before its own start: they use up their turns but give nothing. At best there is
    // one frame per millisecond, and what is still waiting when the slider ends is lost.
    public static IEnumerable<(int Time, int Number)> Payable(SliderDefinition slider, double start, double end)
    {
        var all = slider.Checkpoints; long at = (long)start - 1;
        for (int i = 0; i < all.Count; i++)
        {
            int own = (int)all[i].Time;
            at = Math.Max(at + 1, own);
            if (at > end) yield break;
            if (own >= start) yield return ((int)at, i);
        }
    }

    private static readonly ConditionalWeakTable<PlaySession, StrongBox<int>> reach = new();
    public static int MostCombo(PlaySession session) => Math.Max(session.Ledger.MaximumCombo, reach.GetValue(session,
        s => new StrongBox<int>(s.Objects.Sum(o => 1 + (o.Slider is { } slider ? Payable(slider.Definition, o.Start, o.End).Count() : 0)))).Value);
}
