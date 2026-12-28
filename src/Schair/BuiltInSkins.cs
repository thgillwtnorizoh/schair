using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Ohno.Pictures;
using System.Collections.Concurrent;
using osu.Framework.Graphics.Textures;
using osu.Framework.IO.Stores;
using osu.Framework.Text;

namespace Ohno.Ruleset;

public enum BuiltIn { None, Argon, ArgonPro, Triangles, Retro }

// lazer's own skins. Argon, Argon Pro and Triangles are drawn by lazer's code and have no pictures for notes,
// so their pictures are made here, under the names stable looks for: same sizes and colours as in lazer 2026.1222.0. Movement and timing
// stay stable's. Retro has real pictures inside lazer. Sizes are for a circle of 128. What the scene tints with the combo colour is grey here.
public sealed class BuiltInSkin
{
    public BuiltIn Kind => kind;
    private const float border = 128 * 2f / 58, thick = border * 2.5f, outer = 128 - border * 4, inner = outer - thick * 2, middle = inner - thick * 2;
    private readonly BuiltIn kind;
    private readonly IResourceStore<byte[]> resources;
    private readonly Lazy<GlyphStore> font;
    private bool argon => kind is BuiltIn.Argon or BuiltIn.ArgonPro;

    private BuiltInSkin(BuiltIn kind, IResourceStore<byte[]> resources)
    {
        this.kind = kind; this.resources = resources;
        font = new(() =>
        {
            var glyphs = new Letters(new ResourceStore<byte[]>(resources), argon ? "Fonts/Torus/Torus-Bold" : "Fonts/Venera/Venera-Black");
            glyphs.LoadFontAsync().GetAwaiter().GetResult();
            return glyphs;
        });
    }

    // The framework reads the whole page of letters again for every single letter.
    private sealed class Letters(ResourceStore<byte[]> store, string name) : GlyphStore(store, name)
    {
        private readonly ConcurrentDictionary<int, TextureUpload> pages = new();
        protected override TextureUpload GetPageImage(int page) => pages.GetOrAdd(page, base.GetPageImage);
    }

    public static BuiltIn KindOf(string? type)
    {
        string name = type?.Split(',')[0].Split('.')[^1] ?? "";
        return name switch { "ArgonSkin" => BuiltIn.Argon, "ArgonProSkin" => BuiltIn.ArgonPro, "TrianglesSkin" => BuiltIn.Triangles, "RetroSkin" => BuiltIn.Retro, _ => BuiltIn.None };
    }
    public static BuiltInSkin? Of(string? type, IResourceStore<byte[]> resources) => KindOf(type) is var kind and not BuiltIn.None ? new(kind, resources) : null;

    // Where lazer looks for this skin's sounds before the common ones.
    // The pictures that take part in "Randomize texture", besides the classic ones. A name that a skin does not have is passed over.
    public static readonly string[] Names = [.. "hitcircle hitcircleoverlay sliderstartcircle sliderstartcircleoverlay approachcircle sliderb sliderb-spec sliderfollowcircle sliderscorepoint reversearrow followpoint cursor spinner-clear spinner-spin lz-spm lz-ring-small lz-ring-large lz-rim lz-flash lz-flash-small lz-fill lz-ticks lz-arcs lz-arcs-full lz-side lz-centre lz-centre-small lz-back lz-symbol".Split(' ')];

    public static string[] SoundFolders(string? type) => KindOf(type) switch
    {
        BuiltIn.Argon => ["Samples/Gameplay/Argon/"], BuiltIn.ArgonPro => ["Samples/Gameplay/ArgonPro/", "Samples/Gameplay/Argon/"], BuiltIn.Retro => ["Skins/Retro/"],
        BuiltIn.Triangles => ["Samples/Gameplay/"], _ => [], // before the classic ones, which every other skin falls back to
    };

