using Ohno.CircleGame.Gameplay;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Legacy;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Overlays.Settings;
using osu.Game.Replays;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;

namespace Ohno.Ruleset;

// The original's mods. lazer's side only shows them, changes the song speed and says which ones exclude each other; what they do
// to the play is in schair's own rules, which read them from the map (GameMods).
public static class StableMods
{
    public static GameMods Of(IEnumerable<Mod>? mods)
    {
        var all = GameMods.None;
        foreach (var mod in mods ?? [])
            all |= mod switch
            {
                OhnoNoFail => GameMods.NoFail, OhnoEasy => GameMods.Easy, OhnoHalfTime or OhnoDaycore => GameMods.HalfTime,
                OhnoHardRock => GameMods.HardRock, OhnoSuddenDeath => GameMods.SuddenDeath, OhnoPerfect => GameMods.Perfect | GameMods.SuddenDeath,
                OhnoDoubleTime => GameMods.DoubleTime, OhnoNightcore => GameMods.Nightcore | GameMods.DoubleTime,
                OhnoHidden => GameMods.Hidden, OhnoFlashlight => GameMods.Flashlight,
                OhnoRelax => GameMods.Relax, OhnoAutopilot => GameMods.Autopilot, OhnoSpunOut => GameMods.SpunOut, OhnoScoreV2 => GameMods.ScoreV2,
                OhnoCinema => GameMods.Cinema | GameMods.Autoplay, OhnoAuto => GameMods.Autoplay,
                _ => GameMods.None,
            };
        return all;
    }

    // Everything the mods' settings change in the rules; null when all is as in the original.
    public static MapChange? ChangeOf(IEnumerable<Mod>? mods)
    {
        var plain = new MapChange(); var c = plain;
        foreach (var mod in mods ?? [])
            c = mod switch
            {
                OhnoDifficultyAdjust d => c with { Hp = d.DrainRate.Value, Cs = d.CircleSize.Value, Od = d.OverallDifficulty.Value, Ar = d.ApproachRate.Value },
                SpeedMod { SpeedChange.IsDefault: false } s => c with { Speed = s.SpeedChange.Value },
                OhnoEasy { Retries.IsDefault: false } e => c with { Lives = e.Retries.Value },
                    OhnoSuddenDeath { FailOnSliderTail.Value: true } => c with { FailOnTail = true },
            OhLazer l => c with { HeadCounts = l.HeadAccuracy.Value, LazerOrder = l.LazerOrder.Value, TailSound = l.TailSound.Value, LateFade = l.LateFade.Value, LazerHealth = l.LazerHealth.Value },
            OhnoStrictTracking => c with { Strict = true },
            OhnoDepth d => c with { Depth = d.MaxDepth.Value },
            OhnoMagnetised g => c with { Magnet = g.Strength.Value },
            OhnoRepel r => c with { Repel = r.Strength.Value },
            OhnoRandom r => c with { RandomSeed = r.Seed.Value ??= RNG.Next(), Sharpness = r.AngleSharpness.Value },
            OhnoTargetPractice t => c with { TargetSeed = t.Seed.Value ??= RNG.Next() },
                _ => c,
            };
        return c == plain ? null : c;
    }

    public static MirrorType? MirrorOf(IEnumerable<Mod>? mods) => mods?.OfType<OhnoMirror>().FirstOrDefault()?.Axes.Value;

    // Auto stands before Cinema: lazer takes the first of its kind for Ctrl + play.
    public static IEnumerable<Mod> List(ModType type) => type switch
    {
        ModType.DifficultyReduction => [new OhnoEasy(), new OhnoNoFail(), new MultiMod(new OhnoHalfTime(), new OhnoDaycore())],
        ModType.DifficultyIncrease =>
        [
            new OhnoHardRock(), new MultiMod(new OhnoSuddenDeath(), new OhnoPerfect()), new MultiMod(new OhnoDoubleTime(), new OhnoNightcore()),
            new OhnoHidden(), new OhnoFlashlight(), new OhnoBlinds(), new OhnoTraceable(), new OhnoStrictTracking(), new ModAccuracyChallenge(),
        ],
        ModType.Conversion => [new OhnoScoreV2(), new OhLazer(), new OhnoTargetPractice(), new OhnoRandom(), new OhnoMirror(), new OhnoDifficultyAdjust(), new MultiMod(new OhnoAlternate(), new OhnoSingleTap())],
        ModType.Automation => [new MultiMod(new OhnoAuto(), new OhnoCinema()), new WowMod(), new OhnoRelax(), new OhnoAutopilot(), new OhnoSpunOut()],
        ModType.Fun => [new OhnoTransform(), new MultiMod(new OhnoWindUp(), new OhnoWindDown()), new OhnoAdaptiveSpeed(), new OhnoWiggle(), new MultiMod(new OhnoGrow(), new OhnoDeflate()), new OhnoMuted(), new OhnoNoScope(),
            new OhnoSpinIn(), new OhnoApproachDifferent(), new OhnoFreezeFrame(), new OhnoSynesthesia(), new OhnoBloom(), new OhnoBarrelRoll(), new OhnoBubbles(), new OhnoDepth(), new MultiMod(new OhnoMagnetised(), new OhnoRepel())],
        ModType.System => [new OhnoTouchDevice()],
        _ => [],
    };

