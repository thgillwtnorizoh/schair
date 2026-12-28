using System.ComponentModel;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Game.Configuration;
using osu.Game.Localisation;
using osu.Game.Rulesets.UI;
using Ohno.Game.Play;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Configuration;

namespace Ohno.Ruleset;

public enum OhnoSetting
{
    RenderingMethod,
    // lazer's own osu! settings; the values they start with are stable's behaviour
    SnakingInSliders, SnakingOutSliders, HitAnimations, CursorRipples, PlayfieldBorder,
    CursorTrail, CursorTrailLength, CursorColour, CursorTrailColour, CursorRainbow, CursorRainbowSpeed, // not in stable
    RandomizeTexture, RandomizeSound, RandomSeed,
}

public enum RenderingMethod
{
    [Description("Gameplay")] Gameplay,
    [Description("Editor")] Editor, // slider bodies as in the original's editor
}

public class OhnoConfig(SettingsStore? settings, RulesetInfo ruleset) : RulesetConfigManager<OhnoSetting>(settings, ruleset)
{
    protected override void InitialiseDefaults()
    {
        base.InitialiseDefaults();
        SetDefault(OhnoSetting.RenderingMethod, RenderingMethod.Gameplay);
        SetDefault(OhnoSetting.SnakingInSliders, true);
        SetDefault(OhnoSetting.SnakingOutSliders, false);
        SetDefault(OhnoSetting.HitAnimations, true);
        SetDefault(OhnoSetting.CursorRipples, false);
        SetDefault(OhnoSetting.PlayfieldBorder, PlayfieldBorderStyle.None);
        SetDefault(OhnoSetting.CursorTrail, TrailStyle.Skin);
        SetDefault(OhnoSetting.CursorTrailLength, 1f, 0.25f, 3f, 0.05f);
        SetDefault(OhnoSetting.CursorColour, Colour4.White);
        SetDefault(OhnoSetting.CursorTrailColour, Colour4.White);
        SetDefault(OhnoSetting.CursorRainbow, RainbowStyle.Off);
        SetDefault(OhnoSetting.CursorRainbowSpeed, 1f, 0.1f, 5f, 0.1f);
        SetDefault(OhnoSetting.RandomizeTexture, false);
        SetDefault(OhnoSetting.RandomizeSound, false);
        SetDefault(OhnoSetting.RandomSeed, "");
    }

    // For the test program: a setting by its text, as it is stored.
    public void Set(OhnoSetting setting, string text) => ((osu.Framework.Bindables.IParseable)ConfigStore[setting]).Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    public string Text(OhnoSetting setting) => ConfigStore[setting].ToString(null, System.Globalization.CultureInfo.InvariantCulture)!;
}

public partial class OhnoSettings(OhnoRuleset ruleset) : RulesetSettingsSubsection(ruleset)
{
    [BackgroundDependencyLoader]
    private void load()
    {
        var config = (OhnoConfig)Config;
        SettingsItemV2 tick(OhnoSetting setting, osu.Framework.Localisation.LocalisableString caption, osu.Framework.Localisation.LocalisableString hint = default) =>
            new(new FormCheckBox { Caption = caption, HintText = hint, Current = config.GetBindable<bool>(setting) });
        Children =
        [
            new osu.Framework.Graphics.Containers.Container { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Padding = osu.Game.Overlays.SettingsPanel.CONTENT_PADDING, Child = new ReplayBox() },
            new SettingsButtonV2 { Text = "Export the last replay", Action = ReplayFiles.ExportLast },
            new SettingsItemV2(new FormEnumDropdown<RenderingMethod>
            {
                Caption = "Rendering method",
                HintText = "Some extreme sliders look different in osu!'s editor than in a play. \"Editor\" draws them the editor's way.",
                Current = config.GetBindable<RenderingMethod>(OhnoSetting.RenderingMethod),
            }),
            tick(OhnoSetting.SnakingInSliders, RulesetSettingsStrings.SnakingInSliders),
            tick(OhnoSetting.SnakingOutSliders, RulesetSettingsStrings.SnakingOutSliders, "Not in osu!stable. Can be slow on giant sliders."),
            tick(OhnoSetting.HitAnimations, RulesetSettingsStrings.HitAnimations, RulesetSettingsStrings.HitAnimationsOsuTooltip),
            new SettingsItemV2(new FormEnumDropdown<TrailStyle>
            {
                Caption = RulesetSettingsStrings.CursorTrail,
                HintText = "\"Skin\" is the trail your skin asks for. \"Smooth\" is one soft ribbon that gets thinner towards its end, the same with every skin.",
                Current = config.GetBindable<TrailStyle>(OhnoSetting.CursorTrail),
            }),
            new SettingsItemV2(new FormSliderBar<float> { Caption = "Cursor trail length", Current = config.GetBindable<float>(OhnoSetting.CursorTrailLength), LabelFormat = v => $"{v:0.##}x" }),
            new SettingsColour { LabelText = "Cursor colour (white: the skin's)", Current = config.GetBindable<Colour4>(OhnoSetting.CursorColour) },
            new SettingsColour { LabelText = "Cursor trail colour (white: the skin's)", Current = config.GetBindable<Colour4>(OhnoSetting.CursorTrailColour) },
            new SettingsItemV2(new FormEnumDropdown<RainbowStyle>
            {
                Caption = "Rainbow cursor",
                HintText = "Takes the place of the two colours above. \"Time\" keeps changing, \"Movement\" changes as the cursor moves, \"Trail\" spreads the colours along the trail.",
                Current = config.GetBindable<RainbowStyle>(OhnoSetting.CursorRainbow),
            }),
            new SettingsItemV2(new FormSliderBar<float> { Caption = "Rainbow speed", Current = config.GetBindable<float>(OhnoSetting.CursorRainbowSpeed), LabelFormat = v => $"{v:0.#}x" }),
            tick(OhnoSetting.CursorRipples, RulesetSettingsStrings.CursorRipples),
            new SettingsItemV2(new FormEnumDropdown<PlayfieldBorderStyle> { Caption = RulesetSettingsStrings.PlayfieldBorderStyle, Current = config.GetBindable<PlayfieldBorderStyle>(OhnoSetting.PlayfieldBorder) }),
            tick(OhnoSetting.RandomizeTexture, "Randomize texture", "Shuffles the skin's pictures: each one is drawn as another. Also the health bar, score and combo, if the skin has pictures for them. Not in lazer's menus."),
            tick(OhnoSetting.RandomizeSound, "Randomize sound", "Shuffles the skin's hit sounds, and the fail sound and the like. The map's own sounds and the song stay."),
            new SettingsItemV2(new FormTextBox
            {
                Caption = "Random seed",
                HintText = "The same text or number gives the same shuffle again with the same skin. Leave it empty for a new one in every play.",
                Current = config.GetBindable<string>(OhnoSetting.RandomSeed),
            }),
            new SettingsButtonV2 { Text = "Re-roll seed", Action = () => config.SetValue(OhnoSetting.RandomSeed, Shuffle.Roll(config.Get<string>(OhnoSetting.RandomSeed))) },
        ];
    }
}
