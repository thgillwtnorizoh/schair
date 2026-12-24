using System.Reflection;
using osu.Framework.Logging;
using osu.Game.Beatmaps;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Difficulty.Preprocessing;
using osu.Game.Rulesets.Difficulty.Skills;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace Ohno.Ruleset;

/// <summary>
/// The star rating is lazer's own osu! number: the osu! ruleset that ships inside lazer does the
/// work, so the number always follows the lazer it runs in. It is looked up by name; without it a map has 0 stars.
/// </summary>
public class Stars : DifficultyCalculator
{
    // the mods lazer's calculator looks at; the others leave the number as it is
    private static readonly HashSet<string> counted = ["EZ", "HR", "HT", "DC", "DT", "NC", "FL", "HD", "RX", "AP", "SO", "BL", "MG", "DF", "TC", "TD", "DA"];
    private static readonly Lazy<osu.Game.Rulesets.Ruleset?> osu = new(() =>
    {
        try { return Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu") is { } t ? (osu.Game.Rulesets.Ruleset?)Activator.CreateInstance(t) : null; }
        catch (Exception e) { Logger.Error(e, "schair: lazer's osu! ruleset gives no star rating"); return null; }
    });

    private readonly IWorkingBeatmap map;
    private readonly TokenKeeper keeper;
    private OhnoAttributes? found;
    private (double Time, DifficultyAttributes Value)[]? timed; // in a play: the number after each note, for the pp counter
    private double reached;

    public static osu.Game.Rulesets.Ruleset? Osu => osu.Value;

    public Stars(IRulesetInfo ruleset, IWorkingBeatmap beatmap) : this(ruleset, beatmap, TokenKeeper.Around(beatmap)) { }
    private Stars(IRulesetInfo ruleset, IWorkingBeatmap beatmap, IWorkingBeatmap kept) : base(ruleset, kept) => (map, keeper) = (beatmap, (TokenKeeper)(object)kept);

    protected override IEnumerable<DifficultyHitObject> CreateDifficultyHitObjects(IBeatmap beatmap, Mod[] mods) => [];
    protected override Skill[] CreateSkills(IBeatmap beatmap, Mod[] mods) { found = null; timed = null; reached = double.MinValue; return []; } // once at the start of each calculation

    protected override DifficultyAttributes CreateDifficultyAttributes(IBeatmap beatmap, Mod[] mods, Skill[] skills)
    {
        if (map.Beatmap is OhnoBeatmap) return after(beatmap, mods);
        return found ??= find(mods); // a timed calculation asks again for every note
    }

    // A play's pp counter hands us the converted map, one note more each time. lazer's osu! needs the notes as they were read.
    private DifficultyAttributes after(IBeatmap soFar, Mod[] mods)
    {
        if (timed == null)
        {
            double far = double.MinValue; // a long slider can end after the notes that follow it: the furthest end so far keeps the list in order
            timed = osu.Value is { } ruleset && OriginalMap.PathOf(map.BeatmapInfo.Hash) is { } path
                ? ruleset.CreateDifficultyCalculator(new FlatWorkingBeatmap(path)).CalculateTimed(Translate(ruleset, mods), keeper.Token)
                    .Select(t => (far = Math.Max(far, t.Time), t.Attributes)).ToArray() : [];
        }
        if (timed.Length == 0) return new OhnoAttributes(mods, 0);
        reached = Math.Max(reached, soFar.HitObjects[^1].GetEndTime() + 1); // + 1: stable counts in whole milliseconds
        int low = 0, high = timed.Length; // the last one not after this note
        while (low < high) { int mid = (low + high) / 2; if (timed[mid].Time <= reached) low = mid + 1; else high = mid; }
        var a = timed[Math.Max(low - 1, 0)].Value;
        return new OhnoAttributes(mods, a.StarRating) { MaxCombo = a.MaxCombo, Theirs = a };
    }

    private OhnoAttributes find(Mod[] mods)
    {
        if (osu.Value is not { } ruleset) return new OhnoAttributes(mods, 0);
        var theirs = Translate(ruleset, mods);
        // lazer has this number already: a giant map is not read again just for scrolling past it
        if (theirs.Length == 0 && map.BeatmapInfo is { StarRating: > 0 } info && info.Ruleset.ShortName == "osu") return new OhnoAttributes(mods, info.StarRating);
        // lazer's difficulty cache hands us a map that always answers with the first conversion, which is schair's; so a fresh one from the notes as read
        var a = ruleset.CreateDifficultyCalculator(new FlatWorkingBeatmap(map.Beatmap)).Calculate(theirs, keeper.Token);
        return new OhnoAttributes(mods, a.StarRating) { MaxCombo = a.MaxCombo, Theirs = a };
    }

    public static Mod[] Translate(osu.Game.Rulesets.Ruleset ruleset, Mod[] mods) =>
        mods.Where(m => counted.Contains(m.Acronym)).Select(m => translate(ruleset, m)).OfType<Mod>().ToArray();

    private static Mod? translate(osu.Game.Rulesets.Ruleset ruleset, Mod mine)
    {
        var mod = ruleset.CreateModFromAcronym(mine.Acronym);
        if (mod is ModRateAdjust theirs && mine is ModRateAdjust own) theirs.SpeedChange.Value = own.SpeedChange.Value;
        else if (mod is ModDifficultyAdjust) mod.CopyCommonSettingsFrom(mine);
        return mod;
    }

    /// <summary>Passes everything on to the map, and remembers how lazer cancels this calculation (it tells only the map).</summary>
    public class TokenKeeper : DispatchProxy
    {
        private IWorkingBeatmap inner = null!;
        public CancellationToken Token { get; private set; }

        public static IWorkingBeatmap Around(IWorkingBeatmap map)
        {
            var p = Create<IWorkingBeatmap, TokenKeeper>();
            ((TokenKeeper)(object)p).inner = map;
            return p;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            foreach (var a in args ?? []) if (a is CancellationToken t) Token = t;
            try { return method!.Invoke(inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException); throw; }
        }
    }
}
