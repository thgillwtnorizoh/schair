using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.UI;

namespace Ohno.Ruleset;

/// <summary>
/// lazer's Adaptive Speed: hit early and the song runs faster, late or miss and it runs slower.
/// lazer's numbers, fed by stable's judgement of circles and slider heads.
/// </summary>
public class OhnoAdaptiveSpeed : Mod, IApplicableToRate, IUpdatableByPlayfield, IApplicableToBeatmap
{
    public void ApplyToBeatmap(IBeatmap beatmap) => OhnoBeatmap.Tell(beatmap, this);
    public override string Name => "Adaptive Speed";
    public override string Acronym => "AS";
    public override IconUsage? Icon => OsuIcon.ModAdaptiveSpeed;
    public override LocalisableString Description => "Let track speed adapt to you.";
    public override ModType Type => ModType.Fun;
    public override double ScoreMultiplier => 0.1;
    public override bool ValidForMultiplayer => false;
    public override bool ValidForMultiplayerAsFreeMod => false;
    public override Type[] IncompatibleMods => [typeof(ModRateAdjust), typeof(ModTimeRamp), typeof(ModAutoplay), typeof(WowMod), typeof(OhnoAdaptiveSpeed)];

    [SettingSource("Initial rate", "The starting speed of the track", SettingControlType = typeof(MultiplierSettingsSlider))]
    public BindableNumber<double> InitialRate { get; } = new BindableDouble(1) { MinValue = 0.5, MaxValue = 2, Precision = 0.01 };

    [SettingSource("Adjust pitch", "Should pitch be adjusted with speed")]
    public BindableBool AdjustPitch { get; } = new(true);

    public BindableNumber<double> SpeedChange { get; } = new BindableDouble(1) { MinValue = slowest, MaxValue = fastest };

    private const double slowest = 0.4, fastest = 2.5;
    private const int remembered = 8;

    private readonly RateAdjustModHelper helper;
    private double[] recent = Enumerable.Repeat(1.0, remembered).ToArray();
    private double target = 1;
    private readonly List<(double[] Recent, double Target)> before = []; // the state before each judged part, for rewinding
    private readonly HashSet<int> seen = [];
    private int[]? starts;

    public OhnoAdaptiveSpeed()
    {
        helper = new RateAdjustModHelper(SpeedChange);
        helper.HandleAudioAdjustments(AdjustPitch);
        InitialRate.BindValueChanged(_ => reset());
    }

    private void reset()
    {
        SpeedChange.Value = target = InitialRate.Value;
        recent = Enumerable.Repeat(InitialRate.Value, remembered).ToArray();
        before.Clear(); seen.Clear(); starts = null;
    }

    public void ApplyToTrack(IAdjustableAudioComponent track) { reset(); helper.ApplyToTrack(track); }
    public void ApplyToSample(IAdjustableAudioComponent sample) => sample.AddAdjustment(AdjustableProperty.Frequency, SpeedChange);
    public double ApplyToRate(double time, double rate = 1) => rate * InitialRate.Value;

    public void Update(Playfield playfield)
    {
        if ((playfield as OhnoPlayfield)?.View?.Play is { Session: { } session } play)
        {
            var parts = play.Bubbles;
            if (parts.Count < before.Count) // rewound
            {
                (recent, target) = before[parts.Count];
                before.RemoveRange(parts.Count, before.Count - parts.Count);
                seen.Clear(); foreach (var part in parts) seen.Add(part.Note);
            }
            while (before.Count < parts.Count)
            {
                var part = parts[before.Count];
                before.Add((recent, target));
                // The first part of a note is its circle or slider head; ends and spinners say nothing about timing.
                if (!seen.Add(part.Note) || session.Objects[part.Note].Spinner != null) continue;
                starts ??= session.Objects.Where(o => o.Spinner == null).Select(o => o.Start).Distinct().Order().ToArray();
                int start = session.Objects[part.Note].Start, i = Array.BinarySearch(starts, start) - 1;
                if (i >= 0) judge(part.Hit ? change(start - starts[i], part.Time - starts[i]) : 0.95);
            }
        }
        SpeedChange.Value = Interpolation.DampContinuously(SpeedChange.Value, target, 50, playfield.Clock.ElapsedFrameTime);
    }

    // How much faster than the map the player went from the note before to this one.
    private static double change(double due, double taken) => Math.Clamp(due / taken, 0.9, 1.11);

    private void judge(double change)
    {
        recent = [.. recent[1..], Math.Clamp(change * SpeedChange.Value, slowest, fastest)];
        int agree = 0; // hits that keep going the same way count more
        for (int i = 1; i < remembered; i++) agree += Math.Sign(recent[i] - recent[i - 1]);
        target = Interpolation.Lerp(target, recent.Average(), Math.Abs(agree) / (remembered - 1.0));
    }
}
