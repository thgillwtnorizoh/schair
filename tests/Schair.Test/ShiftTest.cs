using Ohno.Ruleset;
using osu.Framework;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Configuration;
using osu.Framework.Graphics;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Testing.Input;
using osu.Game;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Online;
using osu.Game.Online.API;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens;
using osu.Game.Screens.Play;
using osu.Game.Screens.Select;
using osuTK.Input;

// The whole of lazer, offline and with its own empty data folder: starts one map in song select by keys and clicks and tells what lazer plays.
internal static class ShiftTest
{
    public static int Run(string folder, FilesTest? files = null)
    {
        using var host = Host.GetSuitableDesktopHost("schair-shift-test", new HostOptions { PortableInstallation = true });
        using var outer = new Outer(folder, files);
        host.Run(outer);
        return outer.Good ? 0 : 1;
    }

    private static void say(string t) => Console.WriteLine("TEST " + t);

    private partial class Outer(string folder, FilesTest? files) : osu.Framework.Game
    {
        public bool Good;
        private ManualInputManager input = null!; private Lazer game = null!;
        private int at; private double since, played; private bool acted, failed; private Bindable<bool> active = null!;

        // name, what is pressed, ruleset, expected: watched ("ReplayPlayer") or played ("SoloPlayer"), its mods; null = no play may start; the mods toggled before
        // OHNO_RAM=<plays>,<seconds>: the same map played again and again, with lazer's memory after each play
        private readonly int[]? ram = Environment.GetEnvironmentVariable("OHNO_RAM")?.Split(',').Select(int.Parse).ToArray();
        private void memory(string when)
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess(); var i = GC.GetGCMemoryInfo();
            say($"{when}: program {p.PrivateMemorySize64 >> 20} MB, .NET committed {i.TotalCommittedBytes >> 20}, in use {GC.GetTotalMemory(false) >> 20}, after the last collection {i.HeapSizeBytes >> 20}, {System.Runtime.GCSettings.LatencyMode}");
        }
        private (string Name, Action<Outer> Do, bool Ohno, string? Player, string Mods, string Toggled)[] cases =
        [
            ("Enter", o => o.enter(), true, "SoloPlayer", "", ""),
            ("Shift+Enter", o => o.with(Key.ShiftLeft, o.enter), true, "ReplayPlayer", "WOW", ""),
            ("Enter again", o => o.enter(), true, "SoloPlayer", "", ""),
            ("Shift+click on the logo", o => o.with(Key.ShiftLeft, o.logo), true, "ReplayPlayer", "WOW", ""),
            ("Click on the logo", o => o.logo(), true, "SoloPlayer", "", ""),
            ("Shift+Enter, wow! already on", o => o.with(Key.ShiftLeft, o.enter), true, "ReplayPlayer", "WOW", "WOW"),
            ("osu! ruleset, Shift+Enter", o => o.with(Key.ShiftLeft, o.enter), false, null, "", ""),
            ("osu! ruleset, Ctrl+Enter", o => o.with(Key.ControlLeft, o.enter), false, "ReplayPlayer", "AT", ""),
            ("Ctrl+Enter", o => o.with(Key.ControlLeft, o.enter), true, "ReplayPlayer", "AT", ""),
            ("Shift+Enter with Hidden, Double Time", o => o.with(Key.ShiftLeft, o.enter), true, "ReplayPlayer", "DT,HD,WOW", "HD,DT"),
            ("Shift+Enter with Hard Rock, Flashlight, Auto", o => o.with(Key.ShiftLeft, o.enter), true, "ReplayPlayer", "HR,WOW", "HR,FL,AT"),
            ("Enter with Hidden, Double Time", o => o.enter(), true, "SoloPlayer", "DT,HD", "HD,DT"),
        ];

        private void enter() { input.PressKey(Key.Enter); input.ReleaseKey(Key.Enter); }
        private void with(Key k, Action a) { input.PressKey(k); a(); Scheduler.AddDelayed(() => input.ReleaseKey(k), 300); }
        private void logo() { input.MoveMouseTo(find<osu.Game.Screens.Menu.OsuLogo>(game)!); input.Click(MouseButton.Left); }
        private static T? find<T>(Drawable d) where T : Drawable => osu.Framework.Testing.TestingExtensions.ChildrenOfType<T>(d).FirstOrDefault();

