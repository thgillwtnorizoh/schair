using osu.Framework.Allocation;
using Ohno.Ruleset;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Game;
using osu.Game.Database;
using osu.Game.Graphics.Containers;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Mods;
using osu.Game.Scoring;
using osu.Game.Screens.Ranking;
using osuTK.Input;
using SixLabors.ImageSharp;
using osu.Framework.Extensions.IEnumerableExtensions;

// Replay files in the whole of lazer: drops with the settings closed and open, the settings page, the export button, F2 on the results screen.
// The replay must be one that schair exported for the map in the folder.
internal sealed class FilesTest(string replay, string pictures)
{
    private int at; private double since; private bool acted, failed; private (int Schair, int Osu, int Files) before;
    private long oldStable, oldStandard; private static int mapNotes(ScoreInfo s) => s.MaximumStatistics[osu.Game.Rulesets.Scoring.HitResult.Great]; private int oldCombo;
    private static IEnumerable<T> all<T>(Drawable d) where T : Drawable => osu.Framework.Testing.TestingExtensions.ChildrenOfType<T>(d);
    private static void say(string t) => Console.WriteLine("TEST " + t);
    private readonly string plain = Path.Combine(Directory.CreateTempSubdirectory("schair-files").FullName, "plain.osr"), broken = Path.Combine(Directory.CreateTempSubdirectory("schair-files").FullName, "broken.osr");

    private static void clear(ScoreManager scores) => scores.Delete((System.Linq.Expressions.Expression<Func<ScoreInfo, bool>>?)null, true);
    private bool starsGood; private long wowScore; private int ppCounters; private double ppMost;
    private void stars(OsuGame game, RealmAccess realm)
    {
        var map = game.Dependencies.Get<osu.Framework.Bindables.IBindable<osu.Game.Beatmaps.WorkingBeatmap>>().Value.BeatmapInfo; var cache = game.Dependencies.Get<osu.Game.Beatmaps.BeatmapDifficultyCache>();
        async Task<double?> of(string ruleset)
        {
            var info = realm.Run(r => r.All<osu.Game.Rulesets.RulesetInfo>().AsEnumerable().First(i => i.ShortName == ruleset).Detach()); var made = info.CreateInstance();
            return (await cache.GetDifficultyAsync(map, info, [made.CreateModFromAcronym("HR")!, made.CreateModFromAcronym("DT")!]))?.Stars;
        }
        Task.Run(async () => { double? theirs = await of("osu"), mine = await of("schair"); starsGood = theirs > 0 && theirs == mine; say($"HR,DT stars: osu! {theirs}, schair {mine}"); });
    }