    public SkinSettings Settings()
    {
        if (kind == BuiltIn.Retro)
            return SkinSettings.Read(["[General]", "Version: 1", "SliderBallFlip: 0", "AllowSliderBallTint: 0", "HitCircleOverlayAboveNumber: 1", "SpinnerFadePlayfield: 1",
                "[Colours]", "Combo1: 255,150,0", "Combo2: 5,240,5", "Combo3: 5,5,240", "Combo4: 240,5,5", "[Fonts]", "HitCircleOverlap: 3", "ScoreOverlap: 3", "ComboOverlap: 3"]);
        var s = new SkinSettings { CircleOverlap = 0, CursorRotate = false, AccentPieces = argon, AllowSliderBallTint = argon,
            Look = kind switch { BuiltIn.Argon => LazerLook.Argon, BuiltIn.ArgonPro => LazerLook.ArgonPro, _ => LazerLook.Triangles } };
        if (!argon) return s;
        Rgb[] combos = [new(241, 116, 0), new(0, 241, 53), new(0, 82, 241), new(241, 0, 0), new(232, 235, 0), new(92, 0, 241)];
        for (int i = 0; i < combos.Length; i++) s.Colours[$"Combo{i + 1}"] = combos[i];
        return s;
    }

    // The colours across a slider body, from the edge to the middle; null = stable's own.
    public byte[]? Body(Rgb accent, int size)
    {
        if (kind is not (BuiltIn.Argon or BuiltIn.ArgonPro or BuiltIn.Triangles)) return null;
        var rgba = new byte[size * 4];
        for (int i = 0; i < size; i++)
        {
            float u = (i + 0.5f) / size, shade, alpha, white = 0;
            if (argon)
            {
                float edge = 1 - outer / 128, inside = 1 - (outer - thick * 2) / 128, body = kind == BuiltIn.Argon ? 0.98f : 0.92f;
                float seen = Math.Clamp((u - edge) * size / 2 + 0.5f, 0, 1), into = Math.Clamp((u - inside) * size / 2 + 0.5f, 0, 1);
                shade = 1 + (0.2f - 1) * into; alpha = seen * (1 + (body - 1) * into);
            }
            else
            {
                const float line = 0.128f;
                float into = Math.Clamp((u - line) * size / 2 + 0.5f, 0, 1);
                shade = 1; white = 1 - into; alpha = Math.Clamp(u * size / 2, 0, 1) * (white + into * (0.8f - 0.5f * Math.Max(0, u - line) / (1 - line)));
            }
            byte mix(byte c) => (byte)Math.Round(c * shade * (1 - white) + 255 * white);
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (mix(accent.R), mix(accent.G), mix(accent.B), (byte)Math.Round(alpha * 255));
        }
        return rgba;
    }

    // A picture and its density (pixels per unit), or null when this skin leaves the name to the classic pictures.
    // They never change, so each is made once and kept while lazer runs: changing the skin during a play has to be quick.
    public (Picture Picture, int Density)? Get(string name) => kept.TryGetValue((kind, name), out var p) ? p : kept[(kind, name)] = make(name);
    private static readonly ConcurrentDictionary<(BuiltIn, string), (Picture, int)?> kept = new();

    private (Picture Picture, int Density)? make(string name)
    {
        if (kind == BuiltIn.Retro) return read($"Skins/Retro/{name}.png") is { } p ? (p, 1) : null;
        if (digit(name, "default-") is { } d) return text(d, argon ? 52 / 0.8f : 40 / 0.8f, null);
        if (digit(name, "score-") is { } n) return text(n, 46, null);
        return name switch
        {
            "score-dot" => text(".", 46, null), "score-comma" => text(",", 46, null), "score-percent" => text("%", 46, null), "score-x" => text("x", 46, null),
            "hit0" => result("MISS", new(0xED, 0x11, 0x21)), "hit50" => result("MEH", new(0xFF, 0xCC, 0x22)),
            "hit100" or "hit100k" => result("OK", new(0x88, 0xB3, 0x00)),
            "hit300" or "hit300k" or "hit300g" => kind == BuiltIn.ArgonPro ? empty : result("GREAT", new(0x66, 0xCC, 0xFF)),
            "lz-spm" => text("SPINS PER MINUTE", argon ? 16 : 12, null),
            "spinner-clear" => text("CLEAR", 60, null, 8), "spinner-spin" => text("SPIN", 60, null, 8),
            "sliderendcircle" or "sliderendcircleoverlay" when argon => empty,
            "lighting" or "spinner-approachcircle" => empty,
            _ => argon ? argonPiece(name) : trianglesPiece(name),
        };
    }

