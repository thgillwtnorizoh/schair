using System.Globalization;
using System.Numerics;
using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Skins;

namespace Ohno.CircleGame.Rendering;

public sealed record SceneOptions(bool HitLighting = true, bool Snaking = true, bool BallComboColour = true, bool MapColours = true, bool ShowInvisible = false, bool HiddenApproach = true,
    bool SnakingOut = false, bool HitAnimations = true, bool ApproachCircles = true,
    bool OnlyRings = false, bool FreezeFrame = false, bool FollowPoints = true, Func<int, Rgb>? NoteColour = null, bool Judgements = true); // HiddenApproach: with Hidden the map's first circle keeps its approach circle. The last three are lazer's settings; stable has neither, so they rest

// A slider body in the sprite order. The game draws Path up to Progress.
public sealed class BodySprite : Sprite
{
    public required IReadOnlyList<BodyPiece> Path;
    public required Rgb Track, Border;
    public required float OsuRadius;
    public int Start;
    public required Func<int, float> Progress;
    public object? Painter; // owned by the game
    public Func<int, float>? From; // the share of the path that is gone already (lazer's snaking out); null: none
    public float ProgressNow { get; private set; } // in a frozen copy
    public float FromNow { get; private set; }
    public override Sprite Freeze(int now) { var copy = (BodySprite)base.Freeze(now); copy.ProgressNow = Progress(now); copy.FromNow = From?.Invoke(now) ?? 0; return copy; }
}

// The slider ball faces backwards on every second pass.
// A brighter copy of a slider body for a kiai beat. The game draws it from the body's own picture.
public sealed class BodyFlash(BodySprite body) : Sprite
{
    public BodySprite Body { get; } = body;
}

internal sealed class BallSprite(SliderDefinition slider, bool flips) : Sprite
{
    public void Turn(int now)
    {
        if (slider.Movements.Count == 0 || now < slider.Head.StartTime || now > slider.EndTime) return;
        Reverse = slider.TraversalIndex(now) % 2 == 1;
        FlipX = Reverse && flips;
    }
}

public enum SceneKind { Circle, Slider, Spinner }

public sealed class SceneObject
{
    public required int Index, Start, End, Number;
    public required SceneKind Kind;
    public required Rgb Colour;
    public required Vector2 EndPosition;
    public required bool NewCombo;
    public CircleDefinition? Circle;
    public SliderDefinition? Slider;
    public SpinnerDefinition? SpinnerSource;
    public readonly List<Sprite> Sprites = [];
    internal CirclePart? Head;
    internal readonly List<CirclePart> Ends = [];
    internal Sprite? Follow;
    internal SpinnerPart? Spinner;
    internal readonly List<(int Time, Sprite Sprite)> Ticks = [];
    internal ILookup<int, Sprite>? TicksByTime; // made on first use, when all ticks are there
    internal Sprite? Beat; // the copy lit by the last kiai beat
    public bool HeadDone, Done, Tracking;
}

internal sealed class CirclePart
{
    public required int Start;
    public required Sprite Circle, Overlay, Ring;
    public required NumberSprite Number;
    public readonly List<Sprite> Drawn = [], Dimmed = [];
}

internal sealed class SpinnerPart
{
    public Sprite? Top, Bottom, Middle, Middle2, Glow, Metre, Spin, Clear;
    public NumberSprite? Bonus, Rpm;
    public LazerSpinner? Lazer;
    public int Phase; // 0 = "spin!" shown, 1 = hidden again, 2 = cleared
}

// Everything the original puts on the playfield, as timed sprites in its own draw order. The timings were checked
// against captures of the running original. Gameplay tells it about hits.
public sealed partial class PlayfieldScene
{
    public const int FadeIn = 400, FadeOut = 240;
    private const float spinner_top = 29; // 45 - 16, the original's shift for its usual playfield position

    public readonly List<SceneObject> Objects = [];
    public readonly List<Sprite> Visible = []; // back to front, after Advance
    public int Preempt { get; }
    public int MissAfter => window50; // ms after its time at which an untouched circle is missed
    public float CircleScale { get; } // osu px per 1x picture pixel

    private readonly ISkin skin;
    private readonly SkinSettings look;
    private readonly SceneOptions options;
    private readonly Random random;
    private readonly bool hidden, ringless;
    private int lead; // how long before its time the note now being built appears
    private readonly int window100, window50;
    private readonly float hitRadius, screenCentre;
    private readonly Rgb border;
    private readonly Rgb? trackOverride;
    private readonly bool lateFade; // "oh lazer": an untouched note stays until its last moment
    private readonly List<Rgb> combos = [];
    private readonly Dictionary<char, SkinPicture> circleDigits, scoreDigits;
    private readonly List<Sprite> waiting = [], live = [];
    private int nextWaiting;

    // screenWidth: width of the window in units of 1/480 of its height.
    public PlayfieldScene(Beatmap map, ISkin skin, SceneOptions options, float screenWidth = 640, int seed = 0)
    {
        this.skin = skin; this.options = options; look = skin.Settings; random = new Random(seed); screenCentre = screenWidth / 2;
        lateFade = map.Change is { LateFade: true }; ringless = (map.Mods & GameMods.Hidden) != 0; hidden = ringless && !options.OnlyRings;
        double ar = ModRules.Adjust(map.ApproachRate, ModRules.HardRockOther, map.Mods), od = ModRules.Adjust(map.OverallDifficulty, ModRules.HardRockOther, map.Mods);
        double cs = ModRules.Adjust(map.CircleSize, ModRules.HardRockCircleSize, map.Mods);
        Preempt = difficulty(ar, 1800, 1200, 450); window100 = difficulty(od, 140, 100, 60); window50 = difficulty(od, 200, 150, 100);
        float diameter = (float)(64.0 * (1 - 0.699999988079071 * ((cs - 5.0) / 5.0)));
        CircleScale = diameter / 128; hitRadius = diameter / 2 * SliderBodyShape.RadiusFactor;
        circleDigits = digits(look.CirclePrefix); scoreDigits = digits(look.ScorePrefix);

        // Colours of the map come before the skin's; any line in the map's section removes the skin's whole set of combo colours.
        var own = new Dictionary<string, Rgb>();
        if (options.MapColours && map.Document != null)
            foreach (var entry in map.Document.Section("[Colours]"))
                if (entry.Key is { } key && entry.Value is { } value && SkinSettings.Colour(value) is { } c) own[key.Trim()] = c;
        bool ownCombos = options.MapColours && map.Document?.Section("[Colours]").Any(e => e.Key != null) == true;
        var colours = look.Colours.Where(c => !(ownCombos && isCombo(c.Key))).ToDictionary(c => c.Key, c => c.Value);
        foreach (var (key, c) in own) colours[key] = c;
        for (int i = 1; i <= 8; i++) if (colours.TryGetValue("Combo" + i, out var c)) combos.Add(c);
        border = colours.GetValueOrDefault("SliderBorder", Rgb.White);
        trackOverride = colours.TryGetValue("SliderTrackOverride", out var track) ? track : null;

        prepareLazer(map);
        build(map);
        foreach (var s in Objects.SelectMany(o => o.Sprites).Concat(followPoints())) insert(waiting, s, first_step);
    }