    // The replay of the original's Auto, or of a cursor dance.
    public static ModReplayData Watch(IBeatmap beatmap, IReadOnlyList<Mod> mods, DanceOptions? dance)
    {
        var replay = new Replay();
        if (OriginalMap.Find(beatmap.BeatmapInfo, Of(mods), MirrorOf(mods), ChangeOf(mods)) is { } map && beatmap.HitObjects.Count > 0)
            foreach (var f in AutoPlay.Frames(new PlaySession(map), dance)) replay.Frames.Add(new OhnoReplayFrame(f.Time, f.Cursor, f.Keys) { Drawn = f.Drawn, DrawnOnly = f.DrawnOnly });
        return new ModReplayData(replay, new ModCreatedUser { Username = "Auto" });
    }

    // The frames for the file of a "wow!" play, which has no cursor of its own: one cursor in many places at the same moment.
    public static Step[] WowSteps(BeatmapInfo info, IReadOnlyList<Mod> mods)
    {
        if (OriginalMap.Find(info, Of(mods), MirrorOf(mods), ChangeOf(mods)) is not { } map) throw new InvalidDataException("the map can not be read");
        var into = new List<Step>(); int last = int.MinValue;
        foreach (var f in ManyPlaces.Frames(new PlaySession(map)))
        {
            int time = Math.Max(last, (int)f.Time);
            into.Add(new Step(time, f.Cursor, f.Keys, true, last == int.MinValue ? 0 : Math.Min((double)time - last, 1e6))); last = time;
        }
        return into.ToArray();
    }

    public static Type[] And(this Type[] types, params Type[] more) => [.. types, .. more];
}

public enum MirrorType { Horizontal, Vertical, Both }

// Two mods of lazer that the original does not have. The map is turned while it is read, so everything follows it.
public class OhnoMirror : ModMirror
{
    public override LocalisableString Description => "Turns the map around.";
    public override Type[] IncompatibleMods => [typeof(ModHardRock)];
    public override bool HasImplementation => true; // without this lazer hides the mod
    [SettingSource("Flipped axes")] public Bindable<MirrorType> Axes { get; } = new(MirrorType.Horizontal);
}

public class OhnoTransform : Mod
{
    public override string Name => "Transform";
    public override string Acronym => "TR";
    public override IconUsage? Icon => OsuIcon.ModTransform;
    public override LocalisableString Description => "Notes come flying in. Where you hit them stays the same.";
    public override ModType Type => ModType.Fun;
    public override double ScoreMultiplier => 1;
    public override bool HasImplementation => true;
}

public class OhnoNoFail : ModNoFail
{
    public override double ScoreMultiplier => 0.5;
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(ModRelax), typeof(OhnoAutopilot));
}

public class OhnoEasy : ModEasy
{
    public override LocalisableString Description => "Bigger notes, more time, and two more chances.";
    public override double ScoreMultiplier => 0.5;
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(ModAccuracyChallenge));

    [SettingSource("Extra Lives", "Number of extra lives")]
    public Bindable<int> Retries { get; } = new BindableInt(2) { MinValue = 0, MaxValue = 10 };

    public override IEnumerable<(LocalisableString setting, LocalisableString value)> SettingDescription
    {
        get { if (!Retries.IsDefault) yield return ("Extra lives", Retries.Value == 1 ? "1 life" : $"{Retries.Value} lives"); }
    }
}