    private static readonly (Picture, int) empty = (new Picture(2, 2, new byte[16]), 1);
    private static readonly Rgb pink = new(0xFC, 0x61, 0x8F), deep = new(0xBB, 0x1A, 0x41), blue = new(171, 255, 255);
    private static string? digit(string name, string before) => name.Length == before.Length + 1 && name.StartsWith(before) && char.IsAsciiDigit(name[^1]) ? name[^1..] : null;

    private (Picture, int)? argonPiece(string name)
    {
        switch (name)
        {
            case "hitcircle": case "sliderstartcircle":
            {
                var c = new Canvas(132, 132);
                if (name == "hitcircle") c.Fill(disc(127), grey(0.2f));
                c.Fill(disc(outer), down(1, 1 / 1.1f, outer)); c.Fill(disc(inner), down(1 / 1.5f, 1 / 1.6f, inner)); c.Fill(disc(middle), grey(0.2f));
                return c.Done();
            }
            case "hitcircleoverlay": case "sliderstartcircleoverlay": return new Canvas(132, 132).Fill(ring(128, border), white()).Done();
            case "approachcircle": return texture("Textures/Gameplay/osu/approachcircle.png", 128 / 118f);
            case "sliderb": return new Canvas(132, 132).Fill(disc(outer - 2), down(1, 1 / 1.5f, outer)).Done();
            case "sliderb-spec": return new Canvas(132, 132).Fill(ring(outer, thick), white()).Fill(chevron(0, 0, 9, 14, 6), white()).Done();
            case "sliderfollowcircle": return new Canvas(312, 312).Fill(disc(307), down(1, 1 / 1.5f, 307, 0.3f)).Fill(ring(307, 9.6f), down(1, 1 / 1.5f, 307)).Done();
            case "sliderscorepoint": return new Canvas(16, 16).Fill(ring(12, 3), white()).Done();
            case "reversearrow": // drawn at 0.8 by the scene
            {
                var c = new Canvas(160, 160);
                if (read("Textures/Gameplay/osu/repeat-edge-piece.png") is { } side) c.Put(side, outer * 1.25f / side.Width);
                c.Fill(pill(50, 25), white());
                return c.Cut(either(chevron(-4, 0, 4, 6.5f, 3.4f), chevron(5, 0, 4, 6.5f, 3.4f))).Done(); // the dark body shows through, as the icon is a fifth of the colour
            }
            case "followpoint": return new Canvas(20, 12).Fill(chevron(-2, 0, 1.6f, 3, 1.6f), fade(pink, deep, 8, 0.2f)).Fill(chevron(2, 0, 1.6f, 3, 1.6f), fade(pink, deep, 8)).Done();
            case "lz-ring-small": return new Canvas(12, 12, 4).Fill(ring(9, 4), white()).Done();
            case "lz-ring-large": return new Canvas(18, 18, 4).Fill(ring(14, 4), white()).Done();
            case "lz-rim": return new Canvas(132, 132).Fill(ring(outer + border * 4, border), white()).Done();
            case "lz-flash": return new Canvas(230, 230).Halo(disc(64), 76.8f, Rgb.White, 1).Fill(disc(64), white()).Done();
            case "lz-flash-small": return new Canvas(150, 150).Halo(disc(64), 38.4f, Rgb.White, 1).Fill(disc(64), white()).Done();
            case "lz-fill": return new Canvas(460, 460, 1).Halo(disc(LazerSizes.Disc), 40, pink, 1).Fill(disc(LazerSizes.Disc), (_, _) => (pink.R, pink.G, pink.B, 1)).Done();
            case "lz-ticks":
            {
                var tick = ticks(25, LazerSizes.Disc / 2 * 0.75f, 25, 5);
                return new Canvas(380, 380).Halo(tick, 30, Rgb.White, 0.2f).Fill(hollow(tick, 2), white()).Done();
            }
            case "lz-arcs": return new Canvas(376, 376).Fill(either(arc(LazerSizes.Disc, 0.02f * LazerSizes.Disc / 2, -MathF.PI / 2, 0.31f), arc(LazerSizes.Disc, 0.02f * LazerSizes.Disc / 2, MathF.PI / 2, 0.31f)), white()).Done();
            case "lz-arcs-full": return new Canvas(376, 376).Fill(ring(LazerSizes.Disc, 0.044f * LazerSizes.Disc / 2), white()).Done();
            case "lz-side": return new Canvas(80, 270).Fill(sideArc(0.15f), white()).Done();
            case "lz-centre": return new Canvas(90, 90).Fill(ring(64, 10), white()).Fill(ring(80, 3), white()).Done();
            case "lz-centre-small": return new Canvas(50, 50).Fill(ring(32, 10), white()).Fill(ring(40, 3), white()).Done();
            case var grow when grow.StartsWith("lz-grow-", StringComparison.Ordinal):
            {
                var part = sideArc(0.15f * int.Parse(grow.AsSpan(8), System.Globalization.CultureInfo.InvariantCulture) / 24);
                return new Canvas(80, 270).Halo(part, 20, blue, 0.7f).Fill(part, white()).Done();
            }
            case "cursor": // lazer's cursor is 28 playfield units, 1.6 of ours each
                return new Canvas(48, 48).Fill(disc(44.8f), (_, _) => (pink.R / 1.6f, pink.G / 1.6f, pink.B / 1.6f, 0.4f)).Fill(ring(44.8f, 9.6f), fade(pink, deep, 44.8f))
                    .Fill(ring(44.8f - 12.8f, 3.2f), white(0.8f)).Done();
            case "cursormiddle": return new Canvas(80, 80).Glow(4.5f, 32, blue, 0.4f).Fill(disc(9), white()).Done();
            case "cursortrail": return texture("Textures/Cursor/cursortrail.png", 0.8f * 1.6f, 0.8f);
            case "spinner-glow": return new Canvas(760, 760, 1).Glow(320, 55, pink, 0.6f).Done();
            case "spinner-bottom": return new Canvas(700, 700, 1).Fill(disc(640), (_, _) => (20, 20, 24, 0.55f)).Fill(ring(660, 6), white(0.25f)).Done();
            case "spinner-top": return new Canvas(700, 700, 1).Fill(ticks(25, 300, 30, 6), white(0.9f)).Done();
            case "spinner-middle": return new Canvas(80, 80, 1).Fill(ring(60, 6), white()).Done();
            case "spinner-middle2": return new Canvas(80, 80, 1).Fill(disc(14), white()).Done();
            case "spinner-rpm": return plate();
        }
        return null;
    }

