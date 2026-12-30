using System.Runtime.Versioning;
using Android.Content;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Meitou.Game.Host.Input;

namespace Meitou.Droid;

/// <summary>
/// The soft-keyboard half of the Activity — the other half (and the surface callbacks) is MainActivity.cs, which declares this one by
/// its <c>partial</c> keyword. The game's text fields have no window of their own, so one hidden <see cref="ImeField"/> sits over the
/// SurfaceView as the window's only edit field: when the engine reports an edit box focused (<see cref="ImeInputAdapter.FocusChanged"/>),
/// the field takes the view focus and the keyboard is asked for it; what the IME commits runs back through <see cref="ImeInputAdapter"/>'s
/// queue, and defocus takes the keyboard down. The window's soft-input mode is <c>adjustNothing</c>, so showing the keyboard covers the
/// game instead of resizing it: the surface — and with it the swapchain — survives show and hide untouched, and touch keeps scaling by
/// the content view's unchanged size (<see cref="TouchRouter"/>). The game-side focus edge catches every way a field closes (the kit's
/// click-outside commit, Enter, Escape, a window closing), so the keyboard never outlives its field by more than a frame; the app's own
/// pause hides it too, and the window's re-focus or the next touch re-raises it while a field is still open (the back key closes the
/// keyboard without the game seeing it, docs/android-port.md "Soft keyboard").
/// </summary>
public sealed partial class MainActivity
{
    /// <summary>
    /// The IME's hidden edit field; made with the content view and lives with the Activity.
    /// </summary>
    ImeField? _ime;

    /// <summary>
    /// The focus as the UI thread last heard it; the keyboard is wanted while it names a box worth typing into.
    /// </summary>
    ImeFocus? _imeFocus;