public class OhnoHardRock : ModHardRock
{
    public override double ScoreMultiplier => 1.06;
    public override void ApplyToDifficulty(BeatmapDifficulty difficulty) // for what song select shows; lazer's base leaves these two to the ruleset
    {
        base.ApplyToDifficulty(difficulty);
        difficulty.CircleSize = Math.Min(10, difficulty.CircleSize * 1.3f); difficulty.ApproachRate = Math.Min(10, difficulty.ApproachRate * 1.4f);
    }
}

public class OhnoSuddenDeath : ModSuddenDeath
{
    public override double ScoreMultiplier => 1;
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(OhnoPerfect), typeof(ModNoFail), typeof(ModRelax), typeof(OhnoAutopilot), typeof(ModAutoplay));
    [SettingSource("Also fail when missing a slider tail")] public BindableBool FailOnSliderTail { get; } = new();
    protected override bool FailCondition(HealthProcessor health, JudgementResult result) => false; // schair's rules end the play, a lost slider tick counts there too
}

public class OhnoPerfect : ModPerfect
{
    public override double ScoreMultiplier => 1;
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(OhnoSuddenDeath), typeof(ModNoFail), typeof(ModRelax), typeof(OhnoAutopilot), typeof(ModAutoplay));
    protected override bool FailCondition(HealthProcessor health, JudgementResult result) => false;
}

// The original has fixed speeds, which are the defaults here; lazer lets them be set. With "pitched" the default speed also moves the
// pitch, as the original's Nightcore does, and only the difference to it is stretched.
public abstract class SpeedMod(double speed, bool pitched) : ModRateAdjust, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.Tell(beatmap, this);
    public override void ApplyToTrack(IAdjustableAudioComponent track)
    {
        if (!pitched) { track.AddAdjustment(AdjustableProperty.Tempo, SpeedChange); return; }
        track.AddAdjustment(AdjustableProperty.Frequency, new BindableDouble(speed));
        var rest = new BindableDouble(1); track.AddAdjustment(AdjustableProperty.Tempo, rest); kept.Add(rest);
        SpeedChange.BindValueChanged(v => rest.Value = v.NewValue / speed, true);
    }
    private readonly List<BindableDouble> kept = []; // the track only holds them weakly
    public override void ApplyToSample(IAdjustableAudioComponent sample) { } // hit sounds keep their pitch
}

public abstract class FasterMod(bool pitched) : SpeedMod(1.5, pitched)
{
    [SettingSource("Speed increase", "The actual increase to apply", SettingControlType = typeof(MultiplierSettingsSlider))]
    public override BindableNumber<double> SpeedChange { get; } = new BindableDouble(1.5) { MinValue = 1.01, MaxValue = 2, Precision = 0.01 };
}

public abstract class SlowerMod(bool pitched) : SpeedMod(0.75, pitched)
{
    [SettingSource("Speed decrease", "The actual decrease to apply", SettingControlType = typeof(MultiplierSettingsSlider))]
    public override BindableNumber<double> SpeedChange { get; } = new BindableDouble(0.75) { MinValue = 0.5, MaxValue = 0.99, Precision = 0.01 };
}

public class OhnoHalfTime : SlowerMod
{
    [SettingSource("Adjust pitch", "Should pitch be adjusted with speed")] public BindableBool AdjustPitch { get; } = new();
    private readonly RateAdjustModHelper helper;
    public OhnoHalfTime() : base(false) { helper = new RateAdjustModHelper(SpeedChange); helper.HandleAudioAdjustments(AdjustPitch); }
    public override void ApplyToTrack(IAdjustableAudioComponent track) => helper.ApplyToTrack(track);
    public override string Name => "Half Time"; public override string Acronym => "HT"; public override IconUsage? Icon => OsuIcon.ModHalfTime;
    public override LocalisableString Description => "The song runs slower."; public override ModType Type => ModType.DifficultyReduction;
    public override double ScoreMultiplier => 0.3;
}

public class OhnoDoubleTime : FasterMod
{
    [SettingSource("Adjust pitch", "Should pitch be adjusted with speed")] public BindableBool AdjustPitch { get; } = new();
    private readonly RateAdjustModHelper helper;
    public OhnoDoubleTime() : base(false) { helper = new RateAdjustModHelper(SpeedChange); helper.HandleAudioAdjustments(AdjustPitch); }
    public override void ApplyToTrack(IAdjustableAudioComponent track) => helper.ApplyToTrack(track);
    public override string Name => "Double Time"; public override string Acronym => "DT"; public override IconUsage? Icon => OsuIcon.ModDoubleTime;
    public override LocalisableString Description => "The song runs faster."; public override ModType Type => ModType.DifficultyIncrease;
    public override double ScoreMultiplier => 1.12;
}

