using System.Diagnostics;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;

namespace Meitou.Game.Host;

/// <summary>
/// The Android loop: the engine's Vulkan device on the surface the Activity hands over, its presenter, overlay and loading screen, and the world
/// boot behind that screen — the scene read, <see cref="GameBoot"/>, the audio and the shaders, then the session's ticks and the world's frames
/// until the run ends (docs/engine.md "GameHost keeps only its platform split"; the third loop after <see cref="GameLoop"/>'s window and the
/// Metal loop). Each frame draws the world, then the interface over it through the loading screen's painter — the boot's LoadUi builds the
/// screens and <see cref="CreateInterfacePainter"/> gives them their drawing — under the loading cover while it is up (docs/android-port.md).
/// Once the world has booted the loop survives the surface losses Android forces on a stopped Activity: with the window gone it <i>parks</i>
/// (swapchain and Vulkan surface down, frames, world ticks and sound all still) and goes on with the same world on the next window; only a
/// window that goes during the boot still ends it, through <see cref="LoadingHost.LoadingCancelledException"/>.
/// </summary>
sealed class AndroidGameLoop(GameHost host, IAndroidSurfaceHost surface)
{
    #region Run

    /// <summary>
    /// How often a frame is asked for between presents (the swapchain's FIFO waits the longer part).
    /// </summary>
    static readonly TimeSpan FramePeriod = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// The game frames' cap, read as the other loops read it: the launch flag's, else the config key the settings' Frame limit slider
    /// saves (a fresh phone config comes with the boot's own 30, <see cref="MobileProfile.ApplyFrameLimit"/>); the settings' slider moves it
    /// live, as the desktop's does. The presenter is
    /// vsync-locked, so the cap lands as whole refreshes between presents (<see cref="FrameWait"/>), never a busy spin.
    /// </summary>
    int _fpsLimit = host.GameOptions.FpsLimit ?? host.Config.FpsLimit;

    /// <summary>
    /// Seconds taken off the wait for a capped frame, so the wait ends just before its next frame is due and the swapchain's acquire rounds
    /// the present up to a whole refresh: the cap lands as a vsync multiple (<see cref="BackgroundPacing"/>'s pattern) at any panel rate,
    /// never beating against the FIFO.
    /// </summary>
    const double PresentTolerance = 0.004;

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
    /// The settings window over the game frames, as the desktop's and Metal's loops hold theirs (<see cref="CreateSettingsMenu"/>);
    /// null when no overlay came to build it with, which leaves the Options button logging its verdict as before.
    /// </summary>
    SettingsMenu? _settings;

    /// <summary>
    /// The frame limit as it was when the settings menu was made; <see cref="SaveSettings"/> writes the config's Frame limit only
    /// once it moved off this (<see cref="SettingsLink.SaveDisplayChoices"/>'s rule on the desktop).
    /// </summary>
    int _initialFpsLimit;

    /// <summary>
    /// The world booted: the loop draws game frames rather than the loading screen's own.
    /// </summary>
    bool _worldBooted;

    /// <summary>
    /// The game asked to end (the exit button): the frames stop and the app closes its window with the loop.
    /// </summary>
    bool _quit;

    /// <summary>
    /// The frames stand paused: the window went with the Activity stopped (<see cref="PauseForSurfaceLoss"/>) and no surface is attached;
    /// the engine, device and world live on untouched until the next window (<see cref="ResumeSurface"/>).
    /// </summary>
    bool _paused;

    /// <summary>
    /// The mixer's master gain as it was before the pause muted it (<see cref="PauseForSurfaceLoss"/>), put back by the resume.
    /// </summary>
    float _resumeGain = 1f;

    /// <summary>
    /// The frames drawn (for the log lines).
    /// </summary>
    long _frames;

    /// <summary>
    /// The loop's clock, from the start of <see cref="Run"/>; also the game frames' time.
    /// </summary>
    readonly Stopwatch _clock = new();

    /// <summary>
    /// Opens the device, shows the loading screen, boots the world behind it, draws frames until the run ends (the game's exit, or the host
    /// closing it — with the world booted, a lost surface only pauses them, never ends it), and releases the device; the exit code.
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

