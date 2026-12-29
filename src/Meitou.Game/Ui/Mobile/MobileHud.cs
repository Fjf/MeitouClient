using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's corner cluster (docs/android-port.md "Mobile HUD"): two round buttons low at the left that toggle the player's stats popup and the
/// actions popup, and a third low at the right that toggles what a world drag does through <see cref="MobileControls"/>. Each popup opens anchored
/// at the bottom-left, above its button, never in the desktop's corners; both open at once sit side by side, the actions popup right of the stats
/// one. Their content is what the HUD's bindings already hold this frame, painted at <see cref="PlayerInterface.MobileUiScale"/>; the panels' own
/// layout widgets stay hidden while the flag runs. Text sizes are whole pixels (the FontPixels path), so they hold their finger size whatever the
/// window does; the geometry is base pixels times the scale.
/// </summary>
static class MobileHud
{
    /// <summary>
    /// The action prefix of the cluster's own buttons; everything else reuses the HUD's own actions.
    /// </summary>
    internal const string ActionPrefix = "mobile:";

    /// <summary>
    /// The left panel of the desktop that the stats popup replaces, by layout name (the information panel's extending part goes with it).
    /// </summary>
    static readonly string[] HiddenLeftPanels = ["InformationPanel", "ExtendingPanel", "MedicalPanel", "BountyPanel"];

    const float Margin = 12, Disc = 60, Gap = 10, Pad = 14, ColumnGap = 12, ButtonSize = 56, ButtonGap = 6;
    const float StatsLabel = 100, StatsBar = 112, StatsValue = 46, StatsRowPitch = 15;
    const int DiscTextPixels = 22, ButtonTextPixels = 20, NameTextPixels = 26, RowTextPixels = 20, ValueTextPixels = 18, HeaderTextPixels = 22;

    /// <summary>
    /// The panel of the faithful HUD at the screen's bottom right, and the information group's at the left, are laid out but not shown: the popups
    /// carry their content. The squad bar keeps its place unless the cluster sits where it lies, which it then clears.
    /// </summary>
    internal static void BindHud(PlayerInterface player, UiBindings b)
    {
        if (player.Width <= 0 || player.Height <= 0) return;

        var screen = new UiRect(0, 0, player.Width, player.Height);
        foreach (var root in player.FaithfulHud.Roots)
            foreach (var panel in root.Children)
            {
                var at = panel.Position.RelativeTo(screen, panel.RealPosition);
                if (at.Y + at.Height >= player.Height / 2f &&
                    (at.X >= player.Width * PlayerInterface.RightHudPanels || HiddenLeftPanels.Contains(panel.Name)))
                {
                    if (panel.Name.Length > 0) b.Hidden.Add(panel.Name);
                    else b.HiddenWidgets.Add(panel);
                }
            }

        if (player.FaithfulHud.Find("SquadPanel") is { } squad)
        {
            var at = squad.Position.RelativeTo(screen, squad.RealPosition);
            float clear = (Margin + Disc + Gap) * PlayerInterface.MobileUiScale;
            if (at.X < clear) b.Positions["SquadPanel"] = at with { X = clear };
        }
    }

    /// <summary>
    /// The frame's cluster over the arranged controls: open popups first, the round buttons last so they stay above what they open.
    /// <paramref name="medical"/> and <paramref name="speedCaptions"/> are what the HUD shows this frame for the two panels' rows and speed steps.
    /// </summary>
    internal static void AddCluster(PlayerInterface player, List<UiControl> controls, UiBindings b,
        IReadOnlyList<(string Bar, string Name, string Arrows, int? ModBar)> medical, IReadOnlyList<string> speedCaptions)
    {
        float s = PlayerInterface.MobileUiScale;
        var screen = new UiRect(0, 0, player.Width, player.Height);
        float bottom = screen.Height - (Margin + 2 * Disc + 2 * Gap) * s;

        if (player.MobileStatsOpen) AddStatsPopup(player, controls, b, medical, Margin * s, bottom, s);
        if (player.MobileActionsOpen)
        {
            float x = player.MobileStatsOpen ? (Margin + StatsWidth() + ColumnGap) * s : Margin * s;
            AddActionsPopup(player, controls, b, speedCaptions, x, bottom, s);
        }

        AddCornerButtons(player, controls, screen, s);
    }

