using System.Numerics;
using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Rendering;
using osu.Game.Rulesets.Scoring;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// Runs schair's rules (stable's judgement, score and health) for one play and tells the scene what happened. The rules only run
// forward, so a new scene (other skin or window, going back in a replay) starts them anew and feeds them the same frames again.
public sealed class LivePlay(CoreMap map) : IPlayView
{
    private readonly List<Step> history = [];
    public readonly Tally Tally = new(); // what the play came to so far; light, so it may outlive the play
    public IReadOnlyList<Step> Steps => history; // a player's own play
    // Every note has its result. Going back and playing on to the end tells it again.
    public Action? Ended;
    // A timed click just hit (not told when known input is fed again): when, how far off, what it was worth.
    public Action<int, int, HitResult>? Clicked;
    private bool again;
    private int judged;
    private PlayfieldScene scene = null!;
    private int sceneTime;
    private LazerSounds? sounds;
    private (HitResult Result, int Time)?[] results = [];

    // What the scene was told so far. Another scene (other skin) can be told the same without running the rules again.
    public sealed class Story
    {
        private readonly List<(int Time, Action<PlayfieldScene> Tell)> events = [];
        public void Add(int time, Action<PlayfieldScene> tell) { lock (events) events.Add((time, tell)); }

        // Tells everything from number `next` on, also what is added meanwhile, and gives the number to go on with.
        public int TellTo(PlayfieldScene scene, int next, ref int shownAt, CancellationToken stop = default)
        {
            while (!stop.IsCancellationRequested)
            {
                (int Time, Action<PlayfieldScene> Tell)[] more;
                lock (events) more = events.GetRange(next, Math.Min(events.Count - next, 4096)).ToArray();
                if (more.Length == 0) break;
                foreach (var (time, tell) in more)
                {
                    if (stop.IsCancellationRequested) return next;
                    if (time >= shownAt + 16L) scene.Advance(shownAt = time); // as in ScriptedScene: every tick alone would take far too long
                    tell(scene); next++;
                }
            }
            return next;
        }
    }

    public Story Told { get; private set; } = new();

    public PlaySession? Session { get; private set; } // null: the map has no notes
    public bool Fed => history.Count > 0;
    public string? Problem { get; private set; }

    // keep: the player's own input is fed again up to the same moment; a replay is read again from its start instead.
    public void Start(PlayfieldScene into, bool keep, LazerSounds? with)
    {
        scene = into; sounds?.Hits.Detach(); sounds = null; Told = new(); Bubbles.Clear(); closed = false; judged = 0; // what is fed again below was already heard
        try { Session = new PlaySession(map) { View = this }; results = new (HitResult, int)?[Session.Objects.Count]; Tally.Follow(Session); }
        catch (InvalidDataException e) { Session = null; Problem = e.Message; return; }
        if (keep) { again = true; foreach (var step in history) run(step, true); again = false; } else history.Clear();
        if ((sounds = with) != null) sounds.Hits.Attach(Session);
    }

    // Goes on in another scene with other sounds; the rules, and so the score, notice nothing.
    public void Change(PlayfieldScene into, int told, int shownAt, LazerSounds? with)
    {
        Told.TellTo(into, told, ref shownAt);
        scene = into; sounds?.Hits.Detach(); sounds = with;
        if (Session != null) sounds?.Hits.Attach(Session);
    }

    // The clock was wrong and is now back at an earlier time: what was played after it never happened. Start must follow.
    public void Forget(int after) => history.RemoveAll(s => s.Time > after);

    public void Feed(int time, Vector2 cursor, int buttons, bool sample, double elapsed, bool inputStep = true)
    {
        var step = new Step(time, cursor, buttons, sample, elapsed);
        // After failing the rules only run on for the fall of the notes; the play itself, and so its replay, is over.
        if (Session is { Failed: true }) { run(step, inputStep); return; }
        history.Add(step); run(step, inputStep);
        if (Session is not { } now) return;
        if (now.ScoreChanged) history[^1] = step with { Changed = true };
        Tally.Follow(now);
        if (judged >= results.Length) { judged = int.MinValue; Ended?.Invoke(); }
    }

    private void run(Step s, bool inputStep)
    {
        scene.Advance(sceneTime = s.Time);
        Session?.Frame(s.Time, s.Cursor, s.Buttons & 3, s.Sample, s.Elapsed, inputStep: inputStep);
        if (!closed && Session != null && s.Time >= Session.LastEnd + (long)after_last) close(s.Time);
    }

