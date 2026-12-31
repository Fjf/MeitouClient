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
/// What a pair of fingers does together, as <see cref="TouchGestureRecognizer"/> latches it: the answers the engine gets from touch for the
/// mouse's other tools. A pair's press latches to TwoFingerPan or TwoFingerTwist, whichever threshold crosses first, and until it latches
/// both feeds that have crossed their slop run; CameraPitch takes the frame from a pair as soon as a
/// third finger joins; LongPress is the right button a still finger answers with, recognized on the single finger's still release
/// (<see cref="TouchInputAdapter.LongPressMs"/>).
/// </summary>
public enum TouchGesture
{
    /// <summary>
    /// Not a gesture (a single finger, or a pair whose press has latched to nothing yet — every pair feed that has crossed its slop runs).
    /// </summary>
    None,

    /// <summary>
    /// Two fingers moving together: panning the camera, what the pan keys and the pointer at a window edge do. The press's net travel
    /// locked it here: the rotate keys go quiet for its rest.
    /// </summary>
    TwoFingerPan,

    /// <summary>
    /// Two fingers turning about their midpoint: the camera's turn, what the rotate keys (Q and E by default) do. The press's net angle
    /// locked it here: the pan keys go quiet for its rest, any key held before the lock released.
    /// </summary>
    TwoFingerTwist,

    /// <summary>
    /// Three or more fingers down, dragging together: the camera's tilt, what the pitch keys (, and . by default) do. The vertical drag
    /// is all that counts; the pair's feeds pause while it owns the frame.
    /// </summary>
    CameraPitch,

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
/// <see cref="PlayerInterface.MouseUp"/>). Two fingers are the camera, and the only way to move it: neither feed counts until the press
/// crosses that feed's slop (net travel <see cref="PanSlopDp"/> for the pan, net angle <see cref="TwistSlopDeg"/> for the rotation), then
/// they run until the press latches to one of them — net travel locks the pan (and the rotate keys go quiet), net angle locks the rotation
/// (and the pan keys go quiet) — panning with the pan
/// keys' own step (the state <see cref="Cameras.StrategyCamera"/> reads for its keys and edges, fed here by injecting the keys the pan
/// actions are bound to, so the engine's pan speed and every consumer of those keys stay untouched) and zooming through
/// <see cref="InputState.AddWheel"/>, the wheel the camera's zoom consumes, gated by no latch; the pair's turning line angle turns the
/// camera on the rotate actions' own keys, injected as the pan injects its own and paced by the fingers' accumulated angle. Three fingers
/// tilt it: their centre's
/// vertical drag presses the pitch actions' own keys the same way, and it owns the frame — the pair feeds nothing while the third is down.
/// One finger is the game's own mouse tools, and nothing else: a press the interface takes goes to it at once, so a widget keeps its live
/// drag, and a press on the world waits for the finger to say what it means — travel past <see cref="TapSlopDp"/> is the game's box select,
/// drawn live from where the finger went down, less than that is a tap, which is a click (a tap on open ground with the squad picked is a
/// Move order, <see cref="WorldTapMoves"/>), and a tap held still for <see cref="LongPressMs"/> is the right button. Past the slop the
/// gesture is a drag for good: a finger that comes back to where it started lets go of a collapsed box, never a click. Reports arrive on the
/// app's UI thread through the static entries below (Mono.Android types never cross the seam: finger ids, view pixels and the screen's
/// density only); the game loop calls <see cref="Advance"/> once per frame on the engine's thread, and the queue is the only state the two
/// threads share.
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
    /// The screen's density in dpi, as the view's resources said it; 0 until they say one, which leaves a dp a pixel
    /// (<see cref="PxPerDp"/>).
    /// </summary>
    static int s_densityDpi;
    /// <summary>
    /// Whether this screen's tolerances have been logged yet (<see cref="LogTolerances"/>).
    /// </summary>
    static bool s_tolerancesLogged;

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

    /// <summary>
    /// The screen's density, the view's own <c>DisplayMetrics.DensityDpi</c>: what turns the tolerances' dp into the pixels the fingers
    /// travel in. The view's, not the surface's, because the reports' pixels are the view's; <see cref="PxPerDp"/> makes the rest.
    /// </summary>
    public static void SetDensityDpi(int densityDpi) => Volatile.Write(ref s_densityDpi, densityDpi);

    #endregion

    #region The engine thread's frame

    /// <summary>
    /// How far a pressing finger may travel and still be a tap, in density-independent pixels: <c>16 dp</c>, double the platforms' own tap
    /// slop (Android's is 8 dp) and some 45 px on the S25's ~450 dpi screen — a deliberate drag clears it inside a flick, a held finger's
    /// wobble never does. The game's own click-vs-box threshold is the far smaller <see cref="PlayerInterface.DragThreshold"/>, which a world
    /// press never sees until the drag is decided (<see cref="BeginMarquee"/>); <see cref="TapSlopPx"/> is this in surface pixels.
    /// </summary>
    const float TapSlopDp = 16f;

    /// <summary>
    /// How far a finger may travel and still be a still hold — the right button's stillness — in density-independent pixels: the
    /// tighter <c>12 dp</c> (~34 px on the S25), so a hold drifting with the skin is a drag and never a surprise right click. Read against the
    /// stroke's furthest travel, so a wobble that came back does not make the hold still again; <see cref="LongPressSlopPx"/> is this in
    /// surface pixels.
    /// </summary>
    const float LongPressSlopDp = 12f;

