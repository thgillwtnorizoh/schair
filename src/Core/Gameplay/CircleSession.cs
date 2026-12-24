using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

public enum Judgement { Pending, Hit300, Hit100, Hit50, Miss }

public enum ScorePolicy { PlainLegacy, ScoreV2 }
public sealed record ScoreConfiguration(double K, ScorePolicy Policy)
{
    // Score V2: the combo part and the number of results of a perfect play, and the mods' factor.
    public double MostComboPart { get; init; }
    public int Results { get; init; }
    public double Factor { get; init; } = 1;

    public static ScoreConfiguration FromBeatmap(Beatmap map)
    {
        LegacyScoreMetadata metadata = map.ScoreMetadata ?? throw new System.IO.InvalidDataException(
            "The map has no data for its score multiplier.");
        LegacyScoreMultiplier prepared = metadata.Prepare();
        // The map's difficulty values count without mods here; the mods come in as their Score V1 multiplier.
        double modFactor = ModRules.ScoreMultiplier(map.Mods);
        return new((double)prepared.K * modFactor, ScorePolicy.PlainLegacy);
    }
}
public enum ScoreObjectKind { Circle, Slider, Spinner }
public enum ScoreEventKind { CircleWhole, SliderHead, SliderInterior, SliderRepeatOrTerminal, SliderAggregate, SpinnerProgress, SpinnerFinal }
public readonly record struct ScoreSource(int ObjectId, ScoreObjectKind Kind, int StartTime, int EndTime);
public readonly record struct ScoreEvent(ScoreSource Source, int Sequence, ScoreEventKind Kind, int Raw,
    bool AccountingEnabled, bool ObjectHasSliderType, ScorePolicy Policy, SliderCheckpointKind? ProducerRole = null);
public enum ScoreAccountingStatus { Applied, RecordSuppressed, NoEvent, Unsupported }
public readonly record struct ScoreAccountingOutcome(ScoreAccountingStatus Status, int BaseAmount, int CalculatedDelta,
    int AppliedDelta, int ComboBefore);

// The score, combo and counts of a play.
public sealed class ScoreLedger
{
    public ScoreConfiguration Configuration { get; }
    public int Score { get; private set; }
    private double comboPart, bonus; // Score V2 only
    public int CurrentCombo { get; private set; }
    public int MaximumCombo { get; private set; }
    public ushort ComboSnapshot { get; private set; }
    public ushort N300 { get; private set; }
    public ushort N100 { get; private set; }
    public ushort N50 { get; private set; }
    public ushort NMiss { get; private set; }
    // Not of the original, for the lazer ruleset's second score: the square root of the combo at every step of it, and what spinners gave.
    public double ComboRoots { get; private set; }
    public int SpinnerTurns { get; private set; }
    public int SpinnerBonuses { get; private set; }
    public int EventCount { get; private set; } // for the checks; the original has no such count
    public ScoreEvent? LastEvent { get; private set; }
    public ScoreAccountingOutcome LastOutcome { get; private set; } = new(ScoreAccountingStatus.NoEvent, 0, 0, 0, 0);
    public int LastBaseAmount { get; private set; }
    public string? UnsupportedReason { get; private set; }
    public bool IsSupported => UnsupportedReason is null;
    // The original's 32-bit runtime turns a NaN, infinite or out-of-range
    // double into int.MinValue when converting to int; the int additions after it wrap.
    public static int ToInt32X86(double v) => double.IsNaN(v) || v <= -2147483649.0 || v >= 2147483648.0 ? int.MinValue : (int)v;
    // Combo bonus in the original's operation order: (combo - 1) * ((base / 25) * multiplier), as double, then to int.
    public static int ComboBonus(int comboMinusOne, int b, double k) => ToInt32X86((double)comboMinusOne * ((double)(b / 25) * k));
    public int TotalWholeResults => unchecked(N50 + N100 + N300 + NMiss);
    public int WeightedHitTotal => unchecked(50 * N50 + 100 * N100 + 300 * N300);
    public float AccuracyFraction => TotalWholeResults <= 0 ? 1f : (float)WeightedHitTotal / (float)unchecked(300 * TotalWholeResults);

    public ScoreLedger(ScoreConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // Any finite multiplier is allowed: a map whose header could not be read counts 0 objects in 0 seconds, giving the
        // original's 0/0 multiplier. Out-of-range bonuses convert like in the original.
        if (!double.IsFinite(configuration.K))
            throw new ArgumentOutOfRangeException(nameof(configuration), "The score multiplier must be a finite number.");
        Configuration = configuration;
    }

    public ScoreAccountingOutcome Apply(ScoreEvent e) => Apply(e, null);

