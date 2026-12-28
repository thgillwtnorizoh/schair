using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.Textures;
using osu.Framework.Input;
using osu.Framework.Input.Bindings;
using osu.Framework.IO.Stores;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Input.Handlers;
using osu.Game.Overlays.Settings;
using osu.Game.Replays;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Configuration;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Difficulty.Preprocessing;
using osu.Game.Rulesets.Difficulty.Skills;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Beatmaps.Legacy;
using osuTK;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// Plays the original map file with schair's own rules and drawing: stable's judgement, score and health. With "wow!" every note hits itself.
public partial class OhnoRuleset : osu.Game.Rulesets.Ruleset
{
    public const string Id = "schair"; // the official name; lazer files scores and settings under it
    static OhnoRuleset() => Ohno.CircleGame.Gameplay.ModRules.AssistFactor = 1; // Relax and Autopilot count in full here
    public override string Description => Id;
    public override string ShortName => Id;
    public override string RulesetAPIVersionSupported => CURRENT_RULESET_API_VERSION;

    public override IEnumerable<Mod> GetModsFor(ModType type) => StableMods.List(type);
    public override LegacyMods ConvertToLegacyMods(Mod[] mods) => (LegacyMods)(int)StableMods.Of(mods);
    public override ScoreMultiplierCalculator CreateScoreMultiplierCalculator(ScoreMultiplierContext context) => new StableFactors(context);
    public override DrawableRuleset CreateDrawableRulesetWith(IBeatmap beatmap, IReadOnlyList<Mod>? mods = null)
    {
        (beatmap as OhnoBeatmap)?.ReadOriginal(StableMods.Of(mods), StableMods.MirrorOf(mods), StableMods.ChangeOf(mods));
        return new DrawableOhnoRuleset(this, beatmap, mods);
    }
    // lazer makes one ruleset for each play and asks it here for every skin that the play screen uses.
    public PlayScreenLook Look { get; } = new();
    public override osu.Game.Skinning.ISkinTransformer? CreateSkinTransformer(osu.Game.Skinning.ISkin skin, IBeatmap beatmap) => new PlayScreenSkin(skin, Look);
    public override IRulesetConfigManager CreateConfig(SettingsStore? settings) => new OhnoConfig(settings, RulesetInfo);
    public override RulesetSettingsSubsection CreateSettings() => new OhnoSettings(this);
    public override IBeatmapConverter CreateBeatmapConverter(IBeatmap beatmap) => new OhnoConverter(beatmap, this);
    public override DifficultyCalculator CreateDifficultyCalculator(IWorkingBeatmap beatmap) => new Stars(RulesetInfo, beatmap);
    public override PerformanceCalculator CreatePerformanceCalculator() => new Performance(this);
    public override IEnumerable<KeyBinding> GetDefaultKeyBindings(int variant = 0) => 
        [new(InputKey.Z, OhnoAction.Left), new(InputKey.X, OhnoAction.Right), new(InputKey.MouseLeft, OhnoAction.LeftMouse), new(InputKey.MouseRight, OhnoAction.RightMouse),
         new(InputKey.C, OhnoAction.Smoke)];
    public override ScoreProcessor CreateScoreProcessor() => new OhnoScoreProcessor(this);
    public override HealthProcessor CreateHealthProcessor(double drainStartTime) => new OhnoHealthProcessor();
    public override IEnumerable<HitResult> GetValidHitResults() => [HitResult.Great, HitResult.Ok, HitResult.Meh, HitResult.Miss];
    public override LocalisableString GetDisplayNameForHitResult(HitResult result) => result switch
    {
        HitResult.Great => "300", HitResult.Ok => "100", HitResult.Meh => "50", _ => base.GetDisplayNameForHitResult(result),
    };
    public override Drawable CreateIcon() => new Icon();

    private partial class Icon : CompositeDrawable
    {
        [Resolved(CanBeNull = true)] private osu.Game.OsuGame? game { get; set; }
        [Resolved(CanBeNull = true)] private osu.Game.Input.Bindings.GlobalActionContainer? actions { get; set; }
        [Resolved(CanBeNull = true)] private osu.Framework.Bindables.IBindable<RulesetInfo>? chosen { get; set; }
        [Resolved(CanBeNull = true)] private osu.Game.Scoring.ScoreManager? scores { get; set; }
        [Resolved(CanBeNull = true)] private osu.Game.Database.RealmAccess? realm { get; set; }
        [Resolved(CanBeNull = true)] private osu.Game.Overlays.INotificationOverlay? notices { get; set; }

        // The hand-drawn icon (assets/RulesetSchair256.png), one texture for all the places that show the icon.
        private static (GameHost Host, Texture? Picture) drawn;
        private static readonly object one = new();

