using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone HUD's icon table (docs/android-port.md "Mobile HUD"): which action gets which embedded game-icons.net picture
/// (assets/mobile-icons, attributions in its LICENSES.md), handed to the painter as an embedded resource name in its
/// <see cref="UiPainter.DiscIconProperty"/> — a value ending in <c>.png</c> there is a picture, the old glyph words
/// (<c>"cog"</c>…) draw as before, and an action the table has no picture for simply keeps its caption. <see cref="Decorate"/>
/// gives the cluster's own controls (the drawer tiles, the orders tiles, the stats and actions discs, named <c>mobile-*</c> by
/// <see cref="MobileHud"/>) their icon and a caption line cap, called by <see cref="MobileSlots"/> as the last of the cluster;
/// the slots' discs and picker rows ask <see cref="ForResource"/> directly, their builder being <see cref="MobileSlots"/>'s own.
/// </summary>
static class MobileIcons
{
    /// <summary>
    /// The embedded resource name an icon file's name becomes (the csproj's <c>MobileIcons.%(Filename)</c> logical names).
    /// </summary>
    const string ResourcePrefix = "MobileIcons.", ResourceSuffix = ".png";

    /// <summary>
    /// The caption line cap the decorated controls get: word-wrapped, shrinking to readable size before it ellipsizes (the painter's
    /// <see cref="UiPainter.MaxTextLinesProperty"/> path).
    /// </summary>
    const string MaxLines = "2";

    /// <summary>
    /// The picker's bindable actions' pictures, by action (the slot discs' and picker rows' key — their control's action string carries
    /// only a slot index). The floors and the pause have no picture here: the game's own arrow art, the speed plates' "II" and the
    /// game-icons.net sets' lack of a clean pause or floor glyph make the captions the better read; such actions stay caption-only.
    /// </summary>
    static readonly Dictionary<InputAction, string> ResourceByAction = new()
    {
        [InputAction.ToggleBlock] = "block", [InputAction.ToggleHold] = "hold", [InputAction.TogglePassive] = "passive",
        [InputAction.ToggleRanged] = "aim", [InputAction.ToggleSneak] = "sneak", [InputAction.ToggleTaunt] = "taunt",
        [InputAction.CycleRunSpeed] = "run", [InputAction.Medic] = "medic", [InputAction.Rescue] = "rescue",
        [InputAction.Rest] = "rest", [InputAction.SelectAll] = "select-all", [InputAction.AttackMove] = "attack-move",
        [InputAction.QuickSave] = "save", [InputAction.QuickLoad] = "load", [InputAction.ToggleBuild] = "build",
        [InputAction.ToggleMap] = "map", [InputAction.ToggleInventory] = "inventory", [InputAction.ToggleCharacterStats] = "stats",
    };

    /// <summary>
    /// The cluster's pictures, by the stable action string the control fires: the drawer's tiles (the saves, build, help, feedback,
    /// settings, pause menu, and the desktop's shortcut windows), the orders tiles (the orders panel's own toggles and the run step)
    /// and the stats and actions discs. The drawer's cog and the floor arrows already carry art (the vector wheel, the game's own
    /// skins) and the speed plates their "II"/"1x" captions, so none of them is here.
    /// </summary>
    static readonly Dictionary<string, string> ResourceByControlAction = new(StringComparer.Ordinal)
    {
        ["mobile:quicksave"] = "save", ["mobile:quickload"] = "load", ["meitou:build"] = "build", ["meitou:help"] = "help",
        ["mobile:feedback"] = "feedback", ["mobile:options"] = "options", ["mobile:menu"] = "menu",
        ["meitou:inventory"] = "inventory", ["mobile:map"] = "map", ["mobile:squad"] = "squad", ["mobile:tech"] = "research",
        ["meitou:medic"] = "medic", ["meitou:rescue"] = "rescue", ["mobile:rest"] = "rest",
        ["meitou:order.Block"] = "block", ["meitou:order.Hold"] = "hold", ["meitou:order.Passive"] = "passive",
        ["meitou:order.Ranged"] = "aim", ["meitou:order.Sneak"] = "sneak", ["meitou:order.Taunt"] = "taunt",
        ["meitou:runspeed.1"] = "run", ["mobile:selectall"] = "select-all", ["mobile:attackmove"] = "attack-move",
        ["mobile:stats"] = "stats", ["mobile:actions"] = "actions",
    };

    /// <summary>
    /// The embedded resource name of <paramref name="action"/>'s picture, or null for the actions that stay caption-only.
    /// </summary>
    internal static string? ForResource(InputAction action) =>
        ResourceByAction.GetValueOrDefault(action) is { } name ? Resource(name) : null;

    /// <summary>
    /// The embedded resource name an icon file's name becomes.
    /// </summary>
    static string Resource(string name) => ResourcePrefix + name + ResourceSuffix;

    /// <summary>
    /// The pictures and caption cap of the mobile cluster's controls this frame: every control <see cref="MobileHud"/> named
    /// <c>mobile-*</c> whose action the table knows gets its icon and a two-line caption (word-wrapped, shrinking before it
    /// ellipsizes); the desktop's widgets share some of these actions but never the name, so none is touched.
    /// </summary>
    internal static void Decorate(List<UiControl> controls)
    {
        foreach (UiControl c in controls)
        {
            if (!c.Name.StartsWith("mobile-", StringComparison.Ordinal)
                || ResourceByControlAction.GetValueOrDefault(c.Action) is not { } name
                || c.Properties is not Dictionary<string, string> properties) continue;   // every mobile builder hands it its own dictionary

            properties[UiPainter.DiscIconProperty] = Resource(name);
            properties[UiPainter.MaxTextLinesProperty] = MaxLines;
        }
    }
}
