using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's corner cluster (docs/android-port.md "Mobile HUD"): a cog button at the top left toggles the menu drawer (the saves, build, the
/// floors, help, the feedback form, the settings, the windows and the pause menu) grown down and right from it; a plate the painter fills flush
/// with the top right corner always shows the money and clock beside the pause and speed-step plates; two buttons at the bottom left toggle the
/// stats popup and the orders popup, and while the stats popup is open a third disc beside its button switches it between the medical rows and
/// the lead's skill levels, all rendering anchored at the bottom-left and growing up from the buttons, never in the desktop's corners.
/// Their content is what the HUD's bindings already hold this frame, painted at <see cref="PlayerInterface.MobileUiScale"/>; the layout widgets
/// of the panels they replace stay hidden while the flag runs. Text sizes are whole pixels (the FontPixels path), so they hold their finger size
/// whatever the window does; the geometry is base pixels times the scale.
/// </summary>
static class MobileHud
{
    /// <summary>
    /// The action prefix of the cluster's own buttons; everything else reuses the HUD's own actions.
    /// </summary>
    internal const string ActionPrefix = "mobile:";

    /// <summary>
    /// The start of an order tile's action, the order's name following; the same string the orders panel binds its own toggles to.
    /// </summary>
    const string OrderAction = "meitou:order.";

    /// <summary>
    /// The panels of the desktop that the phone's cluster replaces, by layout name (the information panel's extending part goes with it, the
    /// clock, money, floor and speed panels whose content the time element and the drawer carry, and the squad bar — its tabs, its page and its
    /// own cells — whose place the roster row takes with the cells it draws itself).
    /// </summary>
    static readonly string[] HiddenPanels =
    [
        "InformationPanel", "ExtendingPanel", "MedicalPanel", "BountyPanel", "TimeMoneyPanel", "FloorPanel", "SpeedButtonsPanel", "SquadPanel",
    ];

    internal const float Margin = 12, Disc = 60, Gap = 10, Pad = 14, ColumnGap = 12, ButtonSize = 56, ButtonGap = 6;
    const float DrawerTileW = 84, DrawerTileH = 54;
    const int DrawerColumns = 3;
    const float StatsLabel = 100, StatsBar = 112, StatsValue = 46, StatsRowPitch = 15;

    /// <summary>
    /// The stats popup's skills view rows, in the desktop sheet's order: the whole attributes column, the combat column's melee lines (its
    /// rows before the Ranged heading) and the athletics column's own panel (its rows under the Athletics heading) — ten levelable stats,
    /// panel-complete cuts of <see cref="StatsWindow.StatPanels"/> at <see cref="StatsWindow.StatHeadings"/>' boundaries, without the sheet's
    /// weapons, thievery, sciences and trades panels.
    /// </summary>
    static readonly (StatsEnumerated Stat, bool Attribute)[] SkillRows =
    [
        .. StatsWindow.StatPanels[0].Select(s => (s, true)),
        .. StatsWindow.StatPanels[2][..4].Select(s => (s, false)),
        .. StatsWindow.StatPanels[3][4..].Select(s => (s, false)),
    ];

    const int DiscTextPixels = 22, ButtonTextPixels = 20, DrawerTextPixels = 18, NameTextPixels = 26, RowTextPixels = 20;
    const int ValueTextPixels = 18, HeaderTextPixels = 22;

    /// <summary>
    /// The cluster controls' state colours (the discs' and the plates' alike): plain fill, caption ink, hovered and lit fills — brighter fill
    /// and rim while open or lit, never a side bar. Internal: the IME entry overlay plates its mirrored-text plate in the same two looks
    /// (<see cref="ImeOverlay"/>).
    /// </summary>
    internal static readonly Vector4 ClusterFill = new(0.14f, 0.13f, 0.12f, 0.92f), ClusterInk = new(0.90f, 0.88f, 0.83f, 1f),
        ClusterHover = new(0.24f, 0.22f, 0.20f, 0.94f), ClusterLit = new(0.31f, 0.28f, 0.23f, 1f);

