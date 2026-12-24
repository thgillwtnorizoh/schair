using System.Globalization;
using Ohno.CircleGame.Rendering;

namespace Ohno.CircleGame.Skins;

// skin.ini, osu! mode, only what drawing the playfield needs. Follows the original's reader: the first
// entry of a key counts, keys are case sensitive, "//" starts a comment, a bad value keeps the default.
public sealed class SkinSettings
{
    public const int MaxFileBytes = 1024 * 1024; // our own limit; no real skin comes near it

    public double Version = 2.7; // the default skin, the "User" folder and skins without skin.ini
    public bool IsDefault;
    public bool SliderBallFlip, AllowSliderBallTint, SpinnerNoBlink, OverlayAboveNumber = true, SpinnerFadePlayfield;
    public int AnimationFramerate = -1, CircleOverlap = -2, ScoreOverlap, ComboOverlap;
    public string CirclePrefix = "default", ScorePrefix = "score", ComboPrefix = "score";
    public bool CursorExpand = true, CursorCentre = true, CursorRotate = true, CursorTrailRotate, LayeredHitSounds = true, ComboBurstRandom;
    public bool AccentPieces; // only lazer's Argon in the ruleset: ball, ticks and follow circle take the combo colour, the ball keeps a white rim
    public LazerLook Look;    // only lazer's own skins in the ruleset: how results, hits and spinners move
    public int[] ComboBurstSounds = []; // combos at which the skin wants a sound, instead of the usual ones
    public Dictionary<string, Rgb> Colours = new(defaults);

    // "New style" looks apply to the default skin and to skins of a version above 1.
    public bool NewStyle => IsDefault || Version > 1.0;
    // Time per picture of menu-back, play-skip, sliderfollowcircle, followpoint and scorebar-colour; all others run at 60 per second.
    public double FrameTime(int count) => 1000.0 / (AnimationFramerate > 0 ? AnimationFramerate : Math.Max(1, count));

    private static readonly Dictionary<string, Rgb> defaults = new()
    {
        ["Combo1"] = new(255, 192, 0), ["Combo2"] = new(0, 202, 0), ["Combo3"] = new(18, 124, 255), ["Combo4"] = new(242, 24, 57),
        ["SliderBall"] = new(2, 170, 255), ["SliderBorder"] = new(255, 255, 255), ["SpinnerApproachCircle"] = new(77, 139, 217),
        ["SongSelectActiveText"] = new(0, 0, 0), ["SongSelectInactiveText"] = new(255, 255, 255),
    };

    public static SkinSettings Default => new() { IsDefault = true };

    public static SkinSettings Read(IEnumerable<string> lines)
    {
        var sections = new Dictionary<string, Dictionary<string, string>> { ["General"] = [], ["Colours"] = [], ["Fonts"] = [] };
        string section = "General";
        foreach (string raw in lines)
        {
            if (raw.StartsWith('['))
            {
                int end = raw.IndexOf(']');
                section = end < 0 ? raw.Trim('[') : raw[1..end];
                continue;
            }
            string line = raw.Trim();
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment == 0 || line.Length == 0 || !sections.TryGetValue(section, out var into)) continue;
            if (comment > 0) line = line[..comment].Trim();
            string[] parts = line.Split(':');
            if (parts.Length > 1) into.TryAdd(parts[0].Trim(), parts[1].Trim());
        }

        var s = new SkinSettings { Version = 1.0 };
        var general = sections["General"]; var fonts = sections["Fonts"]; var colours = sections["Colours"];
        if (general.TryGetValue("Version", out string? version))
        {
            // The original falls back to the whole default skin when this number cannot be read; here it only keeps 1.0.
            if (version == "latest") s.Version = 2.7;
            else if (double.TryParse(version, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) s.Version = v;
        }
        flag(general, "SliderBallFlip", ref s.SliderBallFlip);
        flag(general, "SliderBallDontRotate", ref s.SliderBallFlip);
        flag(general, "HitCircleOverlayAboveNumber", ref s.OverlayAboveNumber);
        flag(general, "HitCircleOverlayAboveNumer", ref s.OverlayAboveNumber);
        flag(general, "SpinnerNoBlink", ref s.SpinnerNoBlink);
        flag(general, "AllowSliderBallTint", ref s.AllowSliderBallTint);
        s.SpinnerFadePlayfield = !s.NewStyle;
        flag(general, "SpinnerFadePlayfield", ref s.SpinnerFadePlayfield);
        number(general, "AnimationFramerate", ref s.AnimationFramerate);
        flag(general, "CursorExpand", ref s.CursorExpand); flag(general, "CursorCentre", ref s.CursorCentre); flag(general, "CursorRotate", ref s.CursorRotate);
        flag(general, "ComboBurstRandom", ref s.ComboBurstRandom);
        if (general.TryGetValue("CustomComboBurstSounds", out string? bursts))
            s.ComboBurstSounds = bursts.Split(',').Take(1000).Select(t => int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1).Where(n => n >= 0).ToArray();
        flag(general, "CursorTrailRotate", ref s.CursorTrailRotate); flag(general, "LayeredHitSounds", ref s.LayeredHitSounds);
        if (fonts.TryGetValue("HitCirclePrefix", out string? circle) && circle.Length > 0) s.CirclePrefix = circle;
        if (fonts.TryGetValue("ScorePrefix", out string? score) && score.Length > 0) s.ScorePrefix = score;
        if (fonts.TryGetValue("ComboPrefix", out string? combo) && combo.Length > 0) s.ComboPrefix = combo;
        number(fonts, "HitCircleOverlap", ref s.CircleOverlap);
        number(fonts, "ComboOverlap", ref s.ComboOverlap);
        number(fonts, "ScoreOverlap", ref s.ScoreOverlap);

        s.Colours = [];
        foreach (var (key, value) in colours) if (Colour(value) is { } c) s.Colours[key] = c;
        bool own = s.Colours.ContainsKey("Combo1"); // a skin with its own first combo colour gets none of the default ones
        foreach (var (key, value) in defaults) if (!own || !key.StartsWith("Combo", StringComparison.Ordinal)) s.Colours.TryAdd(key, value);
        return s;
    }

    // "r,g,b" or "r,g,b,a"; numbers outside 0-255 wrap like the original's byte conversion. Opacity is ignored.
    public static Rgb? Colour(string text)
    {
        string[] parts = text.Split(',');
        if (parts.Length is not (3 or 4)) return null;
        Span<int> v = stackalloc int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i])) return null;
        return new((byte)v[0], (byte)v[1], (byte)v[2]);
    }

    private static void flag(Dictionary<string, string> from, string key, ref bool value)
    {
        if (!from.TryGetValue(key, out string? text)) return;
        if (bool.TryParse(text, out bool b)) value = b;
        else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) value = i != 0;
    }

    private static void number(Dictionary<string, string> from, string key, ref int value)
    {
        if (from.TryGetValue(key, out string? text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) value = i;
    }
}

// What the playfield asks of a skin. Pictures come from beatmap, user skin or default, in that order.
public interface ISkin
{
    SkinSettings Settings { get; }
    SkinPicture? Find(string name, int sources = 7);
    // name-0, name-1, ... (dash "") or the single picture, whichever the original would choose.
    IReadOnlyList<SkinPicture> Animation(string name, string dash = "-");
}

public enum LazerLook { None, Argon, ArgonPro, Triangles }