        // Audio starts on a worker as the device and world load (the desktop's OpenDisplay step); it logs its own reason when it cannot start.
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
    /// read on a worker, <see cref="GameBoot.Boot"/>, the audio, the interface's painter, and the active settings' shaders. Its timing goes to the
    /// log; the loading screen keeps drawing between the steps. A failed boot is logged and leaves the loop on its loading frames, so the screen
    /// shows how far it got.
    /// </summary>
    void BootWorld()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (!ReadScene()) return;
            host.BootHost.Boot(_context, interactive: true);
            host.Sound.AttachAudio();
            CreateInterfacePainter();
            host.Player.MobileUi = true;
            Ui.Mobile.MobileSlots.Attach(host.Config);
            // The user's choices into the live session - the desktop's GameLoop step this loop lacked, whose absence left the saved
            // Camera rotation speed (and the seeded camera, markers, fonts and tutorials) unapplied on the phone (user report 2026-12-30:
            // rotation felt unchanged). Sits where the desktop sits it: after the interface exists, before the graphics tier,
            // whose showcase menu reads the same session.
            SettingsLink.ApplyUserConfig(host, host.Player);
            ApplyMobileProfile();
            CreateSettingsMenu();
            ConnectScreenActions();
            Console.WriteLine($"android   the world booted in {watch.Elapsed.TotalSeconds:0.0} s");
            PrecompileActiveShaders();

