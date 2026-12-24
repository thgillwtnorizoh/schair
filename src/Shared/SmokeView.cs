using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Vector2 = System.Numerics.Vector2;

namespace Ohno.Game.Play;

// The original's cursor smoke: puffs of the skin's picture along the way of the cursor while the key is held. They fade in
// 4 seconds; when the key goes up, or the line closes to a shape, the whole line lights up once more from its start and fades in 8.
// Goes by real time, lies above the notes and below the interface. Places are in 480-high units.
public sealed class SmokeView(ISkin skin)
{
    private sealed class Puff { public Vector2 At; public double Born, Lit = double.NaN; public float Turn, Turning; }

    private readonly IReadOnlyList<SkinPicture> part = skin.Find("cursor-smoke", 7) is { } p ? [p] : [];
    private readonly List<Puff> all = [], line = [];
    private Vector2? end; // of the line that is being drawn
    private const int most = 8192; // the original has no limit; far more than 4 seconds of a hand's movement

    public void Clear() { all.Clear(); line.Clear(); end = null; }

    // pixel: the size of one window pixel in these units
    public void Draw(List<Sprite> to, Func<Sprite> fresh, double wall, Vector2 at, bool held, float pixel)
    {
        if (part.Count == 0) return;
        if (held && float.IsFinite(at.X + at.Y)) draw(wall, at, pixel);
        else if (!held && end != null) { light(wall); end = null; }

        all.RemoveAll(x => double.IsNaN(x.Lit) ? wall - x.Born >= 4000 : wall - x.Lit >= 8000);
        foreach (var x in all)
        {
            float alpha = 0.6f * (1 - (float)((wall - x.Born) / 4000));
            if (wall >= x.Lit) { float t = (float)((wall - x.Lit) / 8000); alpha = 1 - t * t; }
            if (alpha <= 0) continue;
            float turned = 1 - (float)Math.Clamp((wall - x.Born) / 500, 0, 1);
            var s = fresh(); s.Frames = part; s.Field = SpriteField.Screen; s.Origin = SpriteOrigin.Centre; s.Position = x.At;
            s.Scale = 0.5f; s.Additive = true; s.Alpha = alpha; s.Rotation = x.Turn + x.Turning * (1 - turned * turned);
            to.Add(s);
        }
    }

    private void draw(double wall, Vector2 at, float pixel)
    {
        if (end == at) return;
        float gap = Math.Max(2 * pixel, part[0].Width * 0.625f / 4), way = end is { } e ? Vector2.Distance(e, at) : 0;
        var from = end is { } old ? old + (at - old) / way * Math.Min(way, gap) : at;
        int count = Math.Clamp((int)(way / gap), 1, 2048);
        for (int i = 0; i < count; i++)
        {
            var puff = new Puff { At = Vector2.Lerp(from, at, (float)i / count), Born = wall, Turn = Random.Shared.NextSingle() * 10, Turning = Random.Shared.NextSingle() * 0.5f - 0.25f };
            all.Add(puff); line.Add(puff); end = puff.At;
        }
        if (all.Count > most) all.RemoveRange(0, all.Count - most);
        if (line.Count > 50 && Vector2.Distance(line[0].At, line[^1].At) < 10 * pixel) light(wall);
    }

    private void light(double wall)
    {
        int n = 0;
        foreach (var x in line) if (wall - x.Born < 4000) x.Lit = wall + 2 * n++;
        line.Clear();
    }
}
