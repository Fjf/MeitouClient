using System.Collections.Concurrent;
using System.Numerics;

namespace Meitou.Game.Host.Input;

/// <summary>
/// What a finger did, queued on the app's UI thread and applied on the engine's (<see cref="TouchInputAdapter"/>).
/// </summary>
enum TouchPhase
{
    /// <summary>
    /// A finger went down at the report's position.
    /// </summary>
    Down,

    /// <summary>
    /// A finger moved to the report's position.
    /// </summary>
    Move,

    /// <summary>
    /// The finger left (a cancel counts as this) from the report's position.
    /// </summary>
    Up,
}

/// <summary>
/// What a pair of fingers does together, as <see cref="TouchGestureRecognizer"/> decides it: the answers the engine gets from touch for
/// the mouse's other tools. TwoFingerPan, PinchZoom and TwoFingerTwist are recognized; LongPress is the right button a still finger
/// answers with, recognized on the single finger's still release (<see cref="TouchInputAdapter.LongPressMs"/>).
/// </summary>
public enum TouchGesture
{
    /// <summary>
    /// Not a gesture (a single finger, or a pair still inside the recognizer's dead zone).
    /// </summary>
    None,

    /// <summary>
    /// Two fingers moving together: panning the camera, what the pan keys and the pointer at a window edge do.
    /// </summary>
    TwoFingerPan,

    /// <summary>
    /// Two fingers spreading or closing: the zoom the wheel's notches do.
    /// </summary>
    PinchZoom,

    /// <summary>
    /// Two fingers turning about their midpoint: the camera's turn, what the rotate keys (Q and E by default) do.
    /// </summary>
    TwoFingerTwist,

    /// <summary>
    /// A finger held still: the right button (Command), the mouse's other click. Recognized at the release of a still, world-bound press
    /// held <see cref="TouchInputAdapter.LongPressMs"/> (a quick right-click there).
    /// </summary>
    LongPress,
}

/// <summary>
/// One queued touch report: its phase, the finger that made it (Android's pointer id), and its position in the window's (the content
/// view's) pixels, which the engine scales to the surface's (<see cref="TouchInputAdapter"/>).
/// </summary>
readonly record struct TouchPointer(TouchPhase Phase, int PointerId, float X, float Y);

/// <summary>
/// The Android pointer, fed to the game as a mouse, and the touch gestures on top of it. One finger is a mouse pointer whose touch is the
/// left button — a down warps the pointer and presses, a move warps it (the button stays held for a drag), an up releases — the same
/// synthetic state the control channel's headless feed proved works with no device attached (<see cref="GameLoop.FeedHeadlessMouse"/>):
/// the position and buttons go into the holder the world's ticks poll (<c>ClientSession.Input</c>, <see cref="InputState"/>) and the hover
/// and clicks go through the interface's own entries (<see cref="PlayerInterface.MouseDown"/>, <see cref="PlayerInterface.MouseMove"/> and
/// <see cref="PlayerInterface.MouseUp"/>). Two fingers are the camera: their decided gesture pans with the pan keys' own step (the state
/// <see cref="Cameras.StrategyCamera"/> reads for its keys and edges, fed here by injecting the keys the pan actions are bound to, so the
/// engine's pan speed and every consumer of those keys stay untouched) and zooms through
/// <see cref="InputState.AddWheel"/>, the wheel the camera's
/// zoom consumes; a third gesture turns the camera on the rotate actions' own keys, injected as the pan injects its own and paced by the
/// fingers' accumulated angle. A single finger's drag depends on <see cref="Mode"/>: a selection drag is the held left button as the
/// mouse has it, a camera drag pans instead, and a tap is a click in both — as is every touch that lands on the interface, which is why
/// the interface
/// stays operable in either mode. Reports arrive on the app's UI thread through the static entries below (Mono.Android types never cross
/// the seam: finger ids and view pixels only); the game loop calls <see cref="Advance"/> once per frame on the engine's thread, and the
/// queue is the only state the two threads share besides the mode.
/// </summary>
public sealed class TouchInputAdapter
{
    #region The UI thread's inbox

    /// <summary>
    /// Reports queued from the UI thread; <see cref="Advance"/> drains them once per frame. Every finger reports, and the engine-side
    /// <see cref="TouchGestureRecognizer"/> decides which of them is the pointer's owner and what the pair is doing.
    /// </summary>
    static readonly ConcurrentQueue<TouchPointer> Inbox = new();

