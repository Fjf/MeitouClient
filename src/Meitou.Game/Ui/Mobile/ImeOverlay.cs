using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Mobile;

/// <summary>
/// The phone's console-style text-entry overlay (docs/android-port.md "Soft keyboard"): while the IME bridge is in a typing session
/// (<see cref="ImeInputAdapter.SessionActive"/>), the whole view sits under a 30 % black plane and one big plate in the cluster's own
/// plate language shows the focused field's <b>live</b> text and a caret — a mirror of what the game paints in its real field, typed
/// into through the bridge as ever. It is display-only: its controls take no press and are never picked, so the game and the interface
/// behave exactly as they do without it, and it leaves with the session (Done, defocus, background). It is added last in the arrangement,
/// over the screens themselves; the plate centres in the leftover space above the keyboard, whose height the app reports as the window's
/// ime inset. A device that reports no ime height under <c>adjustNothing</c> gets the plate at 40 % of the screen height instead — high
/// enough to clear a landscape keyboard that covers the bottom half.
/// </summary>
static class ImeOverlay
{
    /// <summary>
    /// The dimming plane: pure black at 30 % over the whole view ("a slightly dark plane over the game").
    /// </summary>
    static readonly Vector4 Dim = new(0f, 0f, 0f, 0.30f);

    /// <summary>
    /// The plate's width as a share of the screen's, and its height and the entry's glyphs in the screen's own pixels (an entry wants
    /// generous type, not caption pixels; the painter's minimum text size can only raise these further).
    /// </summary>
    const float PlateWidthShare = 0.6f, PlateHeightPixels = 128f;

    /// <summary>
    /// The entry face's drawn pixels, and the caret glyph drawn at the text's end (the field owns the real caret; the plate mirrors it
    /// whole, blinking included, only in spirit).
    /// </summary>
    const int EntryTextPixels = 48;

    /// <summary>
    /// The plate's text look: centred, one line at most, shrinking and ellipsizing by the phone's caption rule (the same look the
    /// cluster's discs get, <see cref="UiPainter.MaxTextLinesProperty"/>), at the font's authored pixels — the painter scales those too.
    /// </summary>
    static IReadOnlyDictionary<string, string> EntryLook(float authoredFontPixels) => new Dictionary<string, string>
    {
        ["TextAlign"] = "Center VCenter",
        ["FontPixels"] = ((int)MathF.Round(authoredFontPixels)).ToString(CultureInfo.InvariantCulture),
        [UiPainter.MaxTextLinesProperty] = "1",
    };

    /// <summary>
    /// A control with no properties of its own (the dim and the plate bare).
    /// </summary>
    static readonly IReadOnlyDictionary<string, string> Bare = new Dictionary<string, string>();

    /// <summary>
    /// Whether the overlay's authored scale has been logged yet (<see cref="Add"/>): the number a mis-sized plate gets read from.
    /// </summary>
    static bool s_scaleLogged;

    /// <summary>
    /// The overlay's controls — dim, plate, mirrored text — when the phone is mid a typing session; nothing otherwise, and never a
    /// pickable control. The arrangement calls this last, above the screens.
    /// </summary>
    internal static void Add(PlayerInterface player, List<UiControl> controls)
    {
        if (!ImeInputAdapter.SessionActive) return;

        // The painter scales every control it draws by viewport height over 1080 times its own interface scale (UiPainter.Scale); the phone's
        // setting rides there, not in PlayerInterface.InterfaceScale (which carries the phone's 2x factor on top). Authored geometry divides
        // that scale out, so plate and caret land at the screen's own pixels.
        float k = player.Height / 1080f * (player.UiPainter?.InterfaceScale ?? 1f);
        if (!s_scaleLogged)
        {
            s_scaleLogged = true;
            System.Console.WriteLine($"android   ime: entry overlay authored at scale {k:0.00}");
        }

        float screenW = player.Width / k, screenH = player.Height / k;

        controls.Add(new UiControl("ime-dim", "Widget", new(0, 0, screenW, screenH), "", "", "", true, Bare, Dim, Pickable: false));

        var (text, password) = FocusedText(player);
        string shown = (password ? new string('•', text.Length) : text.Replace('\n', ' ')) + "|";

        float keyboardPx = TouchInputAdapter.ViewToSurfaceY(ImeInputAdapter.KeyboardHeightViewPx);
        // No reported height (a device that never dispatched an ime inset under adjustNothing): 40 % of the screen height, above where
        // the landscape keyboard sits; with one, the plate centres in what is left above it (a 100-tall view with a 50-tall keyboard
        // centres at 25).
        float centreY = (keyboardPx > 0 ? (player.Height - keyboardPx) / 2 : player.Height * 0.4f) / k;

        float width = screenW * PlateWidthShare, height = PlateHeightPixels / k;
        var plate = new UiRect((screenW - width) / 2, centreY - height / 2, width, height);
        controls.Add(new UiControl("ime-plate", UiPainter.MobilePlateType, plate, "", "", "", true, Bare, MobileHud.ClusterFill,
            MobileHud.ClusterInk, Pickable: false));
        controls.Add(new UiControl("ime-text", "Widget", plate, shown, "", "", true, EntryLook(EntryTextPixels / k), Vector4.Zero,
            MobileHud.ClusterInk, Pickable: false));
    }

    /// <summary>
    /// The focused field's text and whether it is a password box, read from the same sources the engine reads for the keyboard's hints
    /// (<see cref="ImeInputAdapter"/>): the kit's inline editor, the chat's draft, the faithful host's box — in that order, whatever is
    /// editing this frame. A box that just went gives the empty string: the plate then shows a lone caret.
    /// </summary>
    static (string Text, bool Password) FocusedText(PlayerInterface player)
    {
        if (player.HudComposer is { CapturesKeyboard: true, ActiveEditText: { } kit }) return (kit, false);
        if (player.Chat.Typing) return (player.Chat.Draft, false);

        var screens = player.FaithfulScreens;
        var hints = screens?.EditHints;
        return (screens?.FocusedEditText ?? "", hints?.Password == true);
    }
}
