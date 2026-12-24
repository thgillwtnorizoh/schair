using System.Diagnostics;
using System.Security.Cryptography;
using osu.Framework.Audio.Track;
using osu.Framework.Graphics.Textures;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;
using osu.Game.Skinning;
using Ohno.Ruleset;
using Rules = osu.Game.Rulesets.Ruleset;

/// <summary>The same made-up scores through lazer's own osu! calculators (with Classic) and through schair's, in each way lazer asks for pp.</summary>
public static class PerformanceTest
{
    public static int Run(string folder, string[] sets)
    {
        string file = Directory.GetFiles(folder, "*.osu").Single(), hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        string store = Path.Combine(Path.GetTempPath(), "schair-pp-test"), kept = Path.Combine(store, "files", hash[..1], hash[..2], hash);
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!); File.Copy(file, kept, true);
        OriginalMap.UseStorage(new NativeStorage(store));
        Rules theirs = (Rules)Activator.CreateInstance(Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu")!)!, mine = new OhnoRuleset();
        bool good = true;
        void same(string what, double a, double b, string more = "") { bool ok = Math.Abs(a - b) < 1e-6; good &= ok; Console.WriteLine($"  {what,-22} osu! {a,12:0.####} schair {b,12:0.####} {(ok ? "same" : "DIFFERENT")} {more}"); }
        foreach (string set in sets.Prepend(""))
        {
            Console.WriteLine($"[{set}]");
            var acronyms = set.Split(',', StringSplitOptions.RemoveEmptyEntries);
            Mod[] of(Rules r, params string[] extra) => acronyms.Concat(extra).Select(a => r.CreateModFromAcronym(a)!).ToArray();
            FlatWorkingBeatmap fresh() { var w = new FlatWorkingBeatmap(file); w.BeatmapInfo.Hash = hash; return w; }
            var working = fresh();
            var full = theirs.CreateDifficultyCalculator(working).Calculate(of(theirs));
            int notes = working.Beatmap.HitObjects.Count, combo = full.MaxCombo;
            ScoreInfo score(Rules r, Mod[] mods, int ok, int miss, int most) => new(fresh().BeatmapInfo, r.RulesetInfo)
            {
                Mods = mods, MaxCombo = most, Accuracy = (300.0 * (notes - ok - miss) + 100 * ok) / (300.0 * notes),
                Statistics = new() { [HitResult.Great] = notes - ok - miss, [HitResult.Ok] = ok, [HitResult.Miss] = miss },
            };
            var plain = new OhnoAttributes(of(mine), full.StarRating); // as in a results screen when the stars came from lazer's store
            var counted = mine.CreateDifficultyCalculator(fresh()).Calculate(of(mine));
            foreach (var (ok, miss, most) in new[] { (0, 0, combo), (notes / 10, 0, combo), (notes / 10, notes / 20, combo / 2) })
            {
                double want = theirs.CreatePerformanceCalculator()!.Calculate(score(theirs, of(theirs, "CL"), ok, miss, most), full).Total;
                same($"{ok} x 100, {miss} miss", want, mine.CreatePerformanceCalculator()!.Calculate(score(mine, of(mine), ok, miss, most), counted).Total);
                var w = Stopwatch.StartNew();
                same("  stars only", want, mine.CreatePerformanceCalculator()!.Calculate(score(mine, of(mine), ok, miss, most), plain).Total, $"({w.ElapsedMilliseconds} ms)");
            }
            var perfect = score(mine, of(mine), 0, 0, combo); perfect.MaximumStatistics = perfect.Statistics;
            var quick = Stopwatch.StartNew(); double none = mine.CreatePerformanceCalculator()!.Calculate(perfect, plain).Total;
            Console.WriteLine($"  song select's made-up play: {none:0.##} pp in {quick.ElapsedMilliseconds} ms");

            // in a play: lazer hands over the converted map
            var play = fresh(); var map = (OhnoBeatmap)play.GetPlayableBeatmap(mine.RulesetInfo, of(mine));
            map.ReadOriginal(StableMods.Of(of(mine)), StableMods.MirrorOf(of(mine)), StableMods.ChangeOf(of(mine)));
            long before = GC.GetTotalAllocatedBytes(); var watch = Stopwatch.StartNew();
            var timed = mine.CreateDifficultyCalculator(new InPlay(map)).CalculateTimed(of(mine));
            string cost = $"({watch.ElapsedMilliseconds} ms, {(GC.GetTotalAllocatedBytes() - before) >> 20} MB)";
            watch.Restart(); var osuTimed = theirs.CreateDifficultyCalculator(fresh()).CalculateTimed(of(theirs)); string osuCost = $"(osu! alone {watch.ElapsedMilliseconds} ms)";
            Console.WriteLine($"  in a play: {timed.Count} notes, osu! {osuTimed.Count} {cost} {osuCost}");
            // By time, not by number: schair counts notes lazer's reader drops. Up to that moment both must have seen the same notes.
            foreach (double part in new[] { 0.25, 0.5, 1 })
            {
                double far = double.MinValue; int at = (int)(osuTimed.Count * part) - 1;
                double until = osuTimed.Take(at + 1).Max(t => t.Time); at = osuTimed.TakeWhile(t => (far = Math.Max(far, t.Time)) <= until + 1).Count() - 1;
                far = double.MinValue; int here = timed.TakeWhile(t => (far = Math.Max(far, t.Time)) <= until + 1).Count() - 1;
                same($"after {part:0%} of notes", osuTimed[at].Attributes.StarRating, timed[Math.Max(here, 0)].Attributes.StarRating, $"(at {until:0} ms, notes {at + 1} and {here + 1})");
            }
        }
        Console.WriteLine(good ? "pp: all the same" : "pp: DIFFERENT"); return good ? 0 : 1;
    }