    /// <summary>
    /// The surface's size in pixels, as the last report said; 0 while nobody has said one, which means no scaling.
    /// </summary>
    static nint s_surfaceWidth;
    /// <summary>
    /// The surface's height, see <see cref="s_surfaceWidth"/>.
    /// </summary>
    static nint s_surfaceHeight;
    /// <summary>
    /// The content view's size in pixels, see <see cref="s_surfaceWidth"/>.
    /// </summary>
    static nint s_viewWidth;
    /// <summary>
    /// The content view's height, see <see cref="s_surfaceWidth"/>.
    /// </summary>
    static nint s_viewHeight;

    /// <summary>
    /// A finger went down at the view's pixels.
    /// </summary>
    public static void PointerDown(int pointerId, float x, float y) => Inbox.Enqueue(new TouchPointer(TouchPhase.Down, pointerId, x, y));

    /// <summary>
    /// A finger moved to the view's pixels.
    /// </summary>
    public static void PointerMove(int pointerId, float x, float y) => Inbox.Enqueue(new TouchPointer(TouchPhase.Move, pointerId, x, y));

    /// <summary>
    /// A finger left the view's pixels; a cancel counts as this for every finger down, so no button stays held.
    /// </summary>
    public static void PointerUp(int pointerId, float x, float y) => Inbox.Enqueue(new TouchPointer(TouchPhase.Up, pointerId, x, y));

    /// <summary>
    /// The surface's size in pixels — what the swapchain presents and the game draws at; reports scale from the view's size to this.
    /// </summary>
    public static void SetSurfaceSize(nint width, nint height)
    {
        Volatile.Write(ref s_surfaceWidth, width);
        Volatile.Write(ref s_surfaceHeight, height);
    }

    /// <summary>
    /// The content view's size in pixels — the space the finger's coordinates are in; see <see cref="SetSurfaceSize"/>.
    /// </summary>
    public static void SetViewSize(nint width, nint height)
    {
        Volatile.Write(ref s_viewWidth, width);
        Volatile.Write(ref s_viewHeight, height);
    }

    #endregion

    #region The drag mode

    /// <summary>
    /// The mode as an int, so the app's UI thread can set it while the engine's reads it.
    /// </summary>
    static int s_mode = (int)TouchDragMode.SelectionDrag;

    /// <summary>
    /// What a single-finger drag on the world does; see <see cref="TouchDragMode"/>. Settable from anywhere — the touch interface's mode
    /// switch calls <see cref="SetMode"/> or <see cref="ToggleMode"/> — and every change raises <see cref="ModeChanged"/>. A gesture keeps
    /// the mode its press started in; the next press uses the new one.
    /// </summary>
    public static TouchDragMode Mode
    {
        get => CurrentMode;
        set => SetMode(value);
    }

    /// <summary>
    /// The mode now.
    /// </summary>
    public static TouchDragMode CurrentMode => (TouchDragMode)Volatile.Read(ref s_mode);

    /// <summary>
    /// Raised after the mode changed, with the mode it changed to, on the thread that changed it.
    /// </summary>
    public static event Action<TouchDragMode>? ModeChanged;

    /// <summary>
    /// Switches the mode; nothing (no log, no event) when it already is <paramref name="mode"/>.
    /// </summary>
    public static void SetMode(TouchDragMode mode)
    {
        if (CurrentMode == mode) return;
        Volatile.Write(ref s_mode, (int)mode);
        string name = mode == TouchDragMode.CameraDrag ? "camera drag: one finger pans the camera" : "selection drag: one finger selects, as the mouse";
        Console.WriteLine($"android   touch: {name}");
        ModeChanged?.Invoke(mode);
    }

    /// <summary>
    /// Switches between the two modes.
    /// </summary>
    public static void ToggleMode() => SetMode(CurrentMode == TouchDragMode.CameraDrag ? TouchDragMode.SelectionDrag : TouchDragMode.CameraDrag);

    /// <summary>
    /// The mode the interface's drag-mode disc shows and toggles (docs/android-port.md 'Mobile HUD'): the button and this adapter
    /// share one state, so the disc's glyph always matches what a one-finger world drag does.
    /// </summary>
    public sealed class DragModeControls : Ui.Mobile.IMobileControls
    {
        /// <summary>The one instance; the interface assigns it to MobileControls.Active on the Android boot.</summary>
        public static readonly DragModeControls Instance = new();

        public bool DragPansCamera => CurrentMode == TouchDragMode.CameraDrag;

