using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's bindable hotkey discs (docs/android-port.md "Mobile HUD"): four sets of three slots anchored in the bottom-right corner as a
/// triangle rather than a row — slots B and C side by side on the bottom edge (C nearest the corner), slot A nestled above between them, and the
/// set switch's smaller disc at the cluster's top-right, its right edge with C's and its height clear of A's rim and C's badge. A bound disc shows
/// its action's picture and caption (the desktop keybind list's own label, <see cref="SettingsMenu.ActionLabel"/>, and
/// <see cref="MobileIcons"/>' picture for it) and tapping it presses
/// that action's plain key exactly as a desktop key press does (see <see cref="Fire"/>). An empty disc shows "+" and tapping it opens the
/// picker; a bound disc's small "+" badge reopens the
/// picker for that slot. The picker lists <see cref="PickerActions"/>; a row rebinds the open slot (tapping its current action again clears it)
/// and a tap outside closes. The set switch's disc cycles the four sets. Bindings live in <see cref="UserConfig.MobileHotkeys"/>, read by
/// <see cref="Attach"/> at the world boot; the desktop never gains a control from this class.
/// </summary>
static class MobileSlots
{
    #region State and persistence

    /// <summary>
    /// The action prefix of the slots' own controls; <see cref="PlayerInterface.ClickHudControl"/> routes it to <see cref="Press"/>.
    /// </summary>
    internal const string ActionPrefix = "mobileslot:";

    /// <summary>
    /// The curated actions the picker offers: the squad stances, the command and traversal actions, and the windows a phone needs. Every caption
    /// is the desktop keybind list's own label, so no new catalog entries are needed.
    /// </summary>
    internal static readonly InputAction[] PickerActions =
    [
        InputAction.ToggleBlock, InputAction.ToggleHold, InputAction.TogglePassive, InputAction.ToggleRanged, InputAction.ToggleSneak,
        InputAction.ToggleTaunt, InputAction.CycleRunSpeed, InputAction.Medic, InputAction.Rescue, InputAction.Rest,
        InputAction.SelectAll, InputAction.AttackMove, InputAction.QuickSave, InputAction.QuickLoad, InputAction.FloorUp,
        InputAction.FloorDown, InputAction.ToggleBuild, InputAction.ToggleMap, InputAction.ToggleInventory,
        InputAction.ToggleCharacterStats, InputAction.Pause,
    ];

    const int SetCount = 4, SlotsPerSet = 3;
    const float Margin = MobileHud.Margin, SlotDisc = MobileHud.Disc, SetDisc = 44, BadgeFraction = 0.5f, SlotGap = 2;

    /// <summary>
    /// How far slot A rides above the B–C row: the height factor of the equilateral triangle three touching discs' centres form.
    /// </summary>
    const float Nest = 0.866f;

    const int SlotTextPixels = 18, SwitchTextPixels = 22, RowTextPixels = 18;

    /// <summary>
    /// The four sets' bound actions (set-major, null an empty slot), the set the discs show, the slot whose picker is open (-1: none), and the
    /// config rebinding saves to.
    /// </summary>
    static readonly InputAction?[,] Slots = new InputAction?[SetCount, SlotsPerSet];
    static int s_set;
    static int s_editing = -1;
    static UserConfig? s_config;

    static MobileSlots()
    {
        for (int s = 0; s < SetCount; s++)
            for (int i = 0; i < SlotsPerSet; i++)
                Slots[s, i] = PickerActions[s * SlotsPerSet + i];
    }

    /// <summary>
    /// Reads the saved bindings (<see cref="UserConfig.MobileHotkeys"/>) at the world boot; unknown action names (an unbound mod's action, an
    /// old build's word) drop out, leaving the default seeded there.
    /// </summary>
    internal static void Attach(UserConfig config)
    {
        s_config = config;
        if (config.MobileHotkeys is not { } saved) return;

        for (int i = 0; i < Math.Min(saved.Length, SetCount * SlotsPerSet); i++)
            if (Enum.TryParse<InputAction>(saved[i], true, out var action))
                Slots[i / SlotsPerSet, i % SlotsPerSet] = action;
    }