    public ScoreAccountingOutcome Apply(ScoreEvent e, Action? beforeLegacyWrite)
    {
        if (e.Raw == 0) return new(ScoreAccountingStatus.NoEvent, 0, 0, 0, CurrentCombo);
        if (!IsSupported) return new(ScoreAccountingStatus.Unsupported, 0, 0, 0, CurrentCombo);
        bool whole = e.Kind is ScoreEventKind.CircleWhole or ScoreEventKind.SliderAggregate or ScoreEventKind.SpinnerFinal;
        ScoreObjectKind expectedSource = e.Kind switch
        {
            ScoreEventKind.CircleWhole => ScoreObjectKind.Circle,
            ScoreEventKind.SpinnerProgress or ScoreEventKind.SpinnerFinal => ScoreObjectKind.Spinner,
            _ => ScoreObjectKind.Slider
        };
        bool validRaw = e.Kind switch
        {
            ScoreEventKind.CircleWhole or ScoreEventKind.SliderAggregate or ScoreEventKind.SpinnerFinal => e.Raw is 1024 or 512 or 256 or -131072,
            ScoreEventKind.SliderHead => e.Raw is 64 or -262144,
            ScoreEventKind.SliderInterior or ScoreEventKind.SliderRepeatOrTerminal => e.Raw is 8 or 64 or 128 or -262144 or -524288,
            ScoreEventKind.SpinnerProgress => e.Raw is 4096 or 8192 or 16384,
            _ => false
        };
        bool validRole = e.Kind switch
        {
            ScoreEventKind.SliderInterior => e.ProducerRole == SliderCheckpointKind.Interior,
            ScoreEventKind.SliderRepeatOrTerminal => e.ProducerRole is SliderCheckpointKind.Repeat or SliderCheckpointKind.Final,
            _ => e.ProducerRole is null
        };
        if (e.Policy != Configuration.Policy || !validRaw || !validRole || e.Source.Kind != expectedSource ||
            e.ObjectHasSliderType != (expectedSource == ScoreObjectKind.Slider) || e.Source.ObjectId < 0 || e.Sequence < 0)
            return Unsupported("This score event cannot be counted.");

        int b = e.Raw switch { 1024 => 300, 512 => 100, 256 => 50, 64 or 128 => 30, 8 => 10, 8192 => 100, 16384 => 1100, _ => 0 };
        bool scaled = whole && e.Raw > 0;
        if (e.Raw == 8192) SpinnerTurns++; else if (e.Raw == 16384) SpinnerBonuses++;
        int oldCombo = CurrentCombo;
        // The original's order: the counts first, then the points of the hit itself, the bonus for the combo before this hit,
        // the new combo and its maximum, and the score at the end.
        if (whole && e.AccountingEnabled)
        {
            switch (e.Raw)
            {
                case 1024: N300 = unchecked((ushort)(N300 + 1)); break;
                case 512: N100 = unchecked((ushort)(N100 + 1)); break;
                case 256: N50 = unchecked((ushort)(N50 + 1)); break;
                case -131072: NMiss = unchecked((ushort)(NMiss + 1)); break;
            }
        }
        LastBaseAmount = b;
        // The original's order is (combo - 1) * ((base / 25) * multiplier); doubles give another result in another order.
        int delta = unchecked(b + (scaled ? ComboBonus(Math.Max(0, unchecked(oldCombo - 1)), b, Configuration.K) : 0));
        bool comboEnabled = e.Kind != ScoreEventKind.SpinnerProgress && e.Raw != -524288 &&
            !(e.Kind == ScoreEventKind.SliderAggregate && e.Raw > 0);
        if (comboEnabled)
        {
            if (e.Raw > 0)
            {
                CurrentCombo = unchecked(CurrentCombo + 1); ComboRoots += Math.Sqrt(Math.Max(0, CurrentCombo));
                MaximumCombo = Math.Max(MaximumCombo, CurrentCombo);
                ComboSnapshot = unchecked((ushort)CurrentCombo);
            }
            else { CurrentCombo = 0; ComboSnapshot = 0; } // also for a whole slider that was missed
        }
        beforeLegacyWrite?.Invoke(); // The health is changed here: after the combo, before the score.
        // Whether the score is written is another question than whether the counts are.
        // Some negative results carry this bit too; they write a zero.
        bool recordAdmitted = e.AccountingEnabled || (e.Raw & 8388608) > 0;
        int appliedDelta = recordAdmitted ? delta : 0;
        if (recordAdmitted && Configuration.Policy == ScorePolicy.ScoreV2)
        {
            // 700,000 for combo, 300,000 for accuracy, spinner turns beyond the need on top. The combo counts with this event in it.
            int old = Score;
            if (e.Raw is 8192 or 16384) bonus += e.Raw == 8192 ? 100 : 500; else comboPart += Math.Max(0, b) * (1.0 + CurrentCombo / 10.0);
            Score = Configuration.Results == 0 ? 0 : ToInt32X86(Math.Round((700000.0 * comboPart / Configuration.MostComboPart
                + 300000.0 * Math.Pow(AccuracyFraction, 10.0) * ((double)TotalWholeResults / Configuration.Results) + bonus) * Configuration.Factor));
            appliedDelta = unchecked(Score - old);
        }
        else if (recordAdmitted) Score = unchecked(Score + delta);
        EventCount++;
        LastEvent = e;
        LastOutcome = new(recordAdmitted ? ScoreAccountingStatus.Applied : ScoreAccountingStatus.RecordSuppressed,
            b, delta, appliedDelta, oldCombo);
        return LastOutcome;

        ScoreAccountingOutcome Unsupported(string reason)
        {
            UnsupportedReason = reason;
            LastEvent = e;
            LastOutcome = new(ScoreAccountingStatus.Unsupported, 0, 0, 0, CurrentCombo);
            return LastOutcome; // What was counted so far stays, but it is no final score.
        }
    }
}

