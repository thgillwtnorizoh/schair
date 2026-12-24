using System.Numerics;
using Ohno.CircleGame.Rendering;

namespace Ohno.Ruleset;

// lazer's mod Transform: every note comes in from a point beside its place, and that point turns from note to note.
// Only the pictures move; where and when a note must be hit stays the same. Spinners stay in the middle.
public class Swirl
{
    private readonly Dictionary<Sprite, (Vector2 From, int Start)> ways = [];
    private readonly int preempt;

    public Swirl(PlayfieldScene scene)
    {
        preempt = scene.Preempt;
        float distance = (preempt - PlayfieldScene.FadeIn) / 2f, angle = 0;
        foreach (var o in scene.Objects)
        {
            var from = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * distance;
            if (o.Kind != SceneKind.Spinner) foreach (var s in o.Sprites) ways[s] = (from, o.Start);
            angle += PlayfieldScene.FadeIn / 1000f;
        }
    }

    public Vector2 At(Sprite s, int now)
    {
        if (!ways.TryGetValue(s.CopyOf ?? s, out var way) || now >= way.Start) return default;
        float done = Math.Clamp((now - (way.Start - preempt - 1)) / (preempt + 1f), 0, 1);
        return way.From * ((1 + MathF.Cos(MathF.PI * done)) / 2);
    }
}
