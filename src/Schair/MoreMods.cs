using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Rulesets.Mods;
using Ohno.CircleGame.Gameplay;

namespace Ohno.Ruleset;

// Mods that stable does not have. They change what is
// shown, heard or accepted; stable's judgement stays as it is.

public class OhnoDaycore() : SlowerMod(true)
{
    public override string Name => "Daycore";
    public override string Acronym => "DC";
    public override IconUsage? Icon => OsuIcon.ModDaycore;
    public override LocalisableString Description => "Whoaaaaa...";
    public override ModType Type => ModType.DifficultyReduction;
    public override double ScoreMultiplier => 0.3;
}

public class OhnoWindUp : ModWindUp
{
    public override bool HasImplementation => true;
    public override void ApplyToBeatmap(IBeatmap beatmap) { base.ApplyToBeatmap(beatmap); OhnoBeatmap.Tell(beatmap, this); }
}

public class OhnoWindDown : ModWindDown
{
    public override bool HasImplementation => true;
    public override void ApplyToBeatmap(IBeatmap beatmap) { base.ApplyToBeatmap(beatmap); OhnoBeatmap.Tell(beatmap, this); }
}

public class OhnoMuted : ModMuted<OhnoHitObject>
{
    public override bool HasImplementation => true;
}

/// <summary>The cursor fades out as the combo grows; it is back in breaks and spinners.</summary>
public class OhnoNoScope : ModNoScope
{
    public override bool HasImplementation => true;
    public override LocalisableString Description => "Where's the cursor?";
    public override Type[] IncompatibleMods => [.. base.IncompatibleMods, typeof(WowMod)];

    [SettingSource("Hidden at combo", "The combo count at which the cursor becomes completely hidden")]
    public override BindableInt HiddenComboCount { get; } = new(10) { MinValue = 0, MaxValue = 50 };

    public float Wanted => IsBreakTime.Value ? 1 : ComboBasedAlpha;
}

/// <summary>Mods that refuse some key presses.</summary>
public abstract class OneKeyMod : Mod
{
    public override double ScoreMultiplier => 1;
    public override ModType Type => ModType.Conversion;
    public override bool HasImplementation => true;
    public override Type[] IncompatibleMods =>
        [typeof(ModAutoplay), typeof(ModRelax), typeof(WowMod), typeof(OhnoAutopilot), .. new[] { typeof(OhnoAlternate), typeof(OhnoSingleTap) }.Where(t => t != GetType())];

    /// <summary>May this key be pressed, when that one was the last accepted?</summary>
    public abstract bool Allows(OhnoAction key, OhnoAction last);
}

public class OhnoAlternate : OneKeyMod
{
    public override string Name => "Alternate";
    public override string Acronym => "AL";
    public override IconUsage? Icon => OsuIcon.ModAlternate;
    public override LocalisableString Description => "Don't use the same key twice in a row!";
    public override bool Allows(OhnoAction key, OhnoAction last) => key != last;
}

public class OhnoSingleTap : OneKeyMod
{
    public override string Name => "Single Tap";
    public override string Acronym => "SG";
    public override IconUsage? Icon => OsuIcon.ModSingleTap;
    public override LocalisableString Description => "You must only use one key!";
    public override bool Allows(OhnoAction key, OhnoAction last) => key == last;
}

/// <summary>Plays the map as if its file named other CS, AR, OD or HP values.</summary>
public class OhnoDifficultyAdjust : ModDifficultyAdjust
{
    public override bool HasImplementation => true;

    [SettingSource("Circle Size", "Override a beatmap's set CS.", FIRST_SETTING_ORDER - 1, SettingControlType = typeof(DifficultyAdjustSettingsControl))]
    public DifficultyBindable CircleSize { get; } = new() { Precision = 0.1f, MinValue = 0, MaxValue = 10, ExtendedMaxValue = 11, ReadCurrentFromDifficulty = d => d.CircleSize };

    [SettingSource("Approach Rate", "Override a beatmap's set AR.", LAST_SETTING_ORDER + 1, SettingControlType = typeof(DifficultyAdjustSettingsControl))]
    public DifficultyBindable ApproachRate { get; } = new() { Precision = 0.1f, MinValue = 0, MaxValue = 10, ExtendedMinValue = -10, ExtendedMaxValue = 11, ReadCurrentFromDifficulty = d => d.ApproachRate };