    #endregion

    #region Controls

    /// <summary>
    /// Adds the triangle, the set switch and a bound slot's badge under the open screens (docs/android-port.md "Mobile HUD"): where a faithful
    /// panel covers them the panel draws over them and takes the press, uncovered they answer the finger. The picker and the whole cluster's
    /// icons ride over the screens with <see cref="AddChrome"/>.
    /// </summary>
    internal static void AddYielding(PlayerInterface player, List<UiControl> controls)
    {
        float s = PlayerInterface.MobileUiScale;
        float d = SlotDisc * s, gap = SlotGap * s, m = Margin * s;
        var screen = new UiRect(0, 0, player.Width, player.Height);

        // Bottom edge: slot C nearest the corner, slot B beside it; slot A nestled directly above, between the two.
        var centreC = new Vector2(screen.Width - m - d / 2, screen.Height - m - d / 2);
        var centreB = new Vector2(centreC.X - d - gap, centreC.Y);
        var centreA = new Vector2((centreB.X + centreC.X) / 2, centreB.Y - (d + gap) * Nest);

        // The set switch rides the cluster's top-right corner: its right edge flush with C's and its centre lifted past A's rim (a Pythagoras
        // tangent to A at a gap), so it never covers a slot or a badge (flush-above-C sat on A's rim and read as an overlap).
        float setD = SetDisc * s;
        float xSet = screen.Width - m - setD / 2;
        float reachSet = (d + setD) / 2 + gap;
        float dxSet = xSet - centreA.X;
        float aboveA = MathF.Sqrt(Math.Max(0f, reachSet * reachSet - dxSet * dxSet));
        var centreSet = new Vector2(xSet, Math.Min(centreC.Y - d / 2 - gap - setD / 2, centreA.Y - aboveA));

        for (int i = 0; i < SlotsPerSet; i++)
        {
            var centre = i switch { 0 => centreA, 1 => centreB, _ => centreC };
            controls.Add(SlotControl(i, centre, d));
            if (Slots[s_set, i] is not null) controls.Add(BadgeControl(i, centre, d));
        }

        controls.Add(SwitchControl(centreSet, SetDisc * s));
    }

    /// <summary>
    /// The open picker over the screens — called last of the phone's chrome, so it sits above everything else the phone draws — and the whole
    /// cluster's icons (<see cref="MobileIcons.Decorate"/>, which needs the controls the earlier builders added).
    /// </summary>
    internal static void AddChrome(PlayerInterface player, List<UiControl> controls)
    {
        if (s_editing >= 0) AddPicker(controls, new UiRect(0, 0, player.Width, player.Height), PlayerInterface.MobileUiScale);
        MobileIcons.Decorate(controls);
    }

    /// <summary>
    /// One slot's disc: its action's picture and caption, or "+" empty; lit (the active fill) while its picker is open, as the cluster's own
    /// popup buttons are lit while their popup is open.
    /// </summary>
    static UiControl SlotControl(int slot, Vector2 centre, float d)
    {
        var properties = TextProperties(SlotTextPixels);
        if (s_editing == slot) properties["Checked"] = "true";
        string caption = "+";
        if (Slots[s_set, slot] is { } bound)
        {
            caption = Loc.Tr(SettingsMenu.ActionLabel(bound));
            AddIcon(properties, bound);
        }

        return Round($"mobile-slot-{slot}", caption, ActionPrefix + slot,
            new(centre.X - d / 2, centre.Y - d / 2, d, d), properties);
    }

    /// <summary>
    /// Gives a disc or picker row its action's picture and a two-line caption (<see cref="MobileIcons"/>, and the painter's
    /// <see cref="UiPainter.MaxTextLinesProperty"/> path); actions without a picture keep the caption alone.
    /// </summary>
    static void AddIcon(Dictionary<string, string> properties, InputAction action)
    {
        if (MobileIcons.ForResource(action) is not { } icon) return;

        properties[UiPainter.DiscIconProperty] = icon;
        properties[UiPainter.MaxTextLinesProperty] = "2";
    }

