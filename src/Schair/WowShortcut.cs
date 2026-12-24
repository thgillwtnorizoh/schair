using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.Logging;
using osu.Framework.Screens;
using osu.Game;
using osu.Game.Input.Bindings;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens.Play;
using osu.Game.Screens.Ranking;
using osu.Game.Screens.Select;
using osu.Game.Utils;
using osuTK.Input;

namespace Ohno.Ruleset;

// Shift while a play starts in song select = the mods that are on, plus "wow!", like lazer's Ctrl for Auto.
// lazer has no place for this in a ruleset, so it is put into the game by the ruleset's icon in the toolbar.
// Should a later lazer differ, only the shortcut is lost.
public partial class WowShortcut(OsuGame game, GlobalActionContainer actions, IBindable<RulesetInfo> ruleset) : Component, IKeyBindingHandler<GlobalAction>
{
    private static readonly WeakReference<OsuGame?> installed = new(null);
    private bool listening;
    private readonly WeakReference<IScreen?> autoResults = new(null);

    public static void Install(OsuGame? game, GlobalActionContainer? actions, IBindable<RulesetInfo>? ruleset)
    {
        if (game == null || actions == null || ruleset == null || (installed.TryGetTarget(out var known) && known == game)) return;
        installed.SetTarget(game);
        game.Add(new WowShortcut(game, actions, ruleset));
    }

    private bool ours => ruleset.Value?.ShortName == OhnoRuleset.Id;

    protected override void Update()
    {
        base.Update();
        if (listening || game.ScreenStack is not { } stack) return;
        listening = true;
        stack.ScreenPushed += pushed;
    }

    // The loading screen holds its own copy of the mods, which lazer puts back afterwards. The player is made later, from this copy.
    private void pushed(IScreen? from, IScreen to)
    {
        // F2 does nothing on the results of Auto and "wow!", because lazer has not stored them.
        if (from is Player { GameplayState: { } state } && state.Ruleset.ShortName == OhnoRuleset.Id && state.Mods.Any(m => m is ModAutoplay or WowMod)) autoResults.SetTarget(to);
        if (!ours || from is not SoloSongSelect || to is not PlayerLoader loader) return;
        if (GetContainingInputManager()?.CurrentState.Keyboard is not { ShiftPressed: true, ControlPressed: false }) return;
        try { loader.Mods.Value = With(loader.Mods.Value); }
        catch (Exception e) { Logger.Error(e, "schair: could not turn on wow!"); }
    }

    public static IReadOnlyList<Mod> With(IReadOnlyList<Mod> mods)
    {
        if (mods.Any(m => m is WowMod)) return mods;
        var wow = new WowMod();
        var all = mods.Where(m => m is not ICreateReplayData).Append(wow).ToArray(); // one player at a time
        if (!ModUtils.CheckCompatibleSet(all, out var clash)) all = all.Except(clash).Where(m => m != wow).Append(wow).ToArray();
        return all;
    }

    // lazer uses Shift+Enter to open and close a group of maps, so Enter would not start anything. With this ruleset it does what Enter does.
    public bool OnPressed(KeyBindingPressEvent<GlobalAction> e)
    {
        if (e.Action == GlobalAction.ExportReplay)
            return !e.Repeat && autoResults.TryGetTarget(out var results) && results == game.ScreenStack?.CurrentScreen
                   && (results is not ResultsScreen r || r.SelectedScore.Value == null || r.SelectedScore.Value.Equals(r.Score)) && ReplayFiles.ExportAuto();
        if (e.Action != GlobalAction.ToggleCurrentGroup || e.Repeat || !ours || !e.ShiftPressed) return false;
        if (!e.CurrentState.Keyboard.Keys.IsPressed(Key.Enter) && !e.CurrentState.Keyboard.Keys.IsPressed(Key.KeypadEnter)) return false;
        if (game.ScreenStack?.CurrentScreen is not SoloSongSelect) return false;
        actions.TriggerPressed(GlobalAction.Select);
        actions.TriggerReleased(GlobalAction.Select);
        return true;
    }

    public void OnReleased(KeyBindingReleaseEvent<GlobalAction> e) { }
}