    private static bool isCombo(string key) => key.Length == 6 && key.StartsWith("Combo", StringComparison.Ordinal) && key[5] is >= '1' and <= '8';

    private static int difficulty(double d, double a, double b, double c) =>
        (int)(d > 5 ? b + (c - b) * (d - 5) / 5 : d < 5 ? b - (b - a) * (5 - d) / 5 : b);

    private Dictionary<char, SkinPicture> digits(string prefix)
    {
        var found = new Dictionary<char, SkinPicture>();
        foreach (char c in "0123456789") if (skin.Find($"{prefix}-{c}") is { } p) found[c] = p;
        if (skin.Find(prefix + "-comma") is { } comma) found[','] = comma;
        if (skin.Find(prefix + "-dot") is { } dot) found['.'] = dot;
        return found;
    }

    // ---- objects, combo numbers and colours ----

    private void build(Beatmap map)
    {
        int number = 0, colour = 0, version = map.HealthSource?.Version ?? 14;
        bool force = false, first = true; int comboStart = 0;
        foreach (var item in MapObject.Build(map))
        {
            var kind = (SceneKind)(int)item.Kind;
            bool fresh = item.NewCombo;
            int skip = options.MapColours ? item.ColourSkip : 0;
            if (kind == SceneKind.Spinner)
            {
                if (version <= 8) force = true;
                else if (fresh) { colour += skip; force = true; }
            }
            else if (force || fresh || first) { number = 1; colour += skip + 1; force = false; } // counted before its first use: a map starts with colour 2
            else number++;
            var tint = combos.Count > 0 ? combos[colour % combos.Count] : Rgb.White;
            int time = item.Circle?.StartTime ?? item.Slider?.Head.StartTime ?? item.Spinner!.StartTime;
            if (options.NoteColour != null) tint = options.NoteColour(time);
            if (fresh || first) comboStart = time;
            lead = Preempt + (options.FreezeFrame && kind != SceneKind.Spinner ? Math.Max(0, time - comboStart) : 0); // lazer's Freeze Frame: a whole combo appears at once

            switch (kind)
            {
                case SceneKind.Circle:
                    var c = item.Circle!;
                    var o = add(kind, c.StartTime, c.StartTime, number, tint, c.Position, fresh);
                    o.Circle = c; o.Head = circle(c.Position, c.StartTime, number, tint, "hitcircle", first);
                    o.Sprites.AddRange(o.Head.Drawn);
                    break;
                case SceneKind.Slider:
                    slider(item.Slider!, number, tint, first, fresh);
                    break;
                default:
                    spinner(item.Spinner!, map.Mods, fresh);
                    break;
            }
            first = false;
        }
    }

    private SceneObject add(SceneKind kind, int start, int end, int number, Rgb colour, Vector2 last, bool newCombo)
    {
        var o = new SceneObject { Index = Objects.Count, Kind = kind, Start = start, End = end, Number = number, Colour = colour, EndPosition = last, NewCombo = newCombo };
        Objects.Add(o);
        return o;
    }

    private static Sprite sprite(IReadOnlyList<SkinPicture> frames, Vector2 at, float depth) => new() { Frames = frames, Position = at, Depth = depth };
    private Sprite sprite(string name, Vector2 at, float depth) => sprite(skin.Find(name) is { } p ? [p] : [], at, depth);
    private static SpriteStep fade(float from, float to, int start, int end, Ease ease = Ease.None, bool pending = false) => new(StepKind.Fade, start, end, from, to, ease) { Pending = pending };
    private static SpriteStep scale(float from, float to, int start, int end, Ease ease = Ease.None, bool pending = false) => new(StepKind.Scale, start, end, from, to, ease) { Pending = pending };
    private static bool plain(Sprite s) => s.Frames.Count > 0 && s.Frames[0].Source == SkinSource.Default;
    private static bool fromMap(Sprite s) => s.Frames.Count > 0 && s.Frames[0].Source == SkinSource.Beatmap;

    // ---- circles, slider heads ----

    private int hiddenPeak(int start) => start - (int)(Preempt * 0.6);
    private int hiddenGone(int start) => start - (int)(Preempt * 0.3);