    /// <summary>
    /// The bound slot's small "+" badge on its disc's outward rim (A above, B top-left, C top-right, away from the triangle's inside), half over
    /// the edge; a tap reopens the picker for that slot.
    /// </summary>
    static UiControl BadgeControl(int slot, Vector2 centre, float d)
    {
        float bd = d * BadgeFraction;
        var outward = slot switch
        {
            0 => new Vector2(0, -1f),
            1 => new Vector2(-0.707f, -0.707f),
            _ => new Vector2(0.707f, -0.707f),
        };
        var at = centre + outward * d / 2;
        return Round($"mobile-slot-edit-{slot}", "+", ActionPrefix + "edit:" + slot, new(at.X - bd / 2, at.Y - bd / 2, bd, bd),
            TextProperties(SwitchTextPixels));
    }

    /// <summary>
    /// The corner pocket's smaller disc, "n/4" for the set it shows; a tap cycles to the next.
    /// </summary>
    static UiControl SwitchControl(Vector2 centre, float d) =>
        Round("mobile-slot-set", $"{s_set + 1}/{SetCount}", ActionPrefix + "set", new(centre.X - d / 2, centre.Y - d / 2, d, d),
            TextProperties(SwitchTextPixels));

    /// <summary>
    /// The picker for the open slot: a screen-wide catcher first (a release anywhere outside what was added after it closes the picker; the
    /// plate and rows, added later, take the releases over themselves and are no-ops or picks), then the panel above the corner's discs and its
    /// rows, four to a line as in the actions popup.
    /// </summary>
    static void AddPicker(List<UiControl> controls, UiRect screen, float s)
    {
        controls.Add(new("mobile-slot-catcher", "Widget", new(0, 0, screen.Width, screen.Height), "", ActionPrefix + "close", "", true,
            new Dictionary<string, string>(), Vector4.Zero, Pickable: true));

        float row = MobileHud.ButtonSize * s, rowGap = MobileHud.ButtonGap * s, pad = MobileHud.Pad * s;
        float panelW = (2 * MobileHud.Pad + 4 * MobileHud.ButtonSize + 3 * MobileHud.ButtonGap) * s;
        int lines = (PickerActions.Length + 3) / 4;
        float panelH = 2 * pad + lines * (row + rowGap) - rowGap;
        float bottom = screen.Height - (Margin + 2 * SlotDisc + 2 * SlotGap) * s;
        var panel = new UiRect(Math.Max(Margin * s, screen.Width - Margin * s - panelW), Math.Max(Margin * s, bottom - panelH), panelW, panelH);
        controls.Add(new("mobile-slot-picker", "Widget", panel, "", "", "Kenshi_FloatingPanelSkin", true, new Dictionary<string, string>(),
            Vector4.Zero, Pickable: true));

        float rowW = (panelW - pad * 2 - 3 * rowGap) / 4;
        for (int i = 0; i < PickerActions.Length; i++)
        {
            var properties = TextProperties(RowTextPixels);
            if (Slots[s_set, s_editing] == PickerActions[i]) properties["Checked"] = "true";
            AddIcon(properties, PickerActions[i]);
            controls.Add(new($"mobile-slot-action-{i}", "Button",
                new(panel.X + pad + (i % 4) * (rowW + rowGap), panel.Y + pad + (i / 4) * (row + rowGap), rowW, row),
                Loc.Tr(SettingsMenu.ActionLabel(PickerActions[i])), ActionPrefix + "action:" + (int)PickerActions[i], "Kenshi_Button1Skin",
                true, properties, Vector4.Zero, Pickable: true));
        }
    }

