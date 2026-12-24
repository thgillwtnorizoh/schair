using Ohno.CircleGame.Gameplay;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;

namespace Ohno.Ruleset;

// lazer counts the results; score, combo and grade come from stable's rules, with "wow!" too.
public partial class OhnoScoreProcessor(OhnoRuleset ruleset) : ScoreProcessor(ruleset)
{
    private ScoreLedger? ledger; private int mostCombo, notes; private long standard; private double factor = 1; private IReadOnlyList<osu.Game.Rulesets.Mods.Mod>? factored;

    private PlaySession? played; private StableWindows? windows;
    private Final? final; // how a failed play stood when it failed; the rules run on after that
    private sealed record Final(long Standard, long Shown, long Stable, int Combo, int Highest, int Great, int Ok, int Meh, int Miss, double Accuracy);

    public void Follow(PlaySession session)
    {
        if (played != session)
        {
            if (final != null) Accuracy.Value = accuracyOf(session.Ledger); // a replay went back to before the failure
            played = session; windows = new StableWindows(session.Map); final = null;
        }
        if (final != null) { refresh(); return; }
        Follow(session.Ledger, ScoreModes.MostCombo(session), session.Objects.Count);
        if (session.Failed && ledger is { } l) final = new(standard, TotalScore.Value, Math.Max(0, l.Score), l.CurrentCombo, l.MaximumCombo, l.N300, l.N100, l.N50, l.NMiss, accuracyOf(l));
        if (final != null) refresh();
    }

    // Stable's own is a float: 64 % is a little less there, and lazer, which rounds down, would show 63.99 %.
    private static double accuracyOf(ScoreLedger l) => l.TotalWholeResults <= 0 ? 1 : l.WeightedHitTotal / (300.0 * l.TotalWholeResults);

    private void refresh()
    {
        if (final is { } f)
        {
            TotalScoreWithoutMods.Value = standard = f.Standard; TotalScore.Value = f.Shown;
            Combo.Value = f.Combo; HighestCombo.Value = f.Highest;
            Accuracy.Value = f.Accuracy; // lazer leaves out the results that came with the failure
        }
        else if (ledger != null) Follow(ledger, mostCombo, notes);
    }

    public void Follow(ScoreLedger from, int most, int count)
    {
        ledger = from; mostCombo = most; notes = count;
        if (!ReferenceEquals(factored, Mods.Value)) { factored = Mods.Value; factor = ScoreModes.Factor(factored); }
        TotalScoreWithoutMods.Value = standard = ScoreModes.Standard(ledger, most, count);
        TotalScore.Value = ScoreModes.Shown(ledger.Score, standard, factor);
        Combo.Value = ledger.CurrentCombo; HighestCombo.Value = ledger.MaximumCombo;
    }

    // For the unstable rate and the results screen: the click itself, also for a slider.
    protected override HitEvent CreateHitEvent(JudgementResult result) =>
        played != null && result.HitObject is OhnoHitObject note && note.Index < played.Objects.Count && HitErrors.Of(played.Objects[note.Index]) is { } click
            ? new HitEvent(click.Error, result.GameplayRate, click.Result, new TimedNote(windows!, note.StartTime), null, null) : base.CreateHitEvent(result);

    protected override void ApplyScoreChange(JudgementResult result) => refresh();
    protected override double ComputeTotalScore(double comboProgress, double accuracyProgress, double bonusPortion) =>
        ledger != null ? standard : base.ComputeTotalScore(comboProgress, accuracyProgress, bonusPortion);

    public override ScoreRank RankFromScore(double accuracy, IReadOnlyDictionary<HitResult, int> results)
    {
        var counts = new Counts(count(HitResult.Great), count(HitResult.Ok), count(HitResult.Meh), count(HitResult.Miss));
        if (counts.WholeTotal == 0) return ScoreRank.X;
        return OrdinaryRankGrade.Calculate(counts) switch
        {
            RankGrade.XH => ScoreRank.XH, RankGrade.X => ScoreRank.X, RankGrade.SH => ScoreRank.SH, RankGrade.S => ScoreRank.S,
            RankGrade.A => ScoreRank.A, RankGrade.B => ScoreRank.B, RankGrade.C => ScoreRank.C, _ => ScoreRank.D,
        };
        ushort count(HitResult r) => (ushort)results.GetValueOrDefault(r);
    }

    public override void PopulateScore(ScoreInfo score)
    {
        // lazer works the total out itself after each result, which is wrong for Classic.
        refresh();
        base.PopulateScore(score);
        if (ledger != null) score.LegacyTotalScore = final?.Stable ?? Math.Max(0, ledger.Score);
        if (final is { } f)
        {
            score.Statistics[HitResult.Great] = f.Great; score.Statistics[HitResult.Ok] = f.Ok; score.Statistics[HitResult.Meh] = f.Meh; score.Statistics[HitResult.Miss] = f.Miss;
            score.Accuracy = f.Accuracy;
            SavedReplay.Attach(score);
        }
        // Slider ticks count for the combo but are no results of their own; this makes the results screen show the right maximum.
        if (ledger != null && mostCombo > notes) score.MaximumStatistics[HitResult.LegacyComboIncrease] = mostCombo - notes;
    }

    private sealed record Counts(ushort N300, ushort N100, ushort N50, ushort NMiss) : IRankGradeRecord
    {
        public int WholeTotal => N300 + N100 + N50 + NMiss;
        public bool Success => true; // lazer marks a failed play itself
        public int Modifiers => 0;
    }
}

// Shows stable's health and fails when stable would.
public partial class OhnoHealthProcessor : HealthProcessor
{
    public void Follow(PlaySession session)
    {
        if (session.HealthShare is not { } share) return; // the rules could not work it out for this map: no failing
        Health.Value = Math.Clamp(share, 0, 1);
        if (session.Failed) TriggerFailure(); // every time: a watched replay refuses until its last frame
    }

    protected override double GetHealthIncreaseFor(JudgementResult result) => 0;
    protected override bool CheckDefaultFailCondition(JudgementResult result) => false;
}
