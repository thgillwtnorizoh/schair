using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Vector2 = System.Numerics.Vector2;

namespace Ohno.Game.Play;

public enum TrailStyle { Skin, Smooth, Off }
public enum RainbowStyle { Off, Time, Movement, Trail }

// The skin's cursor with its trail, the same on every screen.
public sealed class CursorView
{
    private readonly ISkin skin;
    private readonly float size;
    private readonly IReadOnlyList<SkinPicture> part, ripplePic;
    private readonly Sprite cursor, middle;
    private readonly List<(Vector2 At, double Born, float Turn, float Hue)> trail = [];
    private readonly List<(Vector2 At, double Born)> ripples = [];
    private Vector2 trailEnd, last;
    private double grown, hue, removed; // hue: 0 to 1, once around the colours
    private int wasDown;
    public Func<Sprite>? Fresh { get; set; } // where a sprite for one picture comes from, as new; a game that keeps its sprites gives old ones
    private Sprite fresh() => Fresh?.Invoke() ?? new Sprite();
    public bool Ripples { get; set; }
    public int Taps { get; set; } // buttons that went down since the last picture, also when they are up again (Auto taps a circle within one moment)
    // The player's own taste; as they stand here everything is the skin's.
    public TrailStyle Trail { get; set; }
    public float TrailLength { get; set; } = 1;
    public Rgb Tint { get; set; } = Rgb.White;
    public Rgb TrailTint { get; set; } = Rgb.White;
    public double Refused { get; set; } // 1 = the cursor is red
    // The cursor and its trail go through all colours: with time, with the way the cursor makes, or along the trail as well.
    public RainbowStyle Rainbow { get; set; }
    public float RainbowSpeed { get; set; } = 1; // 1 = once around in 4 seconds, or in 2000 osu! pixels
    public const string Dot = "ohno-soft-dot"; // a skin reader that has this picture (soft, round, white) can draw the smooth trail
    public const string Ring = "ohno-soft-ring"; // the same for a ripple, where no skin has a picture of its own
    private readonly IReadOnlyList<SkinPicture> dot;

    private static Rgb colourOf(double hue)
    {
        byte part(double shift) { double h = (hue + shift) % 1; if (h < 0) h++; return (byte)Math.Round(255 * Math.Clamp(Math.Abs(h * 6 - 3) - 1, 0, 1)); }
        return new(part(0), part(2 / 3.0), part(1 / 3.0));
    }

    // The colour a tenth of the circle further back; grey and white stay as they are.
    private static Rgb beside(Rgb c)
    {
        double high = Math.Max(c.R, Math.Max(c.G, c.B)), low = Math.Min(c.R, Math.Min(c.G, c.B)), span = high - low;
        if (span == 0) return c;
        double h = (high == c.R ? (c.G - c.B) / span : high == c.G ? 2 + (c.B - c.R) / span : 4 + (c.R - c.G) / span) / 6;
        var pure = colourOf(h - 0.1);
        byte mix(byte v) => (byte)Math.Round(low + v / 255.0 * span);
        return new(mix(pure.R), mix(pure.G), mix(pure.B));
    }

    private static float soft(float from, float to, float x) { x = Math.Clamp((x - from) / (to - from), 0, 1); return x * x * (3 - 2 * x); }

    public CursorView(ISkin skin, double size, bool skinOnly, bool ripples = false)
    {
        this.skin = skin; this.size = (float)size; Ripples = ripples;
        // With "always use the skin's cursor" the map's is left out. The middle comes only from where the cursor comes from: a skin with
        // its own cursor and no middle has none, it does not get the default one.
        int sources = skinOnly ? (int)(SkinSource.Default | SkinSource.User) : 7;
        IReadOnlyList<SkinPicture> one(string name, int from) => skin.Find(name, from) is { } p ? [p] : [];
        part = one("cursortrail", sources);
        dot = one(Dot, (int)SkinSource.Default);
        ripplePic = one("cursor-ripple", sources) is { Count: > 0 } own ? own : one("menu-osu-shockwave", (int)SkinSource.Default) is { Count: > 0 } wave ? wave : one(Ring, (int)SkinSource.Default);
        cursor = new Sprite { Field = SpriteField.Screen, Frames = one("cursor", sources), Origin = skin.Settings.CursorCentre ? SpriteOrigin.Centre : SpriteOrigin.TopLeft };
        middle = new Sprite { Field = SpriteField.Screen, Frames = cursor.Frames.Count == 0 ? [] : one("cursormiddle", (int)cursor.Frames[0].Source), Origin = cursor.Origin };
    }

    public void Clear() { trail.Clear(); removed = 0; ripples.Clear(); wasDown = 0; }

