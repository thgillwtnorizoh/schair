using System.Diagnostics;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;

// OHNO_BROWSE=<folder>: what song select asks of the ruleset for every difficulty it shows (stars, then the numbers of the
// selected one), for each map file of the folder, in turn, twice. Says what that costs in memory.
internal static class BrowseTest
{
    public static readonly string? Folder = Environment.GetEnvironmentVariable("OHNO_BROWSE");

    public static async Task Run(BeatmapManager maps, RulesetInfo ruleset, Action<string> say)
    {
        var seen = new List<WorkingBeatmap>();
        foreach (string file in Directory.GetFiles(Folder!, "*.osu").Order())
        {
            string copy = Directory.CreateTempSubdirectory("schair-browse").FullName;
            File.Copy(file, Path.Combine(copy, "map.osu"));
            var set = await maps.Import(new ImportTask(copy));
            if (set == null) { say($"not imported: {Path.GetFileName(file)}"); continue; }
            var working = maps.GetWorkingBeatmap(set.PerformRead(s => s.Beatmaps.Single().Detach()));
            say($"{Path.GetFileName(file)}: {working.Beatmap.HitObjects.Count} notes in lazer's own reader");
            seen.Add(working); // read once by lazer here, so that only the ruleset's share is counted below
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        say($"before browsing: in use {GC.GetTotalMemory(true) >> 20} MB");
        for (int round = 1; round <= 2; round++)
            foreach (var working in seen)
            {
                long made = GC.GetTotalAllocatedBytes(true); var clock = Stopwatch.StartNew();
                double stars = ruleset.CreateInstance().CreateDifficultyCalculator(working).Calculate([]).StarRating;
                long star = clock.ElapsedMilliseconds;
                int notes = working.GetPlayableBeatmap(ruleset, []).HitObjects.Count;
                say($"round {round}: stars {stars:0.00} after {star} ms, {notes} notes, made {(GC.GetTotalAllocatedBytes(true) - made) / 1048576.0:0.0} MB, process {Process.GetCurrentProcess().WorkingSet64 >> 20} MB");
            }
        say($"after browsing: in use {GC.GetTotalMemory(true) >> 20} MB, highest {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB");
    }
}
