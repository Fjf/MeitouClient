using System.Collections.Concurrent;
using System.Numerics;

namespace Meitou.Game.Host.Input;

/// <summary>
/// What a finger did, queued on the app's UI thread and applied on the engine's (<see cref="TouchInputAdapter"/>).
/// </summary>
enum TouchPhase
{
    /// <summary>
    /// A finger went down: the pointer warps there and the left button presses.
    /// </summary>
    Down,

    /// <summary>
    /// A finger moved: the pointer warps there, a held left button keeps dragging.
    /// </summary>
    Move,

    /// <summary>
    /// The finger left: the left button releases.
    /// </summary>
    Up,

    /// <summary>
    /// A gesture a multi-finger recognizer would report (<see cref="TouchGesture"/>); none is recognized yet.
    /// </summary>
    Gesture,
}

/// <summary>
/// The multi-finger gestures a future recognizer reports through <see cref="TouchInputAdapter.Gesture"/>. None is implemented: a single
/// finger is the whole mapping until they are, and these are what a touch screen answers the mouse's other tools with.
/// </summary>
public enum TouchGesture
{
    /// <summary>
    /// Not a gesture (the payload of a plain pointer report).
    /// </summary>
    None,

    /// <summary>
    /// Two fingers moving together: panning the camera, what the middle button's drag and the arrow keys do.
    /// </summary>
    TwoFingerPan,

    /// <summary>
    /// Two fingers spreading or closing: the zoom the wheel's notches do.
    /// </summary>
    PinchZoom,

    /// <summary>
    /// A finger held still: the right button (Command), the mouse's other click.
    /// </summary>
    LongPress,
}

/// <summary>
/// One queued touch report: its phase, the finger that made it (Android's pointer id), and its position in the window's (the content
/// view's) pixels, which the engine scales to the surface's (<see cref="TouchInputAdapter"/>).
/// </summary>
readonly record struct TouchPointer(TouchPhase Phase, int PointerId, float X, float Y, TouchGesture Gesture = TouchGesture.None);

/// <summary>
/// The Android pointer, fed to the game as a mouse: one finger is a mouse pointer whose touch is the left button — a down warps the
/// pointer and presses, a move warps it (the button stays held for a drag), an up releases — the same synthetic state the control
/// channel's headless feed proved works with no device attached (<see cref="GameLoop.FeedHeadlessMouse"/>): the position and buttons go
/// into the holder the world's ticks poll (<c>ClientSession.Input</c>, <see cref="InputState"/>) and the hover and clicks go through the
/// interface's own entries (<see cref="PlayerInterface.MouseDown"/>, <see cref="PlayerInterface.MouseMove"/> and
/// <see cref="PlayerInterface.MouseUp"/>). Reports arrive on the app's UI thread through the static entries below (Mono.Android types
/// never cross the seam: finger ids and view pixels only); the game loop calls <see cref="Advance"/> once per frame on the engine's
/// thread, and the queue is the only state the two threads share. Multi-finger gestures have their hook
/// (<see cref="Gesture"/> and <see cref="TouchGesture"/>) but no recognizer yet.
/// </summary>
public sealed class TouchInputAdapter
{
    #region The UI thread's inbox

    /// <summary>
    /// Reports queued from the UI thread; <see cref="Advance"/> drains them once per frame.
    /// </summary>
    static readonly ConcurrentQueue<TouchPointer> Inbox = new();

    /// <summary>
    /// The finger that owns the pointer: the first one down, until it leaves. Android's ids; -1 while none is down. UI thread only.
    /// </summary>
    static int s_primaryPointer = -1;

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
    /// A finger went down at the view's pixels: the first finger down owns the pointer, every further one waits for the gestures below
    /// and drives nothing.
    /// </summary>
    public static void PointerDown(int pointerId, float x, float y)
    {
        if (s_primaryPointer == -1) s_primaryPointer = pointerId;
        if (s_primaryPointer != pointerId) return;
        Inbox.Enqueue(new TouchPointer(TouchPhase.Down, pointerId, x, y));
    }

