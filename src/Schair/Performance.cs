using osu.Framework.Logging;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Mods;
using osu.Game.Scoring;

namespace Ohno.Ruleset;

/// <summary>
/// What lazer's osu! pp needs to know about a map. lazer keeps these for as long as it runs, so the map itself is never in here:
/// "Theirs" stays empty when the stars were known without a calculation, and is worked out when a play asks for its pp.
/// </summary>
public class OhnoAttributes : DifficultyAttributes
{
    public DifficultyAttributes? Theirs;
    public OhnoAttributes(Mod[] mods, double stars) : base(mods, stars) { }
}

/// <summary>pp is lazer's own osu! number, counted as a play with stable's slider judgement (lazer's "Classic").</summary>
public class Performance(osu.Game.Rulesets.Ruleset ruleset) : PerformanceCalculator(ruleset)
{
    private static readonly Lock gate = new();
    private static (string Map, string Mods, DifficultyAttributes Found)? last; // a results screen asks for the same play several times

    protected override PerformanceAttributes CreatePerformanceAttributes(IScoreInfo score, Mod[] mods, DifficultyAttributes attributes)
    {
        // Song select asks for a made-up perfect play of every map it passes, and shows it nowhere: a giant map is not read for that.
        bool madeUp = score is ScoreInfo own && ReferenceEquals(own.Statistics, own.MaximumStatistics);
        if (Stars.Osu is not { } osu || osu.CreatePerformanceCalculator() is not { } calculator) return new PerformanceAttributes();
        var theirs = Stars.Translate(osu, mods);
        if (((attributes as OhnoAttributes)?.Theirs ?? (madeUp ? null : find(osu, score, theirs))) is not { } known) return new PerformanceAttributes();
        if (score.Beatmap is not BeatmapInfo map) return new PerformanceAttributes();
        var play = new ScoreInfo(map, osu.RulesetInfo)
        {
            // No Fail changes pp but not the stars, so it is not among the translated ones
            Mods = [.. theirs, .. new[] { "CL", mods.Any(m => m.Acronym == "NF") ? "NF" : "" }.Where(a => a != "").Select(osu.CreateModFromAcronym).OfType<Mod>()],
            Accuracy = score.Accuracy, MaxCombo = score.MaxCombo, TotalScore = (score as ScoreInfo)?.LegacyTotalScore ?? score.TotalScore, Statistics = new(score.Statistics),
        };
        return calculator.Calculate(play, known);
    }

    private static DifficultyAttributes? find(osu.Game.Rulesets.Ruleset osu, IScoreInfo score, Mod[] theirs)
    {
        if (score.Beatmap is not BeatmapInfo info || OriginalMap.PathOf(info.Hash) is not { } path) return null;
        string mods = Newtonsoft.Json.JsonConvert.SerializeObject(theirs.Select(m => new osu.Game.Online.API.APIMod(m)));
        lock (gate)
        {
            if (last is { } l && l.Map == info.Hash && l.Mods == mods) return l.Found;
            try
            {
                var found = osu.CreateDifficultyCalculator(new FlatWorkingBeatmap(path)).Calculate(theirs);
                last = (info.Hash, mods, found);
                return found;
            }
            catch (Exception e) { Logger.Log($"schair could not work out pp: {e.Message}"); return null; }
        }
    }
}