    public override IEnumerable<(LocalisableString setting, LocalisableString value)> SettingDescription
    {
        get
        {
            foreach (var (name, value) in new[] { ("Circle size", CircleSize.Value), ("Accuracy", OverallDifficulty.Value), ("HP drain", DrainRate.Value), ("Approach rate", ApproachRate.Value) })
                if (value is { } v) yield return (name, $"{v:0.0}");
        }
    }

    protected override void ApplySettings(BeatmapDifficulty difficulty)
    {
        base.ApplySettings(difficulty);
        if (CircleSize.Value is { } cs) difficulty.CircleSize = cs;
        if (ApproachRate.Value is { } ar) difficulty.ApproachRate = ar;
    }
}

/// <summary>Mods that move or resize the notes' pictures. Where and when a note must be hit stays the same.</summary>
public abstract class PictureMod : Mod
{
    public override double ScoreMultiplier => 1;
    public override ModType Type => ModType.Fun;
    public override bool HasImplementation => true;
}

public class OhnoWiggle : PictureMod
{
    public override string Name => "Wiggle";
    public override string Acronym => "WG";
    public override IconUsage? Icon => OsuIcon.ModWiggle;
    public override LocalisableString Description => "They just won't stay still...";
    public override Type[] IncompatibleMods => [typeof(OhnoTransform)];

    [SettingSource("Strength", "Multiplier applied to the wiggling strength.")]
    public BindableDouble Strength { get; } = new(1) { MinValue = 0.1, MaxValue = 2, Precision = 0.1 };
}

/// <summary>Notes start at another size and reach their own when they must be hit. No approach circles.</summary>
public abstract class SizeMod : PictureMod
{
    public override LocalisableString Description => "Hit them at the right size!";
    public override Type[] IncompatibleMods => [.. new[] { typeof(OhnoGrow), typeof(OhnoDeflate) }.Where(t => t != GetType())];
    public abstract BindableNumber<float> StartScale { get; }
}

public class OhnoGrow : SizeMod
{
    public override string Name => "Grow";
    public override string Acronym => "GR";
    public override IconUsage? Icon => OsuIcon.ModGrow;

    [SettingSource("Starting Size", "The initial size multiplier applied to all objects.")]
    public override BindableNumber<float> StartScale { get; } = new BindableFloat(0.5f) { MinValue = 0, MaxValue = 0.99f, Precision = 0.01f };
}

public class OhnoDeflate : SizeMod
{
    public override string Name => "Deflate";
    public override string Acronym => "DF";
    public override IconUsage? Icon => OsuIcon.ModDeflate;

    [SettingSource("Starting Size", "The initial size multiplier applied to all objects.")]
    public override BindableNumber<float> StartScale { get; } = new BindableFloat(2) { MinValue = 1, MaxValue = 25, Precision = 0.1f };
}

public class OhnoSpinIn : PictureMod
{
    public override string Name => "Spin In"; public override string Acronym => "SI"; public override IconUsage? Icon => OsuIcon.ModSpinIn;
    public override LocalisableString Description => "Circles spin in. No approach circles.";
    public override Type[] IncompatibleMods => [typeof(SizeMod), typeof(OhnoHidden), typeof(OhnoTraceable), typeof(OhnoApproachDifferent)];
}

public class OhnoTraceable : PictureMod
{
    public override string Name => "Traceable"; public override string Acronym => "TC"; public override IconUsage? Icon => OsuIcon.ModTraceable;
    public override ModType Type => ModType.DifficultyIncrease;
    public override LocalisableString Description => "Put your faith in the approach circles...";
    public override Type[] IncompatibleMods => [typeof(OhnoHidden), typeof(OhnoSpinIn), typeof(SizeMod)];
}

public class OhnoFreezeFrame : PictureMod
{
    public override string Name => "Freeze Frame"; public override string Acronym => "FR"; public override IconUsage? Icon => OsuIcon.ModFreezeFrame;
    public override LocalisableString Description => "Burn the notes into your memory.";
    public override Type[] IncompatibleMods => [typeof(OhnoApproachDifferent), typeof(OhnoTransform), typeof(OhnoHidden)];
}

public class OhnoSynesthesia : PictureMod
{
    public override string Name => "Synesthesia"; public override string Acronym => "SY"; public override IconUsage? Icon => OsuIcon.ModSynesthesia;
    public override LocalisableString Description => "Colours hit objects based on the rhythm.";
}