public sealed class CircleState(CircleDefinition definition)
{
    public CircleDefinition Definition { get; } = definition;
    public Judgement Result { get; internal set; }
    public int JudgedAt { get; internal set; }
}

// Points for turns are given when the whole number of turns is seen to change; the grade at the end is worked out separately.
public enum SpinnerSoundStage { ObservedChange, Bonus, Motion, ZeroMotion, Cleanup, PositiveCompletion }

public sealed class SpinnerProgressObservation
{
    public int CachedInteger { get; private set; }
    public int Count { get; private set; }
    public int Observe(float progress, int required, Action? changed = null, Action? bonus = null)
    {
        if (!float.IsFinite(progress) || progress <= int.MinValue || (double)progress >= 2147483648.0)
            throw new ArgumentOutOfRangeException(nameof(progress), "Finite in-range Single progress required.");
        int observed = (int)progress;
        if (observed == CachedInteger) return 0;
        Count = unchecked(Count + 1); // one step, even if several turns were skipped
        changed?.Invoke(); // after the count, before the points are chosen
        int raw = Count > unchecked(required + 3) && unchecked(Count - unchecked(required + 3)) % 2 == 0 ? 16384 :
            Count > 1 ? (Count % 2 == 0 ? 8192 : 4096) : 0;
        if (raw == 16384) bonus?.Invoke(); // before the turns are remembered and the points handed out
        CachedInteger = (int)progress;
        return raw; // only says which points; the ledger gives them
    }
}

public sealed class SpinnerState
{
    public const double InitialInterval = 16.666666666666668;
    public static readonly Vector2 DisplayCenter = new(256, 192); // the middle of the play field
    public SpinnerDefinition Definition { get; }
    public int Required { get; }
    public double Acceleration { get; }
    public double? PreviousAngle { get; private set; }
    public double IntervalEma { get; private set; } = InitialInterval;
    public int StationarySamples { get; private set; }
    public double TargetMotion { get; private set; }
    public double SmoothedMotion { get; private set; }
    public float Progress { get; private set; }
    public SpinnerProgressObservation Observation { get; } = new();
    public bool InputHeld { get; private set; }
    public double VisualRotation { get; private set; } // only for drawing
    public int LastComponentRaw { get; private set; }
    public event Action<SpinnerState, SpinnerSoundStage>? Sound;
    public string? SoundError { get; private set; }
    public Vector2 SoundCenter { get; set; } = DisplayCenter; // only for the sound's left-right balance
    public bool CompletionStarted { get; private set; }
    private void RequestSound(SpinnerSoundStage stage)
    {
        try { Sound?.Invoke(this, stage); }
        catch (Exception e) { SoundError = "Spinner effect failed: " + e.Message; }
    }
    public int FinalRaw { get; private set; }
    public Judgement Result { get; private set; }

    public GameMods Mods { get; }
    // The original's rate helper: values are divided by 1.5 under Double Time and by 0.75 under Half Time.
    private readonly double speed;
    private double Rate(double value) => speed == 1 ? value : value / speed;

    public SpinnerState(SpinnerDefinition definition, double overallDifficulty, GameMods mods = GameMods.None, double? clockRate = null)
    {
        speed = clockRate ?? ModRules.ClockRate(mods);
        Definition = definition;
        Mods = mods;
        int duration = definition.EndTime - definition.StartTime;
        // Any length is allowed: the original computes the same for every length. Ending before the start gives a
        // requirement of 0 or less, which counts as cleared.
        if (!double.IsFinite(overallDifficulty) || overallDifficulty < 0 || overallDifficulty > 10)
            throw new ArgumentOutOfRangeException(nameof(definition), "Finite OD 0-10 required.");
        double od = overallDifficulty;
        double preparedRate = od > 5 ? 5 + (7.5 - 5) * (od - 5) / 5 : 5 - (5 - 3) * (5 - od) / 5;
        Required = (int)((double)((float)duration / 1000f) * preparedRate); // converted in the original's order: float, double, int
        Acceleration = 0.00008 + Math.Max(0.0, ((5000.0 - duration) / 1000.0) / 2000.0);
    }

    public int SampleCursor(Vector2 pointer, Vector2 center, int time, double sampleInterval, bool held)
    {
        Vector2 relative = pointer - center; // subtracted as float; the angle is worked out as double
        return SampleAngle(X87Math.Atan2((double)relative.Y, (double)relative.X), time, sampleInterval, held); // rounded like the original
    }