    /// <summary>
    /// A finger moved; only the pointer's owner moves the pointer.
    /// </summary>
    public static void PointerMove(int pointerId, float x, float y)
    {
        if (s_primaryPointer != pointerId) return;
        Inbox.Enqueue(new TouchPointer(TouchPhase.Move, pointerId, x, y));
    }

    /// <summary>
    /// A finger left; only the pointer's owner releases it. A cancel counts as this, so no button stays held.
    /// </summary>
    public static void PointerUp(int pointerId, float x, float y)
    {
        if (s_primaryPointer != pointerId) return;
        s_primaryPointer = -1;
        Inbox.Enqueue(new TouchPointer(TouchPhase.Up, pointerId, x, y));
    }

    /// <summary>
    /// The hook a future gesture recognizer reports a recognized multi-finger gesture through, anchored at the view's pixels of its
    /// centre. Nothing calls it yet, and <see cref="ApplyGesture"/> drops every report it does queue.
    /// </summary>
    public static void Gesture(TouchGesture gesture, float atX, float atY) => Inbox.Enqueue(new TouchPointer(TouchPhase.Gesture, -1, atX, atY, gesture));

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

    #region The engine thread's frame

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
    /// The pointer's last applied position in surface pixels, the reference of a drag's movement. Engine thread only.
    /// </summary>
    Vector2 _last;
    /// <summary>
    /// Whether the touch pointer currently holds the left button down (a drag in progress). Engine thread only.
    /// </summary>
    bool _held;

    /// <summary>
    /// An adapter over one live host; made by <see cref="Advance"/> the first time that host asks for its frame.
    /// </summary>
    TouchInputAdapter(GameHost host) => _host = host;

    /// <summary>
    /// The loop's one call per frame (the Android loop's line: <c>TouchInputAdapter.Advance(host);</c> before its loading or game frame):
    /// applies every report queued since the last frame, on the engine's own thread.
    /// </summary>
    internal static void Advance(GameHost host)
    {
        if (s_engine is not { } adapter || !ReferenceEquals(adapter._host, host)) s_engine = adapter = new TouchInputAdapter(host);
        while (Inbox.TryDequeue(out var report)) adapter.Apply(report);
    }

    /// <summary>
    /// Applies one report as the pointer event the game's handlers already know — the essential subset of the window loop's
    /// <see cref="GameLoop"/> press/move/release (no settings panel, cinema, photo mode or replay bar: Android has no window loop hosting
    /// those, and the merge of the world boot into the Android loop is where they get their equivalents). The warp reaches the polled state
    /// of every phase, as on the window's move.
    /// </summary>
    void Apply(TouchPointer report)
    {
        var at = SurfacePixels(report);
        var input = _host.Session?.Input;
        input?.SetMousePosition(at.X, at.Y);

        switch (report.Phase)
        {
            case TouchPhase.Down:
                Press(at, input);
                break;
            case TouchPhase.Move:
                Drag(at, input);
                break;
            case TouchPhase.Up:
                Release(at, input);
                break;
            case TouchPhase.Gesture:
                ApplyGesture(report.Gesture, at);
                break;
        }

        _last = at;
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
    /// A recognized multi-finger gesture, dropped: none is recognized yet. TODO (touch, after the world boots on Android): the
    /// recognizer these notes name feeds this — TwoFingerPan pans the camera with the two fingers' mean movement (what the middle
    /// button's drag and the arrow keys do); PinchZoom turns the spread's change into wheel notches (<see cref="InputState.AddWheel"/>,
    /// the camera's zoom); LongPress presses and releases the right button (Command) at the anchor, the Command/Orbit press's menu on
    /// a hold. Their payload (the two fingers, the pan's and spread's deltas) extends the report when they arrive.
    /// </summary>
    static void ApplyGesture(TouchGesture gesture, Vector2 at)
    {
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

    #endregion
}
