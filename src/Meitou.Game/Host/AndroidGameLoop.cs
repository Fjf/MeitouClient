using System.Diagnostics;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Host;

/// <summary>
/// The Android loop: the engine's Vulkan device on the surface the Activity hands over, its presenter, overlay and loading screen, and the world
/// boot behind that screen — the scene read, <see cref="GameBoot"/>, the audio and the shaders, then the session's ticks and the world's frames
/// until the surface goes (docs/engine.md "GameHost keeps only its platform split"; the third loop after <see cref="GameLoop"/>'s window and the
/// Metal loop). It presents world frames only: the interface's drawing (the title menu among them, whose screens the boot's LoadUi does build)
/// joins the frames later, so the opened menu is not on the surface yet.
/// </summary>
sealed class AndroidGameLoop(GameHost host, IAndroidSurfaceHost surface)
{
    #region Run

    /// <summary>
    /// How often a frame is asked for between presents (the swapchain's FIFO waits the longer part).
    /// </summary>
    static readonly TimeSpan FramePeriod = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// Seconds between the alive lines the boot log gets while the loop runs (so a still screen proves the engine runs).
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
    /// The text painter the loading screen draws with; the host keeps it too (<see cref="LoadingHost.Overlay"/>) and frees it with the screen.
    /// </summary>
    DebugOverlay? _overlay;

    /// <summary>
    /// The world booted: the loop draws game frames rather than the loading screen's own.
    /// </summary>
    bool _worldBooted;

    /// <summary>
    /// The frames drawn (for the log lines).
    /// </summary>
    long _frames;

    /// <summary>
    /// The loop's clock, from the start of <see cref="Run"/>; also the game frames' time.
    /// </summary>
    readonly Stopwatch _clock = new();

    /// <summary>
    /// Opens the device, shows the loading screen, boots the world behind it, draws frames until the surface goes, and releases the device; the exit code.
    /// </summary>
    internal int Run()
    {
        _clock.Start();
        OpenDevice();
        StartLoadingScreen();
        BootWorld();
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

        // Audio starts on a worker as the device and world load (the desktop's OpenDisplay step); with no Wwise banks staged it logs its own reason.
        host.Sound.BeginAudio();
    }

    /// <summary>
    /// The text painter and the loading screen with its first frames, as the Metal loop makes them: faithful first, whose spinner on black needs
    /// only the font the app's staged content carries. The painter stands in for the one the desktop's BeginLoadingScreen makes, so the game
    /// frames can keep drawing the screen over the world as it exits.
    /// </summary>
    void StartLoadingScreen()
    {
        _overlay = DebugOverlay.TryCreate(_context, host.Assets.Find);
        if (_overlay is null)
        {
            Console.WriteLine("android   no font resolved: the loading screen cannot draw (the app's kenshi data needs gui/fonts)");
            return;
        }

        host.Loader.Overlay = _overlay;
        try
        {
            host.Loader.Screen = LoadingScreen.Create(_overlay, host.Assets.Find, host.Install.DataDirectory,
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

        host.Loader.BeginLoadingFrames(new AndroidLoadingCanvas(_presenter, _overlay, surface));
        Console.WriteLine("android   loading screen ready");
    }

    #endregion

    #region Boot

    /// <summary>
    /// The world boot behind the loading screen, in the desktop loop's order (<see cref="GameLoop.LoadWorld"/> and what follows it): the scene
    /// read on a worker, <see cref="GameBoot.Boot"/>, the audio, and the active settings' shaders. Its timing goes to the log; the loading screen
    /// keeps drawing between the steps. A failed boot is logged and leaves the loop on its loading frames, so the screen shows how far it got.
    /// </summary>
    void BootWorld()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (!ReadScene()) return;
            host.BootHost.Boot(_context, interactive: true);
            host.Sound.AttachAudio();
            Console.WriteLine($"android   the world booted in {watch.Elapsed.TotalSeconds:0.0} s");
            PrecompileActiveShaders();
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the surface was closed");
            return;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"android   the world boot failed after {watch.Elapsed.TotalSeconds:0.0} s: {e}");
            return;
        }