        public bool ToggleDragMode()
        {
            ToggleMode();
            return DragPansCamera;
        }
    }

    #endregion

    #region The engine thread's frame

    /// <summary>
    /// Pixels the pressing finger must travel before its press turns into a camera drag (<see cref="TouchDragMode.CameraDrag"/>), engine
    /// choice from Android's tap slop rounded for a phone panel: under 20 px at the S25's ~420 dpi a press is a tap and its click, past it
    /// the fingers mean to move the world. The game's own click-vs-box threshold is the smaller <see cref="PlayerInterface.DragThreshold"/>;
    /// it never sees a world press here until the tap's click is synthesized whole.
    /// </summary>
    const float PanStartPx = 20f;

    /// <summary>
    /// Milliseconds a single-finger press must be held still to mean the right button (Command): the desktop's hold that opens the context
    /// menu is 0.2 s (<see cref="Ui.ContextMenuWindow.ContextHoldSeconds"/>); half a second leaves room to decide a hold over a tap. The
    /// press releases as the long press: a quick right-click fires the target's quick order (trade, move, attack), exactly the desktop's
    /// quick right button.
    /// </summary>
    const long LongPressMs = 500;

    /// <summary>
    /// The most a long press's finger may travel, surface px, beside the game's own 5 px click threshold
    /// (<see cref="PlayerInterface.DragThreshold"/>) and the pan's <see cref="PanStartPx"/>: past it the fingers mean a box or a pan, never
    /// a right click.
    /// </summary>
    const float LongPressSlopPx = 12f;

    /// <summary>
    /// Pixels of finger spread per wheel notch: a 1:1 spread of 200 px is one notch, one that takes the camera's zoom step
    /// (<see cref="Cameras.StrategyCamera.ZoomBy"/> at <c>KenshiCamera.WheelNotchInput</c> 1.2) a fifth of the way to its 600-unit reference boom
    /// — a comfortable two-thumb stroke across a phone screen is a dozen notches, 150 to well past 1000. Tunable.
    /// </summary>
    const float PinchPixelsPerNotch = 200f;

    /// <summary>
    /// Degrees of finger twist that spend one frame's hold of a rotate key: the key's own step (at <c>KenshiCamera.YawKeyInput</c> 9 and
    /// <c>KenshiCamera.DefaultRotateSpeed</c> 6, 54°/s) covers ~0.9° in a 60 fps frame, so a slower twist turns the camera about as far as
    /// the fingers turned and a faster one holds the key at the desktop's own rotate speed. Tunable.
    /// </summary>
    const float TwistDegreesPerHold = 0.9f;

    /// <summary>
    /// Pixels a frame's drag must move an axis for that axis's pan key to press: a still or drifting finger releases the keys (the camera
    /// stops), moving presses them again. Smaller than the recognizer's dead zone on purpose — the dead zone decides what the fingers are
    /// doing once, this only asks how hard they are moving now.
    /// </summary>
    const float PanAxisDeadzonePx = 1f;

    /// <summary>
    /// The adapter of the live engine; a remade surface boots a fresh <see cref="GameHost"/> on the app's say-so, and
    /// <see cref="Advance"/> adopts it, so the static inbox never outlives its engine.
    /// </summary>
    static TouchInputAdapter? s_engine;

    /// <summary>
    /// The host whose session, player and loading screen the reports are applied to.
    /// </summary>
    readonly GameHost _host;

    /// <summary>
    /// The fingers down and what their pair is doing; engine thread only, fed by every report.
    /// </summary>
    readonly TouchGestureRecognizer _recognizer = new();

    /// <summary>
    /// The pointer's last applied position in surface pixels, the reference of a drag's movement; follows the primary finger. Engine thread only.
    /// </summary>
    Vector2 _last;
    /// <summary>
    /// Whether the touch pointer currently holds the left button down (a drag in progress). Engine thread only.
    /// </summary>
    bool _held;
    /// <summary>
    /// What the finger(s) down are doing, see <see cref="SingleGesture"/>. Engine thread only.
    /// </summary>
    SingleGesture _gesture;

    /// <summary>
    /// When the primary finger came down, <see cref="Environment.TickCount64"/>; with <see cref="_pressWasWorld"/> it decides a long
    /// press at the release (see <see cref="LongPressMs"/>). Engine thread only.
    /// </summary>
    long _downMs;

    /// <summary>
    /// Whether the primary finger's press went to the world rather than the interface (the interface's own presses — sliders, scrollbars,
    /// window drags — never become right clicks). Engine thread only.
    /// </summary>
    bool _pressWasWorld;