    /// <summary>What reading and rating one map leaves behind, and what each kind of clean-up gives back.</summary>
    public static int Memory(string folder)
    {
        string file = Directory.GetFiles(folder, "*.osu").Single();
        Rules theirs = (Rules)Activator.CreateInstance(Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu")!)!;
        void tell(string what, long ms) { using var p = Process.GetCurrentProcess(); var i = GC.GetGCMemoryInfo(); Console.WriteLine($"{what,-34} {ms,6} ms, program {p.PrivateMemorySize64 >> 20,6} MB, .NET committed {i.TotalCommittedBytes >> 20,6}, in use {GC.GetTotalMemory(false) >> 20,6}"); }
        void step(string what, Action a) { long b = GC.GetTotalAllocatedBytes(); var w = Stopwatch.StartNew(); a(); tell($"{what} (+{(GC.GetTotalAllocatedBytes() - b) >> 20})", w.ElapsedMilliseconds); }
        tell("start", 0);
        var old = System.Runtime.GCSettings.LatencyMode;
        IBeatmap? held = null; FlatWorkingBeatmap? w = null;
        for (int i = 0; i < 3; i++)
        {
            step("read the map", () => { w = new FlatWorkingBeatmap(file); _ = w.Beatmap.HitObjects.Count; });
            step("make it playable (osu!)", () => held = w!.GetPlayableBeatmap(theirs.RulesetInfo));
            step("make it playable (schair)", () => held = w!.GetPlayableBeatmap(new OhnoRuleset().RulesetInfo));
            step("stars", () => theirs.CreateDifficultyCalculator(w!).Calculate());
        }
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.LowLatency; // as in a play
        step("in a play: pp counter", () => theirs.CreateDifficultyCalculator(w!).CalculateTimed());
        System.Runtime.GCSettings.LatencyMode = old;
        step("background collection", () => { GC.Collect(2, GCCollectionMode.Forced, false); GC.WaitForPendingFinalizers(); Thread.Sleep(1500); });
        step("full collection", () => GC.Collect(2, GCCollectionMode.Forced, true, true));
        step("aggressive collection", () => GC.Collect(2, GCCollectionMode.Aggressive, true, true));
        GC.KeepAlive(held); held = null; w = null;
        step("the same with the map let go", () => GC.Collect(2, GCCollectionMode.Aggressive, true, true));
        return 0;
    }

    private class InPlay(IBeatmap map) : WorkingBeatmap(map.BeatmapInfo, null)
    {
        public override IBeatmap GetPlayableBeatmap(osu.Game.Rulesets.IRulesetInfo ruleset, IReadOnlyList<Mod> mods, CancellationToken cancellationToken) => map;
        protected override IBeatmap GetBeatmap() => map;
        public override Texture GetBackground() => null!;
        protected override Track GetBeatmapTrack() => null!;
        protected override ISkin GetSkin() => null!;
        public override Stream GetStream(string storagePath) => null!;
    }
}