    private CirclePart circle(Vector2 at, int start, int number, Rgb colour, string name, bool first)
    {
        var picture = skin.Find(name) ?? skin.Find("hitcircle");
        bool above = look.OverlayAboveNumber;
        var part = new CirclePart
        {
            Start = start,
            Ring = sprite("approachcircle", at, SpriteDepth.Front(2000 + start - lead)),
            Circle = sprite(picture != null ? [picture] : [], at, SpriteDepth.Back(start)),
            Overlay = sprite(skin.Animation((picture?.Name ?? "hitcircle") + "overlay"), at, SpriteDepth.Back(start - (above ? 2 : 1))),
            Number = new NumberSprite { Position = at, Depth = SpriteDepth.Back(start - (above ? 1 : 2)), Scale = 0.8f },
        };
        part.Overlay.FrameTime = 500;
        part.Number.SetText(number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "", circleDigits, look.CircleOverlap);
        part.Circle.Colour = part.Ring.Colour = colour;
        bool ring = options.ApproachCircles && (!ringless || first && options.HiddenApproach && !options.OnlyRings);
        if (ring) part.Drawn.Add(part.Ring);
        part.Drawn.AddRange([part.Circle, part.Overlay, part.Number]);
        part.Dimmed.AddRange([part.Circle, part.Overlay]);

        int appear = start - lead;
        part.Ring.Steps.Add(fade(0, 0.9f, appear, Math.Min(start, appear + FadeIn * 2)));
        part.Ring.Steps.Add(scale(4f * lead / Preempt, 1, appear, start));
        foreach (Sprite s in new[] { part.Circle, part.Overlay, part.Number })
        {
            s.Steps.Add(fade(0, 1, appear, ringless ? hiddenPeak(start) : appear + FadeIn));
            s.Steps.Add(leave(start));
        }
        if (ring && hidden) part.Ring.Steps.Add(leave(start));
        dim(part, colour, start);
        return part;
    }

    // What an untouched circle does: Hidden takes it away early, otherwise it fades between the 100 and the 50 window.
    private SpriteStep leave(int start) => hidden ? fade(1, 0, hiddenPeak(start), hiddenGone(start), pending: true)
        : lateFade ? fade(1, 0, start + window50, start + window50 + 100, pending: true) : fade(1, 0, start + window100, start + window50, pending: true);

    // Objects are drawn darker until 400 ms before their time, then brighten in 100 ms. The combo-coloured picture starts at
    // three quarters of its colour, everything else at 195 of 255.
    private static void dim(CirclePart part, Rgb colour, int start)
    {
        foreach (var s in part.Dimmed)
        {
            s.Steps.RemoveAll(x => x.Kind == StepKind.Colour);
            bool tinted = ReferenceEquals(s, part.Circle);
            s.Colour = tinted ? colour.Dimmed : dark; // already dark before the step begins
            s.Steps.Add(tinted ? SpriteStep.Tint(colour.Dimmed, colour, start - 400, start - 300) : brighten(start));
        }
    }
    private static readonly Rgb dark = new(195, 195, 195);
    private static SpriteStep brighten(int start) => SpriteStep.Tint(dark, Rgb.White, start - 400, start - 300);

    // ---- sliders ----

    private void slider(SliderDefinition s, int number, Rgb colour, bool first, bool fresh)
    {
        int start = s.Head.StartTime, end = s.EndTime, before = lead, appear = start - before;
        Vector2 at = s.Head.Position;
        var o = add(SceneKind.Slider, start, end, number, colour, s.Movements.Count > 0 ? s.EndPosition : at, fresh);
        o.Slider = s;
        o.Head = circle(at, start, number, colour, "sliderstartcircle", first);
        o.Sprites.AddRange(o.Head.Drawn);

        o.Follow = sprite(skin.Animation("sliderfollowcircle"), at, 0.99f);
        o.Follow.Alpha = 0; animationSpeed(o.Follow);
        var ball = new BallSprite(s, look.SliderBallFlip) { Frames = skin.Animation("sliderb", ""), Position = at, Depth = 0.99f, TurnsWithMovement = true };
        bool mapBall = look.AccentPieces && fromMap(ball); // a map's own ball stays as the map drew it, without the skin's rim or colour
        ball.Colour = (plain(ball) || look.AllowSliderBallTint && !mapBall) && options.BallComboColour ? colour : plain(ball) ? look.Colours["SliderBall"] : Rgb.White;
        ball.FrameTime = s.TravelRate > 0 ? Math.Max(150.0 / s.TravelRate * (1000.0 / 60), 1000.0 / 60) : 1000.0 / 60;
        var moving = new List<Sprite> { o.Follow };
        if (plain(ball))
        {
            var shine = sprite("sliderb-spec", at, 1); shine.Additive = true;
            var shadow = sprite("sliderb-nd", at, 0.98f); shadow.Colour = new(5, 5, 5);
            moving.Add(shine); moving.Add(shadow);
        }
        moving.Add(ball);
        if (look.AccentPieces)
        {
            if (!fromMap(o.Follow)) { o.Follow.Colour = colour; o.Follow.Additive = true; }
            if (!mapBall) moving.Add(new BallSprite(s, look.SliderBallFlip) { Frames = skin.Find("sliderb-spec") is { } rim ? [rim] : [], Position = at, Depth = 1, TurnsWithMovement = true });
        }
        o.Sprites.AddRange(moving);

        var path = s.Geometry.Segments;
        int pieces = s.Geometry.Degenerate ? 0 : path.Count, passes = pieces == 0 ? 0 : s.Movements.Count / pieces;
        if (pieces > 2) // the ball is mirrored when the path starts out to the left
            ball.FlipY = Math.Abs(Math.Atan2(path[0].From.Y - path[0].To.Y, path[0].From.X - path[0].To.X)) <= Math.PI / 2;
        if (s.Movements.Count > 0) foreach (var moved in moving) moved.Travel = s;

        Vector2 pathEnd = pieces > 0 ? path[^1].To : at;
        float reach = hitRadius * hitRadius;
        for (int pass = 0; pass < passes; pass++)
        {
            int passStart = s.Movements[pass * pieces].StartTime;
            var last = s.Movements[(pass + 1) * pieces - 1];
            int passEnd = last.EndTime;
            foreach (var tick in s.Checkpoints.Where(c => c.Kind == SliderCheckpointKind.Interior && c.Traversal == pass))
            {
                var t = sprite("sliderscorepoint", tick.Position, SpriteDepth.Back(start - 5));
                t.Additive = plain(t);
                if (look.AccentPieces && !fromMap(t)) t.Colour = colour;
                int from = pass == 0 ? SliderVisuals.FirstPassTickAppear(tick.Time, start, Preempt) : SliderVisuals.LaterTickAppear(tick.Time, passStart);
                int full = from + (pass == 0 ? SliderVisuals.FirstPassTickFade : SliderVisuals.LaterTickFade);
                t.Steps.Add(fade(0, 1, from, full));
                if (hidden) t.Steps.Add(fade(1, 0, Math.Max(full, tick.Time - 1000), tick.Time));
                t.Steps.Add(scale(0.5f, 1.2f, from, from + 150));
                t.Steps.Add(scale(1.2f, 1, from + 150, from + (pass == 0 ? 300 : 350), Ease.Out));
                t.Steps.Add(fade(0, 0, passEnd, passEnd));
                o.Ticks.Add((tick.Time, t));
                // Ticks under the circles at either end of the path are not drawn.
                if (Vector2.DistanceSquared(tick.Position, pathEnd) >= reach && Vector2.DistanceSquared(tick.Position, at) >= reach) o.Sprites.Add(t);
            }
            int seen = pass > 0 ? passStart - (passEnd - passStart) : options.Snaking ? start - SliderVisuals.TwoThirds(before) : appear;
            var part = endCircle(s, last, passEnd, seen, pass, pass < passes - 1, colour);
            o.Ends.Add(part);
            o.Sprites.AddRange(part.Drawn);
        }
        if (pieces == 0)
        {
            // A path without any length: the original judges such a slider but never draws a part of it.
            // Filmed on XNOR XNOR XNOR [Water], which hides notes this way.
            if (!options.ShowInvisible) o.Sprites.Clear();
            return;
        }

        var body = new BodySprite
        {
            Path = new BodyPath(path),
            Track = trackOverride ?? colour, Border = border, OsuRadius = hitRadius, Depth = SpriteDepth.Back(end + 10), Colour = dark, Start = start,
            Progress = options.Snaking ? now => (float)SliderVisuals.SnakeFraction(now, start, before) : _ => 1,
        };
        int lastStart = s.Movements[(passes - 1) * pieces].StartTime;
        if (options.SnakingOut && end > lastStart)
        {
            // On the last way the body goes away behind the ball. A little always stays, a body of no length is not drawn right.
            float gone(int now) => Math.Clamp((now - lastStart) / (float)(end - lastStart), 0, 0.9999f);
            if (passes % 2 == 1) body.From = gone;
            else { var grow = body.Progress; body.Progress = now => Math.Min(grow(now), 1 - gone(now)); }
        }
        body.Steps.Add(fade(0, 1, appear, appear + FadeIn));
        body.Steps.Add(hidden ? fade(1, 0, appear + FadeIn, end, Ease.Out) : fade(1, 0, end, end + FadeOut));
        body.Steps.Add(brighten(start));
        o.Sprites.Add(body);
    }

