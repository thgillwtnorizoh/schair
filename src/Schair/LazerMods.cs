using System;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.UI;

namespace Ohno.Ruleset;

// lazer's mods that change the rules of a play, so a replay with them cannot be watched in stable. All of them reach the play through MapChange.
public abstract class RuleMod : Mod
{
    public override double ScoreMultiplier => 1;
    public override bool HasImplementation => true;
}

/// <summary>The other way round from lazer's Classic: stable plays, but these things go as in lazer.</summary>
public class OhLazer : RuleMod
{
    public override string Name => "oh lazer";
    public override string Acronym => "OL";
    public override IconUsage? Icon => OsuIcon.ModClassic;
    public override LocalisableString Description => "Feeling futuristic?";
    public override ModType Type => ModType.Conversion;
    public override Type[] IncompatibleMods => [typeof(OhnoScoreV2)];

    [SettingSource("Slider heads need accuracy", "A slider gives 300, 100 or 50 by how well its head was hit.")]
    public BindableBool HeadAccuracy { get; } = new(true);
    [SettingSource("lazer's note lock", "A note can be hit once the one before it is due. Hitting it misses the ones that were skipped.")]
    public BindableBool LazerOrder { get; } = new(true);
    [SettingSource("Slider end sound only when hit", "Stable plays it as soon as any part of the slider was hit.")]
    public BindableBool TailSound { get; } = new(true);
    [SettingSource("Fade out circle after a miss", "A note you did not hit stays until its time is over, then fades. Stable starts earlier.")]
    public BindableBool LateFade { get; } = new(true);
    [SettingSource("Lazer health", "Health drains and refills as in lazer. Relax and Autopilot can fail with it.")]
    public BindableBool LazerHealth { get; } = new(true);
}

public class OhnoStrictTracking : RuleMod
{
    public override string Name => "Strict Tracking";
    public override string Acronym => "ST";
    public override IconUsage? Icon => OsuIcon.ModStrictTracking;
    public override LocalisableString Description => "Once you start a slider, follow precisely or get a miss.";
    public override ModType Type => ModType.DifficultyIncrease;
}

public class OhnoDepth : RuleMod
{
    public override string Name => "Depth";
    public override string Acronym => "DP";
    public override IconUsage? Icon => OsuIcon.ModDepth;
    public override LocalisableString Description => "3D. Almost.";
    public override ModType Type => ModType.Fun;
    public override Type[] IncompatibleMods => [typeof(ModAutoplay), typeof(OhnoMagnetised), typeof(OhnoRepel), typeof(OhnoFreezeFrame), typeof(OhnoHidden), typeof(OhnoTraceable), typeof(OhnoSpinIn), typeof(SizeMod), typeof(OhnoTransform)];

    [SettingSource("Maximum depth", "How far away the notes appear.")]
    public BindableFloat MaxDepth { get; } = new(100) { MinValue = 50, MaxValue = 200, Precision = 10 };
    [SettingSource("Show Approach Circles", "Whether approach circles should be visible.")]
    public BindableBool ShowApproachCircles { get; } = new(true);
}

public class OhnoMagnetised : RuleMod, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.TellMoved(beatmap);
    public override string Name => "Magnetised";
    public override string Acronym => "MG";
    public override IconUsage? Icon => OsuIcon.ModMagnetised;
    public override LocalisableString Description => "No need to chase the circles – your cursor is a magnet!";
    public override ModType Type => ModType.Fun;
    public override Type[] IncompatibleMods => [typeof(ModAutoplay), typeof(ModRelax), typeof(OhnoAutopilot), typeof(WowMod), typeof(OhnoWiggle), typeof(OhnoTransform), typeof(OhnoRepel), typeof(OhnoBubbles), typeof(OhnoDepth)];

    [SettingSource("Attraction strength", "How strong the pull is.")]
    public BindableFloat Strength { get; } = new(0.5f) { MinValue = 0.05f, MaxValue = 1, Precision = 0.05f };
}

