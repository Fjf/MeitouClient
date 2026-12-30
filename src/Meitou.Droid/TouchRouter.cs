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
    /// The touch → synthetic-mouse router; made at the first touch and lives with the Activity (across a surface lost and remade the engine
    /// thread keeps running, paused between; the reports' sizes — the pointer's pixel scale among them — ride with every touch anyway, so
    /// the new surface's scale reaches the adapter with the first touch after it).
    /// </summary>
    TouchRouter? _touch;

    /// <summary>
    /// Forwards the gesture with the surface's size as the engine thread currently knows it, so the engine can scale the view's pixels
    /// to the swapchain's, and re-asks the IME while a game field is open (<see cref="RaiseImeForTouch"/>).
    /// </summary>
    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;

        (_touch ??= new TouchRouter(this)).Handle(e, _loop?.Size);
        RaiseImeForTouch();
        return true;
    }
}

/// <summary>
/// MotionEvents → the engine's pointer reports (<see cref="TouchInputAdapter"/>, UI thread): every finger reports its own down, move and up
/// in the window's (the content view's) pixels, and Mono.Android types end here — the engine sees finger ids, view pixels, the screen's
/// density and nothing else. The adapter's engine-side recognizer decides which finger owns the pointer (the first one down) and reads the
/// two-finger pan and pinch out of the reports; a cancel releases all fingers, so no button stays held when the system takes the gesture.
/// </summary>
sealed class TouchRouter(Activity owner)
{
    /// <summary>
    /// A finger went down at the view's pixels.
    /// </summary>
    public void OnPointerDown(int pointerId, float x, float y) => TouchInputAdapter.PointerDown(pointerId, x, y);

    /// <summary>
    /// A finger moved at the view's pixels.
    /// </summary>
    public void OnPointerMove(int pointerId, float x, float y) => TouchInputAdapter.PointerMove(pointerId, x, y);

    /// <summary>
    /// A finger left (or a cancel reached it) at the view's pixels.
    /// </summary>
    public void OnPointerUp(int pointerId, float x, float y) => TouchInputAdapter.PointerUp(pointerId, x, y);

    /// <summary>
    /// One MotionEvent: the sizes the reports scale by go first, then the phase — a down or pointer-down reports the finger that pressed;
    /// a move reports every finger there is; an up or pointer-up releases the finger that left; a cancel releases them all. The adapter's
    /// recognizer reads the pair's motion out of these; nothing is recognized or dropped here — even the still finger's long press (the
    /// right button) is the adapter's decision at its release, not the router's.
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
    /// keeps the last one the adapter heard. The view's own density rides with them: it is what turns the adapter's dp tolerances into the
    /// pixels its fingers travel in.
    /// </summary>
    void ReportSizes(Vector2? surfaceSize)
    {
        var view = owner.FindViewById<ViewGroup>(Android.Resource.Id.Content)?.GetChildAt(0);
        if (view is { Width: > 0, Height: > 0 })
        {
            TouchInputAdapter.SetViewSize(view.Width, view.Height);
            // The dpi as the raw number the dp's definition wants (the binding names the field's enum type, whose values are the dpi figures).
            if (view.Resources?.DisplayMetrics is { } metrics && (int)metrics.DensityDpi > 0)
                TouchInputAdapter.SetDensityDpi((int)metrics.DensityDpi);
        }

        if (surfaceSize is { } size && size.X > 0 && size.Y > 0)
            TouchInputAdapter.SetSurfaceSize((nint)MathF.Round(size.X), (nint)MathF.Round(size.Y));
    }
}
