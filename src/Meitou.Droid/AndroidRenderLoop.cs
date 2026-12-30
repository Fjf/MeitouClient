using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Display;
using Silk.NET.Vulkan;

namespace Meitou.Droid;

/// <summary>
/// The engine thread and the <see cref="IAndroidSurfaceHost"/> the engine sees the window through: the thread runs
/// <see cref="AndroidEngine.Run"/> on it, so the engine's whole Vulkan device lives inside the Activity's, on the thread that draws. The
/// Activity starts one from the first surfaceCreated and keeps it across every surface loss after it — Android destroys the surface whenever
/// the Activity stops — so a lost window only takes the render target with it (<see cref="Detach"/>, which parks the frames with the world
/// and device alive and waits for the engine to let the window go) and a returned one hands it a new ANativeWindow to draw on again
/// (<see cref="Attach"/>). What ends the engine is the Activity itself (<see cref="Dispose"/>, the game's own exit, or a fault), plus, as
/// it was before the world booted, a window that goes while the engine is still loading: that cancels the boot and the thread ends, and
/// the next surface starts a fresh loop (docs/android-port.md "APK host").
/// </summary>
sealed class AndroidRenderLoop : IAndroidSurfaceHost, IDisposable
{
    /// <summary>
    /// The ANativeWindow whose reference this object owns while one is attached (taken with <c>ANativeWindow_fromSurface</c>); 0 between.
    /// The UI thread writes it, the engine thread reads it while <see cref="_hasSurface"/> says it lives, and the reference is released on
    /// the UI thread only once the engine has acknowledged letting the window go (<see cref="SurfaceReleased"/> or the thread's end).
    /// </summary>
    nint _window;

    /// <summary>
    /// The thread running <see cref="Run"/>: the engine's, for the loop's whole life.
    /// </summary>
    readonly Thread _thread;

    /// <summary>
    /// Cleared to end the engine run for good (the Activity's disposal, or a window lost before the boot — see <see cref="Detach"/>); the
    /// engine sees it at the next frame or loading step.
    /// </summary>
    volatile bool _running = true;

    /// <summary>
    /// Whether a window is attached (<see cref="Attach"/>/<see cref="Detach"/>); the engine parks its frames between false and the next true.
    /// </summary>
    volatile bool _hasSurface = true;

    /// <summary>
    /// Set by the engine's <see cref="EngineBooted"/>: a window going from then on detaches the render target instead of ending the run.
    /// </summary>
    volatile bool _booted;

    /// <summary>
    /// The size the surface currently reports (0 before surfaceChanged said one, and between a detach and the next attach); read on the
    /// engine thread, written on the UI thread.
    /// </summary>
    int _wantWidth, _wantHeight;

    /// <summary>
    /// Set whenever an attached window, a loss, or the end changes the state the parked engine waits on; its wait resets it, so the
    /// frame-loop poll bounds any missed wakeup.
    /// </summary>
    readonly ManualResetEventSlim _surfaceChange = new(true);

    /// <summary>
    /// Set when nothing names the window any more (the parked engine's acknowledgement, or the engine thread's end); <see cref="Detach"/>
    /// waits on it before releasing the ANativeWindow reference. <see cref="Attach"/> clears it again.
    /// </summary>
    readonly ManualResetEventSlim _surfaceFree = new(false);

    /// <summary>
    /// Set in the engine thread's own last steps (<see cref="Run"/>'s finally), just before it wakes the waiters: the run is over for good,
    /// whether or not the thread has left yet. It, not <c>Thread.IsAlive</c>, is what tells the Activity to remake the loop, so a
    /// surfaceCreated that arrives the instant a cancelled boot's Detach returns never attaches a window to a dying thread.
    /// </summary>
    volatile bool _engineReturned;

    /// <summary>
    /// The engine thread's fault, when one ended it early (null on a clean run); a dead loop is remade by the next surfaceCreated.
    /// </summary>
    internal Exception? Failure { get; private set; }

    /// <inheritdoc/>
    public event Action? SizeChanged;

    /// <summary>
    /// Raised when the engine returned on its own while the surface still lived: the game asked to end (its exit button), so the app should
    /// close its window with it. Not raised for a teardown the Activity drives (<see cref="Dispose"/> clears the flag first); raised on
    /// the engine thread.
    /// </summary>
    internal event Action? GameExited;

    /// <summary>
    /// The engine has ended (the game's exit, a fault, or a boot cancelled by a lost surface): the Activity makes a fresh loop for the next
    /// surface instead of re-attaching this one.
    /// </summary>
    internal bool EngineFinished => _engineReturned;

