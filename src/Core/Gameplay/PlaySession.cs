using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

public sealed class PlayObject(MapObject source)
{
    public MapObject Source { get; } = source;
    public int Index => Source.Index;
    public int Start { get; } = source.Start;
    public int End { get; } = source.End;
    public ScoreObjectKind Kind => Source.Kind;
    public CircleState? Head { get; internal init; } // the circle itself, or the slider's first circle
    public SliderState? Slider { get; internal init; }
    public SpinnerState? Spinner { get; internal init; }
    public bool Done { get; internal set; }
    public double PerMinute { get; internal set; }
    public Vector2 Position => Head?.Definition.Position ?? SpinnerState.DisplayCenter;
    internal int Stack => Source.Circle?.StackHeight ?? Source.Slider?.Head.StackHeight ?? 0;
    internal bool Broken { get; set; } // Strict Tracking: let go once, so its end is lost
}

// What the screen shows about a play. Every call says what just happened, at the session's current time.
public interface IPlayView
{
    void HeadJudged(PlayObject o, bool hit);
    void Judged(PlayObject o, string name, int points);
    void Settled(PlayObject o); // after score and health of a finished object are written
    void Shaken(PlayObject o);
    void TrackingChanged(PlayObject o, bool tracking);
    void TickPassed(PlayObject o, int time);
    void SpinnerMoved(PlayObject o, float turned);
    void SpinnerBonus(PlayObject o, int points);
    void ComboBroken(int combo);
    void HealthGained(double target);
}

// One play of a map, frame by frame, in the original's order: clicks, current object, active objects, slider and
// spinner input, object updates and late judgements, health. A frame may cover any length of time; nothing is slowed down
// or repeated for it. It uses the scoring, slider and spinner parts of CircleSession.cs.
public sealed class PlaySession
{
    public Beatmap Map { get; }
    public IReadOnlyList<PlayObject> Objects { get; }
    public ScoreLedger Ledger { get; }
    public OrdinaryHealth? Health { get; }
    private readonly LazerHealth? lazer; private int lives; // "oh lazer"
    public double? HealthShare => lazer?.Value ?? Health?.State.H / 200;
    public string? HealthProblem { get; }
    public IPlayView? View { get; set; }
    public int Now { get; private set; }
    public PlayObject? Current { get; private set; } // the one slider or spinner that takes input
    public bool SpinnerClose { get; private set; }   // a spinner starts within 150 ms: pausing waits
    public int Preempt { get; }
    public int Window300 { get; }
    public int Window100 { get; }
    public int Window50 { get; }
    public float HitRadius { get; }
    public int LastEnd { get; }
    public int Judged { get; private set; }
    public ushort Gekis { get; private set; }
    public ushort Katus { get; private set; }
    public bool Failed { get; private set; }
    public GameMods Mods => mods; // with Score V2 where the map brings it along
    public int MostCombo { get; } // the longest combo this map allows
    public bool Perfect => Ledger.MaximumCombo >= MostCombo;
    public bool ScoreChanged { get; private set; } // in the last frame: the original stores a replay frame then
    public int ShownScore { get; private set; }    // what the score display heads for; follows with the input step
    public float ShownAccuracy { get; private set; } = 1;
    public IReadOnlyList<(int Time, int Error)> HitErrors => hitErrors;
    public readonly List<(int Time, float Health)> HealthCurve = []; // a point per finished object, for the results graph

    // Sounds, same meaning as in CircleSession.
    public event Action<CircleDefinition>? CircleSound;
    public event Action<SliderSoundEvent>? SliderSound;
    public event Action<SliderState, bool>? SliderLoop; // true: keep sliding, false: stop
    public event Action<SpinnerState, SpinnerSoundStage>? SpinnerSound;
    public event Action? NoSliderHeld;

    private readonly PlayObject[] objects;
    private readonly List<(int, int)> hitErrors = [];
    private readonly HeldInput input = new();
    private readonly GameMods mods;
    private readonly bool v2, relax, pilot, safe; // safe: can not fail
    private int from, to = -1;           // active objects: objects[from..to]
    private int lastUpdate, lastSample;  // song times of the previous frame and of the previous 60 Hz sample
    private int? lastInput;
    private int hundreds, fifties;       // 100s and 50s or misses in the running combo group
    private readonly MapChange rules;
    public Drift? Drift { get; }         // where the notes are, if not where the map puts them