        private static Texture? picture(GameHost host)
        {
            lock (one)
            {
                if (drawn.Host != host)
                    drawn = (host, new TextureStore(host.Renderer, host.CreateTextureLoaderStore(new NamespacedResourceStore<byte[]>(new OhnoRuleset().CreateResourceStore(), "Textures"))).Get("Icon"));
                return drawn.Picture;
            }
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            WowShortcut.Install(game, actions, chosen);
            ReplayFiles.Install(game, scores, realm, notices);
            Housekeeper.Install();
        }

        [BackgroundDependencyLoader(true)]
        private void load(Storage? storage, GameHost host)
        {
            if (storage != null) OriginalMap.UseStorage(storage);
            AutoSizeAxes = Axes.Both;
            InternalChild = new Sprite { Size = new Vector2(20), Texture = picture(host) };
        }
    }
}

// The numbers are stored in lazer's key bindings: only add at the end.
public enum OhnoAction
{
    [System.ComponentModel.Description("Left button (K1)")] Left,
    [System.ComponentModel.Description("Right button (K2)")] Right,
    [System.ComponentModel.Description("Left button (M1)")] LeftMouse,
    [System.ComponentModel.Description("Right button (M2)")] RightMouse,
    [System.ComponentModel.Description("Smoke")] Smoke,
}

public class OhnoHitObject : HitObject, IHasDuration
{
    public double EndTime { get => StartTime + Duration; set => Duration = value - StartTime; }
    public double Duration { get; set; }
    public int Index; // its number in schair's rules
    public override Judgement CreateJudgement() => new Best300();
    private class Best300 : Judgement { public override HitResult MaxResult => HitResult.Great; }
    protected override HitWindows CreateHitWindows() => HitWindows.Empty;
}

public class OhnoBeatmap : Beatmap<OhnoHitObject>
{
    public CoreMap? Original { get; private set; } // null: not a play yet, or the file could not be read and only lazer's version is there
    // For song select's bars: lazer's own notes, and the mods that change the speed. The circle size and approach rate are this map's, which the mods have changed.
    public IBeatmap? Shown { get; set; }
    public List<IApplicableToRate> Rates { get; } = [];
    public MapInfo Info => MapInfo.Of(Shown ?? this, Difficulty.CircleSize, Difficulty.ApproachRate, Rates, NotesElsewhere);
    public bool NotesElsewhere { get; private set; } // a mod puts them where the file does not say
    public static void Tell(IBeatmap beatmap, IApplicableToRate mod) => (beatmap as OhnoBeatmap)?.Rates.Add(mod);
    public static void TellMoved(IBeatmap beatmap) { if (beatmap is OhnoBeatmap ours) ours.NotesElsewhere = true; }
    public override IEnumerable<BeatmapStatistic> GetStatistics() => Info.Bars();

    // For a play: the original file with the play's mods. Its notes replace lazer's, so lazer counts all of them.
    public void ReadOriginal(Ohno.CircleGame.Gameplay.GameMods mods, MirrorType? mirror, Ohno.CircleGame.Gameplay.MapChange? change)
    {
        if (OriginalMap.Find(BeatmapInfo, mods, mirror, change) is not { } map) return;
        Original = map;
        if (map.HealthSource == null) return;
        // In the order of the rules: notes of the same moment as they stand in the file.
        HitObjects = Ohno.CircleGame.Gameplay.MapObject.Build(map).Select(o =>
        {
            double start = o.Circle?.StartTime ?? o.Slider?.Head.StartTime ?? o.Spinner!.StartTime;
            var note = new OhnoHitObject { Index = o.Index, StartTime = start, EndTime = Math.Max(start, o.Slider?.EndTime ?? o.Spinner?.EndTime ?? start) };
            note.ApplyDefaults(ControlPointInfo, Difficulty);
            return note;
        }).ToList();
    }
}

public class OhnoConverter(IBeatmap beatmap, osu.Game.Rulesets.Ruleset ruleset) : BeatmapConverter<OhnoHitObject>(beatmap, ruleset)
{
    public override bool CanConvert() => true;
    protected override Beatmap<OhnoHitObject> CreateBeatmap() => new OhnoBeatmap();

    // Song select converts every map it shows, again for each mod: the original file, which can take gigabytes, is only read
    // when a play starts. Until then lazer's own notes stand in; a play is refused without any, so there is always one.
    protected override Beatmap<OhnoHitObject> ConvertBeatmap(IBeatmap original, CancellationToken token)
    {
        var converted = base.ConvertBeatmap(original, token);
        if (converted is OhnoBeatmap ours) ours.Shown = original;
        if (converted.HitObjects.Count == 0) converted.HitObjects.Add(new OhnoHitObject());
        return converted;
    }