    // The same pictures as a circle, without ring and number, plus the arrow where the slider turns round.
    private CirclePart endCircle(SliderDefinition s, SliderMovement last, int time, int seen, int pass, bool arrow, Rgb colour)
    {
        int start = s.Head.StartTime;
        var part = circle(last.To, time, 0, colour, "sliderendcircle", false);
        part.Drawn.Clear();
        foreach (var c in part.Dimmed)
        {
            c.Steps.Clear();
            c.Steps.Add(fade(0, 1, seen, hidden ? hiddenPeak(start) : Math.Min(time, seen + FadeIn)));
            if (hidden) c.Steps.Add(fade(1, 0, hiddenPeak(start), hiddenGone(start)));
            if (!hidden || pass == 0) part.Drawn.Add(c); // Hidden keeps only the first end circle
        }
        if (arrow)
        {
            double length = s.Geometry.CumulativeLengths.Count > 0 ? s.Geometry.CumulativeLengths[^1] : 0;
            var a = sprite("reversearrow", last.To, SpriteDepth.Back(pass == 0 ? start - 1 : time - (int)(1000.0 * length / s.TravelRate) - 1));
            float angle = MathF.Atan2(last.From.Y - last.To.Y, last.From.X - last.To.X);
            a.Scale = 0.8f; a.Rotation = angle;
            a.Steps.Add(fade(0, 1, seen, seen + SliderVisuals.ArrowFade));
            for (int t = seen; t < time; t += 300)
            {
                int until = t + Math.Min(300, time - t);
                a.Steps.Add(scale(1.3f, 1, t, until, look.NewStyle ? Ease.Out : Ease.None));
                if (!look.NewStyle) a.Steps.Add(new(StepKind.Rotate, t, until, angle + MathF.PI / 32, angle - MathF.PI / 32));
            }
            if (plain(a) && colour.Sum > 600) a.Colour = Rgb.Black; else part.Dimmed.Add(a);
            part.Drawn.Add(a);
        }
        vanish(part);
        if (pass == 0) dim(part, colour, start); // only the first end circle is darkened with the rest of the slider
        return part;
    }

    // An end circle that is not being followed simply disappears at its time.
    private void vanish(CirclePart part)
    {
        if (hidden) return;
        foreach (var d in part.Drawn) { d.RemovePending(); d.Steps.Add(fade(1, 0, part.Start, part.Start, pending: true)); }
    }

    private void animationSpeed(Sprite s) => s.FrameTime = look.FrameTime(s.Frames.Count);

    // ---- follow points ----

