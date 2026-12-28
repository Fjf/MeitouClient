using System.Diagnostics;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Host;

/// <summary>
/// The Android loop (M2): the engine's Vulkan device on the surface the Activity hands over, its presenter, overlay and loading screen, drawing
/// loading frames on the render thread until the surface goes. The world boot is the next milestone: the loop keeps the screen alive and the log
/// advancing while the host app's lifecycle owns the surface — the third loop after <see cref="GameLoop"/>'s window and the Metal loop
/// (docs/engine.md "GameHost keeps only its platform split").
/// </summary>
sealed class AndroidGameLoop(GameHost host, IAndroidSurfaceHost surface)
{
    #region Run

    /// <summary>
    /// How often a loading frame is asked for between presents (the swapchain's FIFO waits the longer part).
    /// </summary>
    static readonly TimeSpan FramePeriod = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// Seconds between the alive lines the boot log gets while the loop waits (so a still screen proves the engine runs).
    /// </summary>
    const int HeartbeatSeconds = 10;

    /// <summary>
    /// The engine's Vulkan device on the host's surface.
    /// </summary>
    VulkanDevice _device = null!;

    /// <summary>
    /// The renderers' context over <see cref="_device"/>.
    /// </summary>
    GpuContext _context = null!;

    /// <summary>
    /// The swapchain and backbuffer showing <see cref="_context"/>'s frames.
    /// </summary>
    VulkanPresenter _presenter = null!;

    /// <summary>
    /// The frames drawn (for the log lines).
    /// </summary>
    long _frames;

    /// <summary>
    /// The loop's clock, from the start of <see cref="Run"/>.
    /// </summary>
    readonly Stopwatch _clock = new();

    /// <summary>
    /// Opens the device, shows the loading screen, draws frames until the surface goes, and releases the device; the exit code.
    /// </summary>
    internal int Run()
    {
        _clock.Start();
        OpenDevice();
        StartLoadingScreen();
        RunFrames();
        ShutDown();
        return 0;
    }

    /// <summary>
    /// The device on the surface <see cref="IAndroidSurfaceHost.CreateSurface"/> makes, its context and its presenter. No pipeline cache: the
    /// desktop's files are device-specific and do not travel (the shader SPIR-V cache does, and sits in the data folder).
    /// </summary>
    void OpenDevice()
    {
        var (validation, sync, gpu) = VulkanDeviceOptions.FromEnvironment();
        _device = VulkanDevice.Create(new VulkanDeviceOptions
        {
            Validation = validation == true,
            SyncValidation = sync,
            GpuValidation = gpu,
            CreateSurface = instance => surface.CreateSurface(instance),
            InstanceExtensions = AndroidSurfaceFactory.InstanceExtensions,
        });
        Console.WriteLine($"vulkan    {_device.DeviceName}, driver {_device.DriverName}");
        Console.WriteLine($"android   surface {surface.Size.X:0}x{surface.Size.Y:0} at boot (surfaceChanged follows live)");

        _context = new GpuContext(_device);
        _presenter = new VulkanPresenter(_context, vsync: true);
    }

    /// <summary>
    /// The text painter and the loading screen with its first frames, as the Metal loop makes them: faithful first, whose spinner on black needs
    /// only the font the app's staged content carries.
    /// </summary>
    void StartLoadingScreen()
    {
        var overlay = DebugOverlay.TryCreate(_context, host.Assets.Find);
        if (overlay is null)
        {
            Console.WriteLine("android   no font resolved: the loading screen cannot draw (the app's kenshi data needs gui/fonts)");
            return;
        }

        try
        {
            host.Loader.Screen = LoadingScreen.Create(overlay, host.Assets.Find, host.Install.DataDirectory,
                (host.GameOptions.UiMode ?? host.Config.UiMode) == Data.Ui.UiMode.Faithful, host.Loader.Pictures,
                host.Config.ShowsLoadingPicture, Data.LoadOrder.FromInstall(host.Install).Entries, host.Assets.Configured,
                () => host.Config.ModLoadingScreens);
            host.Loader.Screen.SetMultiplayerSlides(host.Replica?.Latest?.Current);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"loading   the loading screen did not load: {e.Message}");
            return;
        }

        host.Loader.BeginLoadingFrames(new AndroidLoadingCanvas(_presenter, overlay, surface));
        Console.WriteLine("android   loading screen ready");
    }

    /// <summary>
    /// Loading frames until the surface goes. The world boot (scene, renderers, session, interface) is the next milestone and hangs its steps in
    /// here behind the screen; until then the loop says so once and keeps the screen and the log alive.
    /// </summary>
    void RunFrames()
    {
        Console.WriteLine("android   boot: the world boots in the next milestone (M2b); drawing loading frames meanwhile");
        double nextBeat = HeartbeatSeconds;
        while (!surface.IsClosed)
        {
            TouchInputAdapter.Advance(host);
            if (!host.Loader.LoadingFrame()) break;

            _frames++;
            if (_clock.Elapsed.TotalSeconds >= nextBeat)
            {
                nextBeat += HeartbeatSeconds;
                Console.WriteLine($"android   alive: {_frames} loading frames drawn");
            }
            Thread.Sleep(FramePeriod);
        }
    }

    /// <summary>
    /// Frees the screen and its painter, the presenter and its backbuffer, the context and the device, in that order (what the Vulkan display's
    /// dispose does); the surface reference itself is the host app's.
    /// </summary>
    void ShutDown()
    {
        host.Loader.EndLoadingScreen();
        _presenter.Dispose();
        _context.Dispose();
        _device.Dispose();
        Console.WriteLine($"android   {_frames} frames in {_clock.Elapsed.TotalSeconds:0.0} s: shut down");
    }

    #endregion
}