    /// <summary>
    /// The stats popup: the lead's name and state word over the medical rows the panel binds this frame, grown up from the stats button.
    /// </summary>
    static void AddStatsPopup(PlayerInterface player, List<UiControl> controls, UiBindings b,
        IReadOnlyList<(string Bar, string Name, string Arrows, int? ModBar)> medical, float x, float bottom, float s)
    {
        float height = (Pad + 16 + 4 + 12 + 8 + medical.Count * StatsRowPitch + Pad) * s;
        var plate = new UiRect(x, bottom - height, StatsWidth() * s, height);
        controls.Add(Plate("mobile-stats-panel", plate));
        string ink = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBoxSkin");

        float y = plate.Y + Pad * s;
        controls.Add(Text("mobile-stats-name", new(plate.X + Pad * s, y, plate.Width - 2 * Pad * s, 16 * s),
            b.Text.GetValueOrDefault("NameText", ""), "Center", ink, NameTextPixels));
        y += 20 * s;
        if (b.Text.TryGetValue("HealthText", out string? health))
        {
            string healthInk = b.Properties.GetValueOrDefault("HealthText")?.GetValueOrDefault("TextColour") ?? ink;
            controls.Add(Text("mobile-stats-health", new(plate.X + Pad * s, y, plate.Width - 2 * Pad * s, 12 * s), health, "Center", healthInk,
                RowTextPixels));
            y += 20 * s;
        }

        float labelX = plate.X + Pad * s, barX = labelX + (StatsLabel + 6) * s, valueX = barX + (StatsBar + 6) * s;
        foreach ((string bar, string name, _, int? _) in medical)
        {
            controls.Add(Text($"mobile-{bar}-name", new(labelX, y + 2 * s, StatsLabel * s, 11 * s), name, "Left VCenter", ink, RowTextPixels));
            AddBarLayers(controls, b, bar, new(barX, y + 2 * s, StatsBar * s, 11 * s));
            controls.Add(Text($"mobile-{bar}-value", new(valueX, y + 2 * s, StatsValue * s, 11 * s),
                b.Text.GetValueOrDefault(bar + "Value", ""), "Right VCenter", ink, ValueTextPixels));
            y += StatsRowPitch * s;
        }
    }