    private (Picture, int)? trianglesPiece(string name)
    {
        switch (name)
        {
            case "hitcircle": return texture("Textures/Gameplay/osu/disc.png", 1) ?? new Canvas(132, 132).Fill(disc(126), grey(0.72f)).Done();
            case "lz-triangle": return new Canvas(104, 92).Fill(triangle(0, 0, 100), white()).Done(); // the moving ones: MovingTriangles
            case "hitcircleoverlay": return new Canvas(132, 132).Fill(ring(128, 9), white()).Done();
            case "approachcircle": return texture("Textures/Gameplay/osu/approachcircle.png", 128 / 118f);
            case "sliderb": return new Canvas(132, 132).Fill(disc(127), white(0.3f)).Fill(ring(128, 10), white()).Done();
            case "sliderfollowcircle": return new Canvas(312, 312).Fill(disc(307), (_, _) => (255, 165, 0, 0.2f)).Fill(ring(307, 12), (_, _) => (255, 165, 0, 1)).Done();
            case "sliderscorepoint": return new Canvas(20, 20).Fill(disc(15), white(0.3f)).Fill(ring(16, 4), white()).Done();
            case "reversearrow": return new Canvas(100, 100).Fill(chevron(0, 0, 13, 22, 11), white()).Done();
            case "followpoint": return new Canvas(18, 18).Glow(4, 4, Rgb.White, 0.2f).Fill(disc(8), white(0.5f)).Done();
            case "cursor":
                return new Canvas(80, 80).Glow(22.4f, 8, new(255, 192, 203), 0.5f).Fill(ring(44.8f, 14.93f), white(0.5f)).Fill(ring(44.8f, 7.47f), white()).Done();
            case "cursormiddle": return new Canvas(14, 14, 4).Halo(disc(6.27f), 1.8f, Rgb.White, 1).Fill(disc(6.27f), (_, _) => (34, 93, 204, 1)).Done();
            case "lz-back": return new Canvas(590, 590, 1).Halo(disc(384 * 1.3f), 40, Rgb.White, 1).Cut(disc(384 * 1.3f)).Done();
            case "lz-fill": return new Canvas(590, 590, 1).Halo(disc(384 * 1.3f), 40, Rgb.White, 1).Fill(disc(384 * 1.3f), white()).Done();
            case "lz-ticks":
            {
                var tick = ticks(8, 384 * 1.3f / 2 * 0.83f, 60 * 1.3f - 13, 13);
                return new Canvas(560, 560, 1).Halo(tick, 26, Rgb.White, 0.8f).Fill(tick, white()).Done();
            }
            case "lz-centre": return new Canvas(230, 230).Halo(disc(128), 40, Rgb.White, 0.5f).Fill(disc(128), white(0.5f)).Fill(ring(128, 9), white()).Done();
            case "lz-symbol":
            {
                Shape stroke(float turn) => (x, y) => pill(48, 9)(x * MathF.Cos(turn) + y * MathF.Sin(turn), y * MathF.Cos(turn) - x * MathF.Sin(turn));
                return new Canvas(52, 52).Fill(either(stroke(MathF.PI / 2), either(stroke(MathF.PI / 6), stroke(-MathF.PI / 6))), white()).Done();
            }
            case "cursortrail": return texture("Textures/Cursor/cursortrail.png", 1.6f);
            case "spinner-glow": return new Canvas(760, 760, 1).Glow(320, 55, new(0x66, 0xCC, 0xFF), 0.5f).Done();
            case "spinner-bottom": return new Canvas(700, 700, 1).Fill(disc(640), (_, _) => (0x17, 0x5F, 0x8C, 0.5f)).Fill(ring(660, 10), white(0.4f)).Done();
            case "spinner-top": return new Canvas(700, 700, 1).Fill(ticks(8, 285, 50, 10), white(0.8f)).Done();
            case "spinner-middle": return new Canvas(120, 120, 1).Fill(ring(110, 9), white()).Done();
            case "spinner-middle2": return new Canvas(120, 120, 1).Fill(disc(20), white()).Done();
            case "spinner-rpm": return plate();
        }
        return null;
    }

