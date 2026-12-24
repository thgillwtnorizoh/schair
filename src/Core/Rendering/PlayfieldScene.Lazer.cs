using System.Globalization;
using System.Numerics;
using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Skins;

namespace Ohno.CircleGame.Rendering;

// One picture of a spinner drawn the way lazer's own skins do. The steps are always: in, stay, out; then the entry's scale and way.
internal sealed class LazerPiece(Sprite sprite, Vector2 offset, float unit, bool centre)
{
    public readonly Sprite Sprite = sprite;
    public readonly Vector2 Offset = offset, Home = sprite.Position - offset;
    public readonly float Unit = unit;
    public readonly bool Centre = centre;

    public void Show(float alpha)
    {
        var steps = Sprite.Steps;
        steps[1] = steps[1] with { From = alpha, To = alpha };
        steps[2] = steps[2] with { From = alpha };
    }

    public void Place(float scale, float turn)
    {
        Sprite.Steps.RemoveAll(s => s.Kind is StepKind.Scale or StepKind.Move);
        Sprite.Scale = Unit * scale; Sprite.Position = Home + Offset * scale; Sprite.Rotation = turn;
    }
}

internal sealed class LazerSpinner
{
    public readonly List<LazerPiece> All = [];
    public LazerPiece? Back, Fill, Ticks, Ring, RingFull, SideLeft, SideRight, GrowLeft, GrowRight, Wide, Narrow, Symbol;
    public IReadOnlyList<SkinPicture>[] Growth = [];
    public int Last, TurnedAt = int.MinValue / 2, ClearedAt = int.MinValue, FlashAt = int.MinValue / 2, Turns;
    public float Turn, Grown, Light = 0.2f, Hold, Side;
}

// How lazer's own skins show results, hits and spinners. Only the ruleset asks for it (SkinSettings.Look); with any other skin
// nothing here runs. Times, sizes and colours come from lazer's source; when something happens stays stable's.
public sealed partial class PlayfieldScene
{
    private const int growth_steps = 24;
    private const float unit = 1.6f; // a screen picture's units per osu px
    private bool argonLook => look.Look is LazerLook.Argon or LazerLook.ArgonPro;

    // Pictures are fetched while the scene is built, not in the middle of a play.
    private void prepareLazer(Beatmap map)
    {
        if (look.Look == LazerLook.None) return;
        foreach (var n in new[] { "hit0", "hit50", "hit100", "hit300" }) skin.Animation(n);
        if (argonLook) foreach (var n in new[] { "lz-ring-small", "lz-ring-large", "lz-rim", "lz-flash", "lz-flash-small" }) skin.Find(n);
    }

    private static readonly Rgb great = new(0x66, 0xCC, 0xFF), ok = new(0x88, 0xB3, 0x00), meh = new(0xFF, 0xCC, 0x22);

    private bool lazerResult(SceneObject o, string name, int points, int now)
    {
        if (look.Look == LazerLook.None || skin.Animation(name) is { Count: > 0 } own && own[0].Source == SkinSource.Beatmap) return false;
        if (o.Spinner?.Lazer is { } spinner) lazerSpinnerEnd(spinner, points > 0, now);
        if (look.Look == LazerLook.ArgonPro && points == 300) return true;
        float depth = o.Kind == SceneKind.Spinner ? SpriteDepth.Low(o.Start + 20) : SpriteDepth.Front(2000 + o.End - 4);
        var text = sprite("hit" + points.ToString(CultureInfo.InvariantCulture), o.EndPosition, depth);
        if (points == 0)
        {
            text.Steps.Add(fade(1, 0, now, now + 800));
            text.Steps.Add(scale(1.6f, 1, now, now + 100, Ease.In));
            text.Steps.Add(SpriteStep.Move(o.EndPosition, o.EndPosition + new Vector2(0, 100 * CircleScale), now, now + 800, Ease.InQuint));
            text.Steps.Add(new(StepKind.Rotate, now, now + 800, 0, 40 * MathF.PI / 180, Ease.InQuint));
        }
        else if (argonLook)
        {
            text.Additive = true;
            text.Steps.Add(fade(0, 0.78f, now, now + 120, Ease.Out));
            text.Steps.Add(fade(0.78f, 0, now + 120, now + 800));
            text.Steps.Add(scale(1, 1.2f, now, now + 1800, Ease.OutQuint));
            burst(o, points, depth, now);
        }
        else text.Steps.Add(fade(1, 0, now, now + 800));
        insert(text);
        return true;
    }