        protected override IDictionary<FrameworkSetting, object> GetFrameworkConfigDefaults() => new Dictionary<FrameworkSetting, object>
        {
            [FrameworkSetting.WindowMode] = WindowMode.Windowed, [FrameworkSetting.WindowedSize] = new System.Drawing.Size(1280, 720), [FrameworkSetting.VolumeUniversal] = 0.0,
        };

        protected override void LoadComplete()
        {
            base.LoadComplete();
            if (ram != null) cases = Enumerable.Range(1, ram[0]).Select(n => ($"play {n}", (Action<Outer>)(o => o.enter()), Environment.GetEnvironmentVariable("OHNO_RAM_OSU") == null, (string?)"SoloPlayer", "NF", "NF")).ToArray(); // OHNO_RAM_OSU=1: with lazer's own osu! ruleset, to compare
            active = (Bindable<bool>)Host.IsActive;
            if (Environment.GetEnvironmentVariable("OHNO_RAM_OSU") != null) typeof(Ohno.Ruleset.OhnoRuleset).Assembly.GetType("Ohno.Ruleset.Housekeeper")!.GetField("Off")!.SetValue(null, true); // osu! without schair's help
            // OHNO_NOISE=<MB each second>: leavings made all the time, as a big library, chat or a fast screen make them
            if (int.TryParse(Environment.GetEnvironmentVariable("OHNO_NOISE"), out int noise)) new System.Threading.Thread(() => { while (true) { for (int i = 0; i < noise; i++) GC.KeepAlive(new byte[32 << 10]); System.Threading.Thread.Sleep(31); } }) { IsBackground = true }.Start();
            Environment.SetEnvironmentVariable("OSU_DISABLE_ERROR_REPORTING", "1");
            game = new Lazer(folder); game.SetupLogging(Host.Storage, Host.CacheStorage); game.SetHost(Host);
            Add(input = new ManualInputManager { RelativeSizeAxes = Axes.Both, UseParentInput = false, Child = game });
        }

        protected override void Update()
        {
            base.Update();
            // lazer starts a play only in an active window, and Windows may open this one behind another: say it is active instead of taking the focus
            if (!Host.IsActive.Value) active.Value = true;
            if (files != null)
            {
                if (game.Ready && game.ScreenStack?.CurrentScreen != null && files.Step(game, input, Host, game.Dependencies.Get<RealmAccess>(), game.Dependencies.Get<osu.Game.Scoring.ScoreManager>(), Time.Elapsed) is { } good) { Good = good; files = null; at = cases.Length + 1; Exit(); }
                return;
            }
            since += Time.Elapsed;
            if (since > (ram == null ? 25000 : 150000)) { say($"STUCK at {(at < cases.Length ? cases[at].Name : "end")}, screen {game.ScreenStack?.CurrentScreen}, window active {Host.IsActive.Value}"); Exit(); since = double.MinValue; return; }
            if (!game.Ready || game.ScreenStack == null) return;
            if (ram != null && at == cases.Length)
            {
                if (game.ScreenStack.CurrentScreen is not SoloSongSelect || since < 9000) return;
                memory("back in song select");
                var w = System.Diagnostics.Stopwatch.StartNew(); GC.Collect(2, GCCollectionMode.Aggressive, true, true); memory($"after a clean-up of {w.ElapsedMilliseconds} ms"); if (Environment.GetEnvironmentVariable("OHNO_HOLD") is { } hold) { say($"holding, process {Environment.ProcessId}"); Thread.Sleep(int.Parse(hold) * 1000); }
            }
            if (at == cases.Length) { Good = !failed; say(Good ? "all good" : "FAILED"); at++; Exit(); return; }
            if (at > cases.Length) return;
            var c = cases[at]; var screen = game.ScreenStack.CurrentScreen;
            if (!acted)
            {
                if (screen is not SoloSongSelect select || !select.IsLoaded) { if (screen is OsuScreen s && s is PlayerLoader or Player) s.Exit(); return; }
                game.Choose(c.Ohno, c.Toggled);
                if (since < (ram == null ? 2500 : 13000)) return;
                if (ram != null) memory("song select");
                acted = true; since = 0; c.Do(this); return;
            }
            if (screen is Player p && p.IsLoaded)
            {
                if (ram != null) { if (played == 0) { played = Time.Current; System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.LowLatency; } if (Time.Current - played < ram[1] * 1000) return; played = 0; memory("in the play"); System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; }
                var mods = string.Join(",", p.Mods.Value.Select(m => m.Acronym).Order());
                bool ok = p.GetType().Name == c.Player && (ram != null || mods == c.Mods);
                next(c.Name, ok, $"{p.GetType().Name}, mods [{mods}]"); p.Exit();
            }
            else if (c.Player == null && since > 4000) next(c.Name, screen is SoloSongSelect, $"no play, screen {screen?.GetType().Name}");
        }