    public bool? Step(OsuGame game, osu.Framework.Testing.Input.ManualInputManager input, osu.Framework.Platform.GameHost host, RealmAccess realm, ScoreManager scores, double elapsed)
    {
        string exports = game.Dependencies.Get<osu.Framework.Platform.Storage>().GetFullPath("exports");
        (int, int, int) count() => realm.Run(r => (r.All<ScoreInfo>().AsEnumerable().Count(s => s.Ruleset.ShortName == "schair" && !s.DeletePending), r.All<ScoreInfo>().AsEnumerable().Count(s => s.Ruleset.ShortName == "osu" && !s.DeletePending),
            Directory.Exists(exports) ? Directory.GetFiles(exports).Length : 0));
        void click(Drawable d) { input.MoveMouseTo(d); input.Click(MouseButton.Left); }
        var settings = all<SettingsOverlay>(game).FirstOrDefault(); if (settings == null) return null; // lazer loads it a little later
        (string Name, Action Do, (int, int, int) More)[] cases =
        [
            ("stars with mods through lazer's cache", () => stars(game, realm), (0, 0, 0)),
            ("drop schair's file, settings closed", () => game.Import(replay), (1, 0, 0)),
            ("drop a plain .osr, settings closed: lazer's own", () => game.Import(plain), (0, 1, 0)),
            ("open the settings", () => { settings.Show(); }, (0, 0, 0)),
            ("scroll to schair", () => { var box = all<ReplayBox>(settings).First(); box.FindClosestParent<UserTrackingScrollContainer>()!.ScrollTo(box); }, (0, 0, 0)),
            ("picture", () => host.TakeScreenshotAsync().ContinueWith(t => { using var i = t.Result; i.SaveAsPng(Path.Combine(pictures, "settings.png")); }), (0, 0, 0)),
            ("drop a plain .osr, settings open: schair's", () => { clear(scores); before = count(); game.Import(plain); }, (1, 0, 0)),
            ("drop a broken file, settings open", () => game.Import(broken), (0, 0, 0)),
            ("the export button", () => click(all<SettingsButtonV2>(settings).First(b => b.Text.ToString() == "Export the last replay")), (0, 0, 1)),
            ("picture 2", () => host.TakeScreenshotAsync().ContinueWith(t => { using var i = t.Result; i.SaveAsPng(Path.Combine(pictures, "settings2.png")); }), (0, 0, 0)),
            ("results screen", () =>
            {
                settings.Hide(); var score = realm.Run(r => r.All<ScoreInfo>().AsEnumerable().Where(s => s.Ruleset.ShortName == "schair" && !s.DeletePending).MaxBy(s => s.Date)!.Detach());
                var map = game.Dependencies.Get<osu.Framework.Bindables.IBindable<osu.Game.Beatmaps.WorkingBeatmap>>().Value.BeatmapInfo; var rules = game.Dependencies.Get<osu.Framework.Bindables.IBindable<osu.Game.Rulesets.RulesetInfo>>().Value;
                // with another map or ruleset selected lazer goes by its main menu, which the test does not have
                say($"selected {map} {map.ID} {rules.ShortName}; the score's {score.BeatmapInfo} {score.BeatmapInfo?.ID} {score.Ruleset.ShortName}, same {map.Equals(score.BeatmapInfo)} {rules.Equals(score.Ruleset)}");
                var found = scores.GetScore(score)?.ScoreInfo; say($"lazer finds the {found?.Ruleset.ShortName} score, the same one {found?.ID == score.ID}"); failed |= found?.Ruleset.ShortName != "schair";
                game.PresentScore(score);
            }, (0, 0, 0)),
            ("F2 on the results screen", () => { say("screen " + all<osu.Framework.Screens.ScreenStack>(game).First().CurrentScreen); input.Key(Key.F2); }, (0, 0, 1)),
            // Auto's play is not stored by lazer: played in full, then exported in both ways and taken back in
            ("Auto to its results", () => game.PerformFromScreen(s =>
            {
                var loader = new osu.Game.Screens.Play.PlayerLoader(() => new osu.Game.Screens.Play.ReplayPlayer((b, m) => m.OfType<osu.Game.Rulesets.Mods.ModAutoplay>().First().CreateScoreFromReplayData(b, m)));
                say("Auto plays " + game.Dependencies.Get<osu.Framework.Bindables.IBindable<osu.Game.Beatmaps.WorkingBeatmap>>().Value.BeatmapInfo);
                s.Push(loader); loader.Mods.Value = [new OhnoRuleset().CreateModFromAcronym("AT")!];
            }, [typeof(osu.Game.Screens.Select.SoloSongSelect)]), (0, 0, 0)), // without the list lazer waits for its main menu, which the test does not have
            ("F2 on Auto's results", () => { say("screen " + all<ScreenStack>(game).First().CurrentScreen); input.Key(Key.F2); }, (0, 0, 1)),
            ("settings again", () => settings.Show(), (0, 0, 0)),
            ("scroll to schair again", () => { var box = all<ReplayBox>(settings).First(); box.FindClosestParent<UserTrackingScrollContainer>()!.ScrollTo(box); }, (0, 0, 0)),
            ("the export button after Auto", () => click(all<SettingsButtonV2>(settings).First(b => b.Text.ToString() == "Export the last replay")), (0, 0, 1)),
            ("drop Auto's file", () => game.Import(Directory.GetFiles(exports).MaxBy(File.GetLastWriteTimeUtc)!), (1, 0, 0)),
            // "wow!" the same way; its file, watched, must be "wow!" again with the same score
            ("Wow to its results", () => { settings.Hide(); game.PerformFromScreen(s =>
            {
                var loader = new osu.Game.Screens.Play.PlayerLoader(() => new osu.Game.Screens.Play.ReplayPlayer((b, m) => m.OfType<WowMod>().First().CreateScoreFromReplayData(b, m)));
                s.Push(loader); loader.Mods.Value = [new WowMod(), new OhnoRuleset().CreateModFromAcronym("HD")!];
            }, [typeof(osu.Game.Screens.Select.SoloSongSelect)]); }, (0, 0, 0)),
            ("F2 on wow!'s results", () => { wowScore = (all<ScreenStack>(game).First().CurrentScreen as ResultsScreen)?.Score?.TotalScore ?? -1; input.Key(Key.F2); }, (0, 0, 1)),
            ("picture 3", () => { say($"pp counters in the play {ppCounters}, highest value {ppMost}"); failed |= ppCounters > 0 && ppMost <= 0; host.TakeScreenshotAsync().ContinueWith(t => { using var i = t.Result; i.SaveAsPng(Path.Combine(pictures, "results.png")); }); }, (0, 0, 0)),
            ("drop wow!'s file", () => game.Import(Directory.GetFiles(exports).MaxBy(File.GetLastWriteTimeUtc)!), (1, 0, 0)),
            ("drop wow!'s file again", () => game.Import(Directory.GetFiles(exports).MaxBy(File.GetLastWriteTimeUtc)!), (0, 0, 0)),
            // lazer's setting "Score display mode" changes the totals of what is stored; both numbers stay
            ("mode Classic", () => { tell("before"); mode(osu.Game.Rulesets.Scoring.ScoringMode.Classic); }, (0, 0, 0)),
            ("mode Standardised", () => { tell("Classic"); failed |= !mine().All(s => s.TotalScore == s.LegacyTotalScore); mode(osu.Game.Rulesets.Scoring.ScoringMode.Standardised); }, (0, 0, 0)),
            ("a score of an older version", () =>
            {
                tell("Standardised"); failed |= !mine().All(s => s.TotalScore == (long)Math.Round(s.TotalScoreWithoutMods * ScoreModes.Factor(s.Mods))) || mine().MaxBy(s => s.Date)!.TotalScore != wowScore;
                var one = mine().MaxBy(s => s.Date)!; oldStable = one.LegacyTotalScore!.Value; oldStandard = one.TotalScoreWithoutMods; oldCombo = one.MaximumStatistics[osu.Game.Rulesets.Scoring.HitResult.LegacyComboIncrease];
                realm.Write(r =>
                {
                    var s = r.All<ScoreInfo>().AsEnumerable().First(x => x.ID == one.ID); s.LegacyTotalScore = null; s.TotalScore = oldStable; s.TotalScoreWithoutMods = 0;
                    s.MaximumStatistics = new(one.MaximumStatistics) { [osu.Game.Rulesets.Scoring.HitResult.LegacyComboIncrease] = 99999 }; s.MaximumStatisticsJson = Newtonsoft.Json.JsonConvert.SerializeObject(s.MaximumStatistics);
                });
                System.Threading.Tasks.Task.Run(ReplayFiles.Settle);
            }, (0, 0, 0)),
            ("the older score is complete", () =>
            {
                tell("completed"); var one = mine().MaxBy(s => s.Date)!;
                long guess = one.MaxCombo == oldCombo + mapNotes(one) ? 1000000 : -1; // a full combo without misses; the spinner bonus of an old score is not known
                failed |= one.LegacyTotalScore != oldStable || one.TotalScoreWithoutMods != guess || one.TotalScore != (long)Math.Round(guess * ScoreModes.Factor(one.Mods)) || one.MaximumStatistics[osu.Game.Rulesets.Scoring.HitResult.LegacyComboIncrease] != oldCombo;
                realm.Write(r => { var s = r.All<ScoreInfo>().AsEnumerable().First(x => x.ID == one.ID); s.TotalScoreWithoutMods = oldStandard; s.TotalScore = wowScore; }); // as it was, for the next step
            }, (0, 0, 0)),
            ("Wow watched from its file", () => game.PerformFromScreen(s =>
            {
                var stored = realm.Run(r => r.All<ScoreInfo>().AsEnumerable().Where(x => x.Ruleset.ShortName == "schair" && !x.DeletePending).MaxBy(x => x.Date)!.Detach());
                say($"stored: {stored.RealmUser.Username} {stored.TotalScore} (results showed {wowScore}) x{stored.MaxCombo} {stored.Rank} passed={stored.Passed} [{string.Join(",", stored.Mods.Select(m => m.Acronym))}]");
                failed |= stored.TotalScore != wowScore || !stored.Passed || !stored.Mods.Any(m => m is WowMod);
                var loader = new osu.Game.Screens.Play.PlayerLoader(() => new osu.Game.Screens.Play.ReplayPlayer(scores.GetScore(stored)!)); s.Push(loader); loader.Mods.Value = stored.Mods;
            }, [typeof(osu.Game.Screens.Select.SoloSongSelect)]), (0, 0, 0)),
        ];
        List<ScoreInfo> mine() => realm.Run(r => r.All<ScoreInfo>().AsEnumerable().Where(s => s.Ruleset.ShortName == "schair" && !s.DeletePending).Select(s => s.Detach()).ToList());
        void mode(osu.Game.Rulesets.Scoring.ScoringMode m) => game.Dependencies.Get<osu.Game.Configuration.OsuConfigManager>().SetValue(osu.Game.Configuration.OsuSetting.ScoreDisplayMode, m);
        void tell(string when) { foreach (var s in mine()) say($"{when}: total {s.TotalScore}, stable's {s.LegacyTotalScore}, standardised {s.TotalScoreWithoutMods}, combo {s.MaxCombo} of {s.MaximumStatistics.Where(x => x.Key is osu.Game.Rulesets.Scoring.HitResult.Great or osu.Game.Rulesets.Scoring.HitResult.LegacyComboIncrease).Sum(x => x.Value)}, miss {s.Statistics.GetValueOrDefault(osu.Game.Rulesets.Scoring.HitResult.Miss)} [{string.Join(",", s.Mods.Select(m => m.Acronym))}]"); }
        if (Environment.GetEnvironmentVariable("OHNO_CASES") == "auto") cases = [cases[1], .. cases.SkipWhile(c => !c.Name.StartsWith("Auto"))]; // the short run
        if (Environment.GetEnvironmentVariable("OHNO_CASES") == "wow") cases = [cases[1], .. cases.SkipWhile(c => !c.Name.StartsWith("Wow"))];
        since += elapsed;
        if (all<ScreenStack>(game).FirstOrDefault()?.CurrentScreen is osu.Game.Screens.Play.Player)
        {
            var found = all<osu.Game.Screens.Play.HUD.PerformancePointsCounter>(game).ToArray(); ppCounters = Math.Max(ppCounters, found.Length);
            foreach (var f in found) ppMost = Math.Max(ppMost, f.Current.Value);
        }
        if (since < 0) return null;
        if (at == 0 && !acted && !File.Exists(plain))
        {
            var file = OsrFile.Read(new MemoryStream(File.ReadAllBytes(replay))); file.Block = null; File.WriteAllBytes(plain, file.Write());
            var b = File.ReadAllBytes(replay); File.WriteAllBytes(broken, b[..(b.Length / 2)]);
            Directory.CreateDirectory(pictures); since = -4000; return null; // time for the old replays to be renewed
        }
        if (at == cases.Length)
        {
            foreach (string f in Directory.GetFiles(exports)) 
            {
                try { using var s = File.OpenRead(f); var o = OsrFile.Read(s); say($"exported {Path.GetFileName(f)}: score={o.Score} own data={o.Block != null}"); }
                catch (Exception e) { failed = true; say($"exported {Path.GetFileName(f)} can not be read: {e.Message}"); }
            }
            say(failed ? "FAILED" : "all good"); return !failed;
        }
        if (at == 0 && !acted)
        {
            // the data folder is kept between runs: see that old replays were renewed, then start without scores
            var kept = realm.Run(r => r.All<ScoreInfo>().AsEnumerable().Where(s => s.Ruleset.ShortName == "schair" && !s.DeletePending).SelectMany(s => s.Files.Where(f => f.Filename == "schair.replay").Select(f => f.File.Hash)).ToList());
            int old = kept.Count(h => OriginalMap.PathOf(h) is { } p && File.ReadAllBytes(p).AsSpan(0, 4).SequenceEqual("SCR1"u8));
            say($"scores kept from earlier runs: {kept.Count}, still in the first format: {old}"); failed |= old > 0;
            clear(scores);
            foreach (string f in Directory.Exists(exports) ? Directory.GetFiles(exports) : []) File.Delete(f);
        }
        var c = cases[at];
        if (!acted) { before = count(); acted = true; since = 0; c.Do(); return null; }
        if (since < 2500) return null;
        var now = count(); var more = (now.Item1 - before.Schair, now.Item2 - before.Osu, now.Item3 - before.Files); bool ok = more == c.More;
        if (c.Name.StartsWith("stars") && !starsGood) ok = false;
        if (c.Name.StartsWith("results") && all<ScreenStack>(game).First().CurrentScreen is not ResultsScreen) ok = false;
        bool auto = c.Name.StartsWith("Auto");
        if (auto && (all<ScreenStack>(game).First().CurrentScreen is not ResultsScreen shown || shown.Score?.Mods.Any(m => m is ModAutoplay) != true)) ok = false;
        bool wow = c.Name.StartsWith("Wow");
        if (wow && (all<ScreenStack>(game).First().CurrentScreen is not ResultsScreen end || end.Score?.Mods.Any(m => m is WowMod) != true)) ok = false;
        else if (c.Name.StartsWith("Wow watched")) { long again = ((ResultsScreen)all<ScreenStack>(game).First().CurrentScreen).Score!.TotalScore; say($"watched again: {again}"); failed |= again != wowScore; }
        if (!ok && since < (auto || wow ? 60000 : 15000)) return null; // lazer's own import can need some seconds
        if (c.Name.StartsWith("scroll")) { ok = ReplayBox.OnScreen; say($"the box is on the screen: {ok}"); }
        failed |= !ok; say($"{(ok ? "ok  " : "BAD ")} {c.Name}: new scores schair {more.Item1}, osu! {more.Item2}, exported files {more.Item3}"); at++; acted = false; since = 0; return null;
    }
}