    private void burst(SceneObject o, int points, float depth, int now)
    {
        var (small, large, reach, colour) = points switch { 300 => (4, 4, 1f, great), 100 => (4, 0, 0.6f, ok), _ => (3, 0, 0.3f, meh) };
        var chance = new Random(o.Start);
        for (int i = 0; i < small + large; i++)
        {
            float travel = 52 * reach * CircleScale, angle = chance.NextSingle() * MathF.Tau, far = travel * (0.5f + chance.NextSingle() / 2);
            var way = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * far;
            var s = sprite(i < small ? "lz-ring-small" : "lz-ring-large", o.EndPosition, depth);
            s.Additive = true; s.Colour = colour;
            s.Steps.Add(fade(1, 0, now, now + 1000, Ease.OutQuint));
            s.Steps.Add(SpriteStep.Move(o.EndPosition + way * 0.3f, o.EndPosition + way, now, now + 600, Ease.OutQuint));
            insert(s);
        }
    }

    // Argon's flash: the circle shrinks away behind a white rim and a glow in its colour.
    private void argonHit(SceneObject o, CirclePart part, int now)
    {
        part.Ring.Steps.Add(fade(part.Ring.Alpha, 0, now, now));
        part.Number.Steps.Add(fade(part.Number.Alpha, 0, now, now + 75));
        part.Circle.Steps.Add(fade(1, 0, now, now + 150, Ease.OutQuint));
        part.Overlay.Steps.Add(fade(1, 0, now, now + 800, Ease.OutCubic));
        foreach (var s in new[] { part.Circle, part.Overlay }) s.Steps.Add(scale(1, 0.8f, now + 12, now + 412, Ease.OutElasticHalf));
        var rim = sprite("lz-rim", part.Circle.Position, part.Overlay.Depth);
        rim.Steps.Add(fade(0, 1, now, now + 80));
        rim.Steps.Add(fade(1, 0, now + 80, now + 230));
        rim.Steps.Add(scale(1, 0.8f, now + 12, now + 412, Ease.OutElasticHalf));
        insert(rim);
        bool lit = options.HitLighting;
        int up = lit ? 60 : 150, gone = lit ? 800 : 640;
        var flash = sprite(lit ? "lz-flash" : "lz-flash-small", part.Circle.Position, part.Overlay.Depth);
        flash.Additive = true; flash.Colour = o.Colour;
        flash.Steps.Add(fade(0, 0.79f, now, now + up));
        flash.Steps.Add(fade(0.79f, 0, now + up, now + gone, Ease.Out));
        insert(flash);
    }