    public void Draw(List<Sprite> to, double wall, double elapsed, Vector2 at, bool pressed, int buttons = -1)
    {
        // as stable: one for every button newly pressed, also while the other one is held; its size does not follow the cursor's
        if (buttons < 0) buttons = pressed ? 1 : 0;
        if (Ripples && (Taps | buttons & ~wasDown) != 0 && ripplePic.Count > 0) ripples.Add((at, wall));
        wasDown = buttons; Taps = 0;
        if (ripples.Count > 0)
        {
            ripples.RemoveAll(r => wall - r.Born >= 700);
            foreach (var r in ripples)
            {
                float t = (float)((wall - r.Born) / 700);
                float ease = 1 - (1 - t) * (1 - t);
                { var s = fresh(); s.Frames = ripplePic; s.Field = SpriteField.Screen; s.Position = r.At; s.Scale = 0.05f + 0.45f * ease; s.Additive = true; s.Alpha = 0.2f * (1 - t); to.Add(s); }
            }
        }
        if (skin.Settings.CursorExpand) grown = Math.Clamp(grown + (pressed ? elapsed : -elapsed) / 100, 0, 1);
        float scale = (1 + 0.3f * (float)(grown * (2 - grown))) * size;
        if (Rainbow == RainbowStyle.Movement) hue += Math.Min(Vector2.Distance(last, at), 1000) / 2000 * RainbowSpeed;
        else if (Rainbow != RainbowStyle.Off) hue += Math.Clamp(elapsed, 0, 100) / 4000 * RainbowSpeed;
        hue %= 1; last = at;
        // How far a piece of the trail is behind the cursor, 0 to 1, matters only for the colours along the trail.
        Rgb shade(float born, float behind) => Rainbow switch
        {
            RainbowStyle.Off => TrailTint, RainbowStyle.Trail => colourOf(hue - 0.5 * behind), _ => colourOf(born),
        };
        if (Trail == TrailStyle.Smooth && dot.Count > 0) ribbon(to, elapsed, at, shade);
        else if (Trail != TrailStyle.Off && part.Count > 0 && part[0].Width >= 5)
        {
            if (middle.Frames.Count > 0) // a trail without gaps, half a second long
            {
                float gap = part[0].Width * 0.625f * scale / 2.5f, way = Vector2.Distance(trailEnd, at);
                if (trail.Count == 0 && way > 200) { trailEnd = at; way = 0; }
                int count = (int)(way / gap);
                for (int i = 0; i < Math.Min(count, 2048); i++) trail.Add((Vector2.Lerp(trailEnd, at, i * gap / way), wall, 0, (float)hue));
                if (count > 0) trailEnd = Vector2.Lerp(trailEnd, at, count * gap / way);
                double life = 500 * TrailLength;
                trail.RemoveAll(t => wall - t.Born >= life);
                foreach (var t in trail) { var s = fresh(); s.Frames = part; s.Field = SpriteField.Screen; s.Position = t.At; s.Scale = scale; s.Additive = true; s.Colour = shade(t.Hue, (float)((wall - t.Born) / life)); s.Alpha = (float)(1 - (wall - t.Born) / life); to.Add(s); }
            }
            else
            {
                if (trail.Count == 0 || wall - trail[^1].Born >= 1000.0 / 60) trail.Add((at, wall, skin.Settings.CursorTrailRotate ? cursor.Rotation : 0, (float)hue));
                double life = 150 * TrailLength;
                trail.RemoveAll(t => wall - t.Born >= life);
                foreach (var t in trail) { var s = fresh(); s.Frames = part; s.Field = SpriteField.Screen; s.Origin = cursor.Origin; s.Position = t.At; s.Scale = scale; s.Rotation = t.Turn; s.Colour = shade(t.Hue, (float)((wall - t.Born) / life)); s.Alpha = (float)(1 - (wall - t.Born) / life); to.Add(s); }
            }
        }
        else trail.Clear();
        var tint = Rainbow == RainbowStyle.Off ? Tint : colourOf(hue);
        cursor.Colour = middle.Colour = new(tint.R, (byte)(tint.G * (1 - Refused)), (byte)(tint.B * (1 - Refused)));
        cursor.Position = middle.Position = at; cursor.Scale = scale; middle.Scale = size;
        cursor.Rotation = skin.Settings.CursorRotate ? (float)(wall % 10000 / 10000 * Math.PI * 2) : 0;
        if (cursor.Frames.Count > 0) to.Add(cursor);
        if (middle.Frames.Count > 0) to.Add(middle);
    }

    // The smooth trail, in the manner of danser's: round dots so close that they make one ribbon. It loses a share of its dots with
    // time and not by their age, so a long trail catches up fast and a short one slowly; it gets thinner towards its end and fades
    // only in the last third. A wider, fainter ribbon of a neighbouring colour lies below. 480-high units are osu! pixels.
    private void ribbon(List<Sprite> to, double elapsed, Vector2 at, Func<float, float, Rgb> shade)
    {
        const float gap = 1.5f; const int most = 1400;
        float way = Vector2.Distance(trailEnd, at);
        if (trail.Count == 0) { if (way > 200) { trailEnd = at; way = 0; } removed = 0; }
        int count = (int)(way / gap), skip = Math.Max(0, count - most);
        var from = trailEnd;
        for (int i = skip + 1; i <= count; i++) trail.Add((trailEnd = Vector2.Lerp(from, at, i * gap / way), 0, 0, (float)hue));
        removed += (trail.Count + 3) * Math.Clamp(elapsed, 0, 100) / 360 / TrailLength;
        int gone = Math.Min(trail.Count, Math.Max((int)removed, trail.Count - most));
        removed -= (int)removed; trail.RemoveRange(0, gone);
        for (int layer = 0; layer < 2; layer++)
        {
            bool glow = layer == 0; int n = trail.Count, first = glow ? 0 : n / 10; // the inner one is a tenth shorter
            for (int i = first; i < n; i++)
            {
                float along = (i - first + 1f) / (n - first); // 0 at the end, 1 at the cursor
                var colour = shade(trail[i].Hue, 1 - (i + 1f) / n);
                { var s = fresh(); s.Frames = dot; s.Field = SpriteField.Screen; s.Position = trail[i].At; s.Colour = glow ? beside(colour) : colour; s.Scale = (glow ? 26 : 16) * size / dot[0].Width * (0.4f + 0.6f * soft(0, 1, along)); s.Alpha = (glow ? 0.08f : 0.45f) * soft(0, 1 / 3f, along); to.Add(s); }
            }
        }
    }
}