            // The phone's boot has no command line, so the dev marker file names the agent control port instead
            // (AndroidDevHooks, docs/agent-playtest.md); the frames poll the socket it binds. Without the marker nothing binds,
            // as on a shipped build. The desktop and Metal loops sit InitControl at this same boot point, after the settings.
            if (AndroidDevHooks.Read() is { } devHooks)
                host.GameOptions.ControlPort = devHooks.ControlPort;
            host.AgentChannel.InitControl();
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
        // lets it slide at once as on Metal) and draw the world under it. The host is told first: from here on a surface that goes parks the
        // frames over the live world instead of ending the run (docs/android-port.md "APK host").
        surface.EngineBooted();
        _worldBooted = true;
        host.Loader.EndLoadingFrames();
        host.Transitions.BeginWarm();
        // The loop's marker for what the boot decided about the title menu, with the two verdicts the desktop's boot answers silently.
        Console.WriteLine($"title     after boot: menu opens {host.OpensOnTitle(true)}, screens built {host.Player.FaithfulScreens is not null}" +
            " (the interface draws over the world from the first game frame)");
        Console.WriteLine($"android   world ready after {watch.Elapsed.TotalSeconds:0.0} s: drawing game frames");
    }

    /// <summary>
    /// The interface's painter on the loading screen's overlay — the desktop loop's <c>CreateDebugTools</c> UI part without its
    /// debug panels and settings panel: <see cref="PlayerInterface.CreateUiPainter"/> makes the faithful painter and the HUD composer over the
    /// overlay the boot's LoadUi built screens for, the item icons connect, and the portrait bar gets the characters' atlas. With none of this the
    /// interface has states but no way to be drawn; the desktop calls the same steps between its boot and its shader precompile.
    /// </summary>
    void CreateInterfacePainter()
    {
        if (_overlay is not { } overlay) return;

        host.Player.CreateUiPainter(overlay, host.Assets.Find);
        if (host.Player.HudComposer is { } hudComposer) hudComposer.Config = host.Config;
        host.ItemIconFiles.ConnectItemIcons();
        if (host.Gpu.Characters is { } portraits)
        {
            var (atlas, sampled) = portraits.PortraitAtlas;
            host.Player.SetUiTexture(PortraitBar.PortraitTexture, atlas, sampled);
        }
    }

    /// <summary>
    /// A phone's graphics, part 2 of 2 (docs/android-port.md "Performance"): the Low tier through the preset tables
    /// (<see cref="MobileProfile.ApplyTier"/>), between the interface's painter and the shaders' precompile as the desktop applies its saved
    /// settings there, so the tier's shaders are the ones precompiled. Only this loop and a fresh config reach it: a desktop run and a config
    /// with saved graphics never do. Without the overlay the settings menu cannot be made, which is said in the log.
    /// </summary>
    void ApplyMobileProfile()
    {
        if (!MobileProfile.Applies(host.Config)) return;
        if (_overlay is not { } overlay)
        {
            Console.WriteLine("android   settings: the mobile tier is not applied: no overlay to build the settings menu with");
            return;
        }

        MobileProfile.ApplyTier(host, overlay);
    }

    /// <summary>
    /// The interface's actions — the other loops' screen-action hookup, whose absence left the title and menu buttons dead on the phone: the
    /// save, load, new game, feedback and main-menu requests go to the host; the exit button ends the run. The options button opens the settings
    /// window made by <see cref="CreateSettingsMenu"/>; where no overlay let that menu be made the tap says so in the log.
    /// </summary>
    void ConnectScreenActions()
    {
        host.Player.ScreenAction += OnScreenAction;
    }

    /// <summary>
    /// One action of the game's screens: the host takes its part (<see cref="HostInput.TakeScreenAction"/>); the run's end stops the frames and
    /// the app closes its window with them; the options button opens the settings window over the frames.
    /// </summary>
    void OnScreenAction(MyGuiEvent e)
    {
        var rest = host.Input.TakeScreenAction(e);
        if (rest == HostInput.ScreenActionRest.Options)
        {
            if (_settings is { } menu) menu.Visible = true;
            else Console.WriteLine("android   options: the phone has no settings menu to open: no overlay built it at boot");
        }
        else if (rest == HostInput.ScreenActionRest.Exit) _quit = true;
    }

    /// <summary>
    /// The phone's settings window, the desktop's own (<see cref="SettingsMenu"/>) — the absence the user's cog→Menu→Options found dead
    /// (2026-12-30): the title and menu screens' Options button only logged a verdict, and the drawer's Options tile stayed disabled, because
    /// this loop never made the menu <see cref="SettingsLink.Connect"/> hands out. It is built the way <see cref="MobileProfile.ApplyTier"/>
    /// builds its throwaway one (the live <see cref="SettingsPanel"/> over the loading screen's overlay), kept live and linked to the running
    /// game, and draws over the interface as the desktop's does. A fresh config's values are already the Low tier's from
    /// <see cref="ApplyMobileProfile"/>; a config the menu saved takes its own rows at boot, the desktop's order (the Metal loop's
    /// <c>ApplySavedSettings</c>' shape — sliders, switches, choices, then the saved preset — minus the display keys and the command line's
    /// run-only keys this loop's own command line never carries). Without the overlay there is no menu, as there is none to build the tier with.
    /// </summary>
    void CreateSettingsMenu()
    {
        if (_overlay is not { } overlay)
        {
            Console.WriteLine("android   options: the phone has no settings menu to open: no overlay to build it with");
            return;
        }

        var values = WorldFrame.CreateSettingsPanel(overlay, host.Gpu, host.Render,
            switches: WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render));
        _settings = new SettingsMenu(host.Player, values, host.Session.Bindings, SaveSettings,
            new Slider("Frame limit", 0, 360, () => _fpsLimit, v => _fpsLimit = (int)MathF.Round(v), "0",
                Text: v => v <= 0 ? "Unlimited" : $"{v:0} fps"), host.Config);
        SettingsLink.Connect(_settings, host);
        host.AgentChannel.SettingsPanel = _settings;
        _initialFpsLimit = _fpsLimit;

        if (MobileProfile.Applies(host.Config))
        {
            Console.WriteLine(_settings.Tiers.StartLine());
            return;
        }

        ApplySavedGraphics(values);
        SettingsLink.ApplyUserConfig(host, host.Player);   // the rows just set into the live session, the boot's own step and order
    }

    /// <summary>
    /// A config the settings menu saved gets its graphics back at the boot, in the desktop's order: the saved slider values, then the switches,
    /// then the technique choices the launcher's keys stand for, then the saved preset over what none of those claimed. Android's command line
    /// names no graphics and it has no display rows, so nothing is kept off the preset the way the desktop's run-only and display keys are.
    /// </summary>
    void ApplySavedGraphics(SettingsPanel values)
    {
        foreach (var slider in values.Sliders.Where(s => !WorldFrame.ChoiceSliders.Contains(s.Label)))
            if (host.Config.Graphics.TryGetValue(slider.Label, out float value))
                slider.Set(Math.Clamp(value, slider.Min, slider.Max));

        foreach (var toggle in values.Toggles)
            if (!LookPresets.HiddenSwitch(toggle.Label) && host.Config.Graphics.TryGetValue(SettingsMenu.SwitchKeyPrefix + toggle.Label, out float value))
                toggle.Set(value >= 0.5f);

        foreach (var choice in values.Sliders.Where(s => WorldFrame.ChoiceSliders.Contains(s.Label)))
            if (host.Config.Graphics.TryGetValue(choice.Label, out float value))
                choice.Set(Math.Clamp(value, choice.Min, choice.Max));

        _settings!.Tiers.ApplySavedPreset();
        Console.WriteLine(_settings.Tiers.StartLine());
    }

    /// <summary>
    /// What closing the settings window writes, the desktop's <c>SaveSettings</c> part the phone has: the mods' Lua settings, the sliders and
    /// switches into <see cref="UserConfig.Graphics"/>, the kept preset, the frame limit once the slider moved, and the key bindings. The
    /// desktop's display choices (vsync, full screen) and its command-line run-only keys have no phone part; the config's UiMode does not
    /// either, as the app runs Faithful whatever it holds.
    /// </summary>
    void SaveSettings()
    {
        host.Modding.FlushLuaSettings();
        if (_fpsLimit != _initialFpsLimit) host.Config.FpsLimit = _initialFpsLimit = _fpsLimit;

        foreach (var slider in _settings!.Sliders) host.Config.Graphics[slider.Label] = slider.Get();
        foreach (var toggle in _settings.Toggles)
            host.Config.Graphics[SettingsMenu.SwitchKey(toggle.Label)] = toggle.Get() ? 1 : 0;
        _settings.Tiers.SavePreset();

        host.Config.Bindings = host.Session.Bindings.ToDictionary();
        host.Config.ModBindings = host.Session.Bindings.ModChanges(host.Config.ModBindings);
        host.Config.Save();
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
    /// Frames until the game asks to end or the run is closed: the game's once the world booted, the loading screen's own while it waits or
    /// failed. A booted loop outlives the window — while no surface is attached it pauses (<see cref="PauseForSurfaceLoss"/>) and waits on
    /// the host, then draws on to the next one as if never interrupted.
    /// </summary>
    void RunFrames()
    {
        Console.WriteLine($"android   frames: vsync FIFO, limit {(_fpsLimit > 0 ? $"{_fpsLimit} fps" : "none")}");
        double nextBeat = HeartbeatSeconds;
        double last = _clock.Elapsed.TotalSeconds;
        while (!_quit && !surface.IsClosed)
        {
            if (!surface.HasSurface)
            {
                PauseForSurfaceLoss();
                surface.WaitForSurfaceChange(FramePeriod);
                continue;
            }

            if (_paused)
            {
                ResumeSurface();
                last = _clock.Elapsed.TotalSeconds;   // the paused stretch is no world time: the next frame spends none of it
            }

            TouchInputAdapter.Advance(host);
            ImeInputAdapter.Advance(host);   // the soft keyboard's text in, the edit focus out (docs/android-port.md "Soft keyboard")
            double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(now - last, 0.25);
            last = now;

            double? gameFrame = _worldBooted ? now : null;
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

            Thread.Sleep(FrameWait(gameFrame));
        }
    }

    /// <summary>
    /// The window went with the Activity stopped (Android destroys every surface on stop): the loop lets go of the window and stops, and
    /// the engine, device and world live on — what a phone game's background is. The swapchain and Vulkan surface go (the presenter
    /// remarke both for the next window), everything held in the way of input lets go (the desktop's focus-loss step), the mixer goes
    /// silent (the world would else be heard ticking behind the home screen), and the host is told the window may be released. The world
    /// is not ticked: no frame is run while paused.
    /// </summary>
    void PauseForSurfaceLoss()
    {
        if (_paused) return;
        _paused = true;

        _presenter.DropSwapchain();
        _device.ReplaceSurface(default);   // nothing of Vulkan names the window after this: the host may release it
        if (host.Sound.Audio is { } audio)
        {
            _resumeGain = audio.Player.Gain;
            audio.Player.Gain = 0f;
        }

        host.Player.Highlight.CancelHold();
        host.Input.CancelSharedPress();
        host.Session.Input.ReleaseAll();

        Console.WriteLine("android   surface lost: frames paused, the world stands still");
        surface.SurfaceReleased();
    }

    /// <summary>
    /// A window came back under the paused loop: its Vulkan surface is made on the still-live device and the presenter remarke its
    /// swapchain at the next frame; the mixer hears again. No boot happened and none is owed — this is the same world the player left.
    /// </summary>
    void ResumeSurface()
    {
        _device.ReplaceSurface(surface.CreateSurface(_device.Instance));
        if (host.Sound.Audio is { } audio) audio.Player.Gain = _resumeGain;

        _paused = false;
        Console.WriteLine($"android   surface back: {surface.Size.X:0}x{surface.Size.Y:0}, the same world draws again (no boot)");
    }

    /// <summary>
    /// The wait before the next frame: <see cref="FramePeriod"/> between free frames (the swapchain's FIFO holds the longer part), and the rest
    /// of the capped frame's span when the game frames are capped. The span counts from the frame's start, so a frame that ran past it waits
    /// nothing (the cap never falls behind to catch up) and a cheap frame ends <see cref="PresentTolerance"/> before the span's end, where the
    /// swapchain's acquire rounds its present up to a whole refresh.
    /// </summary>
    TimeSpan FrameWait(double? gameFrameStart)
    {
        if (gameFrameStart is not double start || _fpsLimit <= 0) return FramePeriod;

        double remaining = start + 1.0 / _fpsLimit - PresentTolerance - _clock.Elapsed.TotalSeconds;
        return remaining > FramePeriod.TotalSeconds ? TimeSpan.FromSeconds(remaining) : FramePeriod;
    }

    /// <summary>
    /// One frame of the booted world, the desktop loop's shape without the window's input and tools: the covered-frame counts, the session's
    /// ticks, what follows them between ticks, the camera from the rig, then the world drawn, the interface over it, and the frame presented.
    /// </summary>
    void RunGameFrame(double dt)
    {
        if (host.Transitions.Covered) host.Transitions.CoveredFrame(dt);
        host.Transitions.AdvanceSkyArrival(dt);
        host.Sound.UpdateAudio(dt);

        // The covered frames preserve the loaded world's exact time, as in GameLoop.AdvanceWorld.
        if (!host.Transitions.Covered) host.Session.Advance(dt);
        host.FrameRunner.StepBetweenTicks(dt);
        // The character editor's steps of the desktop's PlaceSceneCameras: a new game opens the creation editor once its world is there,
        // the editor moves the session's own camera (applied below), and closing it owes the world a warm-up tick.
        host.CharacterEditor.EditorCamera();
        host.CharacterEditor.OpenPendingEditor();
        host.CharacterEditor.ResumeAfterCreation();
        host.AgentChannel.PollControl();   // the agent socket, its queue and the deferred replies, the desktop's and Metal's once-a-frame step
        // The desktop's MoveCamera opens with this: a timed `camera ... --over` move is eased by the tick, which ends it and replies to the
        // command. Left out, the move never advanced or answered and every later command queued behind the unanswered one (docs/android-port.md).
        host.AgentWorld.ControlCameraMoveTick();
        host.CameraSync.ApplyCamera(host.Session.CameraAt());
        // The desktop's PlaceSceneCameras' title step: it holds the title's swap of the character source (and the rest of the title's view),
        // and running it every frame is what hands them back to the gameplay when the title closes. Without it the game drew the title's
        // staged characters — parked far outside the world — and none of the world's.
        host.TitleScreen.ApplyTitleCamera();
        host.BuildingSync.UpdateBuildings();

        DrawGameFrame();
        _frames++;
    }

    /// <summary>
    /// The world drawn into the presenter's backbuffer (the post chain finishes into it, as on the desktop), the interface over it, the loading
    /// screen over both while it is up, and the frame presented.
    /// </summary>
    void DrawGameFrame()
    {
        int width = (int)surface.Size.X, height = (int)surface.Size.Y;
        if (!_presenter.BeginFrame(width, height)) return;

        // The desktop frame's UpdateView before the interface draws: the picking view, the camera's eye and the size the interface projects with.
        // Without it the name tags' range check saw the eye at the origin and Project an identity matrix, so every tag fell outside the
        // original's tag range (docs/android-port.md "Name tags").
        host.CameraSync.UpdateView(width, height);
        host.CameraSync.ViewAspect = width / (float)Math.Max(height, 1);

        host.Gpu.Post!.Target = _presenter.Backbuffer!;
        host.FrameRunner.DrawWorld(width, height);

        // The feedback form's screenshot frame (FeedbackCapture): the interface arranges itself without the menus and dialogs while the flag
        // stands, exactly as on the desktop; the picture is read back off the backbuffer below and the form opens with it.
        bool feedbackShot = host.FeedbackCapture.FeedbackShotRequested;
        host.Player.FeedbackPanel.ShotWithoutMenus = feedbackShot;

        // The painter's target is the backbuffer for the whole frame: the desktop's own path (its PrepareTargets' uiTarget) when nothing needs
        // the world under the interface in a layer of its own — no frame generation, HDR output or clean screenshots here.
        if (_overlay is { } painter)
        {
            painter.Target = _presenter.Backbuffer;
            DrawInterface(painter, width, height);
            // The settings window over the interface, as the desktop draws its panel after the HUD — and not into the feedback form's
            // screenshot, which the desktop strips its own menus from too.
            if (!feedbackShot && host.Player.UiVisible) _settings?.Draw(width, height);
        }

        if (host.Transitions.Covered && host.Loader.Screen is { } screen && _overlay is not null)
        {
            screen.Draw(width, height);
        }
        else host.Loader.Screen?.ReleaseWhenGone();

        byte[]? shotPicture = feedbackShot ? FramebufferCapture.ReadPicture(_context, _presenter.Backbuffer!, width, height) : null;
        _presenter.Present();

        if (feedbackShot)
        {
            host.Player.FeedbackPanel.ShotWithoutMenus = false;
            host.FeedbackCapture.FeedbackCaptured(shotPicture, width, height);
        }
    }

    /// <summary>
    /// The game's interface over the drawn world — the desktop's <c>DrawInterface</c> and its <c>DrawHud</c> step, without the
    /// debug panels, settings panel, cinema and photo tools Android has no keys for. The same showing rule (under the cover only the title's own
    /// warm-up and the screen's exit draw it), the once-a-frame steering steps that keep hover and the world's press current, then the draw
    /// itself, which flushes the painter; the sandbox's and the battle's own panels follow it as on the desktop.
    /// </summary>
    void DrawInterface(DebugOverlay painter, int width, int height)
    {
        bool covered = host.Transitions.Covered;
        bool revealing = host.Loader.Screen is { Exiting: true } && host.Transitions.ActiveSceneLoad is null && !host.Transitions.Warming
            && host.Transitions.SkyArrival is null;
        bool warmTitleUi = host.Transitions.Warming && host.Player.TitleOpen && host.Transitions.SkyArrival is null;
        host.Player.UiVisible = (!covered || revealing || warmTitleUi) && !host.GameOptions.NoPopulation;

        if (!covered && !host.GameOptions.NoPopulation)
        {
            host.Input.UpdateSharedPress();
            host.Player.Steer();
        }
        host.Player.MoveMarker.FadeMarker();

        if (!host.Player.UiVisible) return;
        host.Player.Draw(painter, width, height);
        if (host.Sandbox.IsSandbox) host.Sandbox.DrawSandbox(painter, width, height);
        if (host.Battle.IsBattle) host.Battle.DrawBattleCounter(painter, width, height);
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