    private List<Sprite> followPoints()
    {
        const int spacing = 32, lead = 800;
        var points = new List<Sprite>();
        var frames = skin.Animation("followpoint");
        if (frames.Count == 0 || !options.FollowPoints) return points;
        for (int i = 1; i < Objects.Count; i++)
        {
            var a = Objects[i - 1]; var b = Objects[i];
            if (b.NewCombo || a.Kind == SceneKind.Spinner || b.Kind == SceneKind.Spinner) continue;
            Vector2 from = a.EndPosition, to = b.Slider?.Head.Position ?? b.EndPosition, way = to - from;
            int distance = (int)Vector2.Distance(from, to), gap = b.Start - a.End;
            for (int d = spacing * 3 / 2; d < distance - spacing; d += spacing)
            {
                float share = (float)d / distance;
                int leaves = (int)(a.End + share * gap), comes = leaves - lead;
                var p = sprite(frames, from + share * way, 0);
                animationSpeed(p);
                p.Rotation = MathF.Atan2(way.Y, way.X);
                p.Steps.Add(fade(0, 1, comes, comes + FadeIn));
                if (look.IsDefault)
                {
                    p.Steps.Add(scale(1.5f, 1, comes, comes + FadeIn, Ease.Out));
                    p.Steps.Add(SpriteStep.Move(from + (share - 0.1f) * way, from + share * way, comes, comes + FadeIn, Ease.Out));
                }
                p.Steps.Add(fade(1, 0, leaves, leaves + FadeIn));
                points.Add(p);
            }
        }
        return points;
    }

    // ---- spinners ----

    private Sprite screen(string name, float x, float y, int depthTime, Rgb colour, SpriteOrigin origin = SpriteOrigin.Centre, int sources = 7) => new()
    {
        Frames = skin.Find(name, sources) is { } p ? [p] : [], Field = SpriteField.Screen, Origin = origin, Position = new(x, y), Depth = SpriteDepth.Low(depthTime), Colour = colour,
    };
    private static NumberSprite screenNumber(float x, float y, int depthTime, SpriteOrigin origin) =>
        new() { Field = SpriteField.Screen, Origin = origin, Position = new(x, y), Depth = SpriteDepth.Low(depthTime) };
    private static Sprite bar(float y, float height, int start) => new()
    {
        Frames = [new SkinPicture("white", 640, height, SkinSource.Default)], Field = SpriteField.Screen, Origin = SpriteOrigin.TopLeft,
        Position = new(0, y), Scale = 1.6f, Colour = Rgb.Black, Depth = SpriteDepth.Low(start - 1),
    };

    private void spinner(SpinnerDefinition d, GameMods mods, bool fresh)
    {
        int start = d.StartTime, end = d.EndTime;
        float x = screenCentre, y = spinner_top + 219;
        var o = add(SceneKind.Spinner, start, end, 0, new(128, 128, 128), d.Center, fresh);
        o.SpinnerSource = d;
        var part = o.Spinner = new SpinnerPart();
        if (lazerSpinner(o, part)) return;
        var body = new List<Sprite>();
        var grey = (mods & (GameMods.SpunOut | GameMods.Autopilot)) != 0 ? new Rgb(128, 128, 128) : Rgb.White;
        bool modern = look.NewStyle && skin.Find("spinner-circle", (int)SkinSource.Beatmap) == null && skin.Find("spinner-background", (int)SkinSource.User) == null;
        if (look.SpinnerFadePlayfield) body.AddRange([bar(0, spinner_top, start), bar(461, 19, start)]);
        if (modern)
        {
            part.Top = screen("spinner-top", x, y, start + 1, grey); part.Bottom = screen("spinner-bottom", x, y, start, grey);
            part.Middle = screen("spinner-middle", x, y, start + 3, Rgb.White); part.Middle2 = screen("spinner-middle2", x, y, start + 2, Rgb.White);
            body.AddRange([part.Top, part.Bottom, part.Middle, part.Middle2]);
        }
        else
        {
            part.Top = screen("spinner-circle", x, y, start, grey);
            part.Metre = screen("spinner-metre", x - 320, spinner_top, start + 1, grey, SpriteOrigin.TopLeft);
            part.Metre.CutHeight = 0;
            body.AddRange([screen("spinner-background", x, y, start - 1, look.Colours.GetValueOrDefault("SpinnerBackground", new(100, 100, 100)), sources: 6), part.Top, part.Metre]);
        }
        part.Rpm = screenNumber(x + 80, 448, start + 4, SpriteOrigin.TopRight); part.Rpm.Scale = 0.9f;
        part.Bonus = screenNumber(x, spinner_top + 299, start + 3, SpriteOrigin.Centre);
        var label = screen("spinner-rpm", x - 87, 445, start + 3, grey, SpriteOrigin.TopLeft);
        body.AddRange([part.Rpm, label]);
        Sprite? ring = plain(part.Top) || hidden ? null : screen("spinner-approachcircle", x, y, start + 2, grey);
        if (ring != null) body.Add(ring);
        body.Add(part.Bonus);
        foreach (var s in body)
        {
            s.Steps.Add(fade(0, 1, start - FadeIn, start));
            s.Steps.Add(fade(1, 0, end, end + FadeOut));
        }
        ring?.Steps.Add(scale(1.86f, 0.1f, start, end));
        foreach (var s in new[] { part.Rpm, label }) s.Steps.Add(SpriteStep.Move(s.Position + new Vector2(0, 50), s.Position, start - FadeIn, start, Ease.Out));

        part.Spin = screen("spinner-spin", x, spinner_top + 335, start + 6, Rgb.White);
        part.Spin.Steps.Add(fade(0, 1, start - FadeIn / 2, start));
        part.Spin.Steps.Add(fade(1, 0, end - Math.Min(400, end - start), end));
        part.Clear = screen("spinner-clear", x, spinner_top + 115, start + 7, Rgb.White);
        part.Clear.Steps.Add(fade(0, 0, start, end));
        body.AddRange([part.Spin, part.Clear]);
        if (modern)
        {
            part.Glow = screen("spinner-glow", x, y, start - 1, Rgb.White); part.Glow.Additive = true; part.Glow.Alpha = 0;
            part.Glow.Steps.Add(fade(0, 0, start, end));
            body.Add(part.Glow);
            foreach (var s in new[] { part.Top, part.Bottom, part.Middle, part.Middle2, part.Glow }) s!.Scale = 0.8f;
        }
        o.Sprites.AddRange(body);
    }

    // ---- what gameplay reports ----