    // A click counts when it is less than this many ms off.
    public static (int For300, int For100, int For50) WindowsOf(Beatmap map)
    {
        double od = ModRules.Adjust(map.OverallDifficulty, ModRules.HardRockOther, map.Mods);
        return (range(od, 80, 50, 20), range(od, 140, 100, 60), range(od, 200, 150, 100));
    }

    public PlaySession(Beatmap map, ScoreConfiguration? scoring = null)
    {
        Map = map; mods = map.Mods; rules = map.Change ?? new();
        // The original switches Score V2 on by itself for maps of 7000 objects and more, whose old scores would not fit.
        if (map.Circles.Count + map.Sliders.Count + map.Spinners.Count >= 7000) mods |= GameMods.ScoreV2;
        v2 = (mods & GameMods.ScoreV2) != 0; relax = (mods & GameMods.Relax) != 0; pilot = (mods & GameMods.Autopilot) != 0;
        safe = (relax || pilot) && !rules.LazerHealth || (mods & (GameMods.NoFail | GameMods.Autoplay)) != 0;
        double ar = ModRules.Adjust(map.ApproachRate, ModRules.HardRockOther, mods), od = ModRules.Adjust(map.OverallDifficulty, ModRules.HardRockOther, mods);
        double cs = ModRules.Adjust(map.CircleSize, ModRules.HardRockCircleSize, mods);
        Preempt = range(ar, 1800, 1200, 450); (Window300, Window100, Window50) = WindowsOf(map);
        HitRadius = (float)(64.0 * (1 - 0.699999988079071 * ((cs - 5.0) / 5.0))) / 2f * 1.0004099607467651f;
        var items = MapObject.Build(map);
        Objects = objects = items.Select(o =>
        {
            var slider = o.Slider == null ? null : new SliderState(o.Slider);
            var p = new PlayObject(o) { Head = o.Circle == null ? slider?.Head : new CircleState(o.Circle), Slider = slider, Spinner = o.Spinner == null ? null : new SpinnerState(o.Spinner, od, mods, map.ClockRate) };
            if (p.Spinner is { } s) s.Sound += (state, stage) => SpinnerSound?.Invoke(state, stage);
            return p;
        }).ToArray();
        if (objects.Length == 0) throw new InvalidDataException("The map has no objects.");
        Ledger = new ScoreLedger(scoring ?? (v2 ? scoreV2() : ScoreConfiguration.FromBeatmap(map)));
        LastEnd = objects[^1].End;
        Drift = Drift.Of(map, objects, Preempt, HitRadius);
        MostCombo = objects.Sum(o => 1 + (o.Slider?.Checkpoints.Count ?? 0));
        try
        {
            var chart = HealthChart.FromObjects(map, Preempt, items);
            Health = new(chart, new HealthCalibration().Run(chart), mods: mods, clockRate: map.ClockRate);
            if ((mods & GameMods.Easy) != 0 && (mods & GameMods.SuddenDeath) == 0) Health.SupplyRecoveryCount(map.Change?.Lives ?? 2);
        }
        catch (InvalidDataException e) { HealthProblem = e.Message; }
        if (rules.LazerHealth)
        {
            lazer = new(ModRules.Adjust(map.ScoreMetadata?.Hp ?? 5, ModRules.HardRockOther, map.Mods), objects, map.HealthSource?.Breaks ?? [], rules.HeadCounts);
            if ((mods & GameMods.Easy) != 0 && (mods & GameMods.SuddenDeath) == 0) lives = rules.Lives ?? 2;
        }
    }

    // The combo part of a perfect play, added up in the original's order: first every circle, repeat and end, then the ticks.
    private ScoreConfiguration scoreV2()
    {
        double part = 0; int combo = 0;
        foreach (var o in objects)
        {
            if (o.Slider is { } s)
            {
                int ends = s.Definition.Traversals + 1, ticks = s.Checkpoints.Count - s.Definition.Traversals;
                for (int i = 0; i < ends; i++) part += 30 * (1.0 + ++combo / 10.0);
                for (int i = 0; i < ticks; i++) part += 10 * (1.0 + ++combo / 10.0);
                part += 300 * (1.0 + combo / 10.0);
            }
            else part += 300 * (1.0 + ++combo / 10.0);
        }
        return new(0, ScorePolicy.ScoreV2) { MostComboPart = part, Results = objects.Length, Factor = ModRules.ScoreV2Multiplier(mods) };
    }

