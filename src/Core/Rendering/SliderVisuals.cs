namespace Ohno.CircleGame.Rendering;

// Slider appearance over time, without Hidden, snaking sliders on (the game's default setting). Checked
// against times measured on the running original. start = slider start (head hit time).
public static class SliderVisuals
{
    // The manager's second approach value: approach x 2 / 3, computed in single precision and truncated.
    public static int TwoThirds(int preempt) => (int)(preempt * 2f / 3f);

    // Body (and head) opacity: the same fixed 400 ms fade as circles, from start - preempt.
    public static double BodyAlpha(double time, int start, int preempt) =>
        Math.Clamp((time - (start - preempt)) / CircleVisuals.FadeIn, 0, 1);

    // Snaking: drawn length = fraction x path length, fraction = (now - (start - preempt)) / (preempt / 3), capped at 1,
    // in single precision.
    public static double SnakeFraction(double time, int start, int preempt)
    {
        if (preempt <= 0) return 1;
        return Math.Clamp((float)(time - (start - preempt)) / ((float)preempt / 3f), 0f, 1f);
    }

    // First-pass tick: fades in over 150 ms from halfway between start and the tick, minus 2/3 preempt (int maths).
    public static int FirstPassTickAppear(int tick, int start, int preempt) => (tick - start) / 2 + start - TwoThirds(preempt);
    public const int FirstPassTickFade = 150;

    // Later-pass tick: fades in over the 200 ms that end halfway between its pass start and the tick.
    public static int LaterTickAppear(int tick, int passStart) => passStart + (tick - passStart) / 2 - LaterTickFade;
    public const int LaterTickFade = 200;

    public const int ArrowFade = 150;

    // Head, body, ticks and arrows also follow the circles' dim-until-start-400 step (CircleVisuals.Brightness).

}