    /// <summary>
    /// The keys the four pan actions are bound to, resolved at a pan's start (<see cref="ResolvePanKeys"/>); null when that gesture has none.
    /// </summary>
    Key? _panForward, _panBack, _panLeft, _panRight;

    /// <summary>
    /// The keys the two rotate actions are bound to, resolved at a multi-finger gesture's start (<see cref="ResolveTwistKeys"/>); null when
    /// that gesture has none.
    /// </summary>
    Key? _rotateLeft, _rotateRight;

    /// <summary>
    /// Twist degrees banked since the rotate key last pressed, the fractional accumulator <see cref="SteerTwistKeys"/> spends one hold at a
    /// time (pinch's notches' shape for the angle). Engine thread only.
    /// </summary>
    float _twistCarryDeg;

    /// <summary>
    /// An adapter over one live host; made by <see cref="Advance"/> the first time that host asks for its frame.
    /// </summary>
    TouchInputAdapter(GameHost host) => _host = host;

    /// <summary>
    /// The loop's one call per frame (the Android loop's line: <c>TouchInputAdapter.Advance(host);</c> before its loading or game frame):
    /// applies every report queued since the last frame, on the engine's own thread, then steers the camera gestures' feeds with what the
    /// fingers moved over the frame.
    /// </summary>
    internal static void Advance(GameHost host)
    {
        if (s_engine is not { } adapter || !ReferenceEquals(adapter._host, host)) s_engine = adapter = new TouchInputAdapter(host);
        while (Inbox.TryDequeue(out var report)) adapter.Apply(report);
        adapter.EndFrame();
    }

    /// <summary>
    /// Applies one report as the pointer event the game's handlers already know — the essential subset of the window loop's
    /// <see cref="GameLoop"/> press/move/release (no settings panel, cinema, photo mode or replay bar: Android has no window loop hosting
    /// those, and the merge of the world boot into the Android loop is where they get their equivalents). The warp reaches the polled state
    /// of the primary finger's every phase, as on the window's move; a two-finger pair decides in the recognizer and moves the camera from
    /// <see cref="EndFrame"/>.
    /// </summary>
    void Apply(TouchPointer report)
    {
        var at = SurfacePixels(report);
        InputState? input = _host.Session?.Input;

        switch (report.Phase)
        {
            case TouchPhase.Down:
                _recognizer.PointerDown(report.PointerId, at.X, at.Y);
                WarpIfPrimary(report, at, input);
                if (_recognizer.InMulti) MultiBegin(input);
                else BeginFinger(at, input);
                break;

            case TouchPhase.Move:
                _recognizer.PointerMove(report.PointerId, at.X, at.Y);
                WarpIfPrimary(report, at, input);
                MoveFinger(at, input);
                break;

            case TouchPhase.Up:
                WarpIfPrimary(report, at, input);
                EndPointer(report.PointerId, at, input);
                break;
        }
    }

    /// <summary>
    /// Warps the game's pointer and moves <see cref="_last"/> with the finger that owns the pointer; the others leave it where it is.
    /// </summary>
    void WarpIfPrimary(TouchPointer report, Vector2 at, InputState? input)
    {
        if (report.PointerId != _recognizer.PrimaryId) return;
        input?.SetMousePosition(at.X, at.Y);
        _last = at;
    }

    /// <summary>
    /// A single finger went down. In <see cref="TouchDragMode.SelectionDrag"/> (and always for a press the interface takes, is under a
    /// cover, or precedes the world's boot) this is today's press; in <see cref="TouchDragMode.CameraDrag"/> a press that lands on the
    /// world only warps the pointer and holds the physical button, its click deferred to the release a tap gets (<see cref="EndPointer"/>)
    /// and its movement given to the camera instead (<see cref="MoveFinger"/>).
    /// </summary>
    void BeginFinger(Vector2 at, InputState? input)
    {
        _downMs = Environment.TickCount64;
        // The world-bound test is the hit test itself, not MouseDown's return: the faithful HUD layer consumes every press's return value,
        // world presses included (its screens still forward the press to the world — the attack-move tile's order proves that).
        _pressWasWorld = PressLandsOnWorld(at);
        if (Mode == TouchDragMode.CameraDrag && _pressWasWorld)
        {
            input?.SetPointer(MouseButton.Left, true);
            _gesture = SingleGesture.DeferredPress;
            return;
        }

        Press(at, input);
        _gesture = SingleGesture.ForwardedPress;
    }