        // The start has loaded: the loop's own frames take over the screen's exit (BeginWarm, whose warm-up the loading display alone measures,
        // lets it slide at once as on Metal) and draw the world under it.
        _worldBooted = true;
        host.Loader.EndLoadingFrames();
        host.Transitions.BeginWarm();
        // The loop's marker for what the boot decided about the title menu, with the two verdicts the desktop's boot answers silently.
        Console.WriteLine($"title     after boot: menu opens {host.OpensOnTitle(true)}, screens built {host.Player.FaithfulScreens is not null}" +
            " (the loop presents world frames only)");
        Console.WriteLine($"android   world ready after {watch.Elapsed.TotalSeconds:0.0} s: drawing game frames");
    }

    /// <summary>
    /// The scene the host reads itself, awaited with loading frames; false when it could not be read.
    /// </summary>
    bool ReadScene()
    {
        if (host.LoadScene is not { } readScene) return true;

        var watch = Stopwatch.StartNew();
        host.Loader.LoadingStep("scene");
        if (host.Loader.AwaitLoading(Task.Run(readScene)) is not { } loaded)
        {
            Console.Error.WriteLine("android   the world could not be read");
            return false;
        }

        host.Scene = host.OwnedScene = loaded;
        Console.WriteLine($"android   scene read in {watch.Elapsed.TotalSeconds:0.0} s");
        return true;
    }

    /// <summary>
    /// The active settings' cold shaders, compiled in parallel on workers under the loading screen with live progress (the desktop loop's step,
    /// on this loop's context); the disk cache already in the data folder answers what it holds.
    /// </summary>
    void PrecompileActiveShaders()
    {
        var watch = Stopwatch.StartNew();
        host.Loader.LoadingStep("shaders");
        int compiled = 0, total = 0;
        var work = Task.Run(() => WorldShaderPrecompile.PrecompileActive(_context, host.Gpu, host.Render, (done, count) =>
        {
            Volatile.Write(ref compiled, done);
            Volatile.Write(ref total, count);
        }));
        host.Loader.AwaitLoading(work, () =>
        {
            int count = Volatile.Read(ref total);
            if (count > 0) host.Loader.Screen?.Report(Volatile.Read(ref compiled) / (double)count, null);
        });
        Console.WriteLine($"android   shaders ready in {watch.Elapsed.TotalSeconds:0.0} s");
    }

    #endregion

    #region Frames

    /// <summary>
    /// Frames until the surface goes: the game's once the world booted, the loading screen's own while it waits or failed.
    /// </summary>
    void RunFrames()
    {
        double nextBeat = HeartbeatSeconds;
        double last = _clock.Elapsed.TotalSeconds;
        while (!surface.IsClosed)
        {
            TouchInputAdapter.Advance(host);
            double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(now - last, 0.25);
            last = now;

            if (_worldBooted) RunGameFrame(dt);
            else
            {
                // Not booted (still waiting, or the boot failed): the loading screen keeps animating until its window is gone.
                if (!host.Loader.LoadingFrame()) break;
                _frames++;
            }

            if (_clock.Elapsed.TotalSeconds >= nextBeat)
            {
                // A boot that overran several intervals lands all their beats at once: skip ahead to the next one.
                while (nextBeat <= _clock.Elapsed.TotalSeconds) nextBeat += HeartbeatSeconds;
                Console.WriteLine(_worldBooted
                    ? $"android   alive: {_frames} game frames, camera {host.Camera.Target.X:0}, {host.Camera.Target.Z:0}"
                    : $"android   alive: {_frames} loading frames drawn");
            }
            Thread.Sleep(FramePeriod);
        }
    }

    /// <summary>
    /// One frame of the booted world, the desktop loop's shape without the window's input and tools: the covered-frame counts, the session's
    /// ticks, what follows them between ticks, the camera from the rig, then the world drawn and presented.
    /// </summary>
    void RunGameFrame(double dt)
    {
        if (host.Transitions.Covered) host.Transitions.CoveredFrame(dt);
        host.Transitions.AdvanceSkyArrival(dt);
        host.Sound.UpdateAudio(dt);

        // The covered frames preserve the loaded world's exact time, as in GameLoop.AdvanceWorld.
        if (!host.Transitions.Covered) host.Session.Advance(dt);
        host.FrameRunner.StepBetweenTicks(dt);
        host.CameraSync.ApplyCamera(host.Session.CameraAt());
        host.BuildingSync.UpdateBuildings();

        DrawGameFrame();
        _frames++;
    }

    /// <summary>
    /// The world drawn into the presenter's backbuffer (the post chain finishes into it, as on the desktop), the loading screen over it while it
    /// exits, and the frame presented.
    /// </summary>
    void DrawGameFrame()
    {
        int width = (int)surface.Size.X, height = (int)surface.Size.Y;
        if (!_presenter.BeginFrame(width, height)) return;

        host.Gpu.Post!.Target = _presenter.Backbuffer!;
        host.FrameRunner.DrawWorld(width, height);

        if (host.Transitions.Covered && host.Loader.Screen is { } screen && _overlay is { } painter)
        {
            painter.Target = _presenter.Backbuffer;
            screen.Draw(width, height);
        }
        else host.Loader.Screen?.ReleaseWhenGone();

        _presenter.Present();
    }

    /// <summary>
    /// Frees the screen and its painter (the host's <see cref="LoadingHost.EndLoadingScreen"/>), the renderers, the presenter and its backbuffer,
    /// the context and the device, in that order (what the Vulkan display's dispose does); the surface reference itself is the host app's.
    /// </summary>
    void ShutDown()
    {
        host.Loader.EndLoadingScreen();
        host.Gpu?.Dispose();
        _presenter.Dispose();
        _context.Dispose();
        _device.Dispose();
        Console.WriteLine($"android   {_frames} frames in {_clock.Elapsed.TotalSeconds:0.0} s: shut down");
    }

    #endregion
}
