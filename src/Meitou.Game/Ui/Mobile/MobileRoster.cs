using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's squad roster (docs/android-port.md "Mobile HUD"): the squad bar's own cells (<see cref="PortraitBar.AddSquadCells"/>, the same
/// pipeline the desktop's squad tab lays out — plate, hurt state, the renderer's portrait, name, and the selectable frame) along the bottom edge
/// at the screen's centre, one evenly spaced row on a plate of the bar's own grey, flush with the bottom edge as the layout's bar is, and shrunk
/// to fit between the two corner zones (the cluster's at the left, the hotkey triangle's at the right). The members keep the squad's own order,
/// the first cell the first member as the desktop's bar shows it. The original bar's panel is hidden while the flag runs (<see cref="MobileHud"/>),
/// so the row stands alone. A portrait's tap takes the desktop's own path: the frame's <c>meitou:member</c> action with the member's index.
/// </summary>
static class MobileRoster
{
    /// <summary>
    /// A roster cell's width in base pixels (a finger's target), the most the roster takes when the screen leaves room for it.
    /// </summary>
    const float RosterCell = 46;

    /// <summary>
    /// The row's plate in the squad bar's translucent grey (the painter's <see cref="UiPainter.MobilePlateType"/> brightens it to its own rim).
    /// </summary>
    static readonly Vector4 BarFill = new(0.42f, 0.40f, 0.37f, 0.55f);

    /// <summary>
    /// Adds this frame's roster row, centred on the bottom edge between the corner zones. Added after the other mobile clusters so its plate
    /// underlies, and its frames sit above, what they may cover.
    /// </summary>
    internal static void AddRoster(PlayerInterface player, List<UiControl> controls)
    {
        if (player.Width <= 0) return;
        var members = player.PortraitBar.SquadBarMembers();
        if (members.Count == 0) return;

        float s = PlayerInterface.MobileUiScale;
        var screen = new UiRect(0, 0, player.Width, player.Height);
        float clear = (MobileHud.Margin + MobileHud.Disc + MobileHud.Gap) * s;
        float size = Math.Min(RosterCell * s, (screen.Width - 2 * clear) / members.Count);
        if (size <= 0) return;

        // One row: the cells fill the page left to right, so the phone's own scroll stays at nought for the shared bar's state.
        player.PortraitBar.SquadBarScroll = 0;
        var page = new UiRect((screen.Width - size * members.Count) / 2, screen.Height - MobileHud.Margin * s - size, size * members.Count, size);

        // The bar's plate behind the cells: the page padded at the corners' margin and flush with the bottom edge, as the layout's bar sits there.
        float pad = MobileHud.Margin * s;
        controls.Add(new("mobile-roster-plate", UiPainter.MobilePlateType,
            new(page.X - pad, page.Y - pad, page.Width + 2 * pad, page.Height + pad), "", "", "", true,
            new Dictionary<string, string>(), BarFill, Pickable: false));

        player.PortraitBar.AddSquadCells(controls, members, page, size, members.Count);
    }
}