public class OhnoApproachDifferent : PictureMod
{
    public enum AnimationStyle { Linear, Gravity, InOut1, InOut2, Accelerate1, Accelerate2, Accelerate3, Decelerate1, Decelerate2, Decelerate3 }

    public override string Name => "Approach Different"; public override string Acronym => "AD"; public override IconUsage? Icon => OsuIcon.ModApproachDifferent;
    public override LocalisableString Description => "Never trust the approach circles...";
    public override Type[] IncompatibleMods => [typeof(OhnoHidden), typeof(SizeMod), typeof(OhnoSpinIn), typeof(OhnoFreezeFrame)];

    [SettingSource("Initial size", "Change the initial size of the approach circle, relative to hit circles.")]
    public BindableFloat Scale { get; } = new(4) { MinValue = 1.5f, MaxValue = 10, Precision = 0.1f };
    [SettingSource("Style", "Change the animation style of the approach circles.")]
    public Bindable<AnimationStyle> Style { get; } = new(AnimationStyle.Gravity);

    public osu.Framework.Graphics.Easing Curve => Style.Value switch
    {
        AnimationStyle.Gravity => osu.Framework.Graphics.Easing.InBack,
        AnimationStyle.InOut1 => osu.Framework.Graphics.Easing.InOutCubic, AnimationStyle.InOut2 => osu.Framework.Graphics.Easing.InOutQuint,
        AnimationStyle.Accelerate1 => osu.Framework.Graphics.Easing.In, AnimationStyle.Accelerate2 => osu.Framework.Graphics.Easing.InCubic, AnimationStyle.Accelerate3 => osu.Framework.Graphics.Easing.InQuint,
        AnimationStyle.Decelerate1 => osu.Framework.Graphics.Easing.Out, AnimationStyle.Decelerate2 => osu.Framework.Graphics.Easing.OutCubic, AnimationStyle.Decelerate3 => osu.Framework.Graphics.Easing.OutQuint,
        _ => osu.Framework.Graphics.Easing.None,
    };
}

public class OhnoBloom : PictureMod
{
    public override string Name => "Bloom"; public override string Acronym => "BM"; public override IconUsage? Icon => OsuIcon.ModBloom;
    public override LocalisableString Description => "The cursor blooms into.. a larger cursor!";
    public override Type[] IncompatibleMods => [typeof(OhnoFlashlight), typeof(OhnoNoScope)];

    [SettingSource("Max size at combo", "The combo count at which the cursor reaches its maximum size")]
    public BindableInt MaxSizeComboCount { get; } = new(50) { MinValue = 5, MaxValue = 100 };
    [SettingSource("Final size multiplier", "The multiplier applied to cursor size when combo reaches maximum")]
    public BindableFloat MaxCursorSize { get; } = new(10) { MinValue = 5, MaxValue = 15, Precision = 0.5f };
}

public class OhnoBarrelRoll : PictureMod
{
    public const float Size = 384 / 512f; // so that the turning field stays on the screen

    public override string Name => "Barrel Roll"; public override string Acronym => "BR"; public override IconUsage? Icon => OsuIcon.ModBarrelRoll;
    public override LocalisableString Description => "The whole playfield is on a wheel!";

    [SettingSource("Roll speed", "Rotations per minute")]
    public BindableNumber<double> SpinSpeed { get; } = new BindableDouble(0.5) { MinValue = 0.02, MaxValue = 12, Precision = 0.01 };
    [SettingSource("Direction", "The direction of rotation")]
    public Bindable<osu.Framework.Graphics.RotationDirection> Direction { get; } = new();

    public float Angle(int now) => (float)((Direction.Value == osu.Framework.Graphics.RotationDirection.Counterclockwise ? -1 : 1) * 2 * Math.PI * (now / 60000.0 * SpinSpeed.Value % 1));
    /// <summary>Where a place of the field is seen, and which place of the field is seen there.</summary>
    public System.Numerics.Vector2 Turned(System.Numerics.Vector2 at, int now) => middle + turn(at - middle, Angle(now)) * Size;
    public System.Numerics.Vector2 Back(System.Numerics.Vector2 at, int now) => middle + turn(at - middle, -Angle(now)) / Size;
    private static readonly System.Numerics.Vector2 middle = new(256, 192);
    private static System.Numerics.Vector2 turn(System.Numerics.Vector2 v, float a) { var (sin, cos) = MathF.SinCos(a); return new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos); }
}
