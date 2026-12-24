using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.Textures;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Framework.Utils;
using osu.Game.Graphics;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using Ohno.CircleGame.Rendering;
using osuTK;
using osuTK.Graphics;
using Sprite = osu.Framework.Graphics.Sprites.Sprite;
using GameBeatmap = osu.Game.Beatmaps.IBeatmap;

namespace Ohno.Ruleset;

// lazer's Blinds: two blinds that close further the more health there is, and open in breaks.
public class OhnoBlinds : Mod, IApplicableToDrawableRuleset<OhnoHitObject>, IApplicableToHealthProcessor
{
    public override string Name => "Blinds"; public override string Acronym => "BL"; public override IconUsage? Icon => OsuIcon.ModBlinds;
    public override ModType Type => ModType.DifficultyIncrease; public override double ScoreMultiplier => 1; public override bool HasImplementation => true;
    public override LocalisableString Description => "Play with blinds on your screen.";
    public override Type[] IncompatibleMods => [typeof(OhnoFlashlight)];

    private BlindsView? view;
    public void ApplyToDrawableRuleset(DrawableRuleset<OhnoHitObject> ruleset) => ruleset.Overlays.Add(view = new BlindsView(ruleset.Beatmap));
    public void ApplyToHealthProcessor(HealthProcessor health) => health.Health.BindValueChanged(e => { if (view != null) view.Wanted = (float)e.NewValue; }, true);
}

public partial class BlindsView(GameBeatmap map) : CompositeDrawable
{
    public float Wanted = 1; // health
    private float health = 1;
    private Drawable left = null!, right = null!, leftPanel = null!, rightPanel = null!, leftBack = null!, rightBack = null!;
    [Resolved] private GameHost host { get; set; } = null!;

    [BackgroundDependencyLoader]
    private void load(TextureStore textures)
    {
        RelativeSizeAxes = Axes.Both;
        var picture = textures.Get("Gameplay/osu/blinds-panel");
        InternalChildren =
        [
            left = new Box { Colour = Color4.Black, RelativeSizeAxes = Axes.Y },
            right = new Box { Colour = Color4.Black, RelativeSizeAxes = Axes.Y },
            leftBack = new Sprite { Texture = picture, Colour = Color4.Gray, RelativeSizeAxes = Axes.Y },
            leftPanel = new Sprite { Texture = picture, RelativeSizeAxes = Axes.Y },
            rightBack = new Sprite { Texture = picture, Colour = Color4.Gray, RelativeSizeAxes = Axes.Y },
            rightPanel = new Sprite { Texture = picture, RelativeSizeAxes = Axes.Y },
        ];
    }

    // How far the blinds are allowed to close at this time: shut from the first note on, open in breaks.
    private float closed(double now)
    {
        if (map.HitObjects.Count == 0) return 0;
        double preempt = osu.Game.Beatmaps.IBeatmapDifficultyInfo.DifficultyRange(map.Difficulty.ApproachRate, 1800, 1200, 450);
        double shut = map.HitObjects[0].StartTime - preempt + 250, open = double.NegativeInfinity;
        foreach (var pause in map.Breaks)
        {
            if (!pause.HasEffect || now < pause.StartTime - 500) continue;
            open = pause.StartTime - 500; if (now >= pause.EndTime + 250) shut = pause.EndTime + 250;
        }
        if (now < shut && open == double.NegativeInfinity) return 0;
        return open > shut ? Interpolation.ValueAt(Math.Clamp(now, open, open + 1000), 1f, 0f, open, open + 1000, Easing.OutSine) : Interpolation.ValueAt(Math.Clamp(now, shut, shut + 2500), 0f, 1f, shut, shut + 2500, Easing.OutBounce);
    }

    protected override void Update()
    {
        base.Update();
        if (host.Window == null) return;
        health += (Wanted - health) * (1 - MathF.Pow(0.5f, (float)Math.Abs(Time.Elapsed) / 30)); // most of the way in 200 ms
        var mapping = new WindowMapping(host.Window.ClientSize.Width, host.Window.ClientSize.Height);
        System.Numerics.Vector2 low = mapping.ToWindow(new(0, 0)), high = mapping.ToWindow(new(512, 384));
        float from = ToLocalSpace(new Vector2(low.X, low.Y)).X, to = ToLocalSpace(new Vector2(high.X, high.Y)).X, spare = (to - from) * 0.05f;
        from -= spare; to += spare;
        float gap = Math.Clamp(health, 0, 1) * closed(Time.Current), width = (to - from) * 0.5f * (0.6f * gap * gap + 0.4f * gap);
        // Black up to the panel's inner edge, reaching out over the side of the window.
        left.X = -DrawWidth; left.Width = DrawWidth + from + width;
        right.X = to - width; right.Width = DrawWidth * 2;
        float panel = DrawHeight * (leftPanel is Sprite { Texture: { } t } ? t.DisplayWidth / t.DisplayHeight : 0);
        leftPanel.Width = rightPanel.Width = leftBack.Width = rightBack.Width = panel;
        leftPanel.X = from + width - panel; rightPanel.X = to - width; leftBack.X = from - panel; rightBack.X = to;
    }
}
