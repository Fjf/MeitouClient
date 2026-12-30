using System.Numerics;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The Android window the engine draws on, as the host app hands it over: a Vulkan surface made through
/// <see cref="AndroidSurfaceFactory"/>, its current size, and the news that it is going. Pure Vulkan and managed, so the desktop build compiles
/// it; the app implements it over its <c>SurfaceView</c> (Mono.Android types stay there).
/// </summary>
public interface IAndroidSurfaceHost
{
    /// <summary>
    /// Makes the Vulkan surface of the host's window on the engine's instance, which must have been created with
    /// <see cref="AndroidSurfaceFactory.InstanceExtensions"/>; the engine's device owns the surface from here and destroys it with itself.
    /// </summary>
    SurfaceKHR CreateSurface(Instance instance);

    /// <summary>
    /// The surface's size in pixels; a component is 0 while the window has not laid out yet.
    /// </summary>
    Vector2 Size { get; }

    /// <summary>
    /// Raised after <see cref="Size"/> changed. The frame loop polls the size anyway (the presenter recreates the swapchain for a new one); the
    /// notice is for whoever wants to react between frames.
    /// </summary>
    event Action? SizeChanged;

    /// <summary>
    /// The surface is gone or going (the Activity lost it or was destroyed): the loop ends and releases the device before this turns permanently true.
    /// </summary>
    bool IsClosed { get; }
}
