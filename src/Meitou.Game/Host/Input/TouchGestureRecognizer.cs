using System.Numerics;

namespace Meitou.Game.Host.Input;

/// <summary>
/// The multi-touch geometry of a touch screen, pure managed and on the engine's thread: it holds the fingers currently down (the first one
/// tracked is the <see cref="PrimaryId"/> whose events move the game's pointer) and answers what the fingers did — how far the primary
/// dragged, the mean movement of all fingers and their spread's and line angle's change over the frame just ended, and what the pair's
/// press has latched to: <see cref="MultiGesture"/>'s locked pan or locked rotation, or the camera pitch that takes the frame as soon as a
/// third finger joins. It applies nothing: <see cref="TouchInputAdapter"/> feeds it every finger (positions in
/// surface pixels, the same space it warps the pointer in) and steers the camera with its answers, feeding neither the pan nor the twist
/// until the press crosses that feed's slop gate (<see cref="PanFeedOpen"/>, <see cref="TwistFeedOpen"/>) and running both feeds until the
/// press latches and one goes quiet. Positions are kept since the fingers came down, so a latch, a gate and a drag distance survive a frame
/// with no events.
/// </summary>
sealed class TouchGestureRecognizer
{
    /// <summary>
    /// Pixels the pair's spread must net since it began before the pinch feed (the adapter's wheel) feeds at all, engine choice: 15 at the
    /// S25's ~420 dpi is about a millimetre of skin — past a resting finger's jitter, well under a deliberate stroke. The pinch answers to
    /// no latch: the gate opens and closes with the net, so it feeds during either lock and before either
    /// (docs/android-port.md "Two fingers").
    /// </summary>
    const float PinchFeedGatePx = 15f;

    /// <summary>
    /// The net centre travel, surface pixels, that locks a pair's press to a pan for its rest (see <see cref="Latch"/>); the adapter hands
    /// this screen's <c>24 dp</c> over with <see cref="SetThresholds"/>, and the default is that dp at the S25's density.
    /// </summary>
    float _panLatchPx = 63f;

    /// <summary>
    /// The net angle, degrees, the first two fingers' line must turn about their centre to lock a pair's press to a rotation for its rest
    /// (see <see cref="Latch"/>); the adapter hands its <c>12°</c> threshold over with <see cref="SetThresholds"/>.
    /// </summary>
    float _twistLatchDeg = 12f;

    /// <summary>
    /// The net centre travel, surface pixels, a pair's press must cover before its <b>pan</b> feed counts at all (see
    /// <see cref="PanFeedOpen"/>); the adapter hands this screen's <c>5 dp</c> over with <see cref="SetThresholds"/> and the default is that
    /// dp at the S25's density — past a resting pair's skin wobble, far under <see cref="_panLatchPx"/>.
    /// </summary>
    float _panSlopPx = 14f;

    /// <summary>
    /// The net angle, degrees, a pair must turn before its <b>twist</b> feed counts at all (see <see cref="TwistFeedOpen"/>); the adapter
    /// hands its <c>3°</c> threshold over with <see cref="SetThresholds"/> — above the few degrees a translating pair's line wanders, well
    /// under <see cref="_twistLatchDeg"/>.
    /// </summary>
    float _twistSlopDeg = 3f;

    /// <summary>
    /// Whether this press's pan slop has been crossed; sticky to its last finger leaving, like a latch, so a stroke that crosses and drifts
    /// back keeps feeding (<see cref="_panSlopPx"/>).
    /// </summary>
    bool _panFeedOpen;

    /// <summary>
    /// Whether this press's twist slop has been crossed; sticky like <see cref="_panFeedOpen"/> (<see cref="_twistSlopDeg"/>).
    /// </summary>
    bool _twistFeedOpen;

    /// <summary>
    /// The fingers down, in the order they came down; the first is the primary.
    /// </summary>
    readonly List<Finger> _fingers = new();

    /// <summary>
    /// The primary finger's id, -1 while none is down. It stays the primary while others join, and stays set past its own leaving until
    /// the last finger does, so the finger left over from a finished multi-finger gesture never takes the pointer back.
    /// </summary>
    int _primaryId = -1;

    /// <summary>
    /// Where the primary was when the frame currently ending began (<see cref="TakePrimaryDelta"/>).
    /// </summary>
    Vector2 _lastPrimaryAt;

