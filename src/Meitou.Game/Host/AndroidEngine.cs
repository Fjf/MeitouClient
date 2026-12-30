using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Modding;

namespace Meitou.Game.Host;

/// <summary>
/// The Android entry (the app's <c>MainActivity</c> calls it on its render thread once the surface exists; it reads like <c>Program.Run</c> with
/// the desktop's one-shot modes, console and prompt cut away). Public because the app is its own assembly and everything below — the host, the
/// options and the settings — is the engine's own: the app passes only the surface, and the environment it sets in process before the call:
/// <c>KENSHI_PATH</c> (where the app's staged content sits), <c>MEITOU_DATA_DIR</c> (the writable data folder) and <c>MEITOU_LOG_NAME</c>.
/// </summary>
public static class AndroidEngine
{
    /// <summary>
    /// Boots the engine on <paramref name="surface"/> and draws on this thread until the run ends: the game's own exit, the app's teardown, or a
    /// window lost before the world booted; the exit code (1 when the staged content is not a Kenshi install). After the boot, the window coming
    /// and going only pauses the frames (AndroidGameLoop.RunFrames). A fault is logged and thrown to the app's thread.
    /// </summary>
    public static int Run(IAndroidSurfaceHost surface)
    {
        GameConsole.StartLog();
        Console.WriteLine($"android   engine start, base {AppContext.BaseDirectory}");

        var install = GameInstall.Locate();
        if (install is null)
        {
            Console.Error.WriteLine($"{GameInstall.EnvironmentVariable} names no Kenshi folder with data/gamedata.base: stage the game data first.");
            return 1;
        }

        Console.WriteLine($"install   {install.Root}");
        Loc.Use(install);
        var config = UserConfig.Load();

        var size = surface.Size;
        var game = new GameOptions
        {
            UiMode = Meitou.Data.Ui.UiMode.Faithful,   // the faithful loading screen needs only the staged font (M2)
            NoPrecompile = true,                      // JIT warm-up is heavy under emulation and waits for code mods (M2b decides it)
            ControlPort = 48410,                      // TEMP-QA: the agent socket for the emulator punch-list (adb forward), not for commit
        };
        var world = new Rendering.Frame.WorldOptions { Width = (int)size.X, Height = (int)size.Y, SizeGiven = true };

        // A phone's graphics, part 1 of 2 (docs/android-port.md "Performance"): the start-up keys, on a fresh config before the world
        // loads (the water is made once with its sizes and the clouds fold into the shaders' variants). The tier itself follows after the
        // boot, where the settings reach the renderers (AndroidGameLoop.BootWorld); a saved config keeps the desktop's plain default boot.
        // The frame cap, the camera turn rate and the camera pan rate ride the same fresh-config gate but persist (AndroidGameLoop presents
        // vsync-locked and waits to the cap; the two camera speeds are the twist feed's and the pan feed's camera degrees per key-second),
        // and so does the interface scale (the whole faithful UI at the phone's 0.8, docs/android-port.md "Mobile HUD").
        if (MobileProfile.Applies(config))
        {
            MobileProfile.ApplyStartupKeys(world);
            MobileProfile.ApplyFrameLimit(config);
            MobileProfile.ApplyCameraRotateSpeed(config);
            MobileProfile.ApplyCameraMoveSpeed(config);
            MobileProfile.ApplyInterfaceScale(config);
        }
        Console.WriteLine($"android   window {world.Width}x{world.Height}, data folder {DataFolder.Root}");

        // The world's files as the desktop's RunGame gives them to the host: the data phase for the game database, and the scene the loop
        // reads itself behind its loading screen (GameLoop.LoadWorld, AndroidGameLoop.BootWorld).
        var dataPhase = new ModDataPhase(install, includeServerOnly: true, pluginsDirectory: game.EffectivePluginsDir());
        var host = new GameHost(install, null!, new AssetLocator(install), world, game, config, null)
        {
            DataPhase = dataPhase,
            LoadScene = () => WorldFrame.Load(install, world, null, dataPhase.LoadData),
        };
        return host.RunExternalSurface(surface);
    }
}