    // A circle or slider head was judged. hit = false: clicked too badly to count.
    public void HeadJudged(SceneObject o, bool hit, int now)
    {
        if (o.Head is not { } part || o.HeadDone) return;
        o.HeadDone = true;
        var all = new Sprite[] { part.Circle, part.Overlay, part.Number, part.Ring };
        foreach (var s in all) s.RemovePending();
        if (hit && !options.HitAnimations)
        {
            part.Ring.Steps.Add(fade(part.Ring.Alpha, 0, now, now));
            foreach (var s in new[] { part.Circle, part.Overlay, part.Number }) s.Steps.Add(fade(hidden ? 0 : s.Alpha, 0, now, now + 60, Ease.Out));
            return;
        }
        if (hit && !hidden && argonLook && !fromMap(part.Circle)) { argonHit(o, part, now); return; }
        if (hit)
        {
            foreach (var s in new[] { part.Circle, part.Overlay })
            {
                s.Steps.Add(scale(1, 1.4f, now, now + FadeOut, Ease.Out));
                s.Steps.Add(fade(1, 0, now, now + FadeOut));
            }
            part.Ring.Steps.Add(fade(part.Ring.Alpha, 0, now, now));
            if (look.NewStyle) part.Number.Steps.Add(fade(1, 0, now, now + 60));
            else
            {
                part.Number.Steps.Add(scale(0.8f, 1.12f, now, now + FadeOut, Ease.Out));
                part.Number.Steps.Add(fade(part.Number.Alpha, 0, now, now + FadeOut));
            }
        }
        else
            foreach (var s in all) s.Steps.Add(fade(hidden ? 0 : s.Alpha, 0, now, now + (lateFade ? 100 : 60)));
        // No picture is brought back: under Hidden the circle is gone by now and the original shows no hit effect.
    }

    // Clicked too early: a circle shakes, 8 osu px to both sides for 120 ms. Sliders and spinners do not.
    // Always from the note's own place: Relax shakes a locked note again every frame, and from where the picture is by then it would wander off.
    public void Shake(SceneObject o, int now)
    {
        if (o.Kind != SceneKind.Circle) return;
        foreach (var s in o.Sprites)
        {
            s.Steps.RemoveAll(t => t.Kind == StepKind.Move && t.End - t.Start == 20);
            var (at, right, left) = (o.EndPosition, o.EndPosition + new Vector2(8, 0), o.EndPosition - new Vector2(8, 0));
            s.Steps.Add(SpriteStep.Move(at, right, now, now + 20)); s.Steps.Add(SpriteStep.Move(right, left, now + 20, now + 40));
            s.Steps.Add(SpriteStep.Move(left, right, now + 40, now + 60)); s.Steps.Add(SpriteStep.Move(right, left, now + 60, now + 80));
            s.Steps.Add(SpriteStep.Move(right, left, now + 80, now + 100)); s.Steps.Add(SpriteStep.Move(right, at, now + 100, now + 120)); // not continuous in the original either
        }
    }

    // The ball is being followed from now on.
    public void TrackingStarted(SceneObject o, int now)
    {
        if (o.Follow is not { } follow || o.Tracking) return;
        o.Tracking = true;
        follow.Steps.Clear();
        int from = Math.Max(now, o.Start), end = o.End;
        follow.Steps.Add(fade(0, 1, from, Math.Min(end, from + 60)));
        follow.Steps.Add(scale(0.5f, 1, from, Math.Min(end, from + 180), Ease.Out));
        follow.Steps.Add(fade(1, 0, end, end + 200, Ease.In));
        follow.Steps.Add(scale(1, 0.8f, end, end + 200, Ease.Out));
        var marks = o.Slider!.Checkpoints;
        int pulse = marks.Count > 1 ? Math.Min(200, marks[1].Time - marks[0].Time) : 200;
        for (int i = 0; i < marks.Count - 1; i++)
            follow.Steps.Add(scale(1.1f, 1.1f - pulse / 200f * 0.1f, marks[i].Time, Math.Min(end, marks[i].Time + pulse)));
        if (hidden) return;
        foreach (var part in o.Ends)
            foreach (var s in part.Drawn)
            {
                s.RemovePending();
                if (options.HitAnimations)
                {
                    s.Steps.Add(fade(1, 0, part.Start, part.Start + FadeOut, pending: true));
                    s.Steps.Add(scale(1, 1.4f, part.Start, part.Start + FadeOut, Ease.Out, pending: true));
                }
                else s.Steps.Add(fade(1, 0, part.Start, part.Start + 60, Ease.Out, pending: true));
                revive(s);
            }
    }

    public void TrackingLost(SceneObject o, int now)
    {
        if (o.Follow is not { } follow || !o.Tracking) return;
        o.Tracking = false;
        follow.Steps.Clear();
        int next = o.Slider!.Checkpoints.FirstOrDefault(c => c.Time > now)?.Time ?? o.End;
        follow.Steps.Add(fade(1, 0, next - 100, next));
        follow.Steps.Add(scale(1, 2, next - 100, next));
        if (!o.Done) foreach (var part in o.Ends) vanish(part);
    }

    // A tick collected at its time disappears there; a missed one stays until its pass ends.
    public void TickTaken(SceneObject o, int time)
    {
        // Looked up by time: giant sliders have tens of thousands of ticks, too many to go through for each of them.
        foreach (var s in (o.TicksByTime ??= o.Ticks.ToLookup(t => t.Item1, t => t.Item2))[time])
            for (int i = 0; i < s.Steps.Count; i++)
                if (s.Steps[i] is { Kind: StepKind.Fade, From: 0, To: 0 } gone) s.Steps[i] = gone with { Start = time, End = time };
    }