    /// <summary>
    /// The actions popup: the clock and money, the floor arrows, the speed steps and the windows and orders the shortcut buttons open, grown up
    /// from the actions button (and right of the stats popup when both are open).
    /// </summary>
    static void AddActionsPopup(PlayerInterface player, List<UiControl> controls, UiBindings b, IReadOnlyList<string> speedCaptions,
        float x, float bottom, float s)
    {
        float height = ActionsHeight() * s;
        var plate = new UiRect(x, bottom - height, ActionsWidth() * s, height);
        controls.Add(Plate("mobile-actions-panel", plate));
        string ink = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBoxSkin");

        float innerX = plate.X + Pad * s, innerW = plate.Width - 2 * Pad * s;
        float y = plate.Y + Pad * s;
        controls.Add(Text("mobile-actions-clock", new(innerX, y, innerW - 38 * s, 12 * s), b.Text.GetValueOrDefault("clock", ""),
            "Left VCenter", ink, HeaderTextPixels));
        controls.Add(Text("mobile-actions-money", new(innerX, y + 16 * s, innerW - 38 * s, 12 * s), b.Text.GetValueOrDefault("MoneyAmountText", ""),
            "Left VCenter", ink, HeaderTextPixels));
        controls.Add(Arrow("mobile-floor-up", new(innerX + innerW - 34 * s, y, 34 * s, 13 * s), "Kenshi_FloorArrowUpSkin",
            b.Actions.GetValueOrDefault("FloorArrowUp", "meitou:floor-up")));
        controls.Add(Arrow("mobile-floor-down", new(innerX + innerW - 34 * s, y + 17 * s, 34 * s, 13 * s), "Kenshi_FloorArrowDownSkin",
            b.Actions.GetValueOrDefault("FloorArrowDown", "meitou:floor-down")));
        y += 34 * s;

        for (int i = 0; i < speedCaptions.Count; i++)
            controls.Add(GameButton($"mobile-speed-{i}", new(innerX + i * (ButtonSize + ButtonGap) * s, y, ButtonSize * s, ButtonSize * s),
                speedCaptions[i], b.Actions.GetValueOrDefault($"TimeSpeedButton{i + 1}", $"meitou:speed.{i}"), true));
        y += (ButtonSize + ButtonGap) * s;

        (string Caption, string Action, bool Enabled)[] tiles =
        [
            (Loc.Tr("Inventory"), b.Actions.GetValueOrDefault("ShortcutInventoryButton", "meitou:inventory"), true),
            (Loc.Tr("Map"), ActionPrefix + "map", true),
            (Loc.Tr("Squad"), ActionPrefix + "squad", true),
            (Loc.Tr("Research"), ActionPrefix + "tech", true),
            (Loc.Tr("Build"), b.Actions.GetValueOrDefault("BuildButton", "meitou:build"), true),
            (Loc.Tr("Medic"), b.Actions.GetValueOrDefault("OrdersMedicButton", "meitou:medic"), true),
            (Loc.Tr("Rescue"), b.Actions.GetValueOrDefault("OrdersRescueButton", "meitou:rescue"), true),
            (Loc.Tr("Help"), b.Actions.GetValueOrDefault("ShortcutHelpButton", "meitou:help"), true),
            (Loc.Tr("Options"), ActionPrefix + "options", player.OpenOptions is not null),
        ];
        for (int i = 0; i < tiles.Length; i++)
            controls.Add(GameButton($"mobile-tile-{i}",
                new(innerX + i % 4 * (ButtonSize + ButtonGap) * s, y + i / 4 * (ButtonSize + ButtonGap) * s, ButtonSize * s, ButtonSize * s),
                tiles[i].Caption, tiles[i].Action, tiles[i].Enabled));
    }

    /// <summary>
    /// The three round buttons: stats and actions stacked at the bottom-left corner, the drag-mode switch at the bottom-right. The mode button
    /// reads <see cref="MobileControls.Active"/> (unset: selection) and its toggle goes through the same seam.
    /// </summary>
    static void AddCornerButtons(PlayerInterface player, List<UiControl> controls, UiRect screen, float s)
    {
        float d = Disc * s, m = Margin * s, gap = Gap * s;
        controls.Add(Round("mobile-stats", ActionPrefix + "stats", Loc.Tr("Stats"), new(m, screen.Height - m - d, d, d), player.MobileStatsOpen,
            null));
        controls.Add(Round("mobile-actions", ActionPrefix + "actions", Loc.Tr("Actions"), new(m, screen.Height - m - d - gap - d, d, d),
            player.MobileActionsOpen, null));

        bool pan = MobileControls.Active?.DragPansCamera ?? false;
        controls.Add(Round("mobile-dragmode", ActionPrefix + "dragmode", "", new(screen.Width - m - d, screen.Height - m - d, d, d), pan,
            pan ? "pan" : "select"));
    }