    public int SampleAngle(double theta, int time, double sampleInterval, bool held)
    {
        if (!double.IsFinite(theta) || !double.IsFinite(sampleInterval)) throw new ArgumentOutOfRangeException(nameof(theta));
        if (sampleInterval < 0) return 0;
        // The first angle is only something to compare with. Replays from before 10 May 2019 began at zero instead; that is not done here.
        double previous = PreviousAngle ?? theta;
        double delta = theta - previous;
        if (theta - previous < -Math.PI) delta = 2 * Math.PI + theta - previous;
        else if (previous - theta < -Math.PI) delta = -2 * Math.PI - previous + theta;
        double weight = Math.Pow(0.999, sampleInterval);
        IntervalEma = weight * IntervalEma + (1 - weight) * sampleInterval;
        InputHeld = held;
        if (delta == 0)
        {
            int old = StationarySamples;
            StationarySamples = unchecked(old + 1);
            TargetMotion = old >= 1 ? 0 : TargetMotion / 3.0;
        }
        else
        {
            StationarySamples = 0;
            if (!held || time < Definition.StartTime || time > Definition.EndTime) delta = 0;
            double scaledInterval = Rate(sampleInterval);
            TargetMotion = Math.Abs(delta) >= Math.PI ? 0 : Rate(IntervalEma) > 17.333332697550457 ?
                (scaledInterval > 0 ? delta / scaledInterval : 0) : delta / InitialInterval;
        }
        PreviousAngle = theta; // also when the turn itself did not count
        LastComponentRaw = Observation.Observe(Progress, Required,
            () => RequestSound(SpinnerSoundStage.ObservedChange), () => RequestSound(SpinnerSoundStage.Bonus)); // with the turns from before this frame
        return LastComponentRaw;
    }

    public void Integrate(int time, int updateInterval)
    {
        if (Result != Judgement.Pending || time <= Definition.StartTime || time >= Definition.EndTime || updateInterval <= 0) return;
        double allowance = Rate(Acceleration * (double)updateInterval);
        bool up = TargetMotion > SmoothedMotion;
        if ((Mods & GameMods.Relax) != 0 && (up ? SmoothedMotion < 0 : SmoothedMotion > 0)) allowance /= 4.0; // Relax slows a spin down less quickly
        if ((Mods & (GameMods.SpunOut | GameMods.Autopilot)) != 0) SmoothedMotion = 0.03; // original: both fix the motion in a play
        else SmoothedMotion += up ? Math.Min(TargetMotion - SmoothedMotion, allowance) :
            Math.Max(TargetMotion - SmoothedMotion, -allowance);
        SmoothedMotion = Math.Max(-0.05, Math.Min(SmoothedMotion, 0.05));
        float step = (float)(SmoothedMotion * (double)updateInterval);
        VisualRotation += step;
        RequestSound(SmoothedMotion != 0 ? SpinnerSoundStage.Motion : SpinnerSoundStage.ZeroMotion);
        Progress = (float)(Progress + Math.Min(1f, Math.Abs((float)((double)step / Math.PI))));
    }

    public static int ClassifyModern(int count, int required)
    {
        if (required == 0) return 1024;
        if (count < Math.Max(0, required / 4)) return -131072;
        if (count > required) return 1024;
        return count > unchecked(required - 2) ? 512 : 256;
    }

    public bool Complete(int time)
    {
        if (Result != Judgement.Pending || time <= Definition.EndTime) return false;
        RequestSound(SpinnerSoundStage.Cleanup);
        CompletionStarted = true;
        if (Required == 0 || Observation.Count >= Math.Max(0, Required / 4))
            RequestSound(SpinnerSoundStage.PositiveCompletion); // before the grade is worked out
        // Nothing is added to the turns here any more: the grade uses what was counted during the spinner.
        FinalRaw = ClassifyModern(Observation.Count, Required);
        Result = FinalRaw switch { 1024 => Judgement.Hit300, 512 => Judgement.Hit100, 256 => Judgement.Hit50, _ => Judgement.Miss };
        return true;
    }
}

public sealed class SliderCheckpointState(SliderCheckpoint definition)
{
    public SliderCheckpoint Definition { get; } = definition;
    public bool? Succeeded { get; internal set; } // null = not judged yet
    public int RawResult { get; internal set; }
    public int? JudgedAt { get; internal set; }
}

public enum SliderSoundKind { Head, Tick, RepeatEdge, AggregateEdge }
public sealed record SliderSoundEvent(SliderDefinition Parent, SliderSoundKind Kind, int Index,
    int ScheduleIndex, int Time, float PresentationX);
public sealed record SliderAudioSelection(SliderSoundKind Kind, int Index, int ScheduleIndex);
// Which of a slider's sounds is next. This goes by time and does not ask whether the tick was hit.
public sealed class SliderAudioProgress
{
    public int Index { get; private set; } // starts at 0, not at -1
    public void Reset() => Index = 0;
    public SliderAudioSelection? Advance(SliderDefinition slider, int time, bool tracking, int numericAudioState, Action? continuing = null, Action? cleanup = null)
    {
        int latest = -1, count = slider.Checkpoints.Count;
        for (int i = 0; i < count - 1; i++)
        {
            if (slider.Checkpoints[i].Time > time) break;
            latest = i;
        }
        if (time < slider.Head.StartTime || time > slider.EndTime || numericAudioState != 1) { Index = -1; return null; }
        if (!tracking) { cleanup?.Invoke(); Index = latest; return null; }
        continuing?.Invoke(); // the sliding sound comes before the check for a new tick
        if (latest <= Index) return null;
        Index = latest; // set first, so that a sound that fails is not tried again
        int h = count / slider.Traversals;
        if (h <= 0) throw new System.IO.InvalidDataException("A slider's sound timing is not valid.");
        return unchecked(latest + 1) % h > 0 ? new(SliderSoundKind.Tick, latest, latest) :
            new(SliderSoundKind.RepeatEdge, unchecked(latest + 1) / h, latest);
    }
    public static int AggregateEdge(int start, int end, int soundCount, int time) =>
        time > unchecked(start + unchecked(end - start) / 2) ? unchecked(soundCount - 1) : 0;
}

