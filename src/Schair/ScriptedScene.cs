using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Rendering;
using Ohno.Game.Audio;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// Tells the scene what happens to the notes while there is no real input yet. perfect ("wow!"): every note hits itself exactly on
// time. Otherwise nothing is pressed and everything is missed. All moments are sorted once, so a map with many notes costs nothing extra.
public sealed class ScriptedScene
{
    private const float turn_per_ms = 0.05f; // radians: 477 turns a minute
    private enum What { SpinnerStart, Head, Tick, End }
    private readonly record struct Moment(int Time, What What, SceneObject Object, int Number = 0);

    private readonly PlayfieldScene scene; private readonly bool perfect; private readonly CoreMap map; private readonly PlaySounds? sounds;
    private const int late = 200; // ms: notes that lie further back when time jumps ahead stay silent
    private const int frame = 16;
    private int shownAt = int.MinValue;
    private bool heard;
    private readonly List<Moment> moments = [];
    private readonly List<(SceneObject Object, double Needed, SpinnerProgressObservation Turns)> spinning = [];
    private readonly List<(SceneObject Object, SliderAudioProgress Audio)> sliding = [];
    private int next, last = int.MinValue;

    public ScriptedScene(CoreMap map, PlayfieldScene scene, bool perfect, PlaySounds? sounds = null, ScoreConfiguration? scoring = null)
    {
        if (scoring != null) Ledger = new ScoreLedger(scoring);
        this.sounds = perfect ? sounds : null; this.sounds?.Reset(); this.map = map; this.scene = scene; this.perfect = perfect;
        foreach (var o in scene.Objects)
        {
            int miss = (int)Math.Floor(o.Start + (double)scene.MissAfter) + 1;
            switch (o.Kind)
            {
                case SceneKind.Circle: moments.Add(new(perfect ? o.Start : miss, What.End, o)); break;
                case SceneKind.Slider:
                    moments.Add(new(perfect ? o.Start : Math.Min(miss, Math.Max(o.End, o.Start)), What.Head, o));
                    if (perfect) points(o);
                    moments.Add(new(Math.Max(o.End, o.Start), What.End, o));
                    break;
                default:
                    moments.Add(new(o.Start, What.SpinnerStart, o)); moments.Add(new(Math.Max(o.End, o.Start), What.End, o)); break;
            }
        }
        moments = moments.OrderBy(m => m.Time).ThenBy(m => m.Object.Index).ThenBy(m => m.What).ToList();
    }

    private void points(SceneObject o)
    {
        foreach (var (time, number) in ScoreModes.Payable(o.Slider!, o.Start, o.End)) { moments.Add(new(time, What.Tick, o, number)); Points++; }
    }

    public bool Over => next == moments.Count;
    public int Points { get; private set; } // of all sliders: with one for each note, the longest combo there is

    // Stable's score for what happens here: the same events in the same order as in a real play.
    public ScoreLedger? Ledger { get; }
    private void count(SceneObject o, ScoreEventKind kind, int raw, int number = 0, SliderCheckpointKind? role = null)
    {
        if (!perfect || Ledger == null || raw == 0) return;
        var type = o.Kind switch { SceneKind.Circle => ScoreObjectKind.Circle, SceneKind.Slider => ScoreObjectKind.Slider, _ => ScoreObjectKind.Spinner };
        Ledger.Apply(new(new(o.Index, type, o.Start, o.End), number, kind, raw, true, type == ScoreObjectKind.Slider, Ledger.Configuration.Policy, role));
    }

    private void tick(SceneObject o, int number)
    {
        int all = o.Slider!.Checkpoints.Count, each = Math.Max(1, all / Math.Max(1, o.Slider.Traversals)); bool last = number == all - 1, turn = (number + 1) % each == 0;
        var role = o.Slider.Checkpoints[number].Kind;
        count(o, role == SliderCheckpointKind.Interior ? ScoreEventKind.SliderInterior : ScoreEventKind.SliderRepeatOrTerminal, last ? 128 : turn ? 64 : 8, number, role);
    }

    public void AdvanceTo(int now)
    {
        while (next < moments.Count && moments[next].Time <= now)
        {
            int time = moments[next].Time; heard = sounds != null && now - (long)time <= late;
            // Once per frame of 60 a second, as in a real play: a full step for every tick of a giant slider took ten times real time.
            if (time >= shownAt + (long)frame) scene.Advance(shownAt = time);
            spin(time);
            for (; next < moments.Count && moments[next].Time == time; next++) happen(moments[next], time);
        }
        heard = sounds != null;
        scene.Advance(shownAt = now); spin(now); slide(now);
    }