    // The judgement picture, e.g. "hit300" with 300 points; "hit0" with 0 points for a miss.
    public void Judged(SceneObject o, string name, int points, int now)
    {
        o.Done = true;
        if (!options.Judgements) return;
        if (lazerResult(o, name, points, now)) return;
        const int grow = 120, hold = 500, leaving = 600;
        int gone = now + hold + leaving;
        var frames = skin.Animation(name);
        bool single = frames.Count == 1;
        var particle = points > 0 && frames.Count > 0 ? skin.Find("particle" + points, (int)frames[0].Source) : null;
        bool below = o.Kind != SceneKind.Spinner && particle != null; // with particles the picture lies under the circles
        Sprite make(float depth) => new() { Frames = frames, PlayOnce = true, Position = o.EndPosition, Depth = depth };
        if (below)
        {
            var glow = make(1); glow.Additive = true; glow.Scale = 0.9f;
            glow.Steps.Add(scale(0.6f, 1.1f, now, (int)(now + grow * 0.8)));
            glow.Steps.Add(scale(1.1f, 0.9f, now + grow, (int)(now + grow * 1.2)));
            glow.Steps.Add(scale(0.9f, 1.05f, now, gone));
            glow.Steps.Add(fade(0, 0.5f, now - 16, now + 40, Ease.Out));
            glow.Steps.Add(fade(0.5f, 0, now + 40, now + 340));
            insert(glow);
        }
        if (points > 0 && options.HitLighting)
        {
            var light = sprite("lighting", o.EndPosition, 0); light.Additive = true; light.Colour = o.Colour;
            if (look.NewStyle)
            {
                light.Steps.Add(scale(0.8f, 1.2f, now, now + 600, Ease.Out));
                light.Steps.Add(fade(0, 1, now, now + 200));
                light.Steps.Add(fade(1, 0, now + 400, now + 1400));
            }
            else
            {
                light.Steps.Add(scale(0.8f, 1.85f, now, now + 600, Ease.Out));
                light.Steps.Add(scale(1.85f, 2.2f, now + 600, now + 1400));
                light.Steps.Add(fade(1, 0, now, now + 1400));
            }
            insert(light);
        }
        if (particle != null) insert(new ParticleSprite(particle, o.EndPosition, now, random));

        var picture = make(o.Kind == SceneKind.Spinner ? SpriteDepth.Low(o.Start + 20) : below ? SpriteDepth.Low(o.End) : SpriteDepth.Front(2000 + o.End - 4));
        picture.Steps.Add(fade(0, 1, now, now + (particle != null ? 80 : grow)));
        if (points == 0 && single)
        {
            picture.Steps.Add(scale(2, 1, now, now + grow));
            if (look.NewStyle) picture.Steps.Add(SpriteStep.Move(o.EndPosition + new Vector2(0, -5), o.EndPosition + new Vector2(0, 40), now, gone, Ease.In));
            float turn = (float)(random.NextDouble() * 0.3 - 0.15);
            picture.Steps.Add(new(StepKind.Rotate, now, now + grow, 0, turn));
            picture.Steps.Add(new(StepKind.Rotate, now + grow, gone, turn, turn * 2, Ease.In));
        }
        else if (single && particle == null)
        {
            picture.Steps.Add(scale(0.6f, 1.1f, now, (int)(now + grow * 0.8)));
            picture.Steps.Add(scale(1.1f, 0.9f, now + grow, (int)(now + grow * 1.2)));
            picture.Steps.Add(scale(0.9f, 1, now + grow, (int)(now + grow * 1.4)));
        }
        else if (single) picture.Steps.Add(scale(0.9f, 1.05f, now, gone));
        picture.Steps.Add(fade(1, 0, now + hold, gone));
        insert(picture);
    }

    // turned: radians since the last call; share: part of the needed turns done (1 = cleared).
    // turns, needed: counted half turns and how many clear it; when not given, the share decides.
    // A very short spinner needs 0 turns: the original then divides 0 by 0, and every picture that gets its size from the share
    // is gone from the first frame on. There is no check for the end: a spinner that ends before it starts gets one call.
    public void SpinnerMoved(SceneObject o, int now, float turned, float share, double perMinute, int turns = -1, int needed = 0)
    {
        if (o.Spinner?.Lazer is { } lazer) { if (now >= o.Start) lazerSpinnerMoved(o, o.Spinner, lazer, now, turned, share, perMinute); return; }
        if (o.Spinner is not { Top: { } top } part || now < o.Start) return;
        top.Rotation += part.Middle2?.Frames.Count > 0 ? turned / 2 : turned;
        if (part.Middle2 != null) part.Middle2.Rotation += turned;
        if (part.Bottom != null) part.Bottom.Rotation = top.Rotation / 3;
        part.Rpm?.SetText(perMinute.ToString("#,0", CultureInfo.InvariantCulture), scoreDigits, look.ScoreOverlap);
        if (part.Middle != null)
        {
            float left255 = 255 - 255 * ((float)(now - o.Start) / (o.End - o.Start));
            byte left = float.IsFinite(left255) ? unchecked((byte)(int)left255) : (byte)0;
            part.Middle.Colour = new(255, left, left);
        }
        if (part.Glow != null && part.Phase < 2)
        {
            float full = Math.Min(1, share);
            part.Glow.Colour = new(3, 151, 255);
            part.Glow.Steps[0] = part.Glow.Steps[0] with { From = full, To = full };
            float size = 0.8f + 0.2f * full * (2 - full);
            foreach (var s in new[] { top, part.Bottom, part.Middle, part.Middle2, part.Glow }) s!.Scale = size;
        }
        if (part.Metre != null)
        {
            int percent = (int)Math.Min(99, share * 100), rows = percent / 10;
            if (look.SpinnerNoBlink || random.NextDouble() < percent % 10 / 10.0) rows++; // the bar's top step flickers
            part.Metre.CutTop = (int)(69.2 * (10 - rows)); part.Metre.CutHeight = (int)(69.2 * rows);
            part.Metre.Position.Y = (float)(spinner_top + 43.25 * (10 - rows));
            if (float.IsNaN(share)) part.Metre.CutTop = part.Metre.CutHeight = 0;
        }
        if (part.Phase == 0 && (turns < 0 ? share >= 0.25f : turns >= Math.Max(0, needed / 4)))
        {
            part.Phase = 1;
            part.Spin!.Steps.Clear(); part.Spin.Steps.Add(fade(part.Spin.Alpha, 0, now, now + 300));
        }
        else if (part.Phase == 1 && (turns < 0 ? share >= 1 : turns >= needed))
        {
            part.Phase = 2;
            part.Spin!.Steps.Clear(); part.Spin.Steps.Add(fade(part.Spin.Alpha, 0, now, now + 100));
            var clear = part.Clear!;
            int wide = Math.Min(o.End, now + 240), done = Math.Min(o.End, now + 400);
            clear.Steps.Clear();
            clear.Steps.Add(fade(0, 1, now, done, Ease.Out));
            clear.Steps.Add(scale(2, 0.8f, now, wide, Ease.Out));
            clear.Steps.Add(scale(0.8f, 1, wide, done));
            clear.Steps.Add(fade(1, 0, o.End - 50, o.End));
            revive(clear);
        }
    }