    // ---- pictures and letters inside lazer ----

    private Picture? read(string path) => resources.Get(path) is { Length: > 0 } data ? PictureReader.TryRead(data, out _) : null;

    // lazer's own pictures have two pixels per unit.
    private (Picture, int)? texture(string path, float scale, float alpha = 1)
    {
        if (read(path) is not { } p) return null;
        return new Canvas((int)(p.Width * scale / 2) + 2, (int)(p.Height * scale / 2) + 2).Put(p, scale / 2, alpha).Done();
    }

    private (Picture, int)? plate()
    {
        var c = new Canvas(280, 56).Fill(moved(pill(276, 50), 0, 0), (_, _) => (0, 0, 0, 0.5f));
        write(c, "RPM", 28, Rgb.White, 2, -128);
        return c.Done();
    }

    // Triangles' texts are narrow; while one shows, lazer widens it from 0.8 to 1.2, most of it at once: hits get the width they have for most of the time.
    private (Picture, int)? result(string letters, Rgb colour) => argon ? text(letters, 20, colour, 5) : text(letters, 20, colour, 0, letters == "MISS" ? 0.85f : 1.15f);

    private (Picture, int)? text(string letters, float size, Rgb? colour, float spacing = 0, float wide = 1)
    {
        var c = new Canvas((int)MathF.Ceiling(width(letters, size, spacing) * wide) + (spacing > 0 ? 4 : 0), (int)MathF.Ceiling(size));
        write(c, letters, size, colour ?? Rgb.White, spacing, null, wide);
        return c.Done();
    }