    /// <summary>
    /// Where the fingers' centre was when the frame currently ending began (<see cref="TakeMeanDelta"/>), their spread
    /// (<see cref="TakeSpreadDelta"/>) and their line angle (<see cref="TakeTwistDelta"/>); all re-based when the second finger joins.
    /// </summary>
    Vector2 _lastMeanAt;

    /// <summary>
    /// The spread at the last <see cref="TakeSpreadDelta"/>, see <see cref="_lastMeanAt"/>.
    /// </summary>
    float _lastSpread;

    /// <summary>
    /// The first two fingers' line angle at the last <see cref="TakeTwistDelta"/>, degrees, see <see cref="_lastMeanAt"/>.
    /// </summary>
    float _lastTwistDeg;

    /// <summary>
    /// The fingers' centre height at the last <see cref="TakePitchDelta"/>; re-based whenever a finger joins or leaves three or more down,
    /// since either shifts the centre without any finger travelling.
    /// </summary>
    float _lastPitchY;

    /// <summary>
    /// The centre, spread and line angle the second finger found, the nets <see cref="Latch"/> and <see cref="PinchFeedOpen"/> measure
    /// against.
    /// </summary>
    Vector2 _multiStartMean;

    /// <summary>
    /// The spread the second finger found, see <see cref="_multiStartMean"/>.
    /// </summary>
    float _multiStartSpread;

    /// <summary>
    /// The line angle the second finger found, degrees, see <see cref="_multiStartMean"/>.
    /// </summary>
    float _multiStartTwistDeg;

    /// <summary>
    /// What the fingers currently down are, latched as one: <see cref="TouchGesture.None"/> while they are a single finger or a pair whose
    /// press has latched to nothing yet (every pair feed still runs), <see cref="TouchGesture.TwoFingerPan"/> once the pair's net centre
    /// travel locked the press to a pan (its twist feed quiet for the press's rest), <see cref="TouchGesture.TwoFingerTwist"/> once its net
    /// angle locked it to a rotation (its pan feed quiet, keys it held before the lock released), and <see cref="TouchGesture.CameraPitch"/>
    /// from the third finger joining until every finger leaves — the third wins over whatever the pair had latched to.
    /// </summary>
    public TouchGesture MultiGesture { get; private set; }

    /// <summary>
    /// Whether the pair's spread has netted <see cref="PinchFeedGatePx"/> since the pair began: the pinch feed's gate, open during either
    /// latch and before either. The adapter reads this every frame beside <see cref="TakeSpreadDelta"/>.
    /// </summary>
    public bool PinchFeedOpen => InMulti && MathF.Abs(Spread() - _multiStartSpread) >= PinchFeedGatePx;

    /// <summary>
    /// Whether this press has crossed the pan slop (<see cref="_panSlopPx"/>, set by <see cref="SetThresholds"/>): the pan feed counts only
    /// from then on. Sticky for the press's rest, unlike <see cref="PinchFeedOpen"/>'s net gate — a pan stroke that crosses and drifts back
    /// must keep feeding, not stall mid-drag.
    /// </summary>
    public bool PanFeedOpen => _panFeedOpen;

    /// <summary>
    /// Whether this press has crossed the twist slop (<see cref="_twistSlopDeg"/>): the rotation feed counts only from then on. Sticky like
    /// <see cref="PanFeedOpen"/>.
    /// </summary>
    public bool TwistFeedOpen => _twistFeedOpen;

    /// <summary>
    /// The travel the pan latch waits for, surface pixels (<see cref="_panLatchPx"/>); the number a misread press gets read against.
    /// </summary>
    public float PanLatchPx => _panLatchPx;

    /// <summary>
    /// The angle the rotation latch waits for, degrees (<see cref="_twistLatchDeg"/>).
    /// </summary>
    public float TwistLatchDeg => _twistLatchDeg;

    /// <summary>
    /// Sets the four press thresholds from this screen's density (the adapter's boot log, <see cref="TouchInputAdapter"/>): each feed's slop
    /// in its own unit first, then each latch's. Latches and slops already crossed stand until the fingers leave.
    /// </summary>
    internal void SetThresholds(float panSlopPx, float twistSlopDeg, float panLatchPx, float twistLatchDeg)
    {
        _panSlopPx = panSlopPx;
        _twistSlopDeg = twistSlopDeg;
        _panLatchPx = panLatchPx;
        _twistLatchDeg = twistLatchDeg;
    }

    /// <summary>
    /// The finger whose events move the game's pointer, -1 after the last finger left (<see cref="TouchInputAdapter"/>).
    /// </summary>
    public int PrimaryId => _primaryId;