    /// <summary>
    /// The panel of the faithful HUD at the screen's bottom right, and the information group's, the time, floor and speed panels and the squad
    /// bar, are laid out but not shown: the cluster carries the first group's content and the roster replaces the bar.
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
                    (at.X >= player.Width * PlayerInterface.RightHudPanels || HiddenPanels.Contains(panel.Name)))
                {
                    if (panel.Name.Length > 0) b.Hidden.Add(panel.Name);
                    else b.HiddenWidgets.Add(panel);
                }
            }
    }

    /// <summary>
    /// The frame's cluster over the arranged controls: the popups and the drawer first, the round buttons last so they stay above what they open.
    /// <paramref name="medical"/>, <paramref name="speedCaptions"/> and <paramref name="ordersLead"/> are what the HUD shows this frame for the
    /// panels' rows, the speed steps and the order tiles' lit states.
    /// </summary>
    internal static void AddCluster(PlayerInterface player, List<UiControl> controls, UiBindings b,
        IReadOnlyList<(string Bar, string Name, string Arrows, int? ModBar)> medical, IReadOnlyList<string> speedCaptions,
        Simulation.CharacterSnapshot? ordersLead)
    {
        float s = PlayerInterface.MobileUiScale;
        var screen = new UiRect(0, 0, player.Width, player.Height);
        float bottom = screen.Height - (Margin + 2 * Disc + 2 * Gap) * s;

        if (player.MobileStatsOpen) AddStatsPopup(player, controls, b, medical, ordersLead, Margin * s, bottom, s);
        if (player.MobileActionsOpen)
        {
            float x = player.MobileStatsOpen ? (Margin + StatsWidth() + ColumnGap) * s : Margin * s;
            AddOrdersPopup(player, controls, b, ordersLead, x, bottom, s);
        }

        AddTimeElement(player, controls, b, speedCaptions, screen, s);
        if (player.MobileMenuOpen) AddMenuDrawer(player, controls, b, Margin * s, (Margin + Disc + Gap) * s, s);
        AddCornerButtons(player, controls, screen, s);
    }

    /// <summary>
    /// The stats popup: the lead's name and state word over the view's rows, grown up from the stats button. The medical view shows the medical
    /// rows the panel binds this frame; the skills view shows <see cref="SkillRows"/> at the lead's levels, the desktop sheet's own labels and
    /// truncated whole levels. Every line draws in the cluster's white ink like the roster and time plate: the text box skin's ink is dark and
    /// this plate's fill is dark too, and dark on dark was unreadable on the phone (S25).
    /// </summary>
    static void AddStatsPopup(PlayerInterface player, List<UiControl> controls, UiBindings b,
        IReadOnlyList<(string Bar, string Name, string Arrows, int? ModBar)> medical, Simulation.CharacterSnapshot? lead, float x,
        float bottom, float s)
    {
        bool skills = player.MobileStatsSkills;
        int rows = skills ? SkillRows.Length : medical.Count;
        float height = (Pad + 16 + 4 + 12 + 8 + rows * StatsRowPitch + Pad) * s;
        var plate = new UiRect(x, bottom - height, StatsWidth() * s, height);
        controls.Add(Plate("mobile-stats-panel", plate));

        float y = plate.Y + Pad * s;
        controls.Add(Text("mobile-stats-name", new(plate.X + Pad * s, y, plate.Width - 2 * Pad * s, 16 * s),
            b.Text.GetValueOrDefault("NameText", ""), "Center", ClusterInk, NameTextPixels));
        y += 20 * s;
        if (b.Text.TryGetValue("HealthText", out string? health))
        {
            controls.Add(Text("mobile-stats-health", new(plate.X + Pad * s, y, plate.Width - 2 * Pad * s, 12 * s), health, "Center",
                ClusterInk, RowTextPixels));
            y += 20 * s;
        }

        float labelX = plate.X + Pad * s, barX = labelX + (StatsLabel + 6) * s, valueX = barX + (StatsBar + 6) * s;
        if (skills)
        {
            AddSkillRows(controls, lead, labelX, barX, valueX, ref y, s);
            return;
        }

        foreach ((string bar, string name, _, int? _) in medical)
        {
            controls.Add(Text($"mobile-{bar}-name", new(labelX, y + 2 * s, StatsLabel * s, 11 * s), name, "Left VCenter", ClusterInk,
                RowTextPixels));
            AddBarLayers(controls, b, bar, new(barX, y + 2 * s, StatsBar * s, 11 * s));
            controls.Add(Text($"mobile-{bar}-value", new(valueX, y + 2 * s, StatsValue * s, 11 * s),
                b.Text.GetValueOrDefault(bar + "Value", ""), "Right VCenter", ClusterInk, ValueTextPixels));
            y += StatsRowPitch * s;
        }
    }

    /// <summary>
    /// The skills view's rows: each stat's sheet label (the attributes uppercased as the sheet draws them) and the whole level the sheet shows
    /// — the current number truncated, never rounded, so it agrees with the next-level bar (#514). The value column is the medical rows'.
    /// </summary>
    static void AddSkillRows(List<UiControl> controls, Simulation.CharacterSnapshot? lead, float labelX, float barX, float valueX,
        ref float y, float s)
    {
        foreach ((StatsEnumerated stat, bool attribute) in SkillRows)
        {
            string label = StatsWindow.StatLabel(stat);
            controls.Add(Text($"mobile-skill-{(int)stat}-name", new(labelX, y + 2 * s, valueX - labelX - 6 * s, 11 * s),
                attribute ? label.ToUpperInvariant() : label, "Left VCenter", ClusterInk, RowTextPixels));
            float level = MathF.Floor(lead?.AllSkills.ElementAtOrDefault((int)stat) ?? 0f);
            controls.Add(Text($"mobile-skill-{(int)stat}-value", new(valueX, y + 2 * s, StatsValue * s, 11 * s),
                level.ToString("0", CultureInfo.InvariantCulture), "Right VCenter", ClusterInk, ValueTextPixels));
            y += StatsRowPitch * s;
        }
    }

    /// <summary>
    /// The orders popup: the order toggles the desktop's hotkeys give, lit as the orders panel lights them, grown up from the actions button
    /// (and right of the stats popup when both are open).
    /// </summary>
    static void AddOrdersPopup(PlayerInterface player, List<UiControl> controls, UiBindings b, Simulation.CharacterSnapshot? ordersLead,
        float x, float bottom, float s)
    {
        float height = OrdersHeight() * s;
        var plate = new UiRect(x, bottom - height, ActionsWidth() * s, height);
        controls.Add(Plate("mobile-actions-panel", plate));

        (string Caption, string Action, bool Enabled, bool Lit)[] tiles =
        [
            (Loc.Tr("Medic"), b.Actions.GetValueOrDefault("OrdersMedicButton", "meitou:medic"), true, false),
            (Loc.Tr("Rescue"), b.Actions.GetValueOrDefault("OrdersRescueButton", "meitou:rescue"), true, false),
            (Loc.Tr("Rest"), ActionPrefix + "rest", true, false),
            (Loc.Tr("Block"), OrderAction + nameof(CharacterOrders.Block), true, LeadHas(ordersLead, CharacterOrders.Block)),
            (Loc.Tr("Hold"), OrderAction + nameof(CharacterOrders.Hold), true, LeadHas(ordersLead, CharacterOrders.Hold)),
            (Loc.Tr("Passive"), OrderAction + nameof(CharacterOrders.Passive), true, LeadHas(ordersLead, CharacterOrders.Passive)),
            (Loc.Tr("Aim"), OrderAction + nameof(CharacterOrders.Ranged), true, LeadHas(ordersLead, CharacterOrders.Ranged)),
            (Loc.Tr("Sneak"), OrderAction + nameof(CharacterOrders.Sneak), true, LeadHas(ordersLead, CharacterOrders.Sneak)),
            (Loc.Tr("Taunt"), OrderAction + nameof(CharacterOrders.Taunt), true, LeadHas(ordersLead, CharacterOrders.Taunt)),
            (Loc.Tr("Run"), b.Actions.GetValueOrDefault("SpeedArrowRight", "meitou:runspeed.1"), true, false),
            (Loc.Tr("Select all"), ActionPrefix + "selectall", true, false),
            (Loc.Tr("Attack move"), ActionPrefix + "attackmove", player.AttackMove, player.MobileAttackMoveArmed),
        ];

        float innerX = plate.X + Pad * s, y = plate.Y + Pad * s;
        for (int i = 0; i < tiles.Length; i++)
            controls.Add(GameButton($"mobile-tile-{i}",
                new(innerX + i % 4 * (ButtonSize + ButtonGap) * s, y + i / 4 * (ButtonSize + ButtonGap) * s, ButtonSize * s, ButtonSize * s),
                tiles[i].Caption, tiles[i].Action, tiles[i].Enabled, tiles[i].Lit, wrap: true));
    }

    /// <summary>
    /// The corner plate the money, the clock and the speed steps share, flush with the screen's top right: the money right-aligned over the
    /// clock at its left (both the very strings the classic HUD binds), the pause toggle and the speed steps 0-3 as the cluster's own square
    /// plates at its right (captions from the buttons' own speed table — "II" for the pause, <c>1x/2x/5x</c>-style for the steps, never a
    /// layout's baked captions; the lit one as the HUD lights it, pause its first step), each firing the same <c>TimeSpeedButton</c> action
    /// the classic buttons do. The plate reserves its width by the widest of the money line, the clock line and the speed row, so no amount or
    /// date can make two texts share pixels. It is drawn wholly in the cluster's own language: the painter fills its plate and the steps'
    /// plates, so nothing of it waits on a MyGUI skin.
    /// </summary>
    static void AddTimeElement(PlayerInterface player, List<UiControl> controls, UiBindings b, IReadOnlyList<string> speedCaptions,
        UiRect screen, float s)
    {
        string clock = b.Text.GetValueOrDefault("clock", ""), money = b.Text.GetValueOrDefault("MoneyAmountText", "");
        float headerW = Math.Max(MeasureHeaderWidth(player, clock, s), MeasureHeaderWidth(player, money, s));
        float rowW = (speedCaptions.Count * (ButtonSize + ButtonGap) - ButtonGap) * s;
        var plate = new UiRect(screen.Width - Margin * s - (2 * Pad * s + headerW + ColumnGap * s + rowW), Margin * s,
            2 * Pad * s + headerW + ColumnGap * s + rowW, TimeHeight() * s);
        controls.Add(ClusterPlate("mobile-time-panel", plate));

        // The header lines wear the cluster's white caption ink, as the discs' captions do: the text box skin's ink is dark and this plate's
        // fill is dark too, and dark on dark was unreadable on the phone (S25).
        // The two header lines stack in the middle of the row's height, so the plate is one row of buttons tall whatever they say.
        float headerX = plate.X + Pad * s, headerY = plate.Y + (Pad + (ButtonSize - 34) / 2) * s;
        controls.Add(Text("mobile-time-money", new(headerX, headerY, headerW, 12 * s), money, "Right VCenter", ClusterInk, HeaderTextPixels));
        controls.Add(Text("mobile-time-clock", new(headerX, headerY + 16 * s, headerW, 12 * s), clock, "Left VCenter", ClusterInk,
            HeaderTextPixels));

        float rowX = plate.X + plate.Width - Pad * s - rowW;
        for (int i = 0; i < speedCaptions.Count; i++)
            controls.Add(ClusterPlateButton($"mobile-speed-{i}",
                new(rowX + i * (ButtonSize + ButtonGap) * s, plate.Y + Pad * s, ButtonSize * s, ButtonSize * s),
                speedCaptions[i], b.Actions.GetValueOrDefault($"TimeSpeedButton{i + 1}", $"meitou:speed.{i}")));
    }

    /// <summary>
    /// The width <paramref name="text"/> takes at the pixel size the header line itself draws at — the <c>FontPixels</c> path raised to the
    /// frame's minimum text size, exactly as <see cref="UiPainter"/>'s caption pass raises it — through the frame's text measurer; a part
    /// share of the pixels per letter when no painter measures yet (off the render loop, as in tests).
    /// </summary>
    static float MeasureHeaderWidth(PlayerInterface player, string text, float s)
    {
        int pixels = (int)MathF.Max(HeaderTextPixels, MathF.Round(player.StandardPixels));
        return player.MeasureUiPixelText(text, 0f, pixels, s) is { } measured
            ? MathF.Ceiling(measured.Width)
            : text.Length * pixels * 0.52f;
    }

    /// <summary>
    /// The menu drawer: the saves, build, the floors, help, the feedback form, the settings (the server's own shown only while a server
    /// connection offers it; the settings window is where that server's world settings are edited) and the pause menu, then the windows the
    /// desktop's shortcuts open, grown down and right from the cog button.
    /// </summary>
    static void AddMenuDrawer(PlayerInterface player, List<UiControl> controls, UiBindings b, float x, float y, float s)
    {
        var tiles = new List<(string Caption, string Action, string Skin, bool Enabled)>
        {
            (Loc.Tr("Quicksave"), ActionPrefix + "quicksave", "", true),
            (Loc.Tr("Quickload"), ActionPrefix + "quickload", "", true),
            (Loc.Tr("Build"), b.Actions.GetValueOrDefault("BuildButton", "meitou:build"), "", true),
            ("", b.Actions.GetValueOrDefault("FloorArrowUp", "meitou:floor-up"), "Kenshi_FloorArrowUpSkin", true),
            ("", b.Actions.GetValueOrDefault("FloorArrowDown", "meitou:floor-down"), "Kenshi_FloorArrowDownSkin", true),
            (Loc.Tr("Help"), b.Actions.GetValueOrDefault("ShortcutHelpButton", "meitou:help"), "", true),
            (Loc.Tr("Feedback"), ActionPrefix + "feedback", "", true),
        };
        if (player.HostMenu.Offered) tiles.Add((Loc.Tr("Server"), ActionPrefix + "options", "", player.OpenOptions is not null));
        tiles.Add((Loc.Tr("Options"), ActionPrefix + "options", "", player.OpenOptions is not null));
        tiles.Add((Loc.Tr("Menu"), ActionPrefix + "menu", "", true));
        tiles.Add((Loc.Tr("Inventory"), b.Actions.GetValueOrDefault("ShortcutInventoryButton", "meitou:inventory"), "", true));
        tiles.Add((Loc.Tr("Map"), ActionPrefix + "map", "", true));
        tiles.Add((Loc.Tr("Squad"), ActionPrefix + "squad", "", true));
        tiles.Add((Loc.Tr("Research"), ActionPrefix + "tech", "", true));

        int rows = (tiles.Count + DrawerColumns - 1) / DrawerColumns;
        var plate = new UiRect(x, y, DrawerWidth() * s, (2 * Pad + rows * DrawerTileH + (rows - 1) * ButtonGap) * s);
        controls.Add(Plate("mobile-menu-drawer", plate));

        for (int i = 0; i < tiles.Count; i++)
        {
            var at = new UiRect(plate.X + (Pad + i % DrawerColumns * (DrawerTileW + ButtonGap)) * s,
                plate.Y + (Pad + i / DrawerColumns * (DrawerTileH + ButtonGap)) * s, DrawerTileW * s, DrawerTileH * s);
            controls.Add(tiles[i].Skin.Length > 0
                ? Arrow($"mobile-drawer-{i}", at, tiles[i].Skin, tiles[i].Action)
                : GameButton($"mobile-drawer-{i}", at, tiles[i].Caption, tiles[i].Action, tiles[i].Enabled,
                    pixels: DrawerTextPixels, wrap: true));
        }
    }

    /// <summary>
    /// The round buttons: the menu's cog at the top left above its drawer, the stats and actions buttons stacked at the bottom-left corner, and
    /// while the stats popup is open the skills-view disc beside the stats button (it switches the popup's rows, lit while they are the skills
    /// ones, so it reads as part of the stats control).
    /// </summary>
    static void AddCornerButtons(PlayerInterface player, List<UiControl> controls, UiRect screen, float s)
    {
        float d = Disc * s, m = Margin * s, gap = Gap * s;
        controls.Add(Round("mobile-menu", ActionPrefix + "drawer", "", new(m, m, d, d), player.MobileMenuOpen, "cog"));
        controls.Add(Round("mobile-stats", ActionPrefix + "stats", Loc.Tr("Stats"), new(m, screen.Height - m - d, d, d), player.MobileStatsOpen,
            null));
        if (player.MobileStatsOpen)
            controls.Add(Round("mobile-skills", ActionPrefix + "skills", Loc.Tr("Skills"), new(m + d + gap, screen.Height - m - d, d, d),
                player.MobileStatsSkills, null));
        controls.Add(Round("mobile-actions", ActionPrefix + "actions", Loc.Tr("Actions"), new(m, screen.Height - m - d - gap - d, d, d),
            player.MobileActionsOpen, null));
    }

    /// <summary>
    /// Whether <paramref name="lead"/> holds <paramref name="order"/>: the orders panel lights its own toggle just this way.
    /// </summary>
    static bool LeadHas(Simulation.CharacterSnapshot? lead, CharacterOrders order) => lead is { } held && (held.Orders & order) != 0;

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
    /// The orders popup's width in base pixels: four buttons and the padding.
    /// </summary>
    static float ActionsWidth() => 2 * Pad + 4 * ButtonSize + 3 * ButtonGap;

    /// <summary>
    /// The orders popup's height in base pixels: padding and three rows of tiles.
    /// </summary>
    static float OrdersHeight() => 2 * Pad + 3 * ButtonSize + 2 * ButtonGap;

    /// <summary>
    /// The top-right plate's height in base pixels: the speed row and the padding (the money and clock lines stack beside it, in that height).
    /// </summary>
    static float TimeHeight() => 2 * Pad + ButtonSize;

    /// <summary>
    /// The bottom of the phone's top-right plate in screen pixels. The banner stack starts under it
    /// (<see cref="FeedbackPanel"/>'s in-play button does not exist on the phone: the drawer's tile opens that form).
    /// </summary>
    internal static float TopRightBottom => (Margin + TimeHeight()) * PlayerInterface.MobileUiScale;

    /// <summary>
    /// The menu drawer's width in base pixels: three tiles and the padding.
    /// </summary>
    static float DrawerWidth() => 2 * Pad + DrawerColumns * DrawerTileW + (DrawerColumns - 1) * ButtonGap;

    /// <summary>
    /// A panel's plate in the game's floating art; it takes the presses over its own area, so the world under an open popup does not.
    /// </summary>
    static UiControl Plate(string name, UiRect at) =>
        new(name, "Widget", at, "", "", "Kenshi_FloatingPanelSkin", true, new Dictionary<string, string>(), Vector4.Zero, Pickable: true);

    /// <summary>
    /// A plate in the cluster's own drawn language (<see cref="UiPainter.MobilePlateType"/>, no MyGUI skin involved): the painter fills its
    /// rounded rect and rim in the cluster's state colours; it takes the presses over its own area, so the world under it does not.
    /// </summary>
    static UiControl ClusterPlate(string name, UiRect at) =>
        new(name, UiPainter.MobilePlateType, at, "", "", "", true, new Dictionary<string, string>(), ClusterFill, Pickable: true);

    /// <summary>
    /// A square button in the cluster's own drawn language: a <see cref="ClusterPlate"/> with a centred caption at the button's pixels, lit (the
    /// brighter fill and rim) while its action is the frame's active one.
    /// </summary>
    static UiControl ClusterPlateButton(string name, UiRect at, string caption, string action) =>
        new(name, UiPainter.MobilePlateType, at, caption, action, "", true,
            new Dictionary<string, string> { ["TextAlign"] = "Center VCenter", ["FontPixels"] = ButtonTextPixels.ToString() },
            ClusterFill, ClusterInk, ClusterHover, ClusterLit, Pickable: true);

    /// <summary>
    /// One text line: the standard face at <paramref name="pixels"/>, in <paramref name="ink"/>, aligned by <paramref name="align"/>; the text
    /// never takes a press.
    /// </summary>
    static UiControl Text(string name, UiRect at, string caption, string align, string ink, int pixels) =>
        new(name, "Widget", at, caption, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = align, ["TextColour"] = ink, ["FontPixels"] = pixels.ToString() },
            Vector4.Zero, Pickable: false);

    /// <summary>
    /// One text line in a colour the skins do not name (the cluster's own <see cref="ClusterInk"/>): the same line as above carrying the colour
    /// as the control's <c>TextColour</c> field, which the caption pass reads when no property names one.
    /// </summary>
    static UiControl Text(string name, UiRect at, string caption, string align, Vector4 ink, int pixels) =>
        new(name, "Widget", at, caption, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = align, ["FontPixels"] = pixels.ToString() },
            Vector4.Zero, ink, Pickable: false);

    /// <summary>
    /// A button in the game's own art; its caption is the tile's word (already translated) at <paramref name="pixels"/>, wrapped when it is
    /// <paramref name="wrap"/>'s two words, and drawn lit when <paramref name="lit"/>.
    /// </summary>
    static UiControl GameButton(string name, UiRect at, string caption, string action, bool enabled, bool lit = false,
        int pixels = ButtonTextPixels, bool wrap = false)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = "Center VCenter",
            ["FontPixels"] = pixels.ToString(),
        };
        if (wrap) properties["WordWrap"] = "true";
        if (lit) properties["Checked"] = "true";

        return new(name, "Button", at, caption, action, "Kenshi_Button1Skin", enabled, properties, Vector4.Zero, Pickable: true);
    }

    /// <summary>
    /// A floor arrow in the game's own art (the settings' canvas and the HUD's layout share these skins).
    /// </summary>
    static UiControl Arrow(string name, UiRect at, string skin, string action) =>
        new(name, "Button", at, "", action, skin, true, new Dictionary<string, string>(), Vector4.Zero, Pickable: true);

    /// <summary>
    /// One round cluster button: the painter draws its disc and rim (<see cref="UiPainter.MobileDiscType"/>), brightening fill and rim while open;
    /// <paramref name="icon"/>, when the button shows a mode or a glyph instead of a word, names the drawn glyph.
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
            ClusterFill, ClusterInk, ClusterHover, ClusterLit, Pickable: true);
    }
}