    private bool lazerSpinner(SceneObject o, SpinnerPart part)
    {
        if (look.Look == LazerLook.None || skin.Find("spinner-circle", (int)SkinSource.Beatmap) != null || skin.Find("spinner-top", (int)SkinSource.Beatmap) != null) return false;
        var spinner = part.Lazer = new LazerSpinner { Last = o.Start };
        float x = screenCentre, y = spinner_top + 219;
        int order = o.Start;
        LazerPiece piece(string name, float alpha, float size = 1, bool centre = false, float dx = 0, bool additive = false)
        {
            var s = screen(name, x + dx, y, order++, Rgb.White); s.Additive = additive;
            s.Steps.Add(fade(0, alpha, o.Start - FadeIn, o.Start));
            s.Steps.Add(fade(alpha, alpha, o.Start, o.End));
            s.Steps.Add(fade(alpha, 0, o.End, o.End + FadeOut));
            float first = centre ? 0.3f : 0.2f, full = centre ? argonLook ? 0.8f : 0.5f : 1;
            int from = o.Start - Preempt;
            s.Steps.Add(scale(0, unit * size * first, from, from + Preempt / 4, Ease.OutQuint));
            s.Steps.Add(scale(unit * size * first, unit * size * full, o.Start - Preempt / 2, o.Start, Ease.OutQuint));
            var p = new LazerPiece(s, new(dx, 0), unit, centre);
            if (dx != 0)
            {
                s.Steps.Add(SpriteStep.Move(p.Home, p.Home + p.Offset * first, from, from + Preempt / 4, Ease.OutQuint));
                s.Steps.Add(SpriteStep.Move(p.Home + p.Offset * first, p.Home + p.Offset, o.Start - Preempt / 2, o.Start, Ease.OutQuint));
            }
            spinner.All.Add(p);
            return p;
        }
        if (argonLook)
        {
            spinner.Grown = 0.1f;
            spinner.Fill = piece("lz-fill", 0.2f, 0.1f);
            spinner.Ticks = piece("lz-ticks", 1);
            spinner.Ring = piece("lz-arcs", 1);
            spinner.RingFull = piece("lz-arcs-full", 0);
            float side = LazerSizes.SideArc;
            spinner.SideLeft = piece("lz-side", 0.25f, dx: -side);
            spinner.SideRight = piece("lz-side", 0.25f, dx: side); spinner.SideRight.Sprite.FlipX = true;
            spinner.Growth = [.. Enumerable.Range(1, growth_steps).Select(i => (IReadOnlyList<SkinPicture>)(skin.Find($"lz-grow-{i}") is { } g ? [g] : []))];
            spinner.GrowLeft = piece("lz-grow-1", 0, dx: -side);
            spinner.GrowRight = piece("lz-grow-1", 0, dx: side); spinner.GrowRight.Sprite.FlipX = true;
            spinner.Wide = piece("lz-centre", 1, centre: true);
            spinner.Narrow = piece("lz-centre-small", 0, centre: true);
        }
        else
        {
            spinner.Grown = 0.2f;
            spinner.Back = piece("lz-back", 1);
            spinner.Fill = piece("lz-fill", 0.2f, 0.2f);
            spinner.Ticks = piece("lz-ticks", 0.4f, additive: true);
            spinner.Wide = piece("lz-centre", 1, centre: true);
            spinner.Symbol = piece("lz-symbol", 1, centre: true);
            tint(spinner, 0);
        }
        foreach (var p in spinner.All) o.Sprites.Add(p.Sprite);

        float letters = (argonLook ? 28 : 24) * unit / 46;
        part.Rpm = screenNumber(x, y + (argonLook ? 60 : 120), order++, SpriteOrigin.Centre); part.Rpm.Scale = letters;
        part.Rpm.SetText("0", scoreDigits, look.ScoreOverlap);
        var label = screen("lz-spm", x, y + (argonLook ? 90 : 144), order++, Rgb.White); label.Scale = unit;
        foreach (var s in new[] { part.Rpm, label })
        {
            s.Steps.Add(fade(0, 1, o.Start - FadeIn, o.Start));
            s.Steps.Add(fade(1, 0, o.End, o.End + FadeOut));
        }
        part.Bonus = screenNumber(x, y - (argonLook ? 100 : 120), order, SpriteOrigin.Centre);
        part.Bonus.Steps.Add(fade(0, 0, o.Start - FadeIn, o.End + FadeOut));
        o.Sprites.AddRange([part.Rpm, label, part.Bonus]);
        return true;
    }

    private static void tint(LazerSpinner s, float cleared)
    {
        byte mix(int a, int b, float shade) => (byte)MathF.Round((a + (b - a) * cleared) * shade);
        Rgb colour(float shade) => new(mix(0x44, 0xFF, shade), mix(0xAA, 0xDD, shade), mix(0xDD, 0x55, shade));
        foreach (var p in new[] { s.Back, s.Wide, s.Symbol }) if (p != null) p.Sprite.Colour = colour(1);
        foreach (var p in new[] { s.Fill, s.Ticks }) if (p != null) p.Sprite.Colour = colour(0.5f);
    }