    public void SpinnerBonus(SceneObject o, int points, int now)
    {
        if (o.Spinner?.Bonus is not { } bonus) return;
        bonus.SetText(points.ToString(CultureInfo.InvariantCulture), scoreDigits, look.ScoreOverlap);
        if (o.Spinner.Lazer != null) { lazerBonus(o, bonus, now); return; }
        bonus.Steps.Clear();
        bonus.Steps.Add(fade(1, 0, now, now + 800, Ease.Out));
        bonus.Steps.Add(scale(2, 1.28f, now, now + 800, Ease.Out));
        bonus.Steps.Add(fade(0, 0, o.End + 800, o.End + 800));
        if (o.Spinner.Glow is { } glow)
        {
            glow.Steps.RemoveAll(s => s.Kind == StepKind.Colour);
            glow.Steps.Add(SpriteStep.Tint(Rgb.White, new(3, 151, 255), now, now + 200));
        }
        revive(bonus);
    }

    public void SpinnerEnded(SceneObject o, int now)
    {
        if (o.Spinner?.Glow is not { } glow) return;
        glow.Steps.Clear(); glow.Steps.Add(fade(glow.Alpha, 0, now, now + 300));
        revive(glow);
    }

    // A beat in a kiai part lights every object on the field. speed: percent.
    public void Flash(int now, double beatLength, double speed)
    {
        int full = (int)(beatLength * 0.75 * 100 / speed);
        foreach (var o in Objects)
        {
            if (o.Start - Preempt > now) break;
            if (o.Done || o.End < now) continue;
            Sprite? source = o.Kind == SceneKind.Circle ? o.Head!.Circle : o.Kind == SceneKind.Slider ? o.Sprites.OfType<BodySprite>().FirstOrDefault() : null;
            if (o.Kind == SceneKind.Spinner ? o.Start - FadeIn > now : o.Kind == SceneKind.Circle && source!.FirstTime > now) continue;
            int length = Math.Min(full, o.End - now);
            if (options.HitLighting)
            {
                // A spinner's light lies in the spinner's space, so it is not in the middle: the original's slip.
                var light = sprite("lighting", o.Slider?.Head.Position ?? o.EndPosition, 0); light.Additive = true; light.Colour = o.Colour; light.Scale = 1.2f;
                if (o.Kind == SceneKind.Spinner) light.Field = SpriteField.Screen;
                light.Steps.Add(fade(0, 0.5f, now, now + 50)); light.Steps.Add(fade(0.5f, 0, now + 50, now + length * 2));
                insert(light);
            }
            if (o.Beat != null) live.Remove(o.Beat);
            o.Beat = null;
            if (source == null || !Visible.Contains(source)) continue; // not yet drawn: only the light
            int more = Math.Max(25, 300 - o.Colour.Sum); byte lift(byte c) => (byte)Math.Min(c + more, 255);
            var copy = source is BodySprite body ? new BodyFlash(body) : new Sprite { Frames = source.Frames };
            copy.Position = source.Position; copy.Scale = source.Scale; copy.Depth = source.Depth + 0.1f; copy.Additive = true;
            // A circle's own colour step stays in the copy and wins over the lifted colour, also before it begins.
            copy.Colour = source.Steps.Exists(s => s.Kind == StepKind.Colour) ? source.Colour : new(lift(o.Colour.R), lift(o.Colour.G), lift(o.Colour.B));
            copy.Steps.Add(fade(source.Alpha * 0.3f, 0, now, now + length));
            foreach (var s in source.Steps) if (s.Kind != StepKind.Fade) copy.Steps.Add(s);
            copy.CopyOf = source; insert(copy); o.Beat = copy;
        }
    }

    // ---- per frame ----

    public void Advance(int now)
    {
        while (nextWaiting < waiting.Count && waiting[nextWaiting].FirstTime <= now) insert(waiting[nextWaiting++]);
        Visible.Clear();
        int kept = 0;
        for (int i = 0; i < live.Count; i++)
        {
            var s = live[i];
            if (s is BallSprite ball) ball.Turn(now);
            bool seen, finished;
            if (s is ParticleSprite p) { seen = p.Alive(now); finished = !seen; } else { seen = s.Advance(now); finished = s.Finished; }
            if (finished) continue;
            live[kept++] = s;
            if (seen) Visible.Add(s);
        }
        live.RemoveRange(kept, live.Count - kept);
    }

    // The original keeps sprites waiting by first step and then drawn by depth. Both lists are filled by binary search, and a
    // sprite equal to one already there takes the place where the search ended. So of two sliders at the same time and place
    // the first one lies on top. The order of equals depends on these exact steps: do not replace them with a sort.
    private static readonly Comparer<Sprite> first_step = Comparer<Sprite>.Create((a, b) => a.FirstTime.CompareTo(b.FirstTime));
    private static readonly Comparer<Sprite> depth = Comparer<Sprite>.Create((a, b) => a.Depth.CompareTo(b.Depth));
    private static void insert(List<Sprite> list, Sprite s, Comparer<Sprite> order)
    {
        int at = list.BinarySearch(s, order);
        list.Insert(at < 0 ? ~at : at, s);
    }
    private void insert(Sprite s) => insert(live, s, depth);

    private void revive(Sprite s) { if (s.Finished && !live.Contains(s)) insert(s); }
}