    /// <summary>
    /// The Activity's content: the one SurfaceView with the IME's edit field over it, the window's soft-input mode, and the bridge's
    /// subscriptions. The field is a single pixel at the frame's top-left, so no touch can land on it while the game's own clicks rule, and
    /// <c>StateAlwaysHidden</c> keeps the attached focusable field from raising the keyboard before the game asks (it does not block
    /// an explicit show). The engine's bridge reports from its own thread; this half marshals back with the Activity's own `RunOnUiThread`.
    /// </summary>
    void SetTextInputContent(SurfaceView surface)
    {
        Window!.SetSoftInputMode(SoftInput.AdjustNothing | SoftInput.StateAlwaysHidden);

        var frame = new FrameLayout(this);
        frame.AddView(surface, new FrameLayout.LayoutParams(FrameLayout.LayoutParams.MatchParent, FrameLayout.LayoutParams.MatchParent));

        _ime = new ImeField(this) { FocusWanted = () => _imeFocus is { ReadOnly: false } };
        _ime.Typed += ImeInputAdapter.Type;
        _ime.BackspacePressed += ImeInputAdapter.Backspace;
        _ime.Done += OnImeDone;
        // One pixel, not zero: the framework's own focus search (its juggling when the keyboard appears) skips views with empty
        // bounds, and a field it drops from focus answers the keyboard's delete key with nothing at all.
        frame.AddView(_ime, new FrameLayout.LayoutParams(1, 1));

        ImeInputAdapter.FocusChanged += OnEditFocusChanged;

        // The keyboard's height rides the window's ime insets: adjustNothing never resizes the window, but the insets still dispatch when
        // the keyboard shows and hides. The game's IME entry overlay centres its plate in the space left above that height.
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) frame.SetOnApplyWindowInsetsListener(new ImeInsetsReporter());
        SetContentView(frame);
    }

    /// <summary>
    /// The root view's insets listener: forwards the ime inset's bottom (the keyboard's height in the content view's pixels; the game
    /// scales it to the surface's) to <see cref="ImeInputAdapter.SetKeyboardHeight"/> and lets the insets on down.
    /// </summary>
    [SupportedOSPlatform("android30.0")]   // WindowInsets.GetInsets is 30; below it the overlay centres at its no-height fallback
    sealed class ImeInsetsReporter : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        /// <summary>
        /// The Java <c>WindowInsets.Type</c> bit for the keyboard, as <c>GetInsets</c> takes the raw mask (cf. MainActivity's bars bit).
        /// </summary>
        const int ImeType = 8;

        /// <inheritdoc/>
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            try
            {
                ImeInputAdapter.SetKeyboardHeight(insets.GetInsets(ImeType).Bottom);
            }
            catch (Exception e)
            {
                Console.WriteLine($"android   ime: inset read failed ({e.GetType().Name})");   // a display-only extra never ends the game
            }

            // The view's own default handling (to its children): DispatchApplyWindowInsets here would re-enter this listener forever.
            return v.OnApplyWindowInsets(insets)!;
        }
    }

    /// <summary>
    /// The engine's focus report, applied on the UI thread.
    /// </summary>
    void OnEditFocusChanged(ImeFocus? focus) => RunOnUiThread(() => SetImeFocus(focus));

    /// <summary>
    /// Brings the keyboard up for a field worth typing into or takes it down, and remembers what the game asked for. A read-only box
    /// (MyGUI focuses those to select and copy) shows no keyboard. The field's input type rides the hints: password text hidden and
    /// unsuggested, multi-line text taking the IME's own newline key, plain text with corrections off — these boxes hold names, and the
    /// game re-reads nothing the IME might have rewritten. The action key is Done (the field's Enter) only for a single-line box. The
    /// extract and fullscreen flags keep the landscape keyboard from swapping its own big editor onto the game's screen.
    /// </summary>
    void SetImeFocus(ImeFocus? focus)
    {
        _imeFocus = focus;
        if (_ime is not { } field) return;

        if (focus is null or { ReadOnly: true })
        {
            HideIme();
            return;
        }

        ImeFocus hint = focus.Value;
        field.InputType = ImeInputTypes(hint);
        field.SetSingleLine(!hint.MultiLine);   // the Done action only rides a single-line field; a multi-line one takes the newline key
        field.ImeOptions = (ImeAction)((int)ImeFlags.NoExtractUi | (int)ImeFlags.NoFullscreen | (int)(hint.MultiLine ? ImeAction.ImeNull : ImeAction.Done));
        Imm?.ShowSoftInput(field, ShowFlags.Implicit);

        // Focus last: the show call juggles the window's input focus while it binds the keyboard, and a focus raised before it is
        // dropped a dozen milliseconds later — the keyboard still serves commits on the connection it bound, but its delete key,
        // whose edit the IME only performs against a focused view, goes silent without this last word.
        field.RequestFocus();
    }

    /// <summary>
    /// The field's input type for the hints (<see cref="SetImeFocus"/>).
    /// </summary>
    static InputTypes ImeInputTypes(ImeFocus focus) => focus.Password ? InputTypes.ClassText | InputTypes.TextVariationPassword | InputTypes.TextFlagNoSuggestions
        : focus.MultiLine ? InputTypes.ClassText | InputTypes.TextFlagMultiLine
        : InputTypes.ClassText | InputTypes.TextFlagNoSuggestions;

    /// <summary>
    /// The keyboard down and the field lets go of the view focus, so a physical keyboard's keys and the game's own input are the
    /// window's again while no game field is open.
    /// </summary>
    void HideIme()
    {
        if (_ime is not { } field) return;

        field.ClearFocus();
        if (field.WindowToken is { } token) Imm?.HideSoftInputFromWindow(token, HideSoftInputFlags.None);
    }

    /// <summary>
    /// Re-raises the keyboard the game still asks for, once the window has its focus back (the IME can close on its own — the back key
    /// — with the game's field still open, and only a focus change would otherwise re-show it).
    /// </summary>
    void RestoreIme()
    {
        if (_imeFocus is { ReadOnly: false }) SetImeFocus(_imeFocus);
    }

    /// <summary>
    /// While a game field is open, every touch re-asks the IME (nothing while it is up): a keyboard the system closed on the back key
    /// comes back on the next tap, since the game's field kept its focus all along and no focus change will announce it. The view
    /// focus is asked for too: closing the keyboard drops the field's view focus, and the show refuses a field without it.
    /// </summary>
    void RaiseImeForTouch()
    {
        if (_imeFocus is not { ReadOnly: false } || _ime is not { } field) return;

        if (!field.HasFocus) field.RequestFocus();
        Imm?.ShowSoftInput(field, ShowFlags.Implicit);
    }

    /// <summary>
    /// The keyboard's action key on a single-line field: Enter to the game, which commits the field exactly as the desktop's Enter does,
    /// and the keyboard down with it — the box was just accepted.
    /// </summary>
    void OnImeDone()
    {
        ImeInputAdapter.Enter();
        HideIme();
    }

    /// <summary>
    /// Backgrounding takes the keyboard with the window; the field's focus stays as the game had it and resume re-shows it.
    /// </summary>
    protected override void OnPause()
    {
        HideIme();
        base.OnPause();
    }

    /// <summary>
    /// The bridge goes with the Activity: the engine's static event must not outlive the UI thread it marshals to.
    /// </summary>
    void ReleaseIme()
    {
        ImeInputAdapter.FocusChanged -= OnEditFocusChanged;
        ImeInputAdapter.SetKeyboardHeight(0);
        _ime = null;
        _imeFocus = null;
    }

    /// <summary>
    /// The system's input method manager.
    /// </summary>
    InputMethodManager? Imm => GetSystemService(InputMethodService) as InputMethodManager;
}