    /// <summary>
    /// Milliseconds a single-finger press must be held still to mean the right button (Command): the desktop's hold that opens the context
    /// menu is 0.2 s (<see cref="Ui.ContextMenuWindow.ContextHoldSeconds"/>); half a second leaves room to decide a hold over a tap. The
    /// press releases as the long press: a quick right-click fires the target's quick order (trade, move, attack), exactly the desktop's
    /// quick right button.
    /// </summary>
    const long LongPressMs = 500;

    /// <summary>
    /// Pixels a finger's spread per wheel notch: a 1:1 spread of 200 px is one notch, one that takes the camera's zoom step
    /// (<see cref="Cameras.StrategyCamera.ZoomBy"/> at <c>KenshiCamera.WheelNotchInput</c> 1.2) a fifth of the way to its 600-unit reference
    /// boom — a comfortable two-thumb stroke across a phone screen is a dozen notches, 150 to well past 1000. Tunable.
    /// </summary>
    const float PinchPixelsPerNotch = 200f;

    /// <summary>
    /// Surface pixels of a dragged finger's vertical travel per line fed to the window under it (<see cref="PageDrag"/>): the stats sheet's
    /// own touch line, kept for every window the finger pages — one deliberate thumb's stroke across a phone screen is a screenful. Tunable.
    /// </summary>
    const float DragScrollLinePx = 40f;

    /// <summary>
    /// The net centroid travel a two-finger press must cover before its <b>pan</b> feed counts at all — the stroke's slop: <c>5 dp</c>
    /// (~14 px on the S25). Nothing pans and nothing rotates until a feed's slop is crossed (the user's 2026-12-31 report: the tiniest
    /// finger drift moved the camera, and an intended rotation came with a slight pan too); motion then proceeds from the crossing, the
    /// gated frames' deltas consumed and dropped so the opening carries no accumulated snap-jump, and the gate stays open for the press's
    /// rest, like a latch. The measure is the pair's <i>net</i> centroid travel, not per-axis: a resting or wobbling pair drifts back and
    /// nets nothing, a deliberate flick nets its whole stroke in a frame or two — which kills the accidental pan best without costing a
    /// fast flick more than the frames under the slop. <see cref="PanLatchDp"/> is the far larger lock that mutes the <i>other</i> feed.
    /// Tunable.
    /// </summary>
    const float PanSlopDp = 5f;

    /// <summary>
    /// The net angle a two-finger press must turn before its <b>twist</b> feed counts at all — the rotation's slop: <c>3°</c>, above the
    /// few degrees a translating pair's line wanders and well under the <see cref="TwistLatchDeg"/> lock, so a deliberate turn loses only
    /// its first degrees to nothing. Sticky and snap-free like <see cref="PanSlopDp"/>. Tunable.
    /// </summary>
    const float TwistSlopDeg = 3f;

    /// <summary>
    /// The density-independent pixels of net centroid travel that lock a two-finger press to a pan for its rest — the rotate feed goes
    /// quiet from the lock on: <c>24 dp</c> (~63 px on the S25) is a deliberate stroke, well past a turning pair's centimetre of drift, and
    /// crossed early enough in a drag for the lock to own the rest of it. <see cref="LogTolerances"/> logs the pixels this screen's density
    /// comes to and hands them to the recognizer. Tunable.
    /// </summary>
    const float PanLatchDp = 24f;

    /// <summary>
    /// The degrees of net angle the first two fingers' line must turn about its centre to lock a press to a rotation for its rest — the pan
    /// feed goes quiet from the lock on, releasing any pan key its frames held: <c>12°</c> is a deliberate turn, above the few degrees a
    /// sliding or squeezing pair wanders through, and near the <c>10°</c> twist-start threshold the latch replaces. Tunable.
    /// </summary>
    const float TwistLatchDeg = 12f;

    /// <summary>
    /// Degrees of finger twist that spend one frame's hold of a rotate key: the key's own step (at <c>KenshiCamera.YawKeyInput</c> 9 and
    /// <c>KenshiCamera.DefaultRotateSpeed</c> 6, 54°/s) covers ~0.9° in a 60 fps frame, and spending the hold at <c>0.48°</c> — a third of
    /// that — turns the camera nearly twice as fast as the fingers turn: the phone's pacing choice after a look round found <c>0.72°</c>
    /// (a quarter over 1:1) still a lagging turn. The phone's fresh config raises the key's own step itself
    /// (<see cref="MobileProfile.MobileCameraRotateSpeed"/>), so every degree of twist spends the same holds and the camera turns 3x on top
    /// (the user's "make rotation 2x faster" of 2026-12-30, felt good and asked again the same day for another 50 %, now 3x the game's rate);
    /// cutting this pace further on top of that raise would only overshoot slow turns, since one hold a frame is the most any feeding gives.
    /// Tunable.
    /// </summary>
    const float TwistDegreesPerHold = 0.48f;

    /// <summary>
    /// Pixels of a three-finger vertical drag that spend one frame's hold of a tilt key: a held tilt key tilts 12°/s (<c>mouse speed
    /// tilt</c> 6 × the key's 2, <see cref="Cameras.StrategyCamera.TurnAndTilt"/>) so its frame covers ~0.2°, and 3 px a hold puts ~13° of
    /// tilt in a comfortable 200 px drag and the whole pitch range in about a screen's height — one deliberate swipe from the game's
    /// 30° start to straight down. Tunable.
    /// </summary>
    const float PitchPixelsPerHold = 3f;

