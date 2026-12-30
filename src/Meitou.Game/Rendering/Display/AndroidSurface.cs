using System.Numerics;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The Android window the engine draws on, as the host app hands it over: a Vulkan surface made through
/// <see cref="AndroidSurfaceFactory"/>, its current size, and the news that the run ends. Pure Vulkan and managed, so the desktop build compiles
/// it; the app implements it over its <c>SurfaceView</c> (Mono.Android types stay there). Android destroys the window whenever the Activity stops,
/// so the host takes it away and hands a new one back while the engine runs: the loop then drops its render target and acknowledges with
/// <see cref="SurfaceReleased"/>, waits on <see cref="WaitForSurfaceChange"/>, and asks <see cref="CreateSurface"/> again for the new window.
/// Before the world boots (<see cref="EngineBooted"/>) there is nothing to keep, and a window going ends the run through <see cref="IsClosed"/>.
/// </summary>
public interface IAndroidSurfaceHost
{
    /// <summary>
    /// Makes the Vulkan surface of the host's current window on the engine's instance, which must have been created with
    /// <see cref="AndroidSurfaceFactory.InstanceExtensions"/>: once for the device's first surface, and once more by the loop for every window
    /// re-attached after a loss. The loop destroys what a detach leaves (the swapchain first) and re-attaches by replacing the device's surface
    /// (<c>VulkanDevice.ReplaceSurface</c>); what stands at the end is destroyed with the device.
    /// </summary>
    SurfaceKHR CreateSurface(Instance instance);

    /// <summary>
    /// The surface's size in pixels; a component is 0 while the window has not laid out yet, or while none is attached.
    /// </summary>
    Vector2 Size { get; }

    /// <summary>
    /// Raised after <see cref="Size"/> changed. The frame loop polls the size anyway (the presenter recreates the swapchain for a new one); the
    /// notice is for whoever wants to react between frames.
    /// </summary>
    event Action? SizeChanged;

    /// <summary>
    /// The run must end (the host disposed the loop, or the window went before the world had booted): the loop ends and releases the device
    /// once this turns permanently true, and a loading start cancels on it.
    /// </summary>
    bool IsClosed { get; }

    /// <summary>
    /// A window is attached now and the loop may draw (its size is <see cref="Size"/>, its surface is made through <see cref="CreateSurface"/>);
    /// false while the Activity has none (its surface was destroyed after the boot) and the loop holds the engine without drawing.
    /// </summary>
    bool HasSurface { get; }

    /// <summary>
    /// The engine finished booting, the host told so by the loop: from now on the host keeps the engine across a lost surface, and what the
    /// loop takes a <see cref="HasSurface"/> false for is a park, not the end it was during the boot.
    /// </summary>
    void EngineBooted();

    /// <summary>
    /// The loop has let go of the window: swapchain and Vulkan surface are down and no Vulkan object names it — the host may release its
    /// reference and return from its surface-destroyed callback.
    /// </summary>
    void SurfaceReleased();

    /// <summary>
    /// Blocks the engine thread until a window comes or goes, or the run ends (<paramref name="timeout"/> bounds it; the caller re-reads
    /// <see cref="HasSurface"/> and <see cref="IsClosed"/> after it).
    /// </summary>
    void WaitForSurfaceChange(TimeSpan timeout);
}
