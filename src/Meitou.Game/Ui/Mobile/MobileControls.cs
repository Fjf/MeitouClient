namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// What the phone HUD's bottom-right button asks the touch layer: which mode world drags are in, and a switch to the next one. The Android host
/// assigns an implementation at merge (see the worktree's MERGE-NOTES: the touch workstream's adapter over its own drag mode); nothing else here
/// decides what a mode does, the button only shows and toggles it.
/// </summary>
public interface IMobileControls
{
    /// <summary>
    /// Whether a world drag pans the camera now; false is the game's own selection drag.
    /// </summary>
    bool DragPansCamera { get; }

    /// <summary>
    /// Moves to the next drag mode and reports the one arrived at.
    /// </summary>
    bool ToggleDragMode();
}

/// <summary>
/// The seam the Android host hangs the touch layer's drag mode on for <see cref="MobileHud"/>'s bottom-right button. Unset (always on desktop, and
/// on Android before the touch workstream merges): the mode reads as selection and the button's toggle does nothing but take its own click.
/// </summary>
public static class MobileControls
{
    /// <summary>
    /// The touch layer's controls as the Android host assigned them; null when nothing wired them.
    /// </summary>
    public static IMobileControls? Active { get; set; }
}
