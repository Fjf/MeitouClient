using Meitou.Game.Host;
using Meitou.Game.Rendering.Display;

namespace Meitou.Game;

/// <summary>
/// The host's Android side: the run on a surface the app supplies instead of a window. Runtime dispatch, not a build split — the Android loop is
/// pure Vulkan and managed, so it compiles and stands unused on the desktop (<see cref="AndroidGameLoop"/>).
/// </summary>
sealed partial class GameHost
{
    /// <summary>
    /// The surface the run draws on, given by <see cref="RunExternalSurface"/>; null on desktop, where the loops open their own window.
    /// </summary>
    IAndroidSurfaceHost? _externalSurface;

    /// <summary>
    /// Runs the game on a surface supplied from outside (the Android host app): <see cref="Run"/> takes the
    /// <see cref="AndroidGameLoop"/> path instead of opening a window. Returns the exit code.
    /// </summary>
    internal int RunExternalSurface(IAndroidSurfaceHost surface)
    {
        _externalSurface = surface;
        return Run();
    }
}
