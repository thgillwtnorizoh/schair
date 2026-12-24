namespace Ohno.CircleGame.Rendering;

// Hit-circle appearance over time, without Hidden. Checked against curves measured
// from the running original. All times are game milliseconds; start = the circle's hit time.
public static class CircleVisuals
{
    // The fade-in always takes 400 ms, whatever the approach rate is.
    public const int FadeIn = 400;

    // Body (circle, overlay, number) opacity: 0 -> 1 over FadeIn from start - preempt; after the 100 window it fades
    // to 0 by the 50 window (unhit circles).
    public static double BodyAlpha(double time, int start, int preempt, int window100, int window50)
    {
        if (time > start + window100)
            return Math.Clamp(1.0 - (time - start - window100) / (window50 - window100), 0, 1);
        return Math.Clamp((time - (start - preempt)) / FadeIn, 0, 1);
    }

}
