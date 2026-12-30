namespace Meitou.Game.Host;

/// <summary>
/// The surface the start's loading frames are drawn in (<see cref="LoadingHost.LoadingFrame"/>): the backend's frame begun at the surface's size
/// with the loading screen's overlay drawing into it, then presented. The window behind it is the backend's own (a Vulkan swapchain needs no
/// window object); the interface keeps only what the loading loop asks it.
/// </summary>
interface ILoadingCanvas
{
    /// <summary>
    /// Whether the surface is being closed: the start is then cancelled.
    /// </summary>
    bool IsClosing { get; }

    /// <summary>
    /// The surface's size in pixels (0 before its first layout: the frame is skipped).
    /// </summary>
    (int Width, int Height) FramebufferSize { get; }

    /// <summary>
    /// Handles the window's events, before each frame.
    /// </summary>
    void HandleEvents();

    /// <summary>
    /// Begins a frame of <paramref name="width"/> × <paramref name="height"/> pixels with the loading screen's overlay drawing into it; false when
    /// nothing can be shown now (a minimised window, no drawable): the frame is skipped.
    /// </summary>
    bool BeginLoadingFrame(int width, int height);

    /// <summary>
    /// Presents the frame <see cref="BeginLoadingFrame"/> began.
    /// </summary>
    void PresentLoadingFrame();
}
