using System.Collections.Concurrent;
using System.Threading;

namespace Meitou.Game.Host.Input;

/// <summary>
/// What the edit box with the typing focus asks of the system's keyboard, or null for no such box. The hints are the boxes' own modes:
/// the faithful host's <c>EditBox</c> says whether it is <c>MultiLine</c> or <c>Password</c> (docs/game/ui-input.md "Edit boxes");
/// the kit's inline fields and the chat are plain single-line; a read-only box keeps the caret but takes no typed text.
/// </summary>
public readonly record struct ImeFocus(bool MultiLine, bool Password, bool ReadOnly);

/// <summary>
/// The soft keyboard, bridged both ways (docs/android-port.md "Soft keyboard"). The app's hidden edit field queues what its IME
/// produced on the app's UI thread (<see cref="Type"/>, <see cref="Backspace"/>, <see cref="Enter"/>); <see cref="Advance"/> applies
/// each queued event on the engine's thread through the same entries the window loop's keyboard uses — the typed character goes to
/// <see cref="PlayerInterface.UiText"/> and the Enter and Backspace keys to <see cref="PlayerInterface.UiKey"/> — so every rule the
/// fields already keep (caret, selection, length caps, the party-name limits) applies to phone typing unchanged. Every frame it also
/// reads which edit box has the typing focus (the kit's inline editor, the chat, the faithful host's box) and raises
/// <see cref="FocusChanged"/> when one goes, comes, or changes its hints; the app shows or hides the IME with it. Mono.Android types
/// never cross the seam: strings, keys and hints only, the pattern of <see cref="TouchInputAdapter"/>. The desktop and Metal loops
/// never call <see cref="Advance"/>, so there the event and the queue simply stay unused.
/// </summary>
public static class ImeInputAdapter
{
    #region The UI thread's inbox

    /// <summary>
    /// What the bridge field did, as one engine-side input event.
    /// </summary>
    enum ImeEventKind
    {
        /// <summary>
        /// A character typed.
        /// </summary>
        Text,

        /// <summary>
        /// The field's Enter (the keyboard's action key, or a line break in a multi-line box).
        /// </summary>
        Enter,

        /// <summary>
        /// The keyboard's delete key on the bridge field's phantom-only buffer, reported as a lost character: the game's Backspace.
        /// </summary>
        Backspace,
    }

    /// <summary>
    /// One queued event: its kind and, for <see cref="ImeEventKind.Text"/>, the character.
    /// </summary>
    readonly record struct ImeEvent(ImeEventKind Kind, char Ch);

    /// <summary>
    /// Events queued from the app's UI thread; <see cref="Advance"/> drains them once per frame.
    /// </summary>
    static readonly ConcurrentQueue<ImeEvent> Inbox = new();

    /// <summary>
    /// Text the bridge field gained since its last clear, one event per character: line breaks ride as the field's Enter (which is what
    /// commits a single-line box and what a multi-line one inserts), and control characters drop as the window loop's typed-character
    /// path drops them.
    /// </summary>
    public static void Type(string text)
    {
        foreach (char ch in text)
        {
            if (ch is '\n' or '\r') Inbox.Enqueue(new ImeEvent(ImeEventKind.Enter, '\n'));
            else if (!char.IsControl(ch)) Inbox.Enqueue(new ImeEvent(ImeEventKind.Text, ch));
        }
    }

    /// <summary>
    /// The keyboard's action key on a single-line field: the field's Enter.
    /// </summary>
    public static void Enter() => Inbox.Enqueue(new ImeEvent(ImeEventKind.Enter, '\n'));

    /// <summary>
    /// The keyboard's delete key on the bridge field, reported to the bridge as a lost character: the field's Backspace.
    /// </summary>
    public static void Backspace() => Inbox.Enqueue(new ImeEvent(ImeEventKind.Backspace, '\0'));

    #endregion

    #region The engine thread's frame

    /// <summary>
    /// Raised when the edit box with the typing focus goes, comes, or changes its hints, with the new state (null: none); raised on the
    /// engine thread, and the app marshals to its own.
    /// </summary>
    public static event Action<ImeFocus?>? FocusChanged;

    /// <summary>
    /// Whether a typing session is on: the typing focus is on a box that wants the keyboard (not read-only). What gates the phone's IME
    /// overlay (<see cref="Ui.Mobile.ImeOverlay"/>); reads the engine thread's state, the same the last <see cref="FocusChanged"/> carried.
    /// </summary>
    public static bool SessionActive => s_reported is { ReadOnly: false };