public class OhnoRepel : RuleMod, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.TellMoved(beatmap);
    public override string Name => "Repel";
    public override string Acronym => "RP";
    public override IconUsage? Icon => OsuIcon.ModRepel;
    public override LocalisableString Description => "Hit objects run away!";
    public override ModType Type => ModType.Fun;
    public override Type[] IncompatibleMods => [typeof(ModAutoplay), typeof(OhnoAutopilot), typeof(WowMod), typeof(OhnoWiggle), typeof(OhnoTransform), typeof(OhnoMagnetised), typeof(OhnoBubbles), typeof(OhnoDepth)];

    [SettingSource("Repulsion strength", "How strong the repulsion is.")]
    public BindableFloat Strength { get; } = new(0.5f) { MinValue = 0.05f, MaxValue = 1, Precision = 0.05f };
}

// Only a picture: the replay stays good for stable.
public class OhnoBubbles : PictureMod
{
    public override string Name => "Bubbles";
    public override string Acronym => "BU";
    public override IconUsage? Icon => OsuIcon.ModBubbles;
    public override LocalisableString Description => "Don't let their popping distract you!";
    public override Type[] IncompatibleMods => [typeof(OhnoBarrelRoll), typeof(OhnoMagnetised), typeof(OhnoRepel)];
}

public class OhnoTouchDevice : ModTouchDevice
{
    public override Type[] IncompatibleMods => base.IncompatibleMods.Concat([typeof(OhnoAutopilot), typeof(OhnoBloom)]).ToArray();
}

public class OhnoRandom : RuleMod, IHasSeed, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.TellMoved(beatmap);
    public override string Name => "Random";
    public override string Acronym => "RD";
    public override IconUsage? Icon => OsuIcon.ModRandom;
    public override LocalisableString Description => "It never gets boring!";
    public override ModType Type => ModType.Conversion;
    public override Type[] IncompatibleMods => [typeof(OhnoTargetPractice)];

    [SettingSource("Angle sharpness", "How sharp angles should be")]
    public BindableFloat AngleSharpness { get; } = new(7) { MinValue = 1, MaxValue = 10, Precision = 0.1f };
    [SettingSource("Seed", "Use a custom seed instead of a random one", SettingControlType = typeof(SettingsNumberBox))]
    public Bindable<int?> Seed { get; } = new();
}

// The map is made anew in Core/Gameplay/Remake.cs; how the circles grow is in Motion.cs.
public class OhnoTargetPractice : RuleMod, IHasSeed, IApplicableToDrawableRuleset<OhnoHitObject>, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.TellMoved(beatmap);
    public override string Name => "Target Practice";
    public override string Acronym => "TP";
    public override IconUsage? Icon => OsuIcon.ModTargetPractice;
    public override LocalisableString Description => "Practice keeping up with the beat of the song.";
    public override ModType Type => ModType.Conversion;
    public override Type[] IncompatibleMods => [typeof(OhnoRandom), typeof(OhnoSpunOut), typeof(OhnoStrictTracking), typeof(OhnoSuddenDeath), typeof(OhnoPerfect), typeof(OhnoDepth), typeof(OhnoDifficultyAdjust),
        typeof(OhnoHidden), typeof(SizeMod), typeof(OhnoSpinIn), typeof(OhnoTraceable), typeof(OhnoApproachDifferent), typeof(OhnoFreezeFrame)];

    [SettingSource("Seed", "Use a custom seed instead of a random one", SettingControlType = typeof(SettingsNumberBox))]
    public Bindable<int?> Seed { get; } = new();
    [SettingSource("Metronome ticks", "Whether a metronome beat should play in the background")]
    public BindableBool Metronome { get; } = new(true);

    public void ApplyToDrawableRuleset(DrawableRuleset<OhnoHitObject> ruleset)
    {
        if (Metronome.Value && ruleset.Beatmap.HitObjects.Count > 0) ruleset.Overlays.Add(new MetronomeBeat(ruleset.Beatmap.HitObjects[0].StartTime));
    }
}