public sealed class SliderState(SliderDefinition definition)
{
    public SliderDefinition Definition { get; } = definition;
    public SliderAudioProgress Audio { get; } = new();
    public bool CompletionStarted { get; internal set; }
    public CircleState Head { get; } = new(definition.Head);
    public Judgement Result { get; internal set; }
    public bool Tracking { get; internal set; }
    public int EntryTime { get; internal set; }
    public IReadOnlyList<SliderCheckpointState> Checkpoints { get; } = definition.Checkpoints.Select(c => new SliderCheckpointState(c)).ToArray();
    public int SuccessfulCheckpoints { get; internal set; }
    public int FailedCheckpoints { get; internal set; }
    public int ProcessedCheckpoints => SuccessfulCheckpoints + FailedCheckpoints;
    internal int RememberedMask;
}

// Which mouse button or key holds a slider, by the original's rules for changing from one to the other.
internal sealed class HeldInput
{
    private int current, previous, older;
    private bool leftNew, rightNew;
    public void Publish(int mask)
    {
        mask &= 3;
        if (mask == current) return;
        leftNew = (mask & 1) != 0 && (current & 1) == 0;
        rightNew = (mask & 2) != 0 && (current & 2) == 0;
        older = previous; previous = current; current = mask;
    }
    public bool For(SliderState slider)
    {
        bool auxiliary = current != 0 && (previous != 3 || older != current);
        bool held = false;
        if (current != 0)
        {
            if (slider.RememberedMask == 0 || (current != 3 && auxiliary))
            {
                slider.RememberedMask = leftNew ? 1 : rightNew ? 2 : current;
                held = true;
            }
            else held = (current & slider.RememberedMask) > 0;
        }
        else slider.RememberedMask = 0;
        return held || auxiliary; // Relax is dealt with by the caller.
    }
    public void ConsumeEdges() { leftNew = false; rightNew = false; }
    public bool LeftNew => leftNew;
    public bool RightNew => rightNew;
    public int Current => current;
}

// The health bar: its real value, the value it shows, and how both move.
public sealed class HealthState
{
    public double H { get; private set; }
    public double V { get; private set; }
    public double A { get; private set; }
    public double Rate { get; }
    public double B { get; }
    public double G { get; }
    public bool Fill { get; private set; } = true;
    public int FillFrom { get; private set; }
    public double FillRate { get; private set; } = .02;

    public HealthState(double rate = 0, double b = 1, double g = 1) { Rate = rate; B = b; G = g; }
    public void Reset() { H = 200; A = 200; V = 0; } // the drain rate and the filling stay as they are
    public void Assign(double value) { H = Math.Max(0, Math.Min(200, value)); A = value; }
    public void ConfigureFill(int from, double slope, bool enabled) { FillFrom = from; FillRate = slope; Fill = enabled; }
    public void Subtract(double amount, bool clearFill = false)
    {
        if (clearFill && Fill) Fill = false;
        A = Math.Max(0, A - amount);
        H = Math.Max(0, H - amount); // A negative amount raises health without an upper limit, as in the original.
    }
    public void Add(double amount, bool clearFill = false)
    {
        if (clearFill && Fill) Fill = false;
        A += amount;
        H = Math.Max(0, Math.Min(200, H + amount));
    }
    public static double Phi(double hp, double a, double b, double c) => hp > 5 ?
        b + (c - b) * (hp - 5) / 5 : hp < 5 ? b - (b - a) * (5 - hp) / 5 : b;
    public double PlainDelta(int raw, double hp) => raw switch
    {
        1024 => 6 * G, 512 => G * Phi(hp, 17.6, 2.2, 2.2), 256 => G * Phi(hp, 3.2, .4, .4),
        -131072 => Phi(hp, -6, -25, -40), 64 or 128 => 4 * G, 8 => 3 * G,
        -262144 or -524288 => Phi(hp, -4, -15, -28), 4096 or 8192 => 1.7 * G,
        16384 => 2 * G, 0 => 0,
        // Last object of a combo: 4 = all 300, 2 = no 50 or miss, 1 = the rest.
        1028 => B * 14 + G * 6, 1026 => B * 10 + G * 6, 1025 => B * 6 + G * 6,
        514 => B * 10 + G * Phi(hp, 17.6, 2.2, 2.2), 513 => B * 6 + G * Phi(hp, 17.6, 2.2, 2.2), 257 => B * 6 + G * Phi(hp, 3.2, .4, .4),
        _ => throw new System.IO.InvalidDataException("Unsupported plain health result; decorations/mods are not inferred.")
    };
    public bool ApplyPlain(int raw, double hp, bool clearFill = false)
    {
        if (raw == 0) return false;
        ApplyDelta(PlainDelta(raw, hp), clearFill);
        return true;
    }
    public void ApplyCalibration(int raw, double hp)
    {
        // Only for the calibration: a whole slider or circle with a 300 and the end of a combo. It never reaches the score.
        double delta = raw == 1028 ? 14 * B + 6 * G : PlainDelta(raw, hp);
        ApplyDelta(delta, false);
    }
    private void ApplyDelta(double delta, bool clearFill)
    {
        if (delta > 0) Add(delta, clearFill); else Subtract(-delta, clearFill);
    }
    public void Smooth(int time, double correctedDelta, double hostElapsed, double hostScale, int clockState, bool recovering)
    {
        if (V < H)
        {
            if (Fill)
            {
                if (FillFrom < time && (recovering || clockState == 1))
                    V = Math.Min(200, V + FillRate * (recovering ? hostElapsed : correctedDelta));
            }
            else V = Math.Min(200, V + Math.Abs(H - V) / 4 * hostScale);
        }
        else if (V > H)
        {
            Fill = false;
            V = Math.Max(0, V - Math.Abs(V - H) / 6 * hostScale);
        }
    }
}