    /// <summary>
    /// Pixels a frame's drag must move an axis for that axis's pan key to press: a still or drifting finger releases the keys (the camera
    /// stops), moving presses them again. Smaller than the recognizer's slops, latch thresholds and pinch gate on purpose — those ask what
    /// the press has become, once; this only asks how hard the fingers are moving now.
    /// </summary>
    const float PanAxisDeadzonePx = 1f;

    /// <summary>
    /// <see cref="TapSlopDp"/> in the surface's pixels, the space the recognizer reports travel in.
    /// </summary>
    static float TapSlopPx => TapSlopDp * PxPerDp();

    /// <summary>
    /// <see cref="LongPressSlopDp"/> in the surface's pixels.
    /// </summary>
    static float LongPressSlopPx => LongPressSlopDp * PxPerDp();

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
    /// Whether the running multi-finger stroke belongs to the open world map: latched at <see cref="MultiBegin"/> from the map's answer at
    /// the pair's centre, and read by <see cref="EndFrame"/> to send the stroke's pan and pinch to the map and its twist and tilt to nothing.
    /// Engine thread only.
    /// </summary>
    bool _multiOnMap;

    /// <summary>
    /// When the primary finger came down, <see cref="Environment.TickCount64"/>; with the press's stillness it decides a long press at the
    /// release (see <see cref="LongPressMs"/>). Engine thread only.
    /// </summary>
    long _downMs;

    /// <summary>
    /// Where the primary finger came down, surface pixels: the corner a box select draws from, whatever the finger did since
    /// (<see cref="BeginMarquee"/>). Engine thread only.
    /// </summary>
    Vector2 _pressAt;

    /// <summary>
    /// The most the waiting world press's finger has travelled since it came down, surface pixels: the stroke's intent, which a finger
    /// returning to its start cannot undo. Engine thread only.
    /// </summary>
    float _maxDragPx;

    /// <summary>
    /// Whether the primary finger's press went to the world rather than the interface (the interface's own presses — sliders, scrollbars,
    /// window drags — never become right clicks, and never wait to be read). Engine thread only.
    /// </summary>
    bool _pressWasWorld;

    /// <summary>
    /// Whether the primary finger's press may page a window with its drag: the settings panel answered its press a content press
    /// (<see cref="SettingsMenu.PressScrolls"/>), or the interface took the press and holds no widget that drags
    /// (<see cref="PlayerInterface.UiCapturesPointer"/> as the press went down). Read only in the dragged-move cases; reset at every press.
    /// Engine thread only.
    /// </summary>
    bool _pressPages;

    /// <summary>
    /// Lines of a window's wheel fed since the primary press, signed against <see cref="_pressAt"/>'s height (<see cref="PageDrag"/>); reset
    /// at every press. Engine thread only.
    /// </summary>
    int _scrollLines;

    /// <summary>
    /// The keys the four pan actions are bound to, resolved at a two-finger gesture's start (<see cref="ResolvePanKeys"/>); null when that
    /// gesture has none.
    /// </summary>
    Key? _panForward, _panBack, _panLeft, _panRight;

    /// <summary>
    /// The keys the two rotate actions are bound to, resolved at a multi-finger gesture's start (<see cref="ResolveTwistKeys"/>); null when
    /// that gesture has none.
    /// </summary>
    Key? _rotateLeft, _rotateRight;

    /// <summary>
    /// The keys the two pitch actions are bound to, resolved at a multi-finger gesture's start (<see cref="ResolvePitchKeys"/>); null when
    /// that gesture has none.
    /// </summary>
    Key? _pitchUp, _pitchDown;

    /// <summary>
    /// Twist degrees banked since the rotate key last pressed, the fractional accumulator <see cref="SteerTwistKeys"/> spends one hold at a
    /// time (pinch's notches' shape for the angle). Engine thread only.
    /// </summary>
    float _twistCarryDeg;

