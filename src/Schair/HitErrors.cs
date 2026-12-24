using System.Reflection;
using Ohno.CircleGame.Gameplay;
using osu.Framework.Logging;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Screens.Play.HUD.HitErrorMeters;
using CoreJudgement = Ohno.CircleGame.Gameplay.Judgement;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// Stable's hit windows in lazer's words. Stable counts whole milliseconds and needs an error below the number.
public sealed class StableWindows(int great, int ok, int meh) : HitWindows
{
    public StableWindows(CoreMap map) : this(PlaySession.WindowsOf(map)) { }
    public StableWindows((int Great, int Ok, int Meh) w) : this(w.Great, w.Ok, w.Meh) { }
    public override bool IsHitResultAllowed(HitResult result) => result is HitResult.Great or HitResult.Ok or HitResult.Meh or HitResult.Miss;
    public override void SetDifficulty(double difficulty) { }
    public override double WindowFor(HitResult result) => result switch { HitResult.Great => great, HitResult.Ok => ok, HitResult.Meh => meh, _ => 400 };
}

// Never played. lazer measures an error from a note's end and only when the note is over, which is wrong for sliders and up to a
// frame late for circles. So the real notes have no windows, and each timed click (circle or slider head) is told with this one.
public sealed class TimedNote : OhnoHitObject
{
    public TimedNote(HitWindows windows, double start = 0) { StartTime = start; HitWindows = windows; }
}

public static class HitErrors
{
    // The click on a circle or a slider's head that hit it: how far off (early is negative) and what it was worth alone.
    public static (int Error, HitResult Result)? Of(PlayObject o)
    {
        if (o.Head is not { } head) return null; // a spinner
        HitResult? worth = head.Result switch { CoreJudgement.Hit300 => HitResult.Great, CoreJudgement.Hit100 => HitResult.Ok, CoreJudgement.Hit50 => HitResult.Meh, _ => null };
        return worth is { } result ? (head.JudgedAt - o.Start, result) : null;
    }

    private static readonly FieldInfo? listeners = typeof(JudgementProcessor).GetField("NewJudgement", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? raw = typeof(JudgementResult).GetProperty("RawTime", BindingFlags.Instance | BindingFlags.NonPublic);
    private static bool complained;

    // Tells the hit error meters only: for everything else in lazer the note itself is the result.
    public static void Mark(ScoreProcessor score, TimedNote note, int error, HitResult result)
    {
        if (listeners == null || raw == null)
        {
            if (!complained) Logger.Log("schair: this lazer keeps its results elsewhere, the hit error bar stays empty");
            complained = true; return;
        }
        if (listeners.GetValue(score) is not Action<JudgementResult> all) return;
        JudgementResult? told = null;
        foreach (var one in all.GetInvocationList())
        {
            if (one.Target is not HitErrorMeter) continue;
            if (told == null) { told = new JudgementResult(note, note.CreateJudgement()) { Type = result }; raw.SetValue(told, (double?)(note.StartTime + error)); }
            ((Action<JudgementResult>)one)(told);
        }
    }
}