    // Once per frame, as in a real play: ticks and turns of the sliders under way, and the sound of the ball.
    private void slide(int now)
    {
        if (sounds == null) return;
        foreach (var (o, audio) in sliding)
        {
            var slider = o.Slider!; float x = slider.BallPosition(now).X;
            SliderAudioSelection? due = null;
            try { due = audio.Advance(slider, now, true, 1, () => sounds.Loop(slider, true, now), () => sounds.Loop(slider, false, now)); }
            catch (InvalidDataException) { } // a slider whose length cannot be divided: silent
            if (due != null) sounds.Slider(new(slider, due.Kind, due.Index, due.ScheduleIndex, now, x));
        }
        if (sliding.Count == 0) sounds.NoSliderHeld();
    }

    private void turned(SceneObject o, int needed, SpinnerProgressObservation turns, float progress)
    {
        // Turn by turn, so that the score does not depend on the frame rate.
        for (int at = turns.CachedInteger + 1; at < (int)progress; at++) count(o, ScoreEventKind.SpinnerProgress, turns.Observe(at, needed), turns.Count);
        if (!heard) { count(o, ScoreEventKind.SpinnerProgress, turns.Observe(progress, needed), turns.Count); return; }
        void say(SpinnerSoundStage stage) => sounds!.Spinner(o.SpinnerSource!, turns.Count, needed, SpinnerState.DisplayCenter, stage);
        int raw = turns.Observe(progress, needed, () => say(SpinnerSoundStage.ObservedChange), () => say(SpinnerSoundStage.Bonus));
        count(o, ScoreEventKind.SpinnerProgress, raw, turns.Count);
        say(SpinnerSoundStage.Motion);
    }

    private void spin(int now)
    {
        if (now <= last) return;
        foreach (var (o, needed, turns) in spinning)
        {
            int passed = now - Math.Max(last, o.Start);
            if (passed <= 0) continue;
            if (perfect)
            {
                float progress = (float)((now - o.Start) * turn_per_ms / Math.PI);
                scene.SpinnerMoved(o, now, turn_per_ms * passed, (float)(progress / needed), 477);
                turned(o, (int)needed, turns, progress);
            }
            else scene.SpinnerMoved(o, now, 0, 0, 0);
        }
        last = now;
    }

    private void happen(Moment m, int now)
    {
        var o = m.Object;
        switch (m.What)
        {
            case What.SpinnerStart:
                double needed = o.End <= o.Start ? 1 : Math.Max(1, new SpinnerState(o.SpinnerSource!, ModRules.Adjust(map.OverallDifficulty, ModRules.HardRockOther, map.Mods)).Required);
                spinning.Add((o, needed, new())); break;
            case What.Head: head(o, now); break;
            case What.Tick: scene.TickTaken(o, now); tick(o, m.Number); break;
            case What.End:
                if (o.Kind == SceneKind.Spinner) { spinning.RemoveAll(s => s.Object == o); scene.SpinnerEnded(o, now); }
                else head(o, now);
                ended(o, now);
                count(o, o.Kind switch { SceneKind.Circle => ScoreEventKind.CircleWhole, SceneKind.Slider => ScoreEventKind.SliderAggregate, _ => ScoreEventKind.SpinnerFinal }, 1024);
                scene.Judged(o, perfect ? "hit300" : "hit0", perfect ? 300 : 0, now); break;
        }
    }

    private void head(SceneObject o, int now)
    {
        if (o.HeadDone) return;
        scene.HeadJudged(o, perfect, now);
        if (!perfect || o.Kind != SceneKind.Slider) return;
        count(o, ScoreEventKind.SliderHead, 64);
        scene.TrackingStarted(o, now);
        if (sounds == null) return;
        var audio = new SliderAudioProgress();
        try { audio.Advance(o.Slider!, o.Start - 1, true, 1); } catch (InvalidDataException) { }
        sliding.Add((o, audio));
        if (heard) sounds.Slider(new(o.Slider!, SliderSoundKind.Head, 0, -1, now, o.Slider!.BallPosition(now).X));
    }

    private void ended(SceneObject o, int now)
    {
        if (sounds == null) return;
        if (o.Kind == SceneKind.Circle) { if (heard) sounds.Circle(o.Circle!); return; }
        if (o.Kind == SceneKind.Slider)
        {
            sliding.RemoveAll(s => s.Object == o); var slider = o.Slider!;
            sounds.Loop(slider, false, now);
            if (heard) sounds.Slider(new(slider, SliderSoundKind.AggregateEdge, SliderAudioProgress.AggregateEdge(o.Start, o.End, slider.Samples?.EdgeSounds.Count ?? 0, now), -1, now, slider.BallPosition(now).X));
            return;
        }
        sounds.Spinner(o.SpinnerSource!, 1, 1, SpinnerState.DisplayCenter, SpinnerSoundStage.Cleanup);
        if (heard) sounds.Spinner(o.SpinnerSource!, 1, 1, SpinnerState.DisplayCenter, SpinnerSoundStage.PositiveCompletion);
    }
}