    /// <summary>
    /// Drag pixels banked since a tilt key last pressed, the same accumulator shape as <see cref="_twistCarryDeg"/> for
    /// <see cref="SteerPitchKeys"/>. Engine thread only.
    /// </summary>
    float _pitchCarryPx;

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
        LogTolerances();
        while (Inbox.TryDequeue(out var report)) adapter.Apply(report);
        adapter.EndFrame();
    }

    /// <summary>
    /// Logs the tolerances once, in dp and in the pixels this screen's density came to: the numbers a tap that misfired gets read
    /// against. Waits for the host to have reported a density and both sizes, so the pixels are the screen's own, and hands the pair's
    /// slops and latch thresholds to its recognizer at the same moment.
    /// </summary>
    static void LogTolerances()
    {
        if (s_tolerancesLogged || Volatile.Read(ref s_densityDpi) <= 0 || Volatile.Read(ref s_viewWidth) <= 0) return;

        s_tolerancesLogged = true;
        float pxPerDp = PxPerDp();
        s_engine?._recognizer.SetThresholds(PanSlopDp * pxPerDp, TwistSlopDeg, PanLatchDp * pxPerDp, TwistLatchDeg);
        Console.WriteLine($"android   touch: tap slop {TapSlopDp:0.#} dp = {TapSlopDp * pxPerDp:0} px, still-hold slop {LongPressSlopDp:0.#} dp =" +
            $" {LongPressSlopDp * pxPerDp:0} px, pan slop {PanSlopDp:0.#} dp = {PanSlopDp * pxPerDp:0} px, twist slop {TwistSlopDeg:0.#}°," +
            $" pan latch {PanLatchDp:0.#} dp = {PanLatchDp * pxPerDp:0} px, twist latch {TwistLatchDeg:0.#}°, {pxPerDp:0.00} surface px per dp");
    }

    /// <summary>
    /// Applies one report as the pointer event the game's handlers already know — the essential subset of the window loop's
    /// <see cref="GameLoop"/> press/move/release (no settings panel, cinema, photo mode or replay bar: Android has no window loop hosting
    /// those, and the merge of the world boot into the Android loop is where they get their equivalents). The warp reaches the polled state
    /// of the primary finger's every phase, as on the window's move; a two-finger pair latches in the recognizer and moves the camera from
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
    /// The settings window made by <see cref="AndroidGameLoop"/>, and only while the world shows it: with a cover up the desktop's pointer
    /// never reaches its panel either (the loading screen's click comes first there).
    /// </summary>
    SettingsMenu? Settings => !_host.Transitions.Covered && _host.AgentChannel.SettingsPanel is { Visible: true } menu ? menu : null;

    /// <summary>
    /// A single finger went down. While the settings window is up it takes the whole press, as the desktop loops hand their pointer to the
    /// panel before anything else: the panel's own mouse machine keeps slider, scrollbar and window drags live, and a press it takes never
    /// becomes a world tap or a right-click (its backdrop blocks the world there too). Otherwise: a press the interface takes goes to the game
    /// as its own left press at once, so the widget keeps the live drag its sliders and scrollbars are made of. A press on the world only warps
    /// the pointer and holds the physical button, and tells the game nothing: the game's box select starts 5 px from the press
    /// (<see cref="PlayerInterface.DragThreshold"/>) and a held finger wobbles further than that every time, so the press waits to be read
    /// as a tap or a drag (<see cref="MoveFinger"/> and <see cref="EndPointer"/>).
    /// </summary>
    void BeginFinger(Vector2 at, InputState? input)
    {
        _downMs = Environment.TickCount64;
        _pressAt = at;
        _maxDragPx = 0f;
        _scrollLines = 0;
        if (Settings is { } menu)
        {
            menu.MouseDown(at, MouseButton.Left);
            _pressPages = menu.PressScrolls;
            _gesture = SingleGesture.SettingsPress;
            return;
        }

        // The open world map's viewport takes the press exactly as the desktop's mouse press does — which is why the phone must ask before
        // the world: the map's canvas is no hit-test control, so PressLandsOnWorld would call the map the ground and a tap there would walk
        // the squad (the map-consume leak). Forwarded at once, the map pans live from the press (MapPointerDown's rule, no threshold) and
        // the release is the desktop's left click on the map; the still hold is the map's right button, its move order (see EndPointer).
        if (_host.Player is { } player && player.MapTakesPress(at))
        {
            Press(at, input);
            _pressWasWorld = false;
            _pressPages = false;   // the map answers its own drag: it pans it, and does not page like a window
            _gesture = SingleGesture.MapPress;
            return;
        }

        // The world-bound test is the hit test itself, not MouseDown's return: the faithful HUD layer consumes every press's return value,
        // world presses included (its screens still forward the press to the world — the attack-move tile's order proves that).
        _pressWasWorld = PressLandsOnWorld(at);
        if (_pressWasWorld)
        {
            _pressPages = false;
            input?.SetPointer(MouseButton.Left, true);
            _gesture = SingleGesture.WorldHold;
            return;
        }

        Press(at, input);
        // The interface holds the press: its drag pages a window only while no widget of its own holds that press (a slider, a scroll-bar
        // thumb, a lifted item — PlayerInterface.UiDragWheel checks the same answer every move, this only latches the gesture).
        _pressPages = _host.Player is { UiCapturesPointer: false };
        _gesture = SingleGesture.ForwardedPress;
    }

    /// <summary>
    /// Whether a single-finger press is one the interface will not take: the world, with no loading cover, modal screen or title up, and a
    /// point the interface's own hit tests leave it (<see cref="PlayerInterface.OverHud"/> and <see cref="PlayerInterface.OverPopupOverlay"/>).
    /// This is the gate: a press it calls interface is forwarded as it always was, so the interface — including its drags on sliders and
    /// scrollbars — works; a press it wrongly calls interface still works (it becomes the usual press), and a press it wrongly calls world
    /// still works (its drag reaches the game past the slop, its tap synthesizes the click cycle whole) — only a long drag on such a widget
    /// box-selects instead of sliding.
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
    /// The primary finger moved. A forwarded press and a box select drag as they always did (the interface's hover, the held button's
    /// story); so does a press the settings window took, which the panel's own move handles (a dragged slider, scrollbar or window). A
    /// forwarded press's content press and a settings content press page the window under the finger first (<see cref="PageDrag"/>): the
    /// window's own wheel, the desktop's handler, and once a line is fed the stroke is a window scroll for good (<see
    /// cref="SingleGesture.WindowScroll"/>, no camera delta from then on). A waiting
    /// world press hovers, and its stroke's furthest travel is what decides it: once that clears <see cref="TapSlopPx"/> the press becomes
    /// the game's box select, and stays one however far the finger comes back. The finger left over from a finished
    /// multi-finger gesture moves nothing.
    /// </summary>
    void MoveFinger(Vector2 at, InputState? input)
    {
        switch (_gesture)
        {
            case SingleGesture.SettingsPress:
                if (Settings is { } panel)
                {
                    panel.MouseMove(at);
                    if (_pressPages) PageDrag(at, (p, line) => panel.DragScroll(line));
                }
                break;

            case SingleGesture.ForwardedPress:
                // Feed the window's wheel before the drag: the move that pages it must not also add the camera's delta the drag still owes.
                if (_pressPages && PageDrag(at, WindowPageLine)) _gesture = SingleGesture.WindowScroll;
                Drag(at, input);
                break;

            case SingleGesture.WindowScroll:
                PageDrag(at, WindowPageLine);
                Drag(at, input);
                break;

            case SingleGesture.MarqueeDrag:
                Drag(at, input);
                break;

            case SingleGesture.MapPress:
                // The map pans under the finger (the MouseMove chain's MapPointerMove takes it); the stroke's furthest travel still decides
                // tap against still-hold at the release, and never turns into a marquee: past any travel the stroke stays the map's drag.
                Drag(at, input);
                _maxDragPx = MathF.Max(_maxDragPx, _recognizer.PrimaryDragDistance);
                break;

            case SingleGesture.WorldHold:
                Drag(at, input);
                _maxDragPx = MathF.Max(_maxDragPx, _recognizer.PrimaryDragDistance);
                if (_maxDragPx >= TapSlopPx) BeginMarquee(at, input);
                break;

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
        if (_held && _gesture != SingleGesture.WindowScroll && !player.UiCapturesPointer && !player.ModalOpen)
            _host.Input.AddMouseDelta(at.X - _last.X, at.Y - _last.Y);
    }

    /// <summary>
    /// A line of the finger's drag to the window under it: the same wheel answer a desktop wheel step at this point gets
    /// (<see cref="PlayerInterface.UiDragWheel"/>), the window's own handler. True when a window took it.
    /// </summary>
    bool WindowPageLine(Vector2 at, float line) => _host.Player is { } player && player.UiDragWheel(at, line);

    /// <summary>
    /// The finger's dragged press over a window: feed <paramref name="feed"/> one line for each <see cref="DragScrollLinePx"/> of travel
    /// since the press, down showing earlier lines as the wheel up does (the stats sheet's touch scroll's rule, generalized); true once a
    /// line was fed. A point that takes none (nothing scrollable is under the finger, or it fits) fed none and its press keeps its old
    /// meaning on this and every later move.
    /// </summary>
    bool PageDrag(Vector2 at, Func<Vector2, float, bool> feed)
    {
        int want = (int)((at.Y - _pressAt.Y) / DragScrollLinePx);
        while (_scrollLines != want)
        {
            int line = _scrollLines < want ? 1 : -1;
            if (!feed(at, line)) return _scrollLines != 0;

            _scrollLines += line;
        }

        return _scrollLines != 0;
    }

    /// <summary>
    /// The waiting press's finger travelled past the tap slop: its intent is a drag, so the game takes the press now, at the point the
    /// finger went down (<see cref="_pressAt"/>), and its box spans the whole stroke rather than the part past the slop; the pointer goes
    /// back to the finger so the box follows it. The physical button was already held, so nothing else changes hands.
    /// </summary>
    void BeginMarquee(Vector2 at, InputState? input)
    {
        input?.SetMousePosition(_pressAt.X, _pressAt.Y);
        Press(_pressAt, input);
        input?.SetMousePosition(at.X, at.Y);
        Drag(at, input);
        _gesture = SingleGesture.MarqueeDrag;
    }

    /// <summary>
    /// The primary finger left. A waiting world press is a tap by the time it gets here (one that travelled further left it at
    /// <see cref="BeginMarquee"/>): its click cycle runs whole now, press and release in this frame (vanilla's click path has no hold-time
    /// limit either — a still long press released is a click, so the tap needs no timing of its own), except held still for
    /// <see cref="LongPressMs"/>, which opens the target's context menu when it has one and is its right button when it has none
    /// (<see cref="ContextMenuOpened"/>), or over open ground with the squad selected, which is a Move order
    /// (<see cref="WorldTapMoves"/>). A box select's release and a forwarded press's end the game's press as they always did; the
    /// multi-finger gesture's leftovers just end the state (their feeds stop at <see cref="EndFrame"/>).
    /// </summary>
    void EndPointer(int pointerId, Vector2 at, InputState? input)
    {
        bool stillHold = _gesture is SingleGesture.WorldHold or SingleGesture.MapPress && _maxDragPx < LongPressSlopPx
            && Environment.TickCount64 - _downMs >= LongPressMs;
        int remaining = _recognizer.PointerUp(pointerId);
        if (remaining > 0)
        {
            if (_gesture == SingleGesture.Multi) _gesture = SingleGesture.IgnoreUntilUp;
            return;
        }

        switch (_gesture)
        {
            case SingleGesture.SettingsPress:
                Settings?.MouseUp(at, MouseButton.Left);
                break;

            case SingleGesture.WorldHold:
                input?.SetPointer(MouseButton.Left, false);
                if (stillHold)
                {
                    // Held still past the hold is the desktop's held right button: on a target with a context menu that menu opens at once
                    // and stands for a tap; a target without one keeps the hold's meaning, the quick right-click (its order, a move).
                    if (!ContextMenuOpened(at)) RightTap(at, input);
                }
                else if (WorldTapMoves(at)) { }
                else
                {
                    Press(at, input);
                    Release(at, input);
                }
                break;

            case SingleGesture.MapPress:
                // The left press the map already holds ends as the desktop's left release (MapPickUp: nothing unless the map's own pick is
                // armed). Held still past the hold it is additionally the phone's quick right button: the map's right press arms and its
                // release orders the selection to move (MapRightDown/MapRightUp) — the original's map move order, no ground tap underneath.
                // No context-menu path here: a target projected under a map pixel is not under the finger.
                Release(at, input);
                if (stillHold) RightTap(at, input);
                break;

            case SingleGesture.MarqueeDrag:
                // The finger's own release, wherever it left: a stroke that came back to its start lets go of a collapsed box, which is the
                // drag it intended and never the click it is no longer allowed to be.
                Release(at, input);
                break;

            case SingleGesture.ForwardedPress:
            case SingleGesture.WindowScroll:
                Release(at, input);
                break;
        }

        _gesture = SingleGesture.Idle;
    }

    /// <summary>
    /// A quick right-click at the point: press and release in one frame, the desktop's quick right button — its press fires the target's
    /// quick order (trade with a trader, move on the ground) or its inventory verb (buy one of a stock cell), and the polled button is
    /// still held while the game's release handler runs, as in <see cref="GameLoop"/>'s release ordering. On the world it is the phone's own
    /// right button: the waiting press never reached the game, so no left click comes with it and the selection the hold started on stays.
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
    /// The held-still press opened the target's context menu at the point at once, the way the desktop's held right button opens it past
    /// <see cref="Ui.ContextMenuWindow.ContextHoldSeconds"/> (<see cref="HostInput.UpdateSharedPress"/>): the menu stands open, and its rows act
    /// on a tap's release over them, a tap outside closing it (<see cref="Ui.ContextMenuWindow.ContextMenuRelease"/>). True when a menu opened;
    /// false when the point has none and the hold keeps its meaning as a right-click.
    /// </summary>
    bool ContextMenuOpened(Vector2 at) =>
        _host.Player is { } player && !_host.Transitions.Covered && player.TryOpenSharedContextMenu(at, ctrl: false, alt: false);

    /// <summary>
    /// A world tap with the squad selected over open ground: a plain Move order to the point under the finger, the phone's tap = walk (what a
    /// desktop right click on the ground orders). The tap keeps its click cycle when anything but open ground is under it (a character, a building,
    /// an item) or when nobody is selected, so inspection and selection behave as without it. While a context menu stands open the tap is the
    /// menu's (a row acts, elsewhere the tap closes it, <see cref="Ui.ContextMenuWindow.ContextMenuRelease"/>), as on the desktop where the press
    /// reaches no order while a menu is open (<see cref="PlayerInterface.MouseDownCore"/>). While the build screen holds a building the tap is the
    /// build's too — its place-ghost click (<see cref="Building.BuildMode.BuildClick"/>) — as on the desktop where neither button reaches a walk
    /// order with a building held; a build screen with the hand free keeps the walk, the desktop's right press falling through to the order then
    /// too. Returns whether it ordered.
    /// </summary>
    bool WorldTapMoves(Vector2 at)
    {
        if (!_pressWasWorld || _host.Player is not { } player || player.SelectedIds().Count == 0) return false;

        if (player.ContextMenuWindow.ContextMenuOpen) return false;

        if (player.Build.HoldsBuilding) return false;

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
    /// is fed. A waiting press just lets go of its physical button (nothing was latched, so the gesture clicks nothing). A press the game
    /// already took gets its release, which is the vanilla release at the finger's point: under the game's 5 px threshold that release is a
    /// click there, past it the box select lands on what the partial box holds — the price of a press the game already took, and the reason
    /// a press that may become a tap keeps off the game's press until it knows what it is. A press the settings window took gets its release
    /// the same way: the panel's own click at the finger's point.
    /// </summary>
    void MultiBegin(InputState? input)
    {
        switch (_gesture)
        {
            case SingleGesture.SettingsPress:
                Settings?.MouseUp(_recognizer.PrimaryPosition, MouseButton.Left);
                break;
            case SingleGesture.ForwardedPress:
            case SingleGesture.WindowScroll:
            case SingleGesture.MarqueeDrag:
            case SingleGesture.MapPress:
                Release(_recognizer.PrimaryPosition, input);
                break;
            case SingleGesture.WorldHold:
                input?.SetPointer(MouseButton.Left, false);
                break;
        }

        _gesture = SingleGesture.Multi;
        // Which strokes the map owns latches with the gesture, per press: the desktop's mouse hand commits the whole drag to the window it
        // pressed in, and a per-frame answer would let a stroke leak from the map to the camera at the viewport's edge mid-drag. The map's
        // pan and zoom feeds are the centroid's, so the centroid answers the question: over the open map, this stroke's travel pans the map
        // and its spread zooms it (the original's left-drag pan and wheel zoom, docs/game/ui-screens.md "Map"); over nothing else does the
        // stroke move the camera at all.
        _multiOnMap = _host.Player is { } ui && ui.MapTakesPress(_recognizer.MeanPosition);
        ResolvePanKeys();
        ResolveTwistKeys();
        ResolvePitchKeys();
    }

    /// <summary>
    /// Once the frame's reports are applied: what the fingers moved over the frame goes to the camera, which the fingers alone move. A pair's
    /// feeds count from the first move whose press has crossed that feed's slop (nothing pans or turns before) and its latch mutes one for
    /// the press's rest (docs/android-port.md): the
    /// mean travel presses the pan actions' own keys with the drag's direction — the state
    /// <see cref="Cameras.StrategyCamera.Frame"/> pans on, at its pan speed (camera speed · boom / 600), leash, bounds and follow-clears
    /// included, exactly as the desktop's arrow keys get it; the direction quantizes per axis to what the keys offer, and the world follows
    /// the finger. The pair's spread change goes through <see cref="InputState.AddWheel"/> at
    /// <see cref="PinchPixelsPerNotch"/> pixels a notch, the state the camera's zoom reads
    /// (<see cref="Cameras.StrategyCamera.Frame"/>'s wheel term) — over an interface list too, whose single finger drag pages it
    /// (<see cref="SingleGesture.WindowScroll"/>) while its pinch still spends its notches on the camera (docs/android-port.md) — once it has
    /// netted the recognizer's pinch gate, a feed no latch mutes. The pair's twist angle goes to <see cref="SteerTwistKeys"/> every frame of
    /// a two-finger hold until a locked pan mutes it. A locked
    /// rotation drops the pan movement instead, so the keys held before the lock release and press no more this press; three fingers spend
    /// their centre's vertical drag on the pitch actions' own keys
    /// instead, and the pair's own feeds stop. No gesture, or a cover or no session, releases the keys and the feeds stop.
    /// </summary>
    void EndFrame()
    {
        InputState? input = _host.Session?.Input;
        var pan = default(PanKeys);
        float pinch = 0f;
        float twist = 0f;
        float pitch = 0f;

        if (input is not null && !_host.Transitions.Covered && _gesture == SingleGesture.Multi)
        {
            if (_recognizer.MultiGesture == TouchGesture.CameraPitch)
            {
                // Three fingers own the frame: only the tilt feed runs, and it keeps owning it until every finger leaves — the pair a
                // triple leaves behind drives nothing, as the finger a finished pair leaves behind drives nothing. The map has no tilt:
                // over it the drag is consumed and fed nowhere.
                var drag = _recognizer.TakePitchDelta();
                if (!_multiOnMap) pitch = drag;
            }
            else if (_multiOnMap)
            {
                // The map owns this stroke (it latched at MultiBegin): the centroid's travel pans the map and the pair's spread spends its
                // pinch notches on the map's zoom at the centre — the original's left-drag pan and wheel zoom (docs/game/ui-screens.md
                // "Map") — and the twist and camera keys stay released: the camera under the map stands still.
                var drift = _recognizer.TakeMeanDelta();
                _recognizer.TakeTwistDelta();
                float spread = _recognizer.TakeSpreadDelta();
                _host.Player?.MapTouchPan(drift);
                if (_recognizer.PinchFeedOpen) _host.Player?.MapPinch(_recognizer.MeanPosition, spread / PinchPixelsPerNotch);
            }
            else
            {
                // Both feeds run once open until the press latches; the recognizer's slop gates hold a feed at zero until the press's net
                // travel/angle crosses them — the frame's deltas are taken regardless, so nothing accumulates behind a closed gate and the
                // opening carries no jump. The mute is this frame's movement, so SteerPanKeys releases whatever the frames before the lock
                // held, and the pinch wheel answers to no latch — it feeds during either lock and before either.
                var mean = _recognizer.TakeMeanDelta();
                float turnDeg = _recognizer.TakeTwistDelta();
                float spread = _recognizer.TakeSpreadDelta();
                pan = _recognizer.PanFeedOpen ? Direction(mean) : default;
                twist = _recognizer.TwistFeedOpen ? turnDeg : 0f;
                if (_recognizer.MultiGesture == TouchGesture.TwoFingerPan) twist = 0f;
                else if (_recognizer.MultiGesture == TouchGesture.TwoFingerTwist) pan = default;
                if (_recognizer.PinchFeedOpen) pinch = spread;
            }
        }

        if (pinch != 0f)
        {
            // The desktop's wheel order with the settings window up: the panel's scroll takes the notch first and the camera's zoom gets
            // what it leaves (the window's Scroll answers true whatever it scrolled).
            float steps = pinch / PinchPixelsPerNotch;
            bool scrolled = Settings is { } menu && menu.Scroll(steps);
            if (!scrolled) input!.AddWheel(steps);
        }
        SteerPanKeys(input, pan);
        SteerTwistKeys(input, twist);
        SteerPitchKeys(input, pitch);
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
    /// muted twist leaves at most one frame's press. The direction is the camera's own, not the fingers': the pair's line angle grows
    /// clockwise on the screen, and that twist now turns the camera right (its own rotate-right key), so the world swings the other way under
    /// the fingers — the way a map app's two-finger turn reads. A twist that is nothing, or no session, releases both keys.
    /// </summary>
    void SteerTwistKeys(InputState? input, float twistDeg)
    {
        if (input is null) return;

        _twistCarryDeg = Math.Clamp(_twistCarryDeg + twistDeg, -TwistDegreesPerHold, TwistDegreesPerHold);
        bool right = _twistCarryDeg >= TwistDegreesPerHold;
        bool left = _twistCarryDeg <= -TwistDegreesPerHold;
        if (left || right) _twistCarryDeg = 0f;

        if (_rotateLeft is { } turnLeft) input.SetKey(turnLeft, left);
        if (_rotateRight is { } turnRight) input.SetKey(turnRight, right);
    }

    /// <summary>
    /// Spends the frame's three-finger vertical drag on the tilt keys, one <see cref="PitchPixelsPerHold"/> at a time (the twist carry's
    /// shape: bank, spend whole holds, clamp to one hold so a stopped drag leaves at most one frame's press and banks no tilt for after it).
    /// Dragging down the screen presses the pitch-down key: the desktop's mouse tilt drags the same way — with the game's invert Y on, the
    /// default, both <c>,</c> and mouse down make the view steeper, the camera rising (docs/formats/camera.md "Tilt") — so the fingers drag
    /// the pitch as they drag the desktop's mouse, and up flattens it again. A drag that is nothing, or no session, releases both keys.
    /// </summary>
    void SteerPitchKeys(InputState? input, float dragPx)
    {
        if (input is null) return;

        _pitchCarryPx = Math.Clamp(_pitchCarryPx + dragPx, -PitchPixelsPerHold, PitchPixelsPerHold);
        bool steeper = _pitchCarryPx >= PitchPixelsPerHold;
        bool flatter = _pitchCarryPx <= -PitchPixelsPerHold;
        if (steeper || flatter) _pitchCarryPx = 0f;

        if (_pitchUp is { } tiltUp) input.SetKey(tiltUp, flatter);
        if (_pitchDown is { } tiltDown) input.SetKey(tiltDown, steeper);
    }

    /// <summary>
    /// Reads the keys the four pan actions are bound to now, at a two-finger gesture's start, so a player's own bindings are what gets
    /// pressed; an action bound only to mouse or chords keeps a null key and pans nothing (a mouse-bound pan has no key to fake).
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
    /// Reads the keys the two pitch actions are bound to now (by default <c>,</c> and <c>.</c>), at a multi-finger gesture's start, so a
    /// three-finger tilt drag presses the player's own bindings and the carry starts fresh; an action bound only to mouse or chords keeps a
    /// null key and tilts nothing.
    /// </summary>
    void ResolvePitchKeys()
    {
        if (_host.Session is not { } session) return;
        _pitchUp = PanKey(session.Bindings, InputAction.PitchUp);
        _pitchDown = PanKey(session.Bindings, InputAction.PitchDown);
        _pitchCarryPx = 0f;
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
    /// A distance in the view's pixels as the surface's (the <see cref="SurfacePixels"/> scale on one axis): the app reports the
    /// keyboard's height in view pixels and the game's IME overlay draws in surface pixels. A height still unknown means 1:1.
    /// </summary>
    internal static float ViewToSurfaceY(float viewPixels)
    {
        nint viewHeight = Volatile.Read(ref s_viewHeight), surfaceHeight = Volatile.Read(ref s_surfaceHeight);
        return viewHeight > 0 && surfaceHeight > 0 ? viewPixels * (float)surfaceHeight / viewHeight : viewPixels;
    }

    /// <summary>
    /// Surface pixels in one density-independent pixel: the screen's dpi over 160 (the dp's definition, in the view's own pixels) times the
    /// surface-over-view scale <see cref="SurfacePixels"/> uses. No density or no size reported means 1: a harness with no view, or the first
    /// frames of a boot, before the host read its view's resources.
    /// </summary>
    static float PxPerDp()
    {
        int densityDpi = Volatile.Read(ref s_densityDpi);
        nint viewWidth = Volatile.Read(ref s_viewWidth);
        nint surfaceWidth = Volatile.Read(ref s_surfaceWidth);
        if (densityDpi <= 0 || viewWidth <= 0 || surfaceWidth <= 0) return 1f;
        return densityDpi / 160f * ((float)surfaceWidth / viewWidth);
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
        /// The press went to the game as a left-button press at its down, as the mouse's does: a press the interface takes, whose widget
        /// needs the drag as it happens.
        /// </summary>
        ForwardedPress,

        /// <summary>
        /// The settings window took the press (it is up, and no cover hides the interface): the panel's own mouse machine holds it, and the
        /// press never becomes a world tap, a drag or a long-press right-click — the desktop's pointer is handed to the panel first too.
        /// </summary>
        SettingsPress,

        /// <summary>
        /// The press the interface took became a window's drag: a move past the tap slop fed that window's own wheel (<see cref="PageDrag"/>),
        /// so the window under the finger pages as the desktop's wheel pages it, and the stroke feeds the world camera no more. A drag for
        /// good, like a box select's.
        /// </summary>
        WindowScroll,

        /// <summary>
        /// A world press waiting to be read: the pointer warped and its physical button held, the game told nothing until the finger's
        /// travel decides between a tap and a drag.
        /// </summary>
        WorldHold,

        /// <summary>
        /// The press went to the open world map as the desktop's left press does: forwarded at its down, so the map pans live from the
        /// press's point (the interface's <c>MapPointerDown</c>, no threshold) and its release is the desktop's left click on the map; held
        /// still, the release is additionally the map's right button, the selection's move order (<see cref="EndPointer"/>). A drag never
        /// becomes a marquee.
        /// </summary>
        MapPress,

        /// <summary>
        /// The waiting press's finger cleared the tap slop: the game holds the left button from the press's point and draws its box select
        /// there. A drag for good.
        /// </summary>
        MarqueeDrag,

        /// <summary>
        /// Two fingers are down: the pair's open or latched feeds drive the camera; no single-finger story is on foot.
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
