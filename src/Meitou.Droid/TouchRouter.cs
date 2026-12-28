using System.Numerics;
using Android.Views;
using Meitou.Game.Host.Input;

namespace Meitou.Droid;

/// <summary>
/// The touch half of the Activity — the other half (and the surface callbacks) is MainActivity.cs, which declares this one by its
/// <c>partial</c> keyword. The one SurfaceView is not clickable, so the window hands the Activity every gesture the view tree leaves,
/// and this override forwards each to <see cref="TouchRouter"/>. It consumes all of them.
/// </summary>
public sealed partial class MainActivity
{
    /// <summary>
    /// The touch → synthetic-mouse router; made at the first touch and lives with the Activity (across a surface lost and remade, the
    /// engine thread is fresh and the pointer's pixel scale is re-reported with the next touch).
    /// </summary>
    TouchRouter? _touch;

    /// <summary>
    /// Forwards the gesture with the surface's size as the engine thread currently knows it, so the engine can scale the view's pixels
    /// to the swapchain's.
    /// </summary>
    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;

        (_touch ??= new TouchRouter(this)).Handle(e, _loop?.Size);
        return true;
    }
}

/// <summary>
/// MotionEvents → the engine's pointer reports (<see cref="TouchInputAdapter"/>, UI thread): a single finger is one mouse pointer whose
/// touch is the left button, in the window's (the content view's) pixels. Only the first finger down drives the pointer; the rest wait
/// for the gesture recognizer noted in <see cref="Handle"/>. Mono.Android types end here — the engine sees finger ids, view pixels and
/// nothing else.
/// </summary>
sealed class TouchRouter(Activity owner)
{
    /// <summary>
    /// A finger went down at the view's pixels; the adapter keeps only the first one's.
    /// </summary>
    public void OnPointerDown(int pointerId, float x, float y) => TouchInputAdapter.PointerDown(pointerId, x, y);

    /// <summary>
    /// A finger moved; the adapter warps the pointer when its owner moved.
    /// </summary>
    public void OnPointerMove(int pointerId, float x, float y) => TouchInputAdapter.PointerMove(pointerId, x, y);

    /// <summary>
    /// A finger left (or a cancel reached it); the adapter releases the pointer when its owner left.
    /// </summary>
    public void OnPointerUp(int pointerId, float x, float y) => TouchInputAdapter.PointerUp(pointerId, x, y);

    /// <summary>
    /// One MotionEvent: the sizes the reports scale by go first, then the phase — a down or pointer-down reports the finger that pressed;
    /// a move reports every finger there is, the non-primary ones dropped by the adapter; an up or pointer-up releases the finger that
    /// left; a cancel releases them all, so no button stays held when the system takes the gesture.
    /// TODO (touch, once gestures exist): when two fingers are down, recognize here and report
    /// <see cref="TouchInputAdapter.Gesture"/> instead — two fingers moving together as TwoFingerPan (the camera's pan), their spread
    /// growing or shrinking as PinchZoom (the zoom), and a still primary past a hold as LongPress (the right button). None is recognized
    /// now; the extra fingers simply drive nothing.
    /// </summary>
    internal void Handle(MotionEvent e, Vector2? surfaceSize)
    {
        ReportSizes(surfaceSize);

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                OnPointerDown(e.GetPointerId(0), e.GetX(0), e.GetY(0));
                break;

            // A second finger going down is a Down with the finger's index in the action; moves of all fingers are one plain Move.
            case MotionEventActions.PointerDown:
            {
                int i = PointerIndex(e);
                OnPointerDown(e.GetPointerId(i), e.GetX(i), e.GetY(i));
                break;
            }

            case MotionEventActions.Move:
                for (int i = 0; i < e.PointerCount; i++) OnPointerMove(e.GetPointerId(i), e.GetX(i), e.GetY(i));
                break;

            case MotionEventActions.Up:
                OnPointerUp(e.GetPointerId(0), e.GetX(0), e.GetY(0));
                break;

            case MotionEventActions.PointerUp:
            {
                int i = PointerIndex(e);
                OnPointerUp(e.GetPointerId(i), e.GetX(i), e.GetY(i));
                break;
            }

            case MotionEventActions.Cancel:
                for (int i = 0; i < e.PointerCount; i++) OnPointerUp(e.GetPointerId(i), e.GetX(i), e.GetY(i));
                break;
        }
    }

    /// <summary>
    /// The finger a pointer-down or pointer-up names, the index carried in the action's low byte.
    /// </summary>
    static int PointerIndex(MotionEvent e) => ((int)e.Action & (int)MotionEventActions.PointerIndexMask) >> (int)MotionEventActions.PointerIndexShift;

    /// <summary>
    /// The sizes a report scales by: the content view's (the SurfaceView, the window's one child) in layout pixels, and the surface's as
    /// the engine thread's surface host reports them. A size still unknown (0, before the first layout or the first surfaceChanged)
    /// keeps the last one the adapter heard.
    /// </summary>
    void ReportSizes(Vector2? surfaceSize)
    {
        var view = owner.FindViewById<ViewGroup>(Android.Resource.Id.Content)?.GetChildAt(0);
        if (view is { Width: > 0, Height: > 0 }) TouchInputAdapter.SetViewSize(view.Width, view.Height);

        if (surfaceSize is { } size && size.X > 0 && size.Y > 0)
            TouchInputAdapter.SetSurfaceSize((nint)MathF.Round(size.X), (nint)MathF.Round(size.Y));
    }
}