    private static int range(double d, double a, double b, double c) => (int)(d > 5 ? b + (c - b) * (d - 5) / 5 : d < 5 ? b - (b - a) * (5 - d) / 5 : b);

    // One frame. buttons: 1 = left, 2 = right (a key and its mouse button are one). sample: the 60 Hz frame on which the
    // original reads spinners and stores replays. elapsed: real milliseconds since the previous frame. inputStep: false
    // between the stored frames of a replay, when the original holds no new input.
    public void Frame(int now, Vector2 cursor, int buttons, bool sample, double elapsed, bool running = true, bool inputStep = true)
    {
        ScoreChanged = false;
        Now = now;
        Drift?.Move(now, now - lastUpdate, cursor, from, to);
        input.Publish(buttons);
        // One click per newly pressed side, against the objects that were active in the previous frame.
        if (!Failed && !relax && input.LeftNew) click(cursor);
        if (!Failed && !relax && input.RightNew) click(cursor);

        Current = Failed ? null : Holder(now); SpinnerClose = false;
        for (int i = from; i <= to && !Failed; i++)
            if (objects[i].Kind == ScoreObjectKind.Spinner && Math.Abs(objects[i].Start - now) < 150) SpinnerClose = true;
        findActive(now);

        if (inputStep && (lastInput == null || lastInput <= now))
        {
            lastInput = now;
            if (Current?.Slider is { } slider) track(Current, slider, cursor);
            else if (Current?.Spinner is { } spinner && sample) spin(Current, spinner, cursor, relax ? 1 : buttons);
            ShownScore = Ledger.Score; ShownAccuracy = Ledger.AccuracyFraction;
        }
        if (sample) lastSample = now;

        int passed = now - lastUpdate;
        for (int i = from; i <= to; i++)
        {
            update(objects[i], passed, running);
            judgeLate(objects[i]);
        }
        if (Current?.Slider is not { Tracking: true }) NoSliderHeld?.Invoke();
        input.ConsumeEdges();

        if (lazer != null)
        {
            lazer.Drain(lastUpdate, now);
            Health?.State.Assign(lazer.Value * 200);
        }
        else if (Health is { } health) // also after failing: the bar runs empty during the fail animation
        {
            var eligible = new HealthEligibility(now, lastUpdate, objects[0].Start, LastEnd, Preempt, health.Marker, running ? 1 : 0, health.Chart.Format, health.QueueHead);
            health.FrameWithPreparedCandidates(new(now, lastUpdate, passed, elapsed, elapsed / (1000.0 / 60), running ? 1 : 0, ClearFill: true, SelectedSpinner: Current?.Spinner != null, Paused: false, eligible));
            if (((mods & GameMods.SuddenDeath) != 0 || Map.Change?.TargetSeed != null) && Ledger.NMiss > 0) health.State.Assign(0);
        }
        lastUpdate = now;
        // Relax clicks by itself, wherever the cursor is, for every circle that is due within 12 ms or late.
        if (relax && !Failed)
            for (int i = from; i <= to; i++)
                if (objects[i] is { Done: false, Head.Result: Judgement.Pending } due && due.Start - now < 12) click(cursor);
    }

