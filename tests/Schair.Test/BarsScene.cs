using System.Reflection;
using osu.Framework.Allocation;
using osu.Framework.Audio.Sample;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Beatmaps;
using osu.Game.Overlays;
using osu.Game.Overlays.Toolbar;
using osu.Game.Rulesets;
using osu.Game.Screens.Select;
using osuTK;

/// <summary>OHNO_BARS=1: lazer's own toolbar selector and song select bars with this ruleset's icon, switch sound and numbers,
/// wide and in the narrow form.</summary>
public partial class BarsScene(IBeatmap map, RulesetInfo schair, Action<string> say) : CompositeDrawable
{
    [Cached] private readonly OverlayColourProvider colours = new(OverlayColourScheme.Aquamarine);
    private ToolbarRulesetSelector selector = null!;
    private BeatmapTitleWedge.DifficultyStatisticsDisplay real = null!;

    [BackgroundDependencyLoader]
    private void load()
    {
        RelativeSizeAxes = Axes.Both;
        var bars = map.GetStatistics().Select(s => new BeatmapTitleWedge.StatisticDifficulty.Data(s.Name, s.BarDisplayLength ?? 0, s.BarDisplayLength ?? 0, 1, s.Content)).ToArray();
        var right = new[] { ("Circle Size", "4.2"), ("Approach Rate", "9.6"), ("Accuracy", "8.5"), ("HP Drain", "5") }.Select(x => new BeatmapTitleWedge.StatisticDifficulty.Data(x.Item1, 0.5f, 0.5f, 1, x.Item2)).ToArray();
        var faces = new[] { 0, .12, .37, .62, .87, 1, -1 }.Select(level => new Ohno.Ruleset.MapInfo(100, 0, 0, 0, 0.2 + 0.7 * level, 0, 0, 0, level < 0).Bars().Last())
            .Select(s => new BeatmapTitleWedge.StatisticDifficulty.Data(s.Name, s.BarDisplayLength ?? 0, s.BarDisplayLength ?? 0, 1, s.Content)).ToArray();
        InternalChildren =
        [
            new Box { RelativeSizeAxes = Axes.Both, Colour = colours.Background5 },
            new Container { RelativeSizeAxes = Axes.X, Height = Toolbar.HEIGHT, Child = selector = new ToolbarRulesetSelector() },
            new Container { Position = new Vector2(30, 90), Width = 500, AutoSizeAxes = Axes.Y, Scale = new Vector2(1.8f), Child = new BeatmapTitleWedge.DifficultyStatisticsDisplay { RelativeSizeAxes = Axes.X, Statistics = bars, AccentColour = colours.Highlight1 } },
            new Container { Position = new Vector2(30, 260), Width = 200, AutoSizeAxes = Axes.Y, Scale = new Vector2(1.8f), Child = new BeatmapTitleWedge.DifficultyStatisticsDisplay { RelativeSizeAxes = Axes.X, Statistics = bars, AccentColour = colours.Highlight1 } },
            // As in song select, at the width of a real window.
            new Container { Position = new Vector2(30, 440), Width = 667, AutoSizeAxes = Axes.Y, Scale = new Vector2(1.4f), Child = new GridContainer
            {
                RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Padding = new MarginPadding { Left = SongSelect.WEDGE_CONTENT_MARGIN, Right = 20, Vertical = 7.5f },
                RowDimensions = [new Dimension(GridSizeMode.AutoSize)], ColumnDimensions = [new Dimension(), new Dimension(GridSizeMode.Absolute, 30), new Dimension(GridSizeMode.AutoSize)],
                Content = new Drawable[][] { [real = new BeatmapTitleWedge.DifficultyStatisticsDisplay { RelativeSizeAxes = Axes.X, Statistics = bars, AccentColour = colours.Highlight1 }, Empty(), new BeatmapTitleWedge.DifficultyStatisticsDisplay(autoSize: true) { Statistics = right, AccentColour = colours.Highlight1 }] },
            } },
            // Every face of the Absurdity bar, and "?".
            new Container { Position = new Vector2(30, 560), Width = 800, AutoSizeAxes = Axes.Y, Scale = new Vector2(1.4f), Child = new BeatmapTitleWedge.DifficultyStatisticsDisplay { RelativeSizeAxes = Axes.X, Statistics = faces, AccentColour = colours.Highlight1 } },
        ];
    }

    protected override void LoadComplete()
    {
        base.LoadComplete();
        Scheduler.AddDelayed(() => selector.Current.Value = schair, 500);
        Scheduler.AddDelayed(() =>
        {
            say($"width left for the bars in song select: {real.DrawWidth:0}");
            var sounds = (Dictionary<RulesetInfo, Sample>)typeof(ToolbarRulesetSelector).GetField("rulesetSelectionSample", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(selector)!;
            foreach (var (r, s) in sounds) say($"switch sound of {r.ShortName}: {(s == null ? "none, lazer's default" : $"{s.Length:0} ms")}");
        }, 1500);
    }
}