/// <summary>
/// The window's one edit field for the IME's sake: focusable, focusable in touch mode (the show call refuses anything else), and one
/// pixel across, so it draws nothing worth seeing and no game touch lands on it. It keeps a real edit buffer (the game's text is what
/// the keyboard believes is there),
/// and <see cref="ForwardText"/> turns every change of that buffer — gained characters and lost ones alike — into the same game entries
/// the window loop's keyboard would see; see its note for the phantom character that keeps the field never-empty to the keyboard.
/// A physical keyboard's keys arrive as ordinary key events on this view while the game has a field open: characters land in the
/// buffer and ride the same forward, and its delete lands here too (docs/android-port.md "Soft keyboard").
/// </summary>
sealed class ImeField : EditText
{
    /// <summary>
    /// Text the IME committed since the last forward.
    /// </summary>
    public event Action<string>? Typed;

    /// <summary>
    /// The keyboard's delete on the buffer, reported as a lost character (<see cref="ForwardText"/>'s deletes).
    /// </summary>
    public event Action? BackspacePressed;

    /// <summary>
    /// The keyboard's action key on a single-line field.
    /// </summary>
    public event Action? Done;

    /// <summary>
    /// True while <see cref="RestoreSentinel"/>'s own edit runs, so it is not read as a change to forward.
    /// </summary>
    bool _forwarding;

    /// <summary>
    /// The buffer as <see cref="ForwardText"/> last saw it, phantom included — the diff's left side.
    /// </summary>
    string _seen = "";

    /// <summary>
    /// The phantom character the buffer always holds between commits. Keyboards decide what a delete means from what they believe
    /// the field contains, and several (Samsung's among them) answer a delete on a field they think is empty with nothing at all —
    /// no key event, no input-connection call, no way for the game to learn the player pressed delete. With a character of its own
    /// in the buffer the field is never empty, its delete always has a target, and the character's disappearance is the delete.
    /// It is restored after every change, is never forwarded, and rides under the no-suggestions input types so no keyboard tries
    /// to autocorrect it. It is the zero-width space on purpose: it must draw nothing and enter no word — a visible letter shows up
    /// in the keyboard's suggestion strip (Samsung's offers "xd"-style words built on it), and a digit makes that keyboard treat the
    /// field as a number to reformat (its strip then offers "0.15"-style rewrites of it).
    /// </summary>
    const string Sentinel = "\u200B";

