using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's squad roster (docs/android-port.md "Mobile HUD"): the squad bar's own cells (<see cref="PortraitBar.AddSquadCells"/>, the same
/// pipeline the desktop's squad tab lays out — plate, hurt state, the renderer's portrait, name, and the selectable frame) along the bottom
/// edge at the screen's centre, on a plate of the bar's own grey flush with the bottom edge as the layout's bar is, and shrunk to fit between
/// the two corner zones (the cluster's at the left, the hotkey triangle's at the right). The members keep the squad's own order, the first cell
/// the first member as the desktop's bar shows it. A squad wider than one row's worth (<see cref="MaxCellsPerRow"/> cells) is the same grid the
/// desktop's bar fills: cells left to right, rows stacked upward from the bottom edge, so a big squad is read at once instead of scrolled
/// through — until the cells are too many for the height the HUD leaves them, they keep their finger size. The original bar's panel is hidden
/// while the flag runs (<see cref="MobileHud"/>), so the grid stands alone. A portrait's tap takes the desktop's own path: the frame's
/// <c>meitou:member</c> action with the member's index.
/// </summary>
static class MobileRoster
{
    /// <summary>
    /// A roster cell's width in base pixels (a finger's target), the most the roster takes when the screen leaves room for it.
    /// </summary>
    const float RosterCell = 46;

    /// <summary>
    /// The smallest a roster cell is drawn, base pixels: past it a portrait is noise, and a squad too big for the room the grid has at that
    /// size overflows the strip's top rather than turning every face to specks.
    /// </summary>
    const float RosterCellMin = 26;

    /// <summary>
    /// The most cells the grid lays in one row before it starts another above it: the width the phone's own bar shows faces at without the
    /// screen's corners, and enough across that a squad of a few dozen reads as rows of faces rather than a wall of them.
    /// </summary>
    const int MaxCellsPerRow = 8;

    /// <summary>
    /// The row's plate in the squad bar's translucent grey (the painter's <see cref="UiPainter.MobilePlateType"/> brightens it to its own rim).
    /// </summary>
    static readonly Vector4 BarFill = new(0.42f, 0.40f, 0.37f, 0.55f);

    /// <summary>
    /// Adds this frame's roster grid, centred on the bottom edge between the corner zones and growing up from it. Added after the other mobile
    /// clusters so its plate underlies, and its frames sit above, what they may cover.
    /// </summary>
    internal static void AddRoster(PlayerInterface player, List<UiControl> controls)
    {
        if (player.Width <= 0) return;
        var members = player.PortraitBar.SquadBarMembers();
        if (members.Count == 0) return;

        float s = PlayerInterface.MobileUiScale;
        var screen = new UiRect(0, 0, player.Width, player.Height);
        float clear = (MobileHud.Margin + MobileHud.Disc + MobileHud.Gap) * s;
        float bottom = screen.Height - MobileHud.Margin * s;

        // The strip grows up into the room the top-right plate leaves (docs "Mobile HUD"): its top row stops under that plate, and the cells hold
        // their finger size while every row fits that band, shrinking — and only past the smallest readable cell, overflowing — when they do not.
        int columns = Math.Min(MaxCellsPerRow, members.Count);
        int rows = (members.Count + columns - 1) / columns;
        float band = bottom - (MobileHud.TopRightBottom + MobileHud.Gap * s);
        float size = Math.Max(RosterCellMin * s, Math.Min(RosterCell * s, Math.Min((screen.Width - 2 * clear) / columns, band / rows)));

        // The cells fill the grid left to right and bottom row last, so the phone's own scroll stays at nought for the shared bar's state.
        player.PortraitBar.SquadBarScroll = 0;
        var page = new UiRect((screen.Width - size * columns) / 2, bottom - size * rows, size * columns, size * rows);

        // The bar's plate behind the cells: the page padded at the corners' margin and flush with the bottom edge, as the layout's bar sits there.
        float pad = MobileHud.Margin * s;
        controls.Add(new("mobile-roster-plate", UiPainter.MobilePlateType,
            new(page.X - pad, page.Y - pad, page.Width + 2 * pad, page.Height + pad), "", "", "", true,
            new Dictionary<string, string>(), BarFill, Pickable: false));

        player.PortraitBar.AddSquadCells(controls, members, page, size, columns);
    }
}