    private void lazerSpinnerMoved(SceneObject o, SpinnerPart part, LazerSpinner s, int now, double turned, double share, double perMinute)
    {
        int passed = Math.Clamp(now - s.Last, 0, 1000); s.Last = now;
        float near = 1 - MathF.Pow(0.5f, passed / 40f);
        if (double.IsNaN(share)) { foreach (var p in s.All) p.Show(0); return; }
        float done = (float)Math.Clamp(share, 0, 1);
        if (turned != 0) s.TurnedAt = now;
        bool tracking = now - s.TurnedAt <= 50, cleared = share >= 1;
        if (cleared && s.ClearedAt == int.MinValue) { s.ClearedAt = now; s.Turns = (int)(MathF.Abs(s.Turn) / MathF.Tau); }
        s.Turn += (float)turned;

        // The filling: brighter while turning, and a short flash for every whole turn after clearing.
        if (cleared)
        {
            int turns = (int)(MathF.Abs(s.Turn) / MathF.Tau);
            if (turns != s.Turns) { s.Turns = turns; s.FlashAt = now; }
            int since = now - s.FlashAt;
            s.Light = since < 60 ? 0.4f + 0.2f * since / 60 : 0.4f + 0.2f * MathF.Pow(1 - Math.Clamp((since - 60) / 250f, 0, 1), 5);
        }
        else s.Light += ((tracking ? 0.4f : 0.2f) - s.Light) * near;
        float smallest = argonLook ? 0.1f : 0.2f, largest = argonLook ? 0.98f : 1;
        s.Grown += (smallest + (largest - smallest) * done - s.Grown) * Math.Clamp(passed / 100f, 0, 1);
        s.Hold += ((tracking ? 1 : 0) - s.Hold) * near;
        s.Side += (done - s.Side) * near;
        float full = s.ClearedAt == int.MinValue ? 0 : Math.Clamp((now - s.ClearedAt) / 200f, 0, 1);
        float ambient = 25 * MathF.PI / 180 * (now - o.Start) / 2000f;

        s.Fill!.Show(s.Light); s.Fill.Place(s.Grown, 0);
        s.Ticks!.Place(1, s.Turn + ambient);
        if (argonLook)
        {
            s.Ring!.Show(1 - full); s.Ring.Place(1, 0);
            s.RingFull!.Show(full); s.RingFull.Place(1, 0);
            foreach (var p in new[] { s.SideLeft!, s.SideRight! }) { p.Show(0.25f * (1 - full)); p.Place(1, 0); }
            int step = Math.Clamp((int)MathF.Ceiling(s.Side * growth_steps), 1, growth_steps);
            foreach (var p in new[] { s.GrowLeft!, s.GrowRight! })
            {
                p.Sprite.Frames = s.Growth[step - 1];
                p.Show(done > 0 && !cleared ? 1 : 0); p.Place(1, 0);
            }
            float size = 80 - 40 * s.Hold;
            s.Wide!.Show(1 - s.Hold); s.Wide.Place(0.8f * size / 80, 0);
            s.Narrow!.Show(s.Hold); s.Narrow.Place(0.8f * size / 40, 0);
        }
        else
        {
            tint(s, full);
            s.Back!.Place(1, 0);
            s.Wide!.Place(0.5f, 0);
            s.Symbol!.Place(0.5f, s.Turn / 2);
        }
        part.Rpm?.SetText(perMinute.ToString("#,0", CultureInfo.InvariantCulture), scoreDigits, look.ScoreOverlap);
    }

    private static void lazerSpinnerEnd(LazerSpinner s, bool hit, int now)
    {
        foreach (var p in s.All)
        {
            var sprite = p.Sprite;
            float size = hit ? 1.2f : 0.8f; var ease = hit ? Ease.Out : Ease.In;
            sprite.Steps.RemoveAll(x => x.Kind is StepKind.Scale or StepKind.Move);
            sprite.Steps.Add(scale(sprite.Scale, sprite.Scale * size, now, now + 320, ease));
            if (p.Offset.X != 0) sprite.Steps.Add(SpriteStep.Move(sprite.Position, p.Home + (sprite.Position - p.Home) * size, now, now + 320, ease));
            else if (hit && !p.Centre) sprite.Steps.Add(new(StepKind.Rotate, now, now + 320, sprite.Rotation, sprite.Rotation + MathF.PI, ease));
        }
    }

    private void lazerBonus(SceneObject o, NumberSprite bonus, int now)
    {
        float letters = (argonLook ? 28 : 24) * unit / 46;
        bonus.Steps.Clear();
        bonus.Steps.Add(fade(1, 0, now, now + 1500, Ease.OutQuint));
        bonus.Steps.Add(scale(1.5f * letters, letters, now, now + 1000, Ease.OutQuint));
        bonus.Steps.Add(fade(0, 0, o.End + 1500, o.End + 1500));
        revive(bonus);
    }
}

public static class LazerSizes
{
    public const float Disc = 368, SideLine = 0.12f * Disc / 2, SideArc = (Disc - SideLine) / 2; // osu px; SideArc: from the middle to the side arcs
}