public sealed record PreparedHealthObject(int Start, int End, ScoreObjectKind Kind, bool? NewCombo,
    int RepeatSubsetCount = 0, int ScheduleCount = 0, int SpinnerRequirement = 0);
public sealed record HealthChart(double Hp, int Approach, int Format, IReadOnlyList<PreparedHealthObject> Objects,
    IReadOnlyList<HealthBreak> Breaks)
{
    // The same chart for play: any object order the game accepts, any number of objects, and linear in their number.
    public static HealthChart FromObjects(Beatmap map, int approach, IReadOnlyList<MapObject> items)
    {
        var objects = new List<PreparedHealthObject>(items.Count);
        double od = ModRules.Adjust(map.OverallDifficulty, ModRules.HardRockOther, map.Mods);
        foreach (var o in items)
        {
            int subset = 0, n = o.Slider?.Checkpoints.Count ?? 0, h = o.Slider == null ? 0 : n / o.Slider.Traversals;
            for (int i = 0; i < n - 1 && h > 0; i++) if ((i + 1) % h == 0) subset++;
            objects.Add(new(o.Start, o.End, o.Kind, o.NewCombo, subset, n, o.Spinner == null ? 0 : new SpinnerState(o.Spinner, od).Required));
        }
        return new(ModRules.Adjust(map.ScoreMetadata?.Hp ?? 5, ModRules.HardRockOther, map.Mods), approach, map.HealthSource!.Version, objects, map.HealthSource.Breaks);
    }
    public void Validate()
    {
        if (Objects.Count == 0) throw Unsupported("The map has no objects.");
    }
    private static System.IO.InvalidDataException Unsupported(string reason) => new("Health unavailable: " + reason);
}

public enum HealthRetry { None, PreObject, DurationOverflow, ThirdLowGroup, FinalTarget, Balance }
public sealed record HealthCalibrationResult(double Rate, double B, double G, int Trials,
    IReadOnlyList<double> Snapshots, int PreRetries, int GroupRetries, int EndRetries, int BalanceRetries);