    /// <summary>
    /// One of the slots' round controls, in the shape the painter draws (<see cref="UiPainter.MobileDiscType"/>, the phone's state colours as
    /// the corner cluster's <see cref="MobileHud"/> discs — its own copies, since these discs are this class's controls).
    /// </summary>
    static UiControl Round(string name, string caption, string action, UiRect at, Dictionary<string, string> properties) =>
        new(name, UiPainter.MobileDiscType, at, caption, action, "", true, properties,
            new Vector4(0.14f, 0.13f, 0.12f, 0.92f), new Vector4(0.90f, 0.88f, 0.83f, 1f), new Vector4(0.24f, 0.22f, 0.20f, 0.94f),
            new Vector4(0.31f, 0.28f, 0.23f, 1f), Pickable: true);

    /// <summary>
    /// The centred-caption properties of a disc or a picker row at the given absolute pixel size (the <c>FontPixels</c> path, as the whole
    /// cluster's text uses).
    /// </summary>
    static Dictionary<string, string> TextProperties(int pixels) =>
        new() { ["TextAlign"] = "Center VCenter", ["FontPixels"] = pixels.ToString(CultureInfo.InvariantCulture) };

    #endregion

    #region Presses

    /// <summary>
    /// A disc, badge, set switch or picker row's release: fire the bound action, open or close the picker, cycle the set, or rebind the open
    /// slot and save.
    /// </summary>
    internal static void Press(PlayerInterface player, UiControl c)
    {
        string key = c.Action[ActionPrefix.Length..];
        if (key == "close") { s_editing = -1; return; }
        if (key == "set") { s_editing = -1; s_set = (s_set + 1) % SetCount; return; }
        if (key.StartsWith("edit:", StringComparison.Ordinal)) { s_editing = Parse(key[5..]); return; }
        if (key.StartsWith("action:", StringComparison.Ordinal))
        {
            Rebind((InputAction)Parse(key[7..]));
            return;
        }

        int slot = Parse(key);
        if (Slots[s_set, slot] is null)
        {
            s_editing = slot;
            return;
        }

        s_editing = -1;
        Fire(player, Slots[s_set, slot]!.Value);
    }

    /// <summary>
    /// Presses the action as a desktop key press does: a key the interface itself takes goes only through <see cref="PlayerInterface.UiKey"/>
    /// (the desktop never hands those to the game); otherwise the key is set in the input state (what a polled action, e.g. QuickSave or the
    /// floor steppers, reads, and its press edge holds for the next tick, <see cref="Host.Input.InputState"/>) and the keydown dispatch runs
    /// (orders, selection, windows). The release in the same frame keeps the key from being held down.
    /// </summary>
    static void Fire(PlayerInterface player, InputAction action)
    {
        if (PlainKey(player, action) is not { } key) return;
        if (player.UiKey(key)) return;

        player.Session.Input.SetKey(key, true);
        player.GameHotkeys.Key(key, shift: false);
        player.Session.Input.SetKey(key, false);
    }

    /// <summary>
    /// The action's plain key: its first non-chord, non-mouse binding (the rule the touch adapter's pan-key resolution uses,
    /// <see cref="TouchInputAdapter"/>), or null when the action is only bound to chords or the mouse.
    /// </summary>
    static EngineKey? PlainKey(PlayerInterface player, InputAction action)
    {
        foreach (var binding in player.Session.Bindings.Get(action))
            if (!binding.IsMouse && !binding.IsChord) return binding.Key;
        return null;
    }

    /// <summary>
    /// Binds the open slot to the picked action — a tap on the slot's own current action clears it — closes the picker, and writes
    /// (<see cref="UserConfig.MobileHotkeys"/>, saved at once as the settings screens save).
    /// </summary>
    static void Rebind(InputAction action)
    {
        if (s_editing < 0) return;
        Slots[s_set, s_editing] = Slots[s_set, s_editing] == action ? null : action;
        s_editing = -1;

        if (s_config is not { } config) return;
        var stored = new string[SetCount * SlotsPerSet];
        for (int i = 0; i < stored.Length; i++) stored[i] = Slots[i / SlotsPerSet, i % SlotsPerSet]?.ToString() ?? "";
        config.MobileHotkeys = stored;
        config.Save();
    }

    /// <summary>
    /// Reads one of this class's own action-string numbers: a slot index or an <see cref="InputAction"/> value.
    /// </summary>
    static int Parse(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    #endregion
}