    protected override IEnumerable<OhnoHitObject> ConvertHitObject(HitObject original, IBeatmap beatmap, CancellationToken token) =>
        [new OhnoHitObject { StartTime = original.StartTime, EndTime = original.GetEndTime() }];
}

public partial class DrawableOhnoRuleset(OhnoRuleset ruleset, IBeatmap beatmap, IReadOnlyList<Mod>? mods) : DrawableRuleset<OhnoHitObject>(ruleset, beatmap, mods)
{
    private readonly bool wow = mods?.Any(m => m is WowMod) == true;

    // lazer moves a play on in steps of 1/60 s, and when the song is more than 500 ms ahead it takes that for a sound error and
    // never moves again: one long stall and the whole play is frozen. Without the steps the play goes on where the song
    // is, as stable does. lazer switches them off itself for its own jumps, but the switch is not public.
    [BackgroundDependencyLoader]
    private void load()
    {
        if (typeof(DrawableRuleset).GetProperty("FrameStablePlayback", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) is { } steps) steps.SetValue(this, false);
        else osu.Framework.Logging.Logger.Log("schair: this lazer has no FrameStablePlayback, a long stall can freeze a play");
    }

    // lazer's hit error meters take their windows from the first note that has any (HitErrors.cs).
    public override IEnumerable<HitObject> Objects => timed == null ? base.Objects : base.Objects.Prepend(timed);
    private readonly TimedNote? timed = beatmap is OhnoBeatmap { Original: { } map } && beatmap.HitObjects.Count > 0 ? new TimedNote(new StableWindows(map), beatmap.HitObjects[0].StartTime) : null;

    protected override Playfield CreatePlayfield()
    {
        return new OhnoPlayfield((Beatmap as OhnoBeatmap)?.Original, Beatmap.BeatmapInfo, Mods, () => (Audio as osu.Framework.Audio.IAggregateAudioAdjustment)?.AggregateVolume.Value ?? 1) { Timing = Beatmap.ControlPointInfo, Look = ruleset.Look };
    }
    public override DrawableHitObject<OhnoHitObject> CreateDrawableRepresentation(OhnoHitObject h) => new SilentHit(h, wow, () => (Playfield as OhnoPlayfield)?.View);
    [Resolved(CanBeNull = true)] private osu.Game.Database.RealmAccess? realm { get; set; }
    [Resolved(CanBeNull = true)] private osu.Game.Scoring.ScoreManager? scores { get; set; }

    [Resolved(CanBeNull = true)] private osu.Framework.Platform.Storage? storage { get; set; }
    // Asked for in the player's own play only, never while watching. "wow!" plays by itself, so there is nothing to keep.
    protected override ReplayRecorder? CreateReplayRecorder(osu.Game.Scoring.Score score)
    {
        if (wow || realm == null || scores == null || storage == null || ((OhnoPlayfield)Playfield).View?.Play is not { } play) return null;
        SavedReplay.Await(score.ScoreInfo, play.Steps, play.Tally, realm, scores, storage);
        return new SilentRecorder();
    }

    protected override ReplayInputHandler CreateReplayInputHandler(Replay replay)
    {
        if (replay.Frames.Count == 0 && ReplayScore?.ScoreInfo is { } info && SavedReplay.Of(info) is { } saved) replay.Frames.AddRange(saved);
        ((OhnoPlayfield)Playfield).Replay = replay;
        // lazer never stores what Auto played, so its last play is remembered here for the export.
        if (Mods.Any(m => m is ModAutoplay) && ((OhnoPlayfield)Playfield).View?.Play is { } play)
        {
            var map = Beatmap.BeatmapInfo; var rules = Ruleset.RulesetInfo; var mods = Mods.Where(m => m is not ModAutoplay).ToArray();
            play.Ended = () => { var steps = play.Steps.ToArray(); ReplayFiles.Remember("Auto", map, rules, mods, () => steps, play.Tally.Copy()); };
        }
        if (wow && ((OhnoPlayfield)Playfield).View is { } view)
        {
            var map = Beatmap.BeatmapInfo; var rules = Ruleset.RulesetInfo; var mods = Mods.ToArray();
            view.WowEnded = l => ReplayFiles.Remember("wow!", map, rules, mods, () => StableMods.WowSteps(map, mods),
                new Tally { N300 = l.N300, Gekis = 0, Score = l.Score, Combo = l.MaximumCombo, Perfect = true, MostCombo = l.MaximumCombo, Standard = ScoreModes.Standard(l, l.MaximumCombo, l.TotalWholeResults) });
        }
        return new SilentReplay(replay);
    }
    protected override PassThroughInputManager CreateInputManager() => new Input(Ruleset.RulesetInfo);