    /// <summary>
    /// Whether a single-finger press in <see cref="TouchDragMode.CameraDrag"/> is one the interface will not take: the world, with no
    /// loading cover, modal screen or title up, and a point the interface's own hit tests leave it
    /// (<see cref="PlayerInterface.OverHud"/> and <see cref="PlayerInterface.OverPopupOverlay"/>). This is the mode's gate: a press it
    /// calls interface is forwarded as it always was, so the interface — including its drags on sliders and scrollbars — works in either
    /// mode; a press it wrongly calls interface still works (it becomes the usual press), and a press it wrongly calls world still works
    /// (its release synthesizes the click cycle) — only a long drag on such a widget pans instead of sliding.
    /// </summary>
    bool PressLandsOnWorld(Vector2 at)
    {
        if (_host.Transitions.Covered || _host.Player is not { } player) return false;
        return !player.OverHud(at) && !player.OverPopupOverlay(at) && !player.ModalOpen && !player.TitleOpen;
    }

    /// <summary>
    /// The left button's press at the warped position: the physical state first (<see cref="InputState.SetPointer"/>), then the interface,
    /// and only a press it leaves goes down for the simulation's tick — the order of <see cref="GameLoop"/>'s pointer press. Under a
    /// loading cover, or before the world boots, the press drops, as the desktop drops the clicks those take.
    /// </summary>
    void Press(Vector2 at, InputState? input)
    {
        if (input is null || _host.Player is not { } player || _host.Transitions.Covered) return;

        input.SetPointer(MouseButton.Left, true);
        _held = true;
        if (!player.MouseDown(MouseButton.Left, at, shift: false)) input.SetMouseButton(MouseButton.Left, true);
    }

    /// <summary>
    /// The primary finger moved. A forwarded press drags as it always did (the interface's hover, the held button's story). A deferred
    /// press hovers but holds nothing, until the finger travels <see cref="PanStartPx"/> and its press becomes a camera drag. The camera
    /// drag's own finger, and the finger left over from a finished multi-finger gesture, move nothing.
    /// </summary>
    void MoveFinger(Vector2 at, InputState? input)
    {
        switch (_gesture)
        {
            case SingleGesture.ForwardedPress:
            case SingleGesture.DeferredPress:
                Drag(at, input);
                if (_gesture == SingleGesture.DeferredPress && _recognizer.PrimaryDragDistance >= PanStartPx) BeginCameraPan(input);
                break;
            case SingleGesture.Panning:
            case SingleGesture.Multi:
            case SingleGesture.IgnoreUntilUp:
                break;
        }
    }

    /// <summary>
    /// The warped pointer's hover: under the loading screen or before the world boots, the screen sees it alone; into a booted world the
    /// interface does, and a held drag adds the movement the camera and a held building read (through <see cref="HostInput.AddMouseDelta"/>,
    /// which itself drops it while nothing looks around).
    /// </summary>
    void Drag(Vector2 at, InputState? input)
    {
        if (_host.Loader.Screen is { } screen && (_host.Session is null || _host.Transitions.Covered))
        {
            screen.PointerMove(at);
            return;
        }

        if (_host.Player is not { } player || _host.Transitions.Covered) return;
        player.MouseMove(at);
        if (_held && !player.UiCapturesPointer && !player.ModalOpen) _host.Input.AddMouseDelta(at.X - _last.X, at.Y - _last.Y);
    }

    /// <summary>
    /// The primary finger left. A deferred press whose finger never travelled <see cref="PanStartPx"/> is a tap: the click cycle it deferred
    /// runs whole now, press and release in this frame (vanilla's click path has no hold-time limit either — a still long press released is
    /// a click, so the tap needs no timing of its own), except over open ground with the squad selected, where it is a Move order
    /// (<see cref="WorldTapMoves"/>). A forwarded press releases as it always did; the camera drag's finger and the
    /// multi-finger gesture's leftovers just end the state (their feeds stop at <see cref="EndFrame"/>).
    /// </summary>
    void EndPointer(int pointerId, Vector2 at, InputState? input)
    {
        bool tap = _gesture == SingleGesture.DeferredPress && _recognizer.PrimaryDragDistance < PanStartPx;
        bool longPress = _gesture is SingleGesture.DeferredPress or SingleGesture.ForwardedPress
            && _recognizer.PrimaryDragDistance < LongPressSlopPx && Environment.TickCount64 - _downMs >= LongPressMs;
        int remaining = _recognizer.PointerUp(pointerId);
        if (remaining > 0)
        {
            if (_gesture == SingleGesture.Multi) _gesture = SingleGesture.IgnoreUntilUp;
            return;
        }

        switch (_gesture)
        {
            case SingleGesture.DeferredPress:
                input?.SetPointer(MouseButton.Left, false);
                if (tap && longPress) RightTap(at, input);
                else if (tap && WorldTapMoves(at)) { }
                else if (tap)
                {
                    Press(at, input);
                    Release(at, input);
                }
                break;
            case SingleGesture.ForwardedPress:
                Release(at, input);
                if (longPress && _pressWasWorld) RightTap(at, input);
                break;
        }

        _gesture = SingleGesture.Idle;
    }

