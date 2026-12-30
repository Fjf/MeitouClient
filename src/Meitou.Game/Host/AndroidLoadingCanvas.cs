using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Host;

/// <summary>
/// The Android surface's loading frames: the presenter's swapchain frame, its backbuffer the overlay's target. The surface's events are the
/// Activity's thread's concern (<see cref="IAndroidSurfaceHost.IsClosed"/> is all the loop reads), so <see cref="HandleEvents"/> does nothing;
/// a Choreographer-driven pump comes with the interactive loop.
/// </summary>
sealed class AndroidLoadingCanvas(VulkanPresenter presenter, DebugOverlay overlay, IAndroidSurfaceHost surface) : ILoadingCanvas
{
    /// <inheritdoc/>
    public bool IsClosing => surface.IsClosed;

    /// <inheritdoc/>
    public (int Width, int Height) FramebufferSize => ((int)surface.Size.X, (int)surface.Size.Y);

    /// <inheritdoc/>
    public void HandleEvents()
    {
    }

    /// <inheritdoc/>
    public bool BeginLoadingFrame(int width, int height)
    {
        if (!presenter.BeginFrame(width, height)) return false;
        overlay.Target = presenter.Backbuffer;
        return true;
    }

    /// <inheritdoc/>
    public void PresentLoadingFrame() => presenter.Present();
}
