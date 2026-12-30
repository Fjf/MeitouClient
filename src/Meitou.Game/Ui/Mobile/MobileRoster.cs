using Meitou.Data.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's squad roster (docs/android-port.md "Mobile HUD"): the squad bar's own cells (<see cref="PortraitBar.AddSquadCells"/>, the same
/// pipeline the desktop's squad tab lays out — plate, hurt state, the renderer's portrait, name, and the selectable frame) along the bottom edge
/// at the screen's centre, one row. It shrinks to fit between the two corner zones (the cluster's at the left, the hotkey triangle's at the
/// right); the classic panel keeps its place wherever the mobile cluster left it, hidden or not by the existing rules alone. A portrait's tap
/// takes the desktop's own path: the frame's <c>meitou:member</c> action with the member's index.
/// </summary>
static class MobileRoster
{
    /// <summary>
    /// A roster cell's width in base pixels (a finger's target), the most the roster takes when the screen leaves room for it.
    /// </summary>
    const float RosterCell = 46;

    /// <summary>
    /// Adds this frame's roster row, centred on the bottom edge between the corner zones. Added after the other mobile clusters so its frames
    /// sit above the panels that may underlie them.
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
        player.PortraitBar.AddSquadCells(controls, members, page, size, members.Count);
    }
}