public class OhnoNightcore() : FasterMod(true), IApplicableToDrawableRuleset<OhnoHitObject>
{
    public override string Name => "Nightcore"; public override string Acronym => "NC"; public override IconUsage? Icon => OsuIcon.ModNightcore;
    public override LocalisableString Description => "Faster and higher, with a beat."; public override ModType Type => ModType.DifficultyIncrease;
    public override double ScoreMultiplier => 1.12;
    public void ApplyToDrawableRuleset(DrawableRuleset<OhnoHitObject> ruleset) => ruleset.Overlays.Add(new ModNightcore<OhnoHitObject>.NightcoreBeatContainer());
}

public class OhnoHidden : ModHidden
{
    [SettingSource("Only fade approach circles", "The main object body will not fade when enabled.")]
    public BindableBool OnlyFadeApproachCircles { get; } = new();
    public override Type[] IncompatibleMods => [typeof(OhnoTraceable), typeof(OhnoApproachDifferent), typeof(OhnoSpinIn), typeof(OhnoFreezeFrame)];
    public override LocalisableString Description => "No approach circles, and the notes fade away.";
    public override double ScoreMultiplier => 1.06;
    protected override void ApplyIncreasedVisibilityState(DrawableHitObject hitObject, ArmedState state) { }
    protected override void ApplyNormalVisibilityState(DrawableHitObject hitObject, ArmedState state) { }
}

public class OhnoFlashlight : Mod, IApplicableToScoreProcessor
{
    public override string Name => "Flashlight"; public override string Acronym => "FL"; public override IconUsage? Icon => OsuIcon.ModFlashlight;
    public override LocalisableString Description => "You only see what is near the cursor."; public override ModType Type => ModType.DifficultyIncrease;
    public override double ScoreMultiplier => 1.12; public override bool HasImplementation => true;
    public override Type[] IncompatibleMods => [typeof(OhnoBloom), typeof(OhnoBlinds)];
    public void ApplyToScoreProcessor(ScoreProcessor score) { }
    public ScoreRank AdjustRank(ScoreRank rank, double accuracy) => rank switch { ScoreRank.X => ScoreRank.XH, ScoreRank.S => ScoreRank.SH, _ => rank };

    [SettingSource("Follow delay", "Milliseconds until the flashlight reaches the cursor")]
    public BindableNumber<double> FollowDelay { get; } = new BindableDouble(120) { MinValue = 120, MaxValue = 1200, Precision = 120 };
    [SettingSource("Flashlight size", "Multiplier applied to the default flashlight size.")]
    public BindableFloat SizeMultiplier { get; } = new(1) { MinValue = 0.5f, MaxValue = 2, Precision = 0.1f };
    [SettingSource("Change size based on combo", "Decrease the flashlight size as combo increases.")]
    public BindableBool ComboBasedSize { get; } = new(true);
}

public class OhnoRelax : ModRelax
{
    public override LocalisableString Description => "You only aim, the clicks happen by themselves. No failing, except with oh lazer's health.";
    public override double ScoreMultiplier => 1; public override bool HasImplementation => true;
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(OhnoAutopilot), typeof(ModNoFail), typeof(ModFailCondition));
}

public class OhnoAutopilot : Mod
{
    public override string Name => "Autopilot"; public override string Acronym => "AP"; public override IconUsage? Icon => OsuIcon.ModAutopilot;
    public override LocalisableString Description => "The cursor moves by itself, you only click. No failing, except with oh lazer's health."; public override ModType Type => ModType.Automation;
    public override double ScoreMultiplier => 1; public override bool HasImplementation => true;
    public override Type[] IncompatibleMods => [typeof(ModRelax), typeof(OhnoSpunOut), typeof(ModAutoplay), typeof(ModNoFail), typeof(ModFailCondition)];
}

public class OhnoSpunOut : Mod
{
    public override string Name => "Spun Out"; public override string Acronym => "SO"; public override IconUsage? Icon => OsuIcon.ModSpunOut;
    public override LocalisableString Description => "Spinners spin by themselves."; public override ModType Type => ModType.Automation;
    public override double ScoreMultiplier => 0.9; public override bool HasImplementation => true;
    public override Type[] IncompatibleMods => [typeof(OhnoAutopilot), typeof(ModAutoplay)];
}