    // The original ends a play by the clock, this long after the last note, and does not ask whether every note was judged. Its
    // search skips notes that ended long ago (after a stall, or where notes overlap), so some never are. lazer instead waits for
    // a result for every note and would never end: those notes count as missed for lazer only; stable's score stays.
    private const int after_last = 3000;
    private bool closed;
    private void close(int now)
    {
        closed = true; int left = 0;
        for (int i = 0; i < results.Length; i++) if (results[i] == null) { results[i] = (HitResult.Miss, now); judged++; left++; }
        if (left > 0) osu.Framework.Logging.Logger.Log($"schair: {left} notes were never judged and count as missed");
    }

    // What a note was worth, once it is judged. While lazer goes back in time, later results do not count yet.
    public HitResult? ResultOf(int index, double now) => index < results.Length && results[index] is { } r && r.Time <= now ? r.Result : null;

    private void tell(PlayObject o, Action<PlayfieldScene, SceneObject> what)
    {
        int index = o.Index; void said(PlayfieldScene s) => what(s, s.Objects[index]);
        Told.Add(sceneTime, said); said(scene);
    }

    // What was hit or missed, for the mod Bubbles.
    public List<Bubble> Bubbles { get; } = [];
    private void bubble(PlayObject o, System.Numerics.Vector2 at, bool hit)
    {
        int now = Session!.Now;
        Bubbles.Add(new(now, Session.Drift is { } d ? d.At(o.Index, now).Of(at) : at, o.Index, hit, Session.Ledger.CurrentCombo));
    }

    // The values are taken now, not when the story is told again.
    void IPlayView.HeadJudged(PlayObject o, bool hit) { int now = Session!.Now; bubble(o, o.Position, hit); tell(o, (s, x) => s.HeadJudged(x, hit, now)); if (hit && !again && HitErrors.Of(o) is { } click) Clicked?.Invoke(now, click.Error, click.Result); }
    void IPlayView.Judged(PlayObject o, string name, int points)
    {
        int now = Session!.Now; bool spinner = o.Spinner != null; var place = Session.Drift?.At(o.Index, now);
        if (spinner) bubble(o, o.Position, points > 0);
        else if (o.Slider is { } slider) bubble(o, slider.Definition.BallPosition(o.End), slider.Checkpoints.Count == 0 || slider.Checkpoints[^1].Succeeded == true);
        tell(o, (s, x) => { if (place is { } p) x.EndPosition = p.Of(x.EndPosition); if (spinner) s.SpinnerEnded(x, now); s.Judged(x, name, points, now); });
        if (results[o.Index] == null) judged++;
        results[o.Index] = (name.StartsWith("hit300") ? HitResult.Great : name.StartsWith("hit100") ? HitResult.Ok : name.StartsWith("hit50") ? HitResult.Meh : HitResult.Miss, now);
    }
    void IPlayView.Settled(PlayObject o) { }
    void IPlayView.Shaken(PlayObject o) { int now = Session!.Now; tell(o, (s, x) => s.Shake(x, now)); }
    void IPlayView.TrackingChanged(PlayObject o, bool tracking) { int now = Session!.Now; tell(o, (s, x) => { if (tracking) s.TrackingStarted(x, now); else s.TrackingLost(x, now); }); }
    void IPlayView.TickPassed(PlayObject o, int time) { bubble(o, o.Slider!.Definition.BallPosition(time), true); tell(o, (s, x) => s.TickTaken(x, time)); }
    void IPlayView.SpinnerMoved(PlayObject o, float turned)
    {
        var p = o.Spinner!; int now = Session!.Now, count = p.Observation.Count, required = p.Required; var share = Math.Abs(p.Progress) / p.Required; var speed = o.PerMinute;
        tell(o, (s, x) => s.SpinnerMoved(x, now, turned, share, speed, count, required));
    }
    void IPlayView.SpinnerBonus(PlayObject o, int points) { int now = Session!.Now; tell(o, (s, x) => s.SpinnerBonus(x, points, now)); }
    void IPlayView.ComboBroken(int combo) { if ((map.Mods & (GameMods.Relax | GameMods.Autopilot)) == 0) sounds?.ComboBroken(combo); }
    void IPlayView.HealthGained(double target) { }
}