        private void next(string name, bool ok, string text) { say($"{(ok ? "ok  " : "BAD ")} {name}: {text}"); failed |= !ok; at++; acted = false; since = 0; }
    }

    private partial class Lazer(string folder) : OsuGame
    {
        public bool Ready;
        public override Version AssemblyVersion => new(0, 0); // not a released build: no error reports
        public override EndpointConfiguration CreateEndpoints() => new() { APIUrl = "http://127.0.0.1:9", WebsiteUrl = "http://127.0.0.1:9", SpectatorUrl = "http://127.0.0.1:9", MultiplayerUrl = "http://127.0.0.1:9", MetadataUrl = "http://127.0.0.1:9" };
        protected override Loader CreateLoader() => new Quiet();
        private partial class Quiet : Loader { public override void OnEntering(ScreenTransitionEvent e) { } } // no menu: it asks the internet for news

        protected override Storage CreateStorage(GameHost host, Storage defaultStorage)
        {
            var storage = base.CreateStorage(host, defaultStorage);
            File.WriteAllBytes(storage.GetFullPath("online.db"), []);
            return storage;
        }

        protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
        {
            API = new DummyAPIAccess();
            return base.CreateChildDependencies(parent);
        }

        protected override void LoadComplete()
        {
            LocalConfig.SetValue(OsuSetting.ShowFirstRunSetup, false);
            base.LoadComplete();
            string copy = Directory.CreateTempSubdirectory("schair-shift-test").FullName;
            foreach (string f in Directory.GetFiles(folder)) File.Copy(f, Path.Combine(copy, Path.GetFileName(f)));
            Task.Run(async () =>
            {
                var set = await BeatmapManager.Import(new ImportTask(copy));
                var working = BeatmapManager.GetWorkingBeatmap(set!.PerformRead(s => s.Beatmaps.First().Detach()));
                Schedule(() => open(working));
            }).ContinueWith(t => { if (t.Exception != null) say(t.Exception.ToString()); });
        }

        private void open(osu.Game.Beatmaps.WorkingBeatmap map)
        {
            if (ScreenStack?.CurrentScreen is not Quiet { IsLoaded: true } first || Toolbar?.IsLoaded != true) { Scheduler.AddDelayed(() => open(map), 100); return; }
            Beatmap.Value = map; Ruleset.Value = RulesetStore.GetRuleset("schair")!;
            first.Push(new SoloSongSelect()); Ready = true;
        }

        private bool? last; private string lastToggled = "";
        public void Choose(bool ohno, string toggled)
        {
            if (last == ohno && lastToggled == toggled) return;
            last = ohno; lastToggled = toggled;
            Ruleset.Value = RulesetStore.GetRuleset(ohno ? "schair" : "osu")!;
            SelectedMods.Value = ohno ? Asked.Mods(toggled) : [];
        }
    }
}

internal static class Asked
{
    // "HD,DT" -> the ruleset's mods with those short names
    public static Mod[] Mods(string? names)
    {
        var all = new OhnoRuleset().CreateAllMods().ToArray();
        return (names ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => all.First(m => m.Acronym == n)).ToArray();
    }
}