    /// <summary>
    /// A quick right-click at the point: press and release in one frame, the desktop's quick right button — its press fires the target's
    /// quick order (trade with a trader, move on the ground) or its inventory verb (buy one of a stock cell), and the polled button is
    /// still held while the game's release handler runs, as in <see cref="GameLoop"/>'s release ordering. On the world it follows the
    /// long press's own left release (above), whose click may clear the selection after the order is given — the desktop's right button
    /// never carries a left click, the phone's held finger does.
    /// </summary>
    void RightTap(Vector2 at, InputState? input)
    {
        if (input is null || _host.Player is not { } player || _host.Transitions.Covered) return;

        input.SetPointer(MouseButton.Right, true);
        if (!player.MouseDown(MouseButton.Right, at, shift: false)) input.SetMouseButton(MouseButton.Right, true);
        input.SetPointer(MouseButton.Right, false);
        player.MouseUp(MouseButton.Right, at, shift: false);
        input.SetMouseButton(MouseButton.Right, false);
    }

    /// <summary>
    /// A world tap with the squad selected over open ground: a plain Move order to the point under the finger, the phone's tap = walk (what a
    /// desktop right click on the ground orders). The tap keeps its click cycle when anything but open ground is under it (a character, a building,
    /// an item) or when nobody is selected, so inspection and selection behave as without it. Returns whether it ordered.
    /// </summary>
    bool WorldTapMoves(Vector2 at)
    {
        if (!_pressWasWorld || _host.Player is not { } player || player.SelectedIds().Count == 0) return false;

        if (player.Picking.PickAt(at).Kind is not Meitou.Game.Ui.WorldPicking.Picked.None) return false;
        if (player.Ray(at) is not { } ray || player.Picking.MoveHit(ray.Origin, ray.Direction) is not { } hit) return false;

        player.Move(hit, queued: false);
        player.MoveMarker.PlaceMarker(hit);
        return true;
    }

    /// <summary>
    /// The left button's release: the physical state goes down and the interface's press finishes, unless a cover took the world's clicks
    /// meanwhile — the release itself always reaches the polled state, so no button stays held. As in
    /// <see cref="GameLoop"/>'s pointer release.
    /// </summary>
    void Release(Vector2 at, InputState? input)
    {
        _held = false;
        if (input is null) return;

        input.SetPointer(MouseButton.Left, false);
        if (!_host.Transitions.Covered && _host.Player is { } player) player.MouseUp(MouseButton.Left, at, shift: false);
        input.SetMouseButton(MouseButton.Left, false);
    }

    /// <summary>
    /// The second finger joined the pressing one: the camera's gesture begins, and the single finger's press must be gone before anything
    /// is fed. A deferred press just lets go of its physical button (nothing was latched, so the gesture clicks nothing). A forwarded press
    /// gets its release, which is the vanilla release at the finger's point: under the game's 5 px threshold that release is a click there,
    /// past it the box select lands on what the partial box holds — the price of a press the game already took, and the reason a
    /// CameraDrag press keeps off the game's press until it knows what it is.
    /// </summary>
    void MultiBegin(InputState? input)
    {
        switch (_gesture)
        {
            case SingleGesture.ForwardedPress:
                Release(_recognizer.PrimaryPosition, input);
                break;
            case SingleGesture.DeferredPress:
                input?.SetPointer(MouseButton.Left, false);
                break;
        }

        _gesture = SingleGesture.Multi;
        ResolvePanKeys();
        ResolveTwistKeys();
    }

    /// <summary>
    /// The deferred press's finger travelled enough: its physical button lets go (nothing was latched — this is the hygiene the mode needs
    /// so vanilla's drag select never starts) and the pan's keys take over.
    /// </summary>
    void BeginCameraPan(InputState? input)
    {
        input?.SetPointer(MouseButton.Left, false);
        ResolvePanKeys();
        _gesture = SingleGesture.Panning;
    }

