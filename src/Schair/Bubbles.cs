using System;
using System.Collections.Generic;
using System.Numerics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Ohno.Game.Skins;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Ohno.Ruleset;

/// <summary>One thing that was hit or missed, and where.</summary>
public readonly record struct Bubble(int Time, Vector2 At, int Note, bool Hit, int Combo);

// lazer's Bubbles mod: every judged part of a note leaves a bubble that grows and pops.
public sealed class Bubbles(IRenderer renderer, PlayfieldScene scene)
{
    private const int most = 200; // shown at once
    private readonly IReadOnlyList<SkinPicture> disc = [draw(renderer)];

    private static SkinPicture draw(IRenderer renderer)
    {
        const int size = 256; var pixels = new Rgba32[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                pixels[y * size + x] = new(255, 255, 255, (byte)(255 * Math.Clamp(size / 2f - 1 - Vector2.Distance(new(x + 0.5f, y + 0.5f), new(size / 2f)), 0, 1)));
        return new("schair-bubble", 128, 128, SkinSource.Default, new SkinTexture(renderer, new TextureUpload(Image.LoadPixelData<Rgba32>(pixels, size, size)), size, size));
    }

    private static float outQuint(float t) => 1 - MathF.Pow(1 - t, 5);

    // all: in the order of their times
    public void Draw(List<Sprite> to, Func<Sprite> fresh, IReadOnlyList<Bubble> all, int now)
    {
        float fade = scene.Preempt * 2, length = 1700 + MathF.Pow(fade, 1.07f);
        int end = all.Count; while (end > 0 && all[end - 1].Time > now) end--;
        int first = end; while (first > 0 && end - first < most && now - all[first - 1].Time < length) first--;
        for (int i = first; i < end; i++)
        {
            var b = all[i]; float age = (now - b.Time) / length, full = 0.95f * Math.Min(1.75f, 1.25f + 0.005f * b.Combo), scale, alpha = 1;
            if (age < 0.8f) scale = full * age / 0.8f;
            else { float t = Math.Min(1, (age - 0.8f) / 0.2f); scale = full * (1 + 0.5f * outQuint(t)); alpha = 1 - MathF.Sqrt(1 - (t - 1) * (t - 1)); }
            var c = scene.Objects[b.Note].Colour; Rgb dark = b.Hit ? new((byte)(c.R / 1.1f), (byte)(c.G / 1.1f), (byte)(c.B / 1.1f)) : new(0, 0, 0);
            float open = outQuint(Math.Min(1, age / 0.3f));
            byte mix(byte goal) => (byte)(255 + (goal - 255) * open);
            void add(float size, Rgb colour)
            {
                var s = fresh(); s.Frames = disc; s.Field = SpriteField.Playfield; s.Origin = SpriteOrigin.Centre; s.Position = b.At; s.Scale = size; s.Alpha = alpha * 0.8f; s.Colour = colour;
                to.Add(s);
            }
            if (b.Hit && open < 1) { add(scale, new(mix(dark.R), mix(dark.G), mix(dark.B))); add(scale * (1 - 0.571f * (1 - open)), dark); }
            else add(scale, dark);
        }
    }

    // "wow!" hits everything at its time.
    public static List<Bubble> Perfect(PlayfieldScene scene)
    {
        var all = new List<Bubble>();
        foreach (var o in scene.Objects)
        {
            if (o.Kind == SceneKind.Spinner) { all.Add(new(o.End, o.EndPosition, o.Index, true, 0)); continue; }
            if (o.Slider is { } slider)
            {
                all.Add(new(o.Start, slider.BallPosition(o.Start), o.Index, true, 0));
                foreach (var (time, _) in ScoreModes.Payable(slider, o.Start, o.End)) all.Add(new(time, slider.BallPosition(time), o.Index, true, 0));
            }
            else all.Add(new(o.Start, o.EndPosition, o.Index, true, 0));
        }
        all.Sort((a, b) => a.Time.CompareTo(b.Time));
        for (int i = 0; i < all.Count; i++) all[i] = all[i] with { Combo = i + 1 };
        return all;
    }
}