    /// <summary>
    /// Whether at least two fingers are down.
    /// </summary>
    public bool InMulti => _fingers.Count >= 2;

    /// <summary>
    /// How far the primary finger has travelled since it came down; 0 once it left.
    /// </summary>
    public float PrimaryDragDistance => Primary() is { } finger ? Vector2.Distance(finger.At, finger.DownAt) : 0f;

    /// <summary>
    /// Where the primary finger is now, or the origin once it left.
    /// </summary>
    public Vector2 PrimaryPosition => Primary() is { } finger ? finger.At : default;

    /// <summary>
    /// Where the fingers down are centred — the point the pair's feeds work from (the same <see cref="Mean"/> whose travel pans); the
    /// origin once the last one left (<see cref="EndFrame"/> reads it only inside a live gesture).
    /// </summary>
    public Vector2 MeanPosition => _fingers.Count == 0 ? default : Mean();

    /// <summary>
    /// A finger went down. When this makes two, their gesture begins here (its centre, spread and angle re-based), and whatever
    /// single-finger press was on foot must be released before the gesture feeds anything; <see cref="InMulti"/> tells the caller when that
    /// is.
    /// </summary>
    public void PointerDown(int id, float x, float y)
    {
        var at = new Vector2(x, y);
        if (IndexOf(id) >= 0) return;
        _fingers.Add(new Finger(id, at, at));

        if (_fingers.Count == 1)
        {
            _primaryId = id;
            _lastPrimaryAt = at;
        }
        else if (_fingers.Count == 2)
        {
            MultiGesture = TouchGesture.None;
            _panFeedOpen = false;
            _twistFeedOpen = false;
            _multiStartMean = _lastMeanAt = Mean();
            _multiStartSpread = _lastSpread = Spread();
            _multiStartTwistDeg = _lastTwistDeg = TwistDeg();
        }
        else
        {
            // The third finger (or a fourth, fifth...) takes the gesture from the pair, whatever it had latched to, and its arrival moves the
            // centre without any finger travelling: the pitch measures from where the fingers now are.
            MultiGesture = TouchGesture.CameraPitch;
            _lastPitchY = Mean().Y;
        }
    }

    /// <summary>
    /// A finger moved; an id this does not know (one whose down was never reported) is ignored. A pair whose press has latched to nothing
    /// yet gets one slop-and-latch check (<see cref="Latch"/>).
    /// </summary>
    public void PointerMove(int id, float x, float y)
    {
        int i = IndexOf(id);
        if (i < 0) return;
        _fingers[i] = _fingers[i] with { At = new Vector2(x, y) };
        if (InMulti && MultiGesture == TouchGesture.None) Latch();
    }

    /// <summary>
    /// A finger left; the number still down. The gesture ends with the last finger: the one left over from a finished pair drives nothing.
    /// </summary>
    public int PointerUp(int id)
    {
        int i = IndexOf(id);
        if (i >= 0) _fingers.RemoveAt(i);

        if (_fingers.Count == 0)
        {
            _primaryId = -1;
            MultiGesture = TouchGesture.None;
            _panFeedOpen = false;
            _twistFeedOpen = false;
        }
        else if (_fingers.Count >= 3) _lastPitchY = Mean().Y;   // see PointerDown: a finger leaving shifts the centre untravelled

        return _fingers.Count;
    }

    /// <summary>
    /// The primary finger's movement since the last call; zero once it left. The adapter calls it every frame while its primary finger is
    /// dragging, so the per-frame references stay fresh.
    /// </summary>
    public Vector2 TakePrimaryDelta()
    {
        if (Primary() is not { } finger) return default;
        var delta = finger.At - _lastPrimaryAt;
        _lastPrimaryAt = finger.At;
        return delta;
    }

    /// <summary>
    /// The fingers' centre movement since the last call; zero while a single finger is down.
    /// </summary>
    public Vector2 TakeMeanDelta()
    {
        if (!InMulti) return default;
        var mean = Mean();
        var delta = mean - _lastMeanAt;
        _lastMeanAt = mean;
        return delta;
    }

    /// <summary>
    /// The change of the first two fingers' distance since the last call, positive as they spread; zero while a single finger is down.
    /// </summary>
    public float TakeSpreadDelta()
    {
        if (!InMulti) return 0f;
        float spread = Spread();
        float delta = spread - _lastSpread;
        _lastSpread = spread;
        return delta;
    }