    // The original searches its list, which is sorted by start, for an END time. The same steps are done here because on
    // maps with overlapping objects the result depends on them. Objects that ended more than one approach time ago are
    // left out: after a freeze longer than that they are never judged at all.
    private void findActive(int now)
    {
        int low = 0, high = objects.Length - 1, wanted = now - Preempt, found = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1), end = objects[middle].End;
            if (end == wanted) { found = middle; break; }
            if (end < wanted) low = middle + 1; else high = middle - 1;
        }
        from = found >= 0 ? found : low;
        if (from == objects.Length) { to = from - 1; return; }
        to = from;
        while (to < objects.Length - 1 && objects[to].Start <= now + Preempt) to++;
    }

    // The slider or spinner that a frame at this time would give its input to: always only one.
    internal PlayObject? Holder(int now)
    {
        for (int i = from; i <= to; i++)
            if (objects[i] is var o && o.Start != o.End && o.Start <= now && (o.End >= now || !o.Done)) return o;
        return null;
    }

    // The note that a click at this time and place would hit, if any.
    internal PlayObject? Target(Vector2 cursor, int now) => taker(cursor, now, out bool free) is { } o && free && o.Head?.Result == Judgement.Pending ? o : null;

    // The note that takes a click. free: false when it takes it without being hit, by the stacked rule or because it is not its turn.
    private PlayObject? taker(Vector2 cursor, int now, out bool free)
    {
        free = false;
        if (rules.LazerOrder) return lazerTaker(cursor, now, out free);
        float reach = pilot ? 100 : HitRadius; // Autopilot forgives where the cursor is, not when the click comes
        for (int i = from; i <= to; i++)
        {
            var o = objects[i];
            if (o.Done || o.Start - Preempt > now || o.Start + Window50 < now || !under(o, cursor, now, reach)) continue;
            // In the original's order.
            if (o.Kind == ScoreObjectKind.Circle && i > from && objects[i - 1] is { Done: false } before && before.Stack > 0 && before.Kind != ScoreObjectKind.Spinner &&
                now >= before.Start - Preempt && now <= before.End + 240) return null;
            bool blocked = false;
            for (int k = from; k < i && !blocked; k++) blocked = !objects[k].Done && objects[k].End + 3 < o.Start;
            free = !blocked && Math.Abs(o.Start - now) < (pilot ? 200 : 400);
            return o; // also when the first object under the cursor is a spinner: it takes the click
        }
        return null;
    }

    // Depth makes far notes smaller, so the cursor is brought back to where the map would have it.
    private bool under(PlayObject o, Vector2 cursor, int now, float reach) =>
        Vector2.DistanceSquared(Drift == null ? cursor : Drift.At(o.Index, now).Back(cursor), o.Position) <= reach * reach;

    // lazer's order (oh lazer): a judged note is out of the way, and a note is open once the last one before it is judged or due.
    private PlayObject? lazerTaker(Vector2 cursor, int now, out bool free)
    {
        free = false; PlayObject? before = null;
        for (int i = from; i <= to; i++)
        {
            var o = objects[i];
            if (o.Head?.Result != Judgement.Pending) continue;
            if (o.Start - Preempt <= now && o.Start + Window50 >= now && under(o, cursor, now, pilot ? 100 : HitRadius))
            {
                while (before != null && before.Start >= o.Start) before = objects.Take(before.Index).Skip(from).LastOrDefault(p => p.Head?.Result == Judgement.Pending);
                free = (before == null || now >= before.Start) && Math.Abs(o.Start - now) < (pilot ? 200 : 400);
                return o;
            }
            before = o;
        }
        return null;
    }

    // lazer's order: a hit gives up every earlier note that is still open.
    private void skipBefore(PlayObject o)
    {
        for (int i = from; i < o.Index; i++)
        {
            var p = objects[i];
            if (p.Head?.Result != Judgement.Pending || p.Start >= o.Start) continue;
            if (p.Slider is { } slider) judgeHead(p, slider, true); else judgeCircle(p, true);
        }
    }

    private void click(Vector2 cursor)
    {
        if (taker(cursor, Now, out bool free) is not { } o) return;
        if (!free) { View?.Shaken(o); return; }
        if (o.Kind == ScoreObjectKind.Circle) { judgeCircle(o); if (o.Head!.Result != Judgement.Miss) hitErrors.Add((Now, Now - o.Start)); }
        else if (o.Slider is { } slider && slider.Head.Result == Judgement.Pending)
        {
            slider.RememberedMask = relax ? 0 : input.LeftNew ? 1 : 2;
            if (judgeHead(o, slider)) { Current = o; hitErrors.Add((Now, Now - o.Start)); }
        }
        if (rules.LazerOrder && o.Head?.Result is not (null or Judgement.Pending or Judgement.Miss)) skipBefore(o);
    }

    private Judgement classify(int start) => Math.Abs(Now - start) is var off && off < Window300 ? Judgement.Hit300 : off < Window100 ? Judgement.Hit100 : off < Window50 ? Judgement.Hit50 : Judgement.Miss;

    private void judgeCircle(PlayObject o, bool miss = false)
    {
        var circle = o.Head!;
        circle.Result = miss ? Judgement.Miss : classify(o.Start); circle.JudgedAt = Now;
        o.Done = true;
        bool hit = circle.Result != Judgement.Miss;
        if (hit) CircleSound?.Invoke(circle.Definition);
        View?.HeadJudged(o, hit);
        whole(o, ScoreEventKind.CircleWhole, code(circle.Result));
    }

    private bool judgeHead(PlayObject o, SliderState slider, bool miss = false)
    {
        slider.Head.Result = miss ? Judgement.Miss : classify(o.Start); slider.Head.JudgedAt = Now;
        bool hit = slider.Head.Result != Judgement.Miss;
        if (hit) sliderSound(slider, SliderSoundKind.Head, 0, -1);
        View?.HeadJudged(o, hit);
        emit(o, ScoreEventKind.SliderHead, hit ? 64 : -262144);
        return hit;
    }

    private bool lastOfCombo(PlayObject o) => o.Index == objects.Length - 1 || objects[o.Index + 1].Source.NewCombo;

    private static int code(Judgement j) => j switch { Judgement.Hit300 => 1024, Judgement.Hit100 => 512, Judgement.Hit50 => 256, _ => -131072 };

    private void update(PlayObject o, int passed, bool running)
    {
        if (o.Slider is { } slider)
        {
            if (running && slider.Audio.Advance(slider.Definition, Now, slider.Tracking, 1, () => SliderLoop?.Invoke(slider, true), () => SliderLoop?.Invoke(slider, false)) is { } sound)
            {
                sliderSound(slider, sound.Kind, sound.Index, sound.ScheduleIndex);
                View?.TickPassed(o, slider.Definition.Checkpoints[sound.ScheduleIndex].Time);
            }
        }
        else if (o.Spinner is { } spinner && !o.Done && Now >= o.Start)
        {
            double keep = Math.Pow(0.9, passed / SpinnerState.InitialInterval);
            o.PerMinute = o.PerMinute * keep + (1 - keep) * (Math.Abs(spinner.SmoothedMotion) * 1000) / (Math.PI * 2) * 60;
            double before = spinner.VisualRotation;
            spinner.Integrate(Now, passed);
            double turned = spinner.VisualRotation - before;
            View?.SpinnerMoved(o, (float)(turned / Map.ClockRate));
        }
    }

    private void judgeLate(PlayObject o)
    {
        switch (o.Kind)
        {
            case ScoreObjectKind.Circle:
                if (!o.Done && o.Start + Window50 < Now) judgeCircle(o);
                break;
            case ScoreObjectKind.Slider:
                if (o.Slider!.Head.Result == Judgement.Pending && o.Start + Window50 < Now)
                {
                    judgeHead(o, o.Slider);
                    // Quirk of the original: a first circle that runs out of time passes the same function as a finished
                    // object, so on the last object of a combo it already forgets the combo's 100s and 50s.
                    if (lastOfCombo(o)) hundreds = fifties = 0;
                }
                if (!o.Done && o.End <= Now) endSlider(o, o.Slider);
                break;
            default:
                if (o.Done || o.End >= Now) break;
                o.Done = true;
                o.Spinner!.Complete(Now);
                whole(o, ScoreEventKind.SpinnerFinal, o.Spinner.FinalRaw);
                break;
        }
    }

    private void endSlider(PlayObject o, SliderState slider)
    {
        o.Done = true;
        SliderLoop?.Invoke(slider, false);
        int good = (slider.Head.Result is Judgement.Pending or Judgement.Miss ? 0 : 1) + slider.SuccessfulCheckpoints;
        double ratio = good / (double)(slider.Checkpoints.Count + 1);
        if (ratio > 0 && (!rules.TailSound || slider.Checkpoints.Count == 0 || slider.Checkpoints[^1].Succeeded == true)) sliderSound(slider, SliderSoundKind.AggregateEdge, SliderAudioProgress.AggregateEdge(o.Start, o.End, slider.Definition.Samples?.EdgeSounds.Count ?? 0, Now), -1);
        // Score V2: not better than what the first circle was worth.
        bool full = !v2 || slider.Head.Result == Judgement.Hit300, half = !v2 || slider.Head.Result is Judgement.Hit300 or Judgement.Hit100;
        slider.Result = ratio == 1 && full ? Judgement.Hit300 : ratio >= 0.5 && half ? Judgement.Hit100 : ratio > 0 ? Judgement.Hit50 : Judgement.Miss;
        if (rules.HeadCounts && slider.Head.Result is not (Judgement.Pending or Judgement.Miss)) slider.Result = slider.Head.Result;
        whole(o, ScoreEventKind.SliderAggregate, code(slider.Result));
    }

    // Holding a slider: at most one due tick, repeat or end per frame.
    private void track(PlayObject o, SliderState slider, Vector2 cursor)
    {
        if (o.Done) return;
        if (Drift != null) cursor = Drift.At(o.Index, Now).Back(cursor);
        float radius = HitRadius * (slider.Tracking ? 2.4f : 1f);
        bool held = relax || input.For(slider), inside = held && Vector2.DistanceSquared(cursor, slider.Definition.RequiredPosition(Now)) < radius * radius;
        if (inside && !slider.Tracking) { slider.EntryTime = Now; slider.Tracking = true; View?.TrackingChanged(o, true); }
        int due = 0, count = slider.Checkpoints.Count, raw = 0, at = slider.ProcessedCheckpoints;
        while (due < count && slider.Checkpoints[due].Definition.Time <= Now) due++;
        if (at < due)
        {
            var point = slider.Checkpoints[at];
            bool good = inside && slider.EntryTime <= point.Definition.Time && !(o.Broken && at == count - 1);
            if (good) { slider.SuccessfulCheckpoints++; raw = due == count ? 128 : due % (count / slider.Definition.Traversals) == 0 ? 64 : 8; }
            else { slider.FailedCheckpoints++; raw = slider.ProcessedCheckpoints == count ? -524288 : -262144; }
            point.Succeeded = good; point.RawResult = raw; point.JudgedAt = Now;
        }
        if (!inside && slider.Tracking && slider.ProcessedCheckpoints < count) {
            slider.Tracking = false; View?.TrackingChanged(o, false);
            if (rules.Strict && !o.Broken && Now >= o.Start) { o.Broken = true; emit(o, ScoreEventKind.SliderInterior, -262144, at, SliderCheckpointKind.Interior); }
        }
        if (raw == 0) return;
        var role = slider.Checkpoints[at].Definition.Kind;
        emit(o, role == SliderCheckpointKind.Interior ? ScoreEventKind.SliderInterior : ScoreEventKind.SliderRepeatOrTerminal, raw, at, role);
    }

    private void spin(PlayObject o, SpinnerState spinner, Vector2 cursor, int buttons)
    {
        if (o.Done) return;
        double since = lastSample > 0 ? Now - lastSample : SpinnerState.InitialInterval;
        int raw = spinner.SampleCursor(cursor, SpinnerState.DisplayCenter, Now, since, buttons != 0);
        if (raw == 16384) View?.SpinnerBonus(o, 1000 * (spinner.Observation.Count - (spinner.Required + 3)) / 2);
        emit(o, ScoreEventKind.SpinnerProgress, raw, spinner.Observation.Count);
    }

    private void sliderSound(SliderState slider, SliderSoundKind kind, int index, int schedule) =>
        SliderSound?.Invoke(new(slider.Definition, kind, index, schedule, Now, slider.Definition.BallPosition(Now).X));

    // A finished object. The last one of a combo gets the geki, katu or mu mark, which decides the picture and the health
    // gained; the score uses the plain value.
    private void whole(PlayObject o, ScoreEventKind kind, int raw)
    {
        Judged++;
        if ((mods & GameMods.Perfect) != 0 && (raw is 512 or 256)) raw = -131072;
        if (raw == 512) hundreds++; else if (raw is 256 or -131072) fifties++;
        int mark = 0;
        if (lastOfCombo(o))
        {
            bool open = false;
            if (o.Kind != ScoreObjectKind.Spinner)
                for (int i = o.Index; i >= 0 && !open && !(objects[i].Done && objects[i].Source.NewCombo); i--) open = !objects[i].Done;
            if (raw > 0) mark = hundreds == 0 && fifties == 0 && !open ? 4 : fifties == 0 && !open ? 2 : 1;
            hundreds = fifties = 0;
        }
        string name = raw switch { 1024 => "hit300", 512 => "hit100", 256 => "hit50", _ => "hit0" };
        View?.Judged(o, name + (mark == 4 ? "g" : mark == 2 ? "k" : ""), raw switch { 1024 => 300, 512 => 100, 256 => 50, _ => 0 });
        if (mark == 4) Gekis++; else if (mark == 2) Katus++;
        emit(o, kind, raw, mark: mark);
        View?.Settled(o);
    }

    private void emit(PlayObject o, ScoreEventKind kind, int raw, int sequence = 0, SliderCheckpointKind? role = null, int mark = 0)
    {
        if (raw == 0) return;
        ScoreChanged = true;
        int combo = Ledger.CurrentCombo;
        Ledger.Apply(new(new(o.Index, o.Kind, o.Start, o.End), sequence, kind, raw, true, o.Kind == ScoreObjectKind.Slider, Ledger.Configuration.Policy, role), () =>
        {
            if (lazer != null) { lazerResult(o, kind, raw); return; }
            if (Health is not { } health) return;
            double before = health.State.H;
            health.ApplyResultHp(raw | (raw > 0 ? mark : 0), clearFill: true);
            if (health.State.H > before) View?.HealthGained(health.State.H);
            // A finished object notes the share of the health a perfect play has at it; missed ticks note nothing.
            if ((kind is ScoreEventKind.CircleWhole or ScoreEventKind.SliderAggregate or ScoreEventKind.SpinnerFinal) && health.Calibration.Snapshots[o.Index] is > 0 and var full) HealthCurve.Add((Now, (float)Math.Min(1, health.State.H / full)));
        });
        if (Ledger.CurrentCombo == 0 && raw < 0 && raw != -524288)
        {
            View?.ComboBroken(combo);
            if ((mods & GameMods.SuddenDeath) != 0 || Map.Change?.TargetSeed != null) empty();
        }
        else if (raw == -524288 && Map.Change is { FailOnTail: true } && (mods & GameMods.SuddenDeath) != 0) empty();
        if (lazer == null && Health is { Failed: false } h && h.CheckFailure(Now, new(NoFail: safe)) == HealthFailure.Latched) Failed = true;
    }

    private void empty()
    {
        Health?.State.Assign(0);
        if (lazer == null) return;
        lazer.Empty();
        if (!safe) Failed = true;
    }

    // Slider heads that need accuracy count as a note of their own; the finished slider then only closes the combo.
    private void lazerResult(PlayObject o, ScoreEventKind kind, int raw)
    {
        var plain = raw switch { 1024 => HealthResult.Great, 512 => HealthResult.Ok, 256 => HealthResult.Meh, _ => HealthResult.Miss };
        var result = kind switch
        {
            ScoreEventKind.CircleWhole or ScoreEventKind.SpinnerFinal => plain,
            ScoreEventKind.SliderAggregate => !rules.HeadCounts ? plain : raw > 0 ? HealthResult.NothingHit : HealthResult.Nothing,
            ScoreEventKind.SpinnerProgress => raw == 16384 ? HealthResult.SpinnerBonus : HealthResult.SpinnerTurn,
            ScoreEventKind.SliderHead when rules.HeadCounts => o.Slider!.Head.Result switch { Judgement.Hit300 => HealthResult.Great, Judgement.Hit100 => HealthResult.Ok, Judgement.Hit50 => HealthResult.Meh, _ => HealthResult.Miss },
            // a lost end costs no health when the head needs accuracy
            _ => raw == -524288 && rules.HeadCounts ? HealthResult.TailMiss : raw < 0 ? HealthResult.PartMiss : raw == 8 ? HealthResult.TickHit : HealthResult.PartHit,
        };
        bool whole = kind is ScoreEventKind.CircleWhole or ScoreEventKind.SliderAggregate or ScoreEventKind.SpinnerFinal;
        double before = lazer!.Value;
        if (lazer.Apply(whole && (o.Index == 0 || o.Source.NewCombo), result, whole && raw > 0 && lastOfCombo(o)) && !safe)
        {
            if (lives > 0) { lives--; lazer.Refill(); } else Failed = true;
        }
        Health?.State.Assign(lazer.Value * 200);
        if (lazer.Value > before) View?.HealthGained(lazer.Value * 200);
        if (whole) HealthCurve.Add((Now, (float)lazer.Value));
    }
}