    /// <summary>
    /// A medical row's bar, layered as the panel's own: hurt red to its share, bandage yellow over it, the green (or a robot's gauge) over that,
    /// the splint past the green, and the crushed cross over the whole bar.
    /// </summary>
    static void AddBarLayers(List<UiControl> controls, UiBindings b, string bar, UiRect at)
    {
        AddBarLayer(controls, b, bar, "Red", "Kenshi_LifeBarHurtSkin", at);
        AddBarLayer(controls, b, bar, "Yellow", "Kenshi_LifeBarHealedSkin", at);
        bool robot = b.Progress.ContainsKey(bar + "Robot");
        AddBarLayer(controls, b, bar, robot ? "Robot" : "Green",
            robot ? "Kenshi_LifeBarRobotSkin" : "Kenshi_LifeBarSkin", at);
        AddBarLayer(controls, b, bar, "White", "Kenshi_LifeBarSplintSkin", at);
        if (b.Progress.TryGetValue(bar + "Crushed", out float crushed) && crushed > 0)
            controls.Add(new($"{bar}-crushed", "Widget", at, "", "", "Kenshi_LifeBarCrushedSkin", true, new Dictionary<string, string>(),
                Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The one layer of a medical bar cut to the fraction the bindings hold for it; skipped when there is none or it shows nothing.
    /// </summary>
    static void AddBarLayer(List<UiControl> controls, UiBindings b, string bar, string layer, string skin, UiRect at)
    {
        if (!b.Progress.TryGetValue(bar + layer, out float fraction) || fraction <= 0.004f) return;

        controls.Add(new($"{bar}-{layer}", "Widget", at with { Width = at.Width * Math.Clamp(fraction, 0f, 1f) }, "", "", skin, true,
            new Dictionary<string, string>(), Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The stats popup's width in base pixels: padding, the row's label, bar and value columns and their gaps.
    /// </summary>
    static float StatsWidth() => 2 * Pad + StatsLabel + StatsBar + StatsValue + 3 * 6;

    /// <summary>
    /// The actions popup's width in base pixels: four buttons and the padding.
    /// </summary>
    static float ActionsWidth() => 2 * Pad + 4 * ButtonSize + 3 * ButtonGap;

    /// <summary>
    /// The actions popup's height in base pixels: padding, the clock and money header, the speed row and three rows of tiles.
    /// </summary>
    static float ActionsHeight() => 2 * Pad + 34 + 4 * (ButtonSize + ButtonGap);

    /// <summary>
    /// A panel's plate in the game's floating art; it takes the presses over its own area, so the world under an open popup does not.
    /// </summary>
    static UiControl Plate(string name, UiRect at) =>
        new(name, "Widget", at, "", "", "Kenshi_FloatingPanelSkin", true, new Dictionary<string, string>(), Vector4.Zero, Pickable: true);

    /// <summary>
    /// One text line: the standard face at <paramref name="pixels"/>, in <paramref name="ink"/>, aligned by <paramref name="align"/>; the text
    /// never takes a press.
    /// </summary>
    static UiControl Text(string name, UiRect at, string caption, string align, string ink, int pixels) =>
        new(name, "Widget", at, caption, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = align, ["TextColour"] = ink, ["FontPixels"] = pixels.ToString() },
            Vector4.Zero, Pickable: false);

    /// <summary>
    /// A button in the game's own art; its caption is the tile's word (already translated) at the cluster's text size.
    /// </summary>
    static UiControl GameButton(string name, UiRect at, string caption, string action, bool enabled) =>
        new(name, "Button", at, caption, action, "Kenshi_Button1Skin", enabled,
            new Dictionary<string, string> { ["TextAlign"] = "Center VCenter", ["FontPixels"] = ButtonTextPixels.ToString() },
            Vector4.Zero, Pickable: true);

    /// <summary>
    /// A floor arrow in the game's own art (the settings' canvas and the HUD's layout share these skins).
    /// </summary>
    static UiControl Arrow(string name, UiRect at, string skin, string action) =>
        new(name, "Button", at, "", action, skin, true, new Dictionary<string, string>(), Vector4.Zero, Pickable: true);

    /// <summary>
    /// One round cluster button: the painter draws its disc and rim (<see cref="UiPainter.MobileDiscType"/>), brightening fill and rim while open;
    /// <paramref name="icon"/>, when the button shows a mode instead of a word, names the drawn glyph.
    /// </summary>
    static UiControl Round(string name, string action, string caption, UiRect at, bool on, string? icon)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = "Center VCenter",
            ["FontPixels"] = DiscTextPixels.ToString(),
        };
        if (on) properties["Checked"] = "true";
        if (icon is not null) properties[UiPainter.DiscIconProperty] = icon;

        return new(name, UiPainter.MobileDiscType, at, caption, action, "", true, properties,
            new Vector4(0.14f, 0.13f, 0.12f, 0.92f), new Vector4(0.90f, 0.88f, 0.83f, 1f),
            new Vector4(0.24f, 0.22f, 0.20f, 0.94f), new Vector4(0.31f, 0.28f, 0.23f, 1f), Pickable: true);
    }
}