    /// <summary>
    /// The field as the bridge wants it: focusable in touch mode, with the forwarder and the action listener wired, and the
    /// phantom already in the buffer.
    /// </summary>
    public ImeField(Context context) : base(context)
    {
        FocusableInTouchMode = true;
        SetOnEditorActionListener(new DoneListener(this));
        TextChanged += (_, _) => ForwardText();
        RestoreSentinel("");
    }

    /// <summary>
    /// Forwards what the IME just committed, by diffing the buffer against the last change seen. The buffer keeps everything the
    /// keyboard committed (like any real field's) — yanking text back out makes keyboards treat the field as empty and their delete
    /// key becomes a local no-op, heard nowhere. What the diff gained is what the player typed; what it lost is deletes, which ride
    /// as the game's Backspace (the game's caret and the buffer's move in lockstep: the keyboard edits only before its caret, and
    /// that is where the game's Backspace deletes too). The phantom at the buffer's start is never forwarded and is put back if it
    /// is ever deleted, so the field never looks empty to the keyboard, and each change commits whole characters because the
    /// bridge asks the keyboard for no suggestions and no composing.
    /// </summary>
    void ForwardText()
    {
        if (_forwarding) return;

        string typed = Text ?? "";

        string before = _seen;
        int common = 0;
        while (common < typed.Length && common < before.Length && typed[common] == before[common]) common++;

        int tail = 0;
        while (tail < typed.Length - common && tail < before.Length - common &&
               typed[^(tail + 1)] == before[^(tail + 1)]) tail++;

        for (int deleted = before.Length - common - tail; deleted > 0; deleted--) BackspacePressed?.Invoke();

        string gained = typed.Substring(common, typed.Length - common - tail);
        if (gained.Length > 0) Typed?.Invoke(gained);

        _seen = typed;
        if (!typed.StartsWith(Sentinel, StringComparison.Ordinal)) RestoreSentinel(typed);
    }

    /// <summary>
    /// Back to starting with the phantom (its text kept; the keyboard never sees it leave), caret behind it where the keyboard
    /// will edit next.
    /// </summary>
    void RestoreSentinel(string text)
    {
        _forwarding = true;
        Text = Sentinel + text;
        _seen = Sentinel + text;
        SetSelection(Text.Length);
        _forwarding = false;
    }

    /// <summary>
    /// Raises <see cref="Done"/> for the action listener.
    /// </summary>
    void RaiseDone() => Done?.Invoke();

    /// <summary>
    /// Whether the bridge still wants this field to hold the window's view focus, asked of the Activity when focus is lost.
    /// </summary>
    internal Func<bool>? FocusWanted;

    /// <summary>
    /// The view focus the IME needs can be taken by the framework without asking — the window's focus juggling when the keyboard
    /// appears drops it a beat after the bridge's show call raised it, and typing rides on without it while the keyboard's delete
    /// key (whose edit needs a focused view) goes silent. While a game field is open this field is the window's edit focus, so it
    /// takes itself back once, later, when the taker has settled.
    /// </summary>
    protected override void OnFocusChanged(bool gainFocus, Android.Views.FocusSearchDirection direction, Android.Graphics.Rect? previouslyFocusedRect)
    {
        base.OnFocusChanged(gainFocus, direction, previouslyFocusedRect);
        if (gainFocus || FocusWanted?.Invoke() != true) return;

        Post(() =>
        {
            if (FocusWanted?.Invoke() != true || HasFocus) return;

            RequestFocus();
        });
    }

    /// <summary>
    /// The IME's action key (Done on the game's single-line fields; any accepted action here) as the field's <see cref="Done"/>.
    /// </summary>
    sealed class DoneListener(ImeField owner) : Java.Lang.Object, TextView.IOnEditorActionListener
    {
        /// <inheritdoc/>
        public bool OnEditorAction(TextView? v, ImeAction actionId, KeyEvent? e)
        {
            if (actionId is not (ImeAction.Done or ImeAction.Go or ImeAction.Next or ImeAction.Search or ImeAction.Send)) return false;

            owner.RaiseDone();
            return true;
        }
    }
}