    /// <summary>
    /// Once the frame's reports are applied: what the fingers moved over the frame goes to the camera. The pan (one finger in
    /// <see cref="TouchDragMode.CameraDrag"/>, or two fingers whose pair decided <see cref="TouchGesture.TwoFingerPan"/>) presses the pan
    /// actions' own keys with the drag's direction — the state <see cref="Cameras.StrategyCamera.Frame"/> pans on, at its pan speed
    /// (camera speed · boom / 600), leash, bounds and follow-clears included, exactly as the desktop's arrow keys get it; the direction
    /// quantizes per axis to what the keys offer, and the world follows the finger. The pinch's spread change goes through
    /// <see cref="InputState.AddWheel"/> at <see cref="PinchPixelsPerNotch"/> pixels a notch, the state the camera's zoom reads
    /// (<see cref="Cameras.StrategyCamera.Frame"/>'s wheel term) — over an interface list too, which has no touch scroll yet. The pair's
    /// twist angle goes to <see cref="SteerTwistKeys"/> every frame of a two-finger hold, whatever it decided (turning while sliding still
    /// turns), and is spent on the rotate actions' own keys. No gesture, or a
    /// cover or no session, releases the keys and the feeds stop.
    /// </summary>
    void EndFrame()
    {
        InputState? input = _host.Session?.Input;
        var pan = default(PanKeys);
        float pinch = 0f;
        float twist = 0f;

        if (input is not null && !_host.Transitions.Covered)
        {
            if (_gesture == SingleGesture.Panning) pan = Direction(_recognizer.TakePrimaryDelta());
            else if (_gesture == SingleGesture.Multi)
            {
                // Twist is orthogonal to the pair's decided gesture (a map app's two-finger manipulation): the line angle spends the rotate
                // keys during every two-finger gesture, so turning while sliding or zooming still turns the camera.
                twist = _recognizer.TakeTwistDelta();
                switch (_recognizer.MultiGesture)
                {
                    case TouchGesture.TwoFingerPan: pan = Direction(_recognizer.TakeMeanDelta()); break;
                    case TouchGesture.PinchZoom: pinch = _recognizer.TakeSpreadDelta(); break;
                }
            }
        }

        if (pinch != 0f) input!.AddWheel(pinch / PinchPixelsPerNotch);
        SteerPanKeys(input, pan);
        SteerTwistKeys(input, twist);
    }

    /// <summary>
    /// The pan keys a frame's drag movement presses: the finger drags the world, so dragging down (positive y) is the camera's forward,
    /// dragging right its left — the inverse of the key names, which move the camera. Movement under <see cref="PanAxisDeadzonePx"/> on an
    /// axis releases that axis.
    /// </summary>
    static PanKeys Direction(Vector2 moved) => new(
        Forward: moved.Y > PanAxisDeadzonePx,
        Back: moved.Y < -PanAxisDeadzonePx,
        Left: moved.X > PanAxisDeadzonePx,
        Right: moved.X < -PanAxisDeadzonePx);

    /// <summary>
    /// Holds the resolved keys at the frame's wants (each axis a separate key, so a diagonal drags on two, as the keys do). Setting a key
    /// to the state it has is nothing (<see cref="InputState.SetKey"/>), so this is safe every frame.
    /// </summary>
    void SteerPanKeys(InputState? input, PanKeys pan)
    {
        if (input is null) return;
        if (_panForward is { } fwd) input.SetKey(fwd, pan.Forward);
        if (_panBack is { } back) input.SetKey(back, pan.Back);
        if (_panLeft is { } left) input.SetKey(left, pan.Left);
        if (_panRight is { } right) input.SetKey(right, pan.Right);
    }