public sealed class HealthCalibration
{
    public const int MaxTrials = 10000, MaxWork = 400_000_000; // our own limits, not the original's
    public double Rate { get; private set; } = .05;
    public double B { get; private set; } = 1;
    public double G { get; private set; } = 1;
    public int Trials { get; private set; }
    public double LastH { get; private set; }
    public double LastA { get; private set; }
    public double LastMean { get; private set; }
    public HealthRetry LastRetry { get; private set; }
    public double LastGapLoss { get; private set; }
    public int LastExcludedGap { get; private set; }
    public int LastBreaksConsumed { get; private set; }
    public IReadOnlyList<double> Snapshots => Array.AsReadOnly(snapshots);
    private double[] snapshots = [];
    private HealthChart? activeChart;
    private int work, preRetries, groupRetries, endRetries, balanceRetries;
    public HealthRetry Trial(HealthChart chart)
    {
        chart.Validate();
        if (activeChart is not null && !ReferenceEquals(activeChart, chart)) throw new System.IO.InvalidDataException("Reuse calibration only for the same prepared chart.");
        if (activeChart is null) { activeChart = chart; snapshots = Enumerable.Repeat(double.NaN, chart.Objects.Count).ToArray(); }
        Trials++;
        var state = new HealthState(Rate, B, G); state.Reset();
        double l = HealthState.Phi(chart.Hp, 195, 160, 60), u = HealthState.Phi(chart.Hp, 198, 170, 80);
        double e = HealthState.Phi(chart.Hp, 198, 180, 80), w = HealthState.Phi(chart.Hp, 8, 4, 0);
        int previousEnd = unchecked(chart.Objects[0].Start - chart.Approach), breakIndex = 0, low = 0;
        HealthRetry retry = HealthRetry.None;
        for (int i = 0; i < chart.Objects.Count; i++)
        {
            Work(); var o = chart.Objects[i]; int excluded = 0;
            if (breakIndex < chart.Breaks.Count)
            {
                var b = chart.Breaks[breakIndex];
                if (b.Start >= previousEnd && b.End <= o.Start)
                {
                    excluded = chart.Format >= 8 ? unchecked(b.End - previousEnd) : unchecked(b.End - b.Start);
                    breakIndex++; // at most one, even when there are several breaks in the gap
                }
            }
            LastExcludedGap = excluded; LastBreaksConsumed = breakIndex;
            LastGapLoss = Rate * (double)unchecked(unchecked(o.Start - previousEnd) - excluded);
            state.Subtract(LastGapLoss);
            previousEnd = o.End;
            if (state.H <= l) { Rate *= .96; preRetries++; retry = HealthRetry.PreObject; break; }
            double d = Rate * (double)unchecked(o.End - o.Start), overflow = Math.Max(0, d - state.H);
            state.Subtract(d);
            if (o.Kind == ScoreObjectKind.Slider)
            {
                for (int k = 0; k < o.RepeatSubsetCount + 2; k++) { Work(); state.ApplyCalibration(64, chart.Hp); }
                for (int k = 0; k < o.ScheduleCount - o.RepeatSubsetCount - 1; k++) { Work(); state.ApplyCalibration(8, chart.Hp); }
            }
            else if (o.Kind == ScoreObjectKind.Spinner)
                for (int k = 0; k < o.SpinnerRequirement; k++) { Work(); state.ApplyCalibration(8192, chart.Hp); }
            if (overflow > 0 && state.H - overflow <= l) { Rate *= .96; preRetries++; retry = HealthRetry.DurationOverflow; break; }
            bool boundary = i == chart.Objects.Count - 1 || chart.Objects[i + 1].NewCombo == true;
            state.ApplyCalibration(boundary ? 1028 : 1024, chart.Hp);
            if (boundary && state.H < u && ++low > 2)
            {
                B *= 1.07; G *= 1.03; groupRetries++; retry = HealthRetry.ThirdLowGroup; break;
            }
            snapshots[i] = state.H; // What an earlier try wrote further on stays, as in the original.
        }
        if (retry == HealthRetry.None && state.H < e)
        {
            Rate *= .94; B *= 1.01; G *= 1.01; endRetries++; retry = HealthRetry.FinalTarget;
        }
        LastMean = (state.A - 200) / (double)chart.Objects.Count; // also worked out when this try failed
        if (retry == HealthRetry.None && LastMean < w)
        {
            Rate *= .96; B *= 1.02; G *= 1.01; balanceRetries++; retry = HealthRetry.Balance;
        }
        LastH = state.H; LastA = state.A; LastRetry = retry;
        if (!double.IsFinite(Rate) || !double.IsFinite(B) || !double.IsFinite(G) || Rate <= 0)
            throw new System.IO.InvalidDataException("Working out the health drain gave a number that is not finite.");
        return retry;
    }
    public HealthCalibrationResult Run(HealthChart chart, int trialLimit = MaxTrials)
    {
        for (int n = 0; n < trialLimit; n++)
            if (Trial(chart) == HealthRetry.None)
                return new(Rate, B, G, Trials, Array.AsReadOnly((double[])snapshots.Clone()), preRetries, groupRetries, endRetries, balanceRetries);
        throw new System.IO.InvalidDataException("Working out the health drain took too many tries.");
    }
    private void Work()
    {
        if (++work > MaxWork) throw new System.IO.InvalidDataException("Working out the health drain took too many steps.");
    }
}

public readonly record struct HealthEligibility(int Time, int PreviousTime, int FirstStart, int LastEnd, int Approach,
    int Marker, int ClockState, int Format, int? QueueHead = null, bool Special = false, int SpecialUntil = 0,
    bool Recorded = false, int RecordedUntil = 0)
{
    public bool Evaluate()
    {
        if (Special && PreviousTime <= SpecialUntil) return false;
        if (Recorded && RecordedUntil >= PreviousTime) return false;
        if (Time < unchecked(FirstStart - Approach)) return false;
        if (Time > LastEnd) return false;
        if (Marker >= 0 || ClockState == 0) return false;
        return QueueHead is null || Time <= QueueHead.Value || Format < 8;
    }
}
public enum HealthFailure { NotChecked, Healthy, Suppressed, Recovery, Latched, AlreadyLatched }
public readonly record struct HealthFailureGates(bool NoFail = false, bool Relax = false, bool Relax2 = false,
    bool Recorded = false, bool RecordedContinuation = false, bool Special = false)
{
    public bool Suppress => NoFail || Relax || Relax2 || (Recorded && !RecordedContinuation) || Special;
}
public readonly record struct HealthFrame(int Time, int PreviousTime, double CorrectedDelta, double HostElapsed,
    double HostScale, int ClockState, bool ClearFill, bool SelectedSpinner, bool Paused, HealthEligibility LateEligibility);