    private const float baked = 100; // the size lazer's fonts are stored at
    private float width(string letters, float size, float spacing) => letters.Sum(l => (font.Value.Get(l)?.XAdvance ?? 0) * size / baked) + spacing * (letters.Length - 1);

    // In the middle of the canvas, or from the given place to the right. All letters stand on one line, centred by the height of a capital.
    private void write(Canvas c, string letters, float size, Rgb colour, float spacing, float? from, float wide = 1)
    {
        float scale = size / baked, x = from ?? -width(letters, size, spacing) / 2;
        var tall = font.Value.Get('0'); float centre = tall == null ? 0 : tall.YOffset + heightOf('0') / 2f;
        foreach (char l in letters)
        {
            if (font.Value.Get(l) is not { } glyph) continue;
            using var upload = font.Value.Get($"{font.Value.FontName}/{l}");
            if (upload != null)
            {
                var rgba = new byte[upload.Width * upload.Height * 4]; int i = 0;
                foreach (var p in upload.Data) { (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (colour.R, colour.G, colour.B, p.A); i += 4; }
                c.Put(new Picture(upload.Width, upload.Height, rgba), scale, 1, (x + (glyph.XOffset + upload.Width / 2f) * scale) * wide, (glyph.YOffset + upload.Height / 2f - centre) * scale, wide);
            }
            x += glyph.XAdvance * scale + spacing;
        }
    }
    private int heightOf(char l) { using var u = font.Value.Get($"{font.Value.FontName}/{l}"); return u?.Height ?? 0; }

    // ---- shapes: distance to the edge, negative inside; the middle of the canvas is 0,0 ----

    private delegate float Shape(float x, float y);
    private delegate (float R, float G, float B, float A) Paint(float x, float y);

    private static Shape disc(float size) => (x, y) => MathF.Sqrt(x * x + y * y) - size / 2;
    private static Shape ring(float size, float line) => (x, y) => MathF.Abs(MathF.Sqrt(x * x + y * y) - (size - line) / 2) - line / 2;
    private static Shape pill(float width, float height) => (x, y) => MathF.Sqrt(MathF.Pow(Math.Max(MathF.Abs(x) - (width - height) / 2, 0), 2) + y * y) - height / 2;
    private static Shape moved(Shape s, float dx, float dy) => (x, y) => s(x - dx, y - dy);
    private static Shape both(Shape a, Shape b) => (x, y) => Math.Max(a(x, y), b(x, y));
    private static Shape either(Shape a, Shape b) => (x, y) => Math.Min(a(x, y), b(x, y));
    private static Shape hollow(Shape s, float line) => (x, y) => { float d = s(x, y); return Math.Max(d, -d - line); };
    // Part of a ring with round ends: share of the whole ring, its middle in the given direction.
    private static Shape arc(float size, float line, float middle, float share) => (x, y) =>
    {
        float radius = (size - line) / 2, half = share * MathF.PI, angle = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(y, x) - middle, MathF.Tau));
        if (angle <= half) return MathF.Abs(MathF.Sqrt(x * x + y * y) - radius) - line / 2;
        float far = MathF.Sqrt(x * x + y * y), px = far * MathF.Cos(angle - half) - radius, py = far * MathF.Sin(angle - half);
        return MathF.Sqrt(px * px + py * py) - line / 2;
    };
    // The spinner's left arc; its middle is the middle of the picture.
    private static Shape sideArc(float share) => moved(arc(LazerSizes.Disc, LazerSizes.SideLine, MathF.PI, share), LazerSizes.SideArc, 0);
    // Two strokes meeting in a point on the right.
    private static Shape chevron(float cx, float cy, float reach, float rise, float line) => (x, y) =>
    {
        float px = x - cx + reach / 2, py = MathF.Abs(y - cy), t = Math.Clamp(((reach - px) * reach + py * rise) / (reach * reach + rise * rise), 0, 1);
        float dx = px - reach * (1 - t), dy = py - rise * t;
        return MathF.Sqrt(dx * dx + dy * dy) - line / 2;
    };
    private static Shape triangle(float cx, float cy, float size) => (x, y) =>
        Math.Max(y - cy - size * 0.433f, MathF.Abs(x - cx) * 0.866f - (y - cy + size * 0.433f) * 0.5f);
    private static Shape ticks(int count, float radius, float length, float line) => (x, y) =>
    {
        float step = MathF.Tau / count, turn = MathF.Round(MathF.Atan2(y, x) / step) * step, along = x * MathF.Cos(turn) + y * MathF.Sin(turn), beside = -x * MathF.Sin(turn) + y * MathF.Cos(turn);
        return MathF.Sqrt(MathF.Pow(Math.Max(MathF.Abs(along - radius) - length / 2, 0), 2) + beside * beside) - line / 2;
    };

    private static Paint white(float alpha = 1) => (_, _) => (255, 255, 255, alpha);
    private static Paint grey(float shade, float alpha = 1) => (_, _) => (255 * shade, 255 * shade, 255 * shade, alpha);
    private static Paint down(float top, float bottom, float height, float alpha = 1) => (_, y) => { float g = 255 * (top + (bottom - top) * Math.Clamp(y / height + 0.5f, 0, 1)); return (g, g, g, alpha); };
    private static Paint fade(Rgb a, Rgb b, float height, float shade = 1) => (_, y) =>
    {
        float t = Math.Clamp(y / height + 0.5f, 0, 1);
        return ((a.R + (b.R - a.R) * t) * shade, (a.G + (b.G - a.G) * t) * shade, (a.B + (b.B - a.B) * t) * shade, 1);
    };

    private sealed class Canvas
    {
        private readonly int width, height, density;
        private readonly float[] rgba; // colour not multiplied by alpha; clear pixels keep the colour of the nearest shape, so edges stay clean
        private readonly float[] near;

        public Canvas(int unitsWide, int unitsHigh, int density = 2)
        {
            this.density = density; width = Math.Max(1, unitsWide) * density; height = Math.Max(1, unitsHigh) * density;
            rgba = new float[width * height * 4]; near = new float[width * height]; Array.Fill(near, float.MaxValue);
        }

        private delegate (float R, float G, float B, float A, float Far) Pixel(float x, float y);
        private Canvas each(Pixel pixel, int left = 0, int top = 0, int right = int.MaxValue, int bottom = int.MaxValue)
        {
            left = Math.Max(0, left); right = Math.Min(width, right); top = Math.Max(0, top); bottom = Math.Min(height, bottom);
            if (top < bottom) Parallel.For(top, bottom, py =>
            {
                for (int px = left, i = py * width + left; px < right; px++, i++)
                {
                    var (r, g, b, a, far) = pixel((px + 0.5f - width / 2f) / density, (py + 0.5f - height / 2f) / density);
                    int at = i * 4; float below = rgba[at + 3], total = a + below * (1 - a);
                    if (total <= 0) { if (far < near[i]) { near[i] = far; (rgba[at], rgba[at + 1], rgba[at + 2]) = (r, g, b); } continue; }
                    if (a <= 0) continue;
                    float share = a / total;
                    rgba[at] += (r - rgba[at]) * share; rgba[at + 1] += (g - rgba[at + 1]) * share; rgba[at + 2] += (b - rgba[at + 2]) * share; rgba[at + 3] = total;
                }
            });
            return this;
        }

        public Canvas Fill(Shape shape, Paint paint) => each((x, y) => { float d = shape(x, y); var (r, g, b, a) = paint(x, y); return (r, g, b, a * Math.Clamp(0.5f - d * density, 0, 1), d); });

        public Canvas Glow(float radius, float reach, Rgb colour, float strength) => each((x, y) =>
        {
            float t = Math.Clamp(1 - Math.Abs(MathF.Sqrt(x * x + y * y) - radius) / reach, 0, 1);
            return (colour.R, colour.G, colour.B, strength * t * t, 0);
        });

        // A glow around a shape, strongest at its edge.
        public Canvas Halo(Shape shape, float reach, Rgb colour, float strength) => each((x, y) =>
        {
            float t = Math.Clamp(1 - Math.Max(shape(x, y), 0) / reach, 0, 1);
            return (colour.R, colour.G, colour.B, strength * t * t, 0);
        });

        public Canvas Cut(Shape shape)
        {
            for (int py = 0, i = 3; py < height; py++)
                for (int px = 0; px < width; px++, i += 4)
                    rgba[i] *= 1 - Math.Clamp(0.5f - shape((px + 0.5f - width / 2f) / density, (py + 0.5f - height / 2f) / density) * density, 0, 1);
            return this;
        }

        // Another picture, scale = units per pixel, its middle at the given place; averaged where it gets smaller.
        public Canvas Put(Picture p, float scale, float alpha = 1, float cx = 0, float cy = 0, float wide = 1)
        {
            int fine = Math.Clamp((int)MathF.Ceiling(1 / (scale * density)), 1, 4);
            return each((x, y) =>
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < fine; sy++)
                    for (int sx = 0; sx < fine; sx++)
                    {
                        float u = (x + ((sx + 0.5f) / fine - 0.5f) / density - cx) / (scale * wide) + p.Width / 2f - 0.5f, v = (y + ((sy + 0.5f) / fine - 0.5f) / density - cy) / scale + p.Height / 2f - 0.5f;
                        int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v);
                        for (int k = 0; k < 4; k++)
                        {
                            int ix = x0 + (k & 1), iy = y0 + (k >> 1);
                            if (ix < 0 || iy < 0 || ix >= p.Width || iy >= p.Height) continue;
                            int at = (iy * p.Width + ix) * 4;
                            float w = ((k & 1) == 1 ? u - x0 : 1 - u + x0) * (k >> 1 == 1 ? v - y0 : 1 - v + y0) * p.Rgba[at + 3];
                            r += p.Rgba[at] * w; g += p.Rgba[at + 1] * w; b += p.Rgba[at + 2] * w; a += w;
                        }
                    }
                return a <= 0 ? (255, 255, 255, 0, float.MaxValue) : (r / a, g / a, b / a, a / (fine * fine * 255) * alpha, 0);
            }, from(cx, p.Width, width), from(cy, p.Height, height), to(cx, p.Width, width), to(cy, p.Height, height)); // nothing of it lies outside

            int from(float c, int size, int all) => (int)MathF.Floor((c - (size / 2f + 1) * scale) * density + all / 2f) - 1;
            int to(float c, int size, int all) => (int)MathF.Ceiling((c + (size / 2f + 1) * scale) * density + all / 2f) + 1;
        }

        public (Picture, int) Done()
        {
            var bytes = new byte[rgba.Length];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)Math.Clamp(MathF.Round(i % 4 == 3 ? rgba[i] * 255 : rgba[i]), 0, 255);
            return (new Picture(width, height, bytes), density);
        }
    }
}