    /// <summary>
    /// The signed change of the first two fingers' line angle since the last call, degrees, positive as the pair turns clockwise on the
    /// screen (surface pixels, y down), folded to the shortest way round; zero while a single finger is down.
    /// </summary>
    public float TakeTwistDelta()
    {
        if (!InMulti) return 0f;
        float angle = TwistDeg();
        float delta = WrapDegrees(angle - _lastTwistDeg);
        _lastTwistDeg = angle;
        return delta;
    }

    /// <summary>
    /// The change of the fingers' centre height since the last call, positive as they drag down the screen (surface pixels, y down); zero
    /// while fewer than three fingers are down. <see cref="TouchInputAdapter"/> banks it for the camera's tilt.
    /// </summary>
    public float TakePitchDelta()
    {
        if (_fingers.Count < 3) return 0f;
        float y = Mean().Y;
        float delta = y - _lastPitchY;
        _lastPitchY = y;
        return delta;
    }

    /// <summary>
    /// Opens the feeds' slop gates and latches the pair's press, on the first move that reaches each threshold: the pan feed opens at the
    /// net centre travel <see cref="_panSlopPx"/> and the twist feed at the net line angle <see cref="_twistSlopDeg"/> (both sticky —
    /// nothing counts until the press's slop is crossed, and motion then proceeds from there, the adapter dropping the frames' deltas
    /// before the crossing, so the opening carries no accumulated jump); the press itself latches on the first move whose net centre travel
    /// reaches <see cref="_panLatchPx"/> or whose net line angle reaches <see cref="_twistLatchDeg"/>. Whichever crosses first owns the press
    /// until the last finger leaves, and the angle wins the tie of the one move that crosses both — a deliberate turn is a rotation whatever
    /// pixel motion came with it, as the angle's own threshold decided alone before the latch. Every slop is below its latch, so a latched
    /// feed's gate is open by the same move that locked it. The locked feed's muting itself is the adapter's
    /// (<see cref="TouchInputAdapter"/>).
    /// </summary>
    void Latch()
    {
        float travel = Vector2.Distance(Mean(), _multiStartMean);
        float twist = MathF.Abs(WrapDegrees(TwistDeg() - _multiStartTwistDeg));
        if (!_panFeedOpen && travel >= _panSlopPx) _panFeedOpen = true;
        if (!_twistFeedOpen && twist >= _twistSlopDeg) _twistFeedOpen = true;
        if (twist >= _twistLatchDeg) MultiGesture = TouchGesture.TwoFingerTwist;   // the turn's degrees are already spent by the adapter's every-frame take
        else if (travel >= _panLatchPx) MultiGesture = TouchGesture.TwoFingerPan;
    }

    /// <summary>
    /// The primary finger's entry, or null once it left.
    /// </summary>
    Finger? Primary() => IndexOf(_primaryId) is var i && i >= 0 ? _fingers[i] : null;

    /// <summary>
    /// The centre of the fingers down.
    /// </summary>
    Vector2 Mean()
    {
        var sum = Vector2.Zero;
        foreach (var finger in _fingers) sum += finger.At;
        return sum / _fingers.Count;
    }

    /// <summary>
    /// The distance between the first two fingers down (a third finger joins a latched press without changing the spread it measures).
    /// </summary>
    float Spread() => _fingers.Count < 2 ? 0f : Vector2.Distance(_fingers[0].At, _fingers[1].At);

    /// <summary>
    /// The angle of the line between the first two fingers down, degrees, in screen space (y down), so it grows as the pair turns
    /// clockwise on the screen.
    /// </summary>
    float TwistDeg()
    {
        if (_fingers.Count < 2) return 0f;
        var from = _fingers[0].At;
        var to = _fingers[1].At;
        return MathF.Atan2(to.Y - from.Y, to.X - from.X) * (180f / MathF.PI);
    }

    /// <summary>
    /// An angle difference folded to (-180, 180] degrees, the shortest way round.
    /// </summary>
    static float WrapDegrees(float degrees)
    {
        degrees %= 360f;
        if (degrees > 180f) degrees -= 360f;
        if (degrees <= -180f) degrees += 360f;
        return degrees;
    }

    /// <summary>
    /// The slot of the finger with this id, -1 for none.
    /// </summary>
    int IndexOf(int id)
    {
        for (int i = 0; i < _fingers.Count; i++) if (_fingers[i].Id == id) return i;
        return -1;
    }

    /// <summary>
    /// One finger: its id, where it is now and where it came down.
    /// </summary>
    record struct Finger(int Id, Vector2 At, Vector2 DownAt);
}