    private partial class Input(RulesetInfo ruleset) : RulesetInputManager<OhnoAction>(ruleset, 0, SimultaneousBindingMode.Unique), ICanAttachHUDPieces
    {
        // The key overlay follows what the rules were given, so it also moves while a replay is watched. As in stable, a mouse
        // button pressed together with its key does not count.
        private partial class Key(string name, int mask, int value) : osu.Game.Screens.Play.HUD.InputTrigger(name)
        {
            public bool Follow(int keys)
            {
                bool on = (keys & mask) == value;
                if (on == IsActive) return false;
                if (on) Activate(); else Deactivate();
                return on;
            }
            public void Reset() { if (IsActive) Deactivate(); for (int n = ActivationCount.Value; n > 0; n--) Deactivate(false); }
        }

        private readonly Key[] keys = [new("K1", 4, 4), new("K2", 8, 8), new("M1", 5, 1), new("M2", 10, 2)];
        private osu.Game.Screens.Play.HUD.ClicksPerSecond.ClicksPerSecondController? clicks;

        void ICanAttachHUDPieces.Attach(osu.Game.Screens.Play.HUD.InputCountController to) { KeyBindingContainer.AddRange(keys); to.AddRange(keys); }
        void ICanAttachHUDPieces.Attach(osu.Game.Screens.Play.HUD.ClicksPerSecond.ClicksPerSecondController to) => clicks = to;

        public void Show(int held, bool now) { foreach (var k in keys) if (k.Follow(held) && now) clicks?.AddInputTimestamp(); }
        public void Restart() { foreach (var k in keys) k.Reset(); }
    }

    protected override void LoadComplete()
    {
        base.LoadComplete();
        if (((OhnoPlayfield)Playfield).View is { } view && KeyBindingInputManager is Input input) { view.KeysHeld = input.Show; view.ReplayRestarted = input.Restart; }
    }

    private partial class SilentHit(OhnoHitObject h, bool wow, Func<SceneView?> view) : DrawableHitObject<OhnoHitObject>(h)
    {
        protected override void CheckForResult(bool userTriggered, double timeOffset)
        {
            var seen = view();
            if (seen?.Play is { Session: not null } live) { if (live.ResultOf(HitObject.Index, Time.Current) is { } result) ApplyResult(result); return; }
            if (timeOffset < 0 || seen != null && !seen.Reached(Time.Current - timeOffset)) return; // the scene is still being made
            ApplyResult(wow ? HitResult.Great : HitResult.Miss); // a miss: nothing to play by
        }
    }
}

public partial class OhnoPlayfield(CoreMap? map, BeatmapInfo info, IReadOnlyList<Mod> mods, Func<double> loudness) : Playfield
{
    public SceneView? View { get; private set; }
    public osu.Game.Beatmaps.ControlPoints.ControlPointInfo? Timing;
    public PlayScreenLook? Look;
    public Replay? Replay; // watched instead of playing

    // lazer shows its menu cursor when a ruleset has none; ours is drawn by the scene.
    protected override GameplayCursorContainer? CreateCursor() => mods.Any(m => m is WowMod) || map == null ? null : new NoCursor();
    private partial class NoCursor : GameplayCursorContainer { protected override Drawable CreateCursor() => Empty(); }

    [BackgroundDependencyLoader]
    private void load()
    {
        // The scene first: its rules decide what the notes report in the same frame.
        if (map != null) AddInternal(View = new SceneView(map, info, mods, loudness, () => Replay) { RelativeSizeAxes = Axes.Both, Timing = Timing, Around = Look });
        AddInternal(HitObjectContainer);
        AddInternal(border = new PlayfieldBorder { RelativeSizeAxes = Axes.None, Depth = 1 }); // behind the notes
        settings?.BindWith(OhnoSetting.PlayfieldBorder, border.PlayfieldBorderStyle);
    }

    [Resolved(CanBeNull = true)] private OhnoConfig? settings { get; set; }
    [Resolved] private osu.Framework.Platform.GameHost host { get; set; } = null!;
    private PlayfieldBorder border = null!;

    // The scene places the field in window pixels, so the border is brought there too.
    protected override void Update()
    {
        base.Update();
        if (border.PlayfieldBorderStyle.Value == PlayfieldBorderStyle.None || host.Window == null) return;
        var mapping = new Ohno.CircleGame.Rendering.WindowMapping(host.Window.ClientSize.Width, host.Window.ClientSize.Height);
        System.Numerics.Vector2 low = mapping.ToWindow(System.Numerics.Vector2.Zero), high = mapping.ToWindow(new(512, 384));
        border.Position = ToLocalSpace(new osuTK.Vector2(low.X, low.Y));
        border.Size = ToLocalSpace(new osuTK.Vector2(high.X, high.Y)) - border.Position;
    }
}
