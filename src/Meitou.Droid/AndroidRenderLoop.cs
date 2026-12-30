using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Display;
using Silk.NET.Vulkan;

namespace Meitou.Droid;

/// <summary>
/// The render thread over one live surface, and the <see cref="IAndroidSurfaceHost"/> the engine sees it through: the thread runs
/// <see cref="AndroidEngine.Run"/> on it, so the engine's whole Vulkan device lives inside the surface's, on the thread that draws. The Activity
/// starts one from surfaceCreated and stops it from surfaceDestroyed; a new surface gets a fresh boot (pause/destroy stops the engine, resume
/// starts it again — keeping it alive across a lost surface is the M2b punch-list).
/// </summary>
sealed class AndroidRenderLoop : IAndroidSurfaceHost, IDisposable
{
    /// <summary>
    /// The ANativeWindow whose reference this thread owns (taken with <c>ANativeWindow_fromSurface</c>); the engine's surface is made from it, and
    /// the thread releases the reference last.
    /// </summary>
    readonly nint _window;

    /// <summary>
    /// The thread running <see cref="Run"/>.
    /// </summary>
    readonly Thread _thread;

    /// <summary>
    /// Cleared to end the engine loop; seen at the next loading frame.
    /// </summary>
    volatile bool _running = true;

    /// <summary>
    /// The size the surface currently reports (0 before surfaceChanged said one); read on the engine thread, written on the UI thread.
    /// </summary>
    int _wantWidth, _wantHeight;

    /// <summary>
    /// The engine thread's fault, when one ended it early (null on a clean stop); a fresh surface gets a fresh loop either way.
    /// </summary>
    internal Exception? Failure { get; private set; }

    /// <inheritdoc/>
    public event Action? SizeChanged;

    /// <summary>
    /// Raised when the engine returned on its own while the surface still lived: the game asked to end (its exit button), so the app should
    /// close its window with it. Not raised for a teardown the Activity drives (surfaceDestroyed disposes the loop first, clearing the flag);
    /// raised on the engine thread.
    /// </summary>
    internal event Action? GameExited;

    AndroidRenderLoop(nint anativeWindow, int width, int height)
    {
        _window = anativeWindow;
        Volatile.Write(ref _wantWidth, width);
        Volatile.Write(ref _wantHeight, height);
        _thread = new Thread(Run) { Name = "meitou-render", IsBackground = true };
        _thread.Start();
    }

    /// <summary>
    /// Starts the thread over the ANativeWindow pointer (its reference is transferred to the loop): <paramref name="width"/> x
    /// <paramref name="height"/> is the surface's size as far as it is known, 0 when it is not yet.
    /// </summary>
    internal static AndroidRenderLoop Start(nint anativeWindow, int width, int height) => new(anativeWindow, width, height);

    /// <summary>
    /// The surface's new size from surfaceChanged; the presenter remakes the swapchain for it at the next frame.
    /// </summary>
    internal void SetSize(int width, int height)
    {
        Volatile.Write(ref _wantWidth, width);
        Volatile.Write(ref _wantHeight, height);
        SizeChanged?.Invoke();
    }

    /// <inheritdoc/>
    public SurfaceKHR CreateSurface(Instance instance) => AndroidSurfaceFactory.Create(instance, _window);

    /// <inheritdoc/>
    public Vector2 Size => new(Volatile.Read(ref _wantWidth), Volatile.Read(ref _wantHeight));

    /// <inheritdoc/>
    public bool IsClosed => !_running;

    /// <summary>
    /// Stops the engine loop and waits for the thread, so the device is idle and gone before the surface is.
    /// </summary>
    public void Dispose()
    {
        _running = false;
        _thread.Join(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// The thread body: the engine on this surface until the loop stops; a fault is kept and logged, and the surface reference is released
    /// whichever way it ends.
    /// </summary>
    void Run()
    {
        try
        {
            int exit = AndroidEngine.Run(this);
            Console.WriteLine($"droid   engine ended, exit {exit}");

            // The engine loop stopped while nothing had asked for it: the game's own exit, so the window goes with it. A Dispose racing this
            // only adds a Finish to its own teardown, which costs nothing.
            if (_running) GameExited?.Invoke();
        }
        catch (Exception e)
        {
            Failure = e;
            Console.WriteLine($"droid   engine thread ended: {e}");
        }
        finally
        {
            ANativeWindowRelease(_window);
        }
    }

    /// <summary>
    /// The NDK's <c>ANativeWindow_release</c>: the reference <c>ANativeWindow_fromSurface</c> took (libandroid.so, public since API 9).
    /// </summary>
    [DllImport("libandroid.so", EntryPoint = "ANativeWindow_release")]
    static extern nint ANativeWindowRelease(nint window);
}