public sealed class OrdinaryHealth
{
    public HealthState State { get; }
    public HealthCalibrationResult Calibration { get; }
    public HealthChart Chart { get; }
    public bool Eligible { get; private set; }
    public bool Failed { get; private set; }
    public int? FailureTime { get; private set; }
    public bool Recovering { get; private set; }
    public int RecoveryCount { get; private set; }
    public HealthFailure LastFailure { get; private set; }
    public int ResultEvents { get; private set; }
    public double LastPassiveLoss { get; private set; }
    public int Marker { get; private set; } // 0 until an object starts: health drains from the first object on, not from its appearance
    public int? QueueHead => queue.Count == 0 ? null : queue.Peek();
    private readonly Queue<int> queue = new();
    public OrdinaryHealth(HealthChart chart, HealthCalibrationResult calibration, int fillOffset = 0, GameMods mods = GameMods.None, double? clockRate = null)
    {
        double speed = clockRate ?? ModRules.ClockRate(mods);
        Chart = chart; Calibration = calibration;
        // The calibrated drain rate is scaled by 0.75 under Half Time.
        State = new(speed < 1 ? calibration.Rate * speed : calibration.Rate, calibration.B, calibration.G);
        int first = chart.Objects[0].Start, from = fillOffset > 0 ? -fillOffset : 0;
        double slope = .02;
        if (first * slope < 200)
        {
            int denominator = unchecked(first + fillOffset);
            if (denominator <= 0) throw new System.IO.InvalidDataException("The health bar's first fill has no length.");
            slope = 200 / (double)denominator;
        }
        else if (first > 10000) from = unchecked(first - 10000);
        if (speed > 1) slope *= speed; // The first filling is 1.5x faster under Double Time.
        State.ConfigureFill(from, slope, true); State.Reset(); // the drain rate and the filling stay
        int[] ends = chart.Objects.Select(o => o.End).ToArray();
        foreach (var b in chart.Breaks)
        {
            // Only breaks that start after the first object's start (and end after the clock at loading) are queued.
            if (b.Start <= first) continue;
            int midpoint = unchecked(b.Start + unchecked(b.End - b.Start) / 2);
            int index = Array.BinarySearch(ends, midpoint); if (index < 0) index = ~index;
            index--;
            if (index < 0) throw new System.IO.InvalidDataException("Unsupported original break predecessor index; no repair.");
            queue.Enqueue(ends[index]);
        }
    }
    public void ApplyResultHp(int raw, bool clearFill)
    {
        if (State.ApplyPlain(raw, Chart.Hp, clearFill)) ResultEvents++;
    }
    public HealthFailure CheckFailure(int time, HealthFailureGates gates = default)
    {
        if (State.H > 0 || double.IsNaN(State.H)) return LastFailure = HealthFailure.Healthy;
        if (gates.Suppress) return LastFailure = HealthFailure.Suppressed;
        if (RecoveryCount > 0) { BeginRecovery(); return LastFailure = HealthFailure.Recovery; }
        if (Failed) return LastFailure = HealthFailure.AlreadyLatched;
        // Only notes that the play failed; what happens then is up to the caller.
        Failed = true; FailureTime = time;
        return LastFailure = HealthFailure.Latched;
    }
    public void SupplyRecoveryCount(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        RecoveryCount = count; // Easy's extra chances; 0 without it
    }
    public void BeginRecovery()
    {
        if (RecoveryCount <= 0) throw new InvalidOperationException("No supplied recovery count.");
        if (State.H < 160)
        {
            State.Add(160, true);
            State.ConfigureFill(State.FillFrom, .07999999821186066, true);
        }
        Recovering = true; RecoveryCount--;
        // Stopping the song for the recovery is up to the caller.
    }
    public void Frame(HealthFrame frame)
    {
        if (frame.Paused) return;
        AdvanceState(frame);
        Eligible = frame.LateEligibility.Evaluate();
    }
    public void FrameWithPreparedCandidates(HealthFrame frame)
    {
        if (frame.Paused) return;
        AdvanceState(frame);
        UpdateBreakState(frame.Time, Chart.Objects.Select(o => o.Start));
        Eligible = (frame.LateEligibility with { Marker = Marker, QueueHead = QueueHead }).Evaluate();
    }
    private void AdvanceState(HealthFrame frame)
    {
        PassiveStep(frame.PreviousTime, frame.Time, frame.SelectedSpinner, Eligible, frame.ClearFill);
        State.Smooth(frame.Time, frame.CorrectedDelta, frame.HostElapsed, frame.HostScale, frame.ClockState, Recovering);
        if (Recovering && State.V > State.H - 5) Recovering = false;
        // Draining alone never fails a play: that is only looked at when a note is judged.
    }
    // One step of the drain: rate x elapsed whole milliseconds, x0.25 when the
    // current object is a spinner; a negative elapsed time raises health without the upper clamp.
    public void PassiveStep(int previousTime, int time, bool spinner, bool active, bool clearFill = true)
    {
        LastPassiveLoss = 0;
        if (!active) return;
        LastPassiveLoss = (State.Rate / 1.0) * (double)unchecked(time - previousTime);
        LastPassiveLoss *= spinner ? (double).25f : (double)1f;
        State.Subtract(LastPassiveLoss, clearFill);
    }
    public void UpdateBreakState(int time, IEnumerable<int> candidateStarts)
    {
        bool active = Chart.Breaks.Any(b => b.Start <= time && time <= b.End);
        if (active)
        {
            Marker = time;
            // Breaks that are over leave the queue only while in a break.
            while (queue.Count > 0 && queue.Peek() < time) queue.Dequeue();
        }
        if (Marker >= 0 && candidateStarts.Any(s => s <= time && s >= Marker)) Marker = -1;
    }
}