    /// <summary>
    /// The keyboard's height in the content view's pixels — the window's ime inset bottom (<c>src/Meitou.Droid/ImeBridge.cs</c>), 0 while
    /// nothing reported it or it is hidden. The UI thread writes it, the engine thread's overlay draws with it.
    /// </summary>
    static int s_keyboardHeightViewPx;

    /// <summary>
    /// The app's report of the keyboard's height; see <see cref="s_keyboardHeightViewPx"/>. Logs each new non-zero height — the number
    /// a misplaced entry plate gets read from (<see cref="Ui.Mobile.ImeOverlay"/>).
    /// </summary>
    public static void SetKeyboardHeight(int viewPixels)
    {
        viewPixels = Math.Max(0, viewPixels);
        if (Volatile.Read(ref s_keyboardHeightViewPx) == viewPixels) return;

        Volatile.Write(ref s_keyboardHeightViewPx, viewPixels);
        if (viewPixels > 0) Console.WriteLine($"android   ime: keyboard height {viewPixels} view px");
    }

    /// <summary>
    /// The keyboard's height in view pixels, <see cref="SetKeyboardHeight"/>; <see cref="Ui.Mobile.ImeOverlay"/> scales it to the surface.
    /// </summary>
    public static int KeyboardHeightViewPx => Volatile.Read(ref s_keyboardHeightViewPx);

    /// <summary>
    /// The engine the focus and the queue were last read for; a remade surface boots a fresh one and <see cref="Advance"/> adopts it.
    /// </summary>
    static GameHost? s_engine;

    /// <summary>
    /// What <see cref="FocusChanged"/> last carried; the frame compares against it and raises only on a change (engine thread only).
    /// </summary>
    static ImeFocus? s_reported;

    /// <summary>
    /// The loop's one call per frame, beside <see cref="TouchInputAdapter.Advance"/>: applies every text event queued since the last
    /// frame, then reports the edit focus so the app's keyboard follows the game's fields within a frame.
    /// </summary>
    internal static void Advance(GameHost host)
    {
        if (!ReferenceEquals(s_engine, host)) AdoptEngine(host);

        while (Inbox.TryDequeue(out ImeEvent e)) Apply(host, e);

        var focus = CurrentFocus(host);
        if (focus == s_reported) return;

        s_reported = focus;
        Console.WriteLine($"android   ime: {FocusLine(focus)}");
        FocusChanged?.Invoke(focus);
    }

    /// <summary>
    /// The frame's report as the log reads it: which kind of box took the typing focus, or that none has it.
    /// </summary>
    static string FocusLine(ImeFocus? focus) => focus is null ? "focus gone"
        : focus.Value.Password ? "focus on a password box"
        : focus.Value.MultiLine ? "focus on a multi-line box"
        : "focus on a plain box";

    /// <summary>
    /// A fresh engine's screens hold no focus and its fields never saw the old engine's queue: the stale events drop and a focus that
    /// outlived the old engine reports gone, so the app hides its keyboard along with the surface that died.
    /// </summary>
    static void AdoptEngine(GameHost host)
    {
        s_engine = host;
        while (Inbox.TryDequeue(out _)) { }

        if (s_reported is null) return;

        s_reported = null;
        Console.WriteLine("android   ime: focus gone (new engine)");
        FocusChanged?.Invoke(null);
    }

    /// <summary>
    /// One queued event to the first that takes it, exactly as the window loop's keyboard sends it: a typed character or the chat's,
    /// else the screens' edit box; Enter and Backspace as keys the same fields already take from a keyboard.
    /// </summary>
    static void Apply(GameHost host, ImeEvent e)
    {
        if (host.Player is not { } player) return;

        switch (e.Kind)
        {
            case ImeEventKind.Text:
                player.UiText(e.Ch);
                break;
            case ImeEventKind.Enter:
                player.UiKey(Key.Enter);
                break;
            case ImeEventKind.Backspace:
                player.UiKey(Key.Backspace);
                break;
        }
    }

    /// <summary>
    /// The edit box with the typing focus, in the order the interface's text entries take it: a hidden interface has none; the kit's
    /// inline editor and the chat's input are plain single-line; the faithful host's box carries its layout's own modes.
    /// </summary>
    static ImeFocus? CurrentFocus(GameHost host)
    {
        if (host.Player is not { } player || !player.UiVisible) return null;
        if (player.HudComposer is { CapturesKeyboard: true } || player.Chat.Typing) return new ImeFocus(false, false, false);

        return player.FaithfulScreens?.EditHints is { } hints ? new ImeFocus(hints.MultiLine, hints.Password, hints.ReadOnly) : null;
    }

    #endregion
}