    AndroidRenderLoop(nint anativeWindow, int width, int height)
    {
        Volatile.Write(ref _window, anativeWindow);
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
    /// A window came back to the parked engine (its Activity started again): the thread adopts the new ANativeWindow (its reference
    /// transfers here) and wakes; the loop makes the Vulkan surface and swapchain for it on its next frames. The engine never re-boots
    /// through here — only a finished thread forces a fresh boot, and the Activity then discards this loop.
    /// </summary>
    internal void Attach(nint anativeWindow, int width, int height)
    {
        if (_hasSurface)
        {
            Console.Error.WriteLine("droid   surface attached while one still lived: dropped");
            ANativeWindowRelease(anativeWindow);
            return;
        }

        Volatile.Write(ref _window, anativeWindow);
        Volatile.Write(ref _wantWidth, width);
        Volatile.Write(ref _wantHeight, height);
        _surfaceFree.Reset();
        _hasSurface = true;
        _surfaceChange.Set();
        SizeChanged?.Invoke();
        Console.WriteLine($"droid   surface attached: {width}x{height}");
    }

    /// <summary>
    /// The surface's new size from surfaceChanged; the presenter remakes the swapchain for it at the next frame.
    /// </summary>
    internal void SetSize(int width, int height)
    {
        Volatile.Write(ref _wantWidth, width);
        Volatile.Write(ref _wantHeight, height);
        SizeChanged?.Invoke();
    }

    /// <summary>
    /// The window is going (surfaceDestroyed), before Android itself takes it: the engine stops naming it and this waits for that —
    /// a booted engine parks its frames, drops the swapchain and Vulkan surface and acknowledges (<see cref="SurfaceReleased"/>), and its
    /// thread and world live for the next window; an engine still loading takes the loss as the end of its run, waited out here as it
    /// always was, and <see cref="EngineFinished"/> tells the Activity to remake the loop for the next surface. The ANativeWindow
    /// reference goes either way, once the engine is done with the window.
    /// </summary>
    internal void Detach()
    {
        if (!_hasSurface) return;

        _hasSurface = false;
        Volatile.Write(ref _wantWidth, 0);
        Volatile.Write(ref _wantHeight, 0);
        if (!_booted) _running = false;   // before the boot the loss is still the end: the loading steps cancel on IsClosed
        _surfaceChange.Set();

        if (!_surfaceFree.Wait(TimeSpan.FromSeconds(30)))
            Console.Error.WriteLine("droid   the engine did not release the window within 30 s");
        ReleaseWindow();
    }

    /// <summary>
    /// Ends the engine for good and waits for the thread, so the device is idle and gone before the Activity is: a parked loop is woken
    /// and takes its frames' exit; a loading one cancels as on a lost surface.
    /// </summary>
    public void Dispose()
    {
        _running = false;
        _surfaceChange.Set();
        _thread.Join(TimeSpan.FromSeconds(30));
        ReleaseWindow();
    }

    /// <inheritdoc/>
    public SurfaceKHR CreateSurface(Instance instance) => AndroidSurfaceFactory.Create(instance, Volatile.Read(ref _window));

    /// <inheritdoc/>
    public Vector2 Size => new(Volatile.Read(ref _wantWidth), Volatile.Read(ref _wantHeight));

    /// <inheritdoc/>
    public bool IsClosed => !_running;

    /// <inheritdoc/>
    public bool HasSurface => _hasSurface;

    /// <inheritdoc/>
    public void EngineBooted()
    {
        if (_booted) return;

        _booted = true;
        Console.WriteLine("droid   engine booted: a lost surface will now park the frames, not reload the game");
    }

    /// <inheritdoc/>
    public void SurfaceReleased() => _surfaceFree.Set();

    /// <inheritdoc/>
    public void WaitForSurfaceChange(TimeSpan timeout)
    {
        _surfaceChange.Reset();
        _surfaceChange.Wait(timeout);
    }

    /// <summary>
    /// The thread body: the engine until the run ends; a fault is kept and logged, and the waiters are always left — the thread's end
    /// means nothing names the window any more (the engine shut its device down), which is what both <see cref="Detach"/> and the parked
    /// loop's wait are for. The window reference itself is released by <see cref="Detach"/> or <see cref="Dispose"/>, on the UI thread.
    /// </summary>
    void Run()
    {
        try
        {
            int exit = AndroidEngine.Run(this);
            Console.WriteLine($"droid   engine ended, exit {exit}");

            // The engine loop stopped while nothing had asked for it: the game's own exit, so the window goes with it. A Dispose racing
            // this only adds a Finish to its own teardown, which costs nothing.
            if (_running) GameExited?.Invoke();
        }
        catch (Exception e)
        {
            Failure = e;
            Console.WriteLine($"droid   engine thread ended: {e}");
        }
        finally
        {
            _engineReturned = true;
            _running = false;
            _surfaceFree.Set();
            _surfaceChange.Set();
        }
    }

    /// <summary>
    /// Lets go of the held ANativeWindow reference, once (a loop detached then disposed releases exactly once).
    /// </summary>
    void ReleaseWindow()
    {
        var window = Interlocked.Exchange(ref _window, 0);
        if (window != 0) ANativeWindowRelease(window);
    }

    /// <summary>
    /// The NDK's <c>ANativeWindow_release</c>: the reference <c>ANativeWindow_fromSurface</c> took (libandroid.so, public since API 9).
    /// </summary>
    [DllImport("libandroid.so", EntryPoint = "ANativeWindow_release")]
    static extern nint ANativeWindowRelease(nint window);
}