    /// <summary>
    /// Spends the frame's twist on the rotate keys, one <see cref="TwistDegreesPerHold"/> at a time: the angle banks in the carry (pinch's
    /// fractional notches' shape), the key presses while the carry holds a full hold and the hold is then spent, so a slow twist pulses the
    /// key and a fast one holds it every frame — the engine integrates its own turn from there, smoothing included. The carry clamps to one
    /// hold, so a hard twist runs the key at the desktop's rotate speed but banks no spin for after the fingers stopped, and a stopped or
    /// undecided gesture leaves at most one frame's press. Clockwise on the screen grabs the world with the fingers and turns it clockwise,
    /// the camera orbiting left; a twist that is nothing, or no session, releases both keys.
    /// </summary>
    void SteerTwistKeys(InputState? input, float twistDeg)
    {
        if (input is null) return;

        _twistCarryDeg = Math.Clamp(_twistCarryDeg + twistDeg, -TwistDegreesPerHold, TwistDegreesPerHold);
        bool left = _twistCarryDeg >= TwistDegreesPerHold;
        bool right = _twistCarryDeg <= -TwistDegreesPerHold;
        if (left || right) _twistCarryDeg = 0f;

        if (_rotateLeft is { } turnLeft) input.SetKey(turnLeft, left);
        if (_rotateRight is { } turnRight) input.SetKey(turnRight, right);
    }

    /// <summary>
    /// Reads the keys the four pan actions are bound to now, at a pan's start, so a player's own bindings are what gets pressed; an action
    /// bound only to mouse or chords keeps a null key and pans nothing (a mouse-bound pan has no key to fake).
    /// </summary>
    void ResolvePanKeys()
    {
        if (_host.Session is not { } session) return;
        _panForward = PanKey(session.Bindings, InputAction.MoveForward);
        _panBack = PanKey(session.Bindings, InputAction.MoveBack);
        _panLeft = PanKey(session.Bindings, InputAction.MoveLeft);
        _panRight = PanKey(session.Bindings, InputAction.MoveRight);
    }

    /// <summary>
    /// Reads the keys the two rotate actions are bound to now, at a multi-finger gesture's start, so a twist presses the player's own
    /// bindings and the angle starts fresh; an action bound only to mouse or chords keeps a null key and rotates nothing.
    /// </summary>
    void ResolveTwistKeys()
    {
        if (_host.Session is not { } session) return;
        _rotateLeft = PanKey(session.Bindings, InputAction.RotateLeft);
        _rotateRight = PanKey(session.Bindings, InputAction.RotateRight);
        _twistCarryDeg = 0f;
    }

    /// <summary>
    /// The plain key a pan or rotate action is bound to, or null.
    /// </summary>
    static Key? PanKey(InputBindings bindings, InputAction action)
    {
        foreach (Binding b in bindings.Get(action))
            if (!b.IsMouse && !b.IsChord) return b.Key;
        return null;
    }

    /// <summary>
    /// A report's view pixels in surface pixels. Either size unknown means the two agree (the SurfaceView is laid out to the window and
    /// its surface to it); the sizes are read fresh, so a rotation mid-queue scales by the latest pair.
    /// </summary>
    static Vector2 SurfacePixels(TouchPointer report)
    {
        nint viewWidth = Volatile.Read(ref s_viewWidth);
        nint viewHeight = Volatile.Read(ref s_viewHeight);
        nint surfaceWidth = Volatile.Read(ref s_surfaceWidth);
        nint surfaceHeight = Volatile.Read(ref s_surfaceHeight);

        float scaleX = viewWidth > 0 && surfaceWidth > 0 ? (float)surfaceWidth / viewWidth : 1f;
        float scaleY = viewHeight > 0 && surfaceHeight > 0 ? (float)surfaceHeight / viewHeight : 1f;
        return new Vector2(report.X * scaleX, report.Y * scaleY);
    }

    /// <summary>
    /// What a single finger's press has become on the engine thread, until every finger leaves.
    /// </summary>
    enum SingleGesture
    {
        /// <summary>
        /// No finger down: nothing is owed.
        /// </summary>
        Idle,

        /// <summary>
        /// The press went to the game as a left-button press at its down, as the mouse's does: interface or selection-drag mode.
        /// </summary>
        ForwardedPress,

        /// <summary>
        /// A camera-drag press on the world: pointer warped, physical button held, click deferred to a tap's release, pan on travel.
        /// </summary>
        DeferredPress,

        /// <summary>
        /// A camera-drag press that travelled: the camera pans on this finger's movement; the press was let go.
        /// </summary>
        Panning,

        /// <summary>
        /// Two fingers are down: their decided gesture feeds the camera; no single-finger story is on foot.
        /// </summary>
        Multi,

        /// <summary>
        /// A multi-finger gesture lost a finger: the one left over drives nothing until it leaves too.
        /// </summary>
        IgnoreUntilUp,
    }

    /// <summary>
    /// Which pan keys this frame's movement wants down.
    /// </summary>
    readonly record struct PanKeys(bool Forward, bool Back, bool Left, bool Right);

    #endregion
}