public class OhnoScoreV2 : Mod
{
    public override string Name => "Score V2"; public override string Acronym => "SV2"; public override IconUsage? Icon => OsuIcon.ModScoreV2;
    public override LocalisableString Description => "The original's second way of counting: one million is the most, without bonus and mods."; public override ModType Type => ModType.Conversion;
    public override double ScoreMultiplier => 1; public override bool HasImplementation => true;
}

public class OhnoAuto : ModAutoplay
{
    public override LocalisableString Description => "Watch a perfect play. The cursor can dance.";
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(OhnoAutopilot), typeof(OhnoSpunOut), typeof(ModFailCondition));

    [SettingSource("Cursor dance", "How the cursor moves between the notes. Original is osu!'s own Auto.")]
    public Bindable<AutoStyle> Style { get; } = new(AutoStyle.Original);

    [SettingSource("Dance on sliders", "Not used by Original.")]
    public Bindable<SliderDance> Sliders { get; } = new(SliderDance.Off);

    [SettingSource("Spinner shape", "What the cursor draws on spinners. Not used by Original.")]
    public Bindable<SpinnerDance> Spinners { get; } = new(SpinnerDance.Circle);

    public override ModReplayData CreateReplayData(IBeatmap beatmap, IReadOnlyList<Mod> mods) =>
        StableMods.Watch(beatmap, mods, new DanceOptions(Style.Value, Sliders.Value) { Spinners = Spinners.Value });
}

public class OhnoCinema : ModCinema, IApplicableToDrawableRuleset<OhnoHitObject>
{
    public override LocalisableString Description => "Only the video or the background, with the sounds of a perfect play.";
    public override Type[] IncompatibleMods => base.IncompatibleMods.And(typeof(OhnoAutopilot), typeof(OhnoSpunOut));
    public override ModReplayData CreateReplayData(IBeatmap beatmap, IReadOnlyList<Mod> mods) => StableMods.Watch(beatmap, mods, null);

    // The notes still run for the sounds.
    public void ApplyToDrawableRuleset(DrawableRuleset<OhnoHitObject> ruleset) { ruleset.AlwaysPresent = true; ruleset.Hide(); }
}

// lazer's newer way to ask for the score factors it shows; the score itself is counted by schair's own rules.
public class StableFactors : ScoreMultiplierCalculator
{
    public StableFactors(ScoreMultiplierContext context) : base(context)
    {
        Single<OhnoNoFail>(0.5); Single<OhnoEasy>(e => 0.5 * Math.Max(0.4, 0.8 - 0.1 * Math.Max(0, e.Retries.Value - 2)) / 0.8); Single<OhnoHalfTime>(m => slow(m)); Single<OhnoDaycore>(m => slow(m)); Single<OhnoWindUp>(0.5); Single<OhnoDifficultyAdjust>(0.5); Single<OhnoWindDown>(0.5);
        Single<OhnoHardRock>(1.06); Single<OhnoHidden>(1.06); Single<OhnoFlashlight>(f => 1 + Math.Clamp(1.2 - 0.2 * (f.SizeMultiplier.Value - 1), 1.02, 1.2) switch { var v => (v - 1) * 0.6 / (f.ComboBasedSize.Value ? 1 : 5) });
        Single<OhnoDoubleTime>(m => fast(m)); Single<OhnoNightcore>(m => fast(m));
        Single<OhnoSpunOut>(0.9); Single<OhnoRelax>(1); Single<OhnoAutopilot>(1);
        Single<OhnoMagnetised>(m => 0.7 - m.Strength.Value * 0.6);
        Single<OhnoAdaptiveSpeed>(0.1); Single<OhnoRandom>(0.7); Single<OhnoTargetPractice>(0.01);
    }
    // The original's factor at its own speed, moving with a set speed the way lazer's does.
    private static double slow(SpeedMod m) => m.SpeedChange.IsDefault ? 0.3 : Math.Max(0.1, 0.3 * ((int)(m.SpeedChange.Value * 20) / 20.0 * 1.4 - 0.5) / 0.55);
    private static double fast(SpeedMod m) => m.SpeedChange.IsDefault ? 1.12 : 1 + 0.24 * ((int)(m.SpeedChange.Value * 10) / 10.0 - 1);
}
