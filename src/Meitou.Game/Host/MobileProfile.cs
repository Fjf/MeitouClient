using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;

namespace Meitou.Game.Host;

/// <summary>
/// The Android boot's graphics profile (docs/android-port.md "Performance"): the <see cref="QualityTiers.LowPreset">Low quality tier</see>,
/// applied through the preset tables themselves, with the start-up-only keys the tier tables cannot carry. It applies to a fresh or reset
/// config (<see cref="Applies"/>, the one the desktop starts at High) and is session-only as to graphics: nothing here reads or writes
/// <c>meitou.user.json</c>'s graphics, and the game's settings menu can still change and save everything it always could. The keys it persists are the
/// frame cap, the camera's turn and pan rates and the interface scale (<see cref="ApplyFrameLimit"/>, <see cref="ApplyCameraRotateSpeed"/>,
/// <see cref="ApplyCameraMoveSpeed"/>, <see cref="ApplyInterfaceScale"/>), which are not graphics and must outlive the boot to be editable.
/// These entry points sit on paths only the Android host reaches
/// (<see cref="AndroidEngine"/>, <see cref="AndroidGameLoop"/>), so a desktop run cannot change.
/// </summary>
static class MobileProfile
{
    /// <summary>
    /// The wave resolution a phone starts with, the texels a side of each wind-wave map (<c>--water-waves 128</c>, WaveWorks' Normal): the
    /// CPU FFT is one phone core's worth of work a step at the default 256² (Observed on an S25: 31.8 ms of pooled CPU per step), and no
    /// tier lowers it — on desktop its cost stays within the noise (<see cref="QualityTiers.OutsideTiers"/>). Low draws the game's water,
    /// so no step runs; the value stands ready for a player who turns Meitou's water on.
    /// </summary>
    const int MobileWaveResolution = 128;

    /// <summary>
    /// The water grid a phone starts with (<c>--water-grid 256</c>): the Low tier's own value for the start-up-read
    /// <see cref="WorldFrame.WaterGridSlider"/> (<see cref="QualityTiers.PresetSliders"/>), set before the world loads because the water is
    /// made once with it and the tier is applied after (the desktop's <c>Program</c> reads the saved sizes the same way).
    /// </summary>
    const int MobileWaterGrid = 256;

    /// <summary>
    /// The frame limit a fresh phone config starts with: 30 fps. The Low tier's phone render reaches the panel's full rate in easy scenes, and every
    /// frame past 30 is energy spent on pictures no one can use — the phone's own heat and battery cost (its title run at ~1.5 A and 42 °C skin,
    /// Observed 2026-12-29, docs/android-port.md "Performance"). The cap rides the settings' Frame limit slider's own key
    /// (<see cref="UserConfig.FpsLimit"/>), so the phone's future settings menu edits the boot's default and an explicit value always wins.
    /// </summary>
    const int MobileFrameFps = 30;

    /// <summary>
    /// The value <see cref="UserConfig.FpsLimit"/> holds on a config whose Frame limit no one moved: the default of a freshly built config
    /// itself, so the phone's cap never rewrites a chosen value (and an explicit 150 reads as untouched).
    /// </summary>
    static readonly int DesktopFrameFps = new UserConfig().FpsLimit;

    /// <summary>
    /// The camera turn rate a fresh phone config starts with: the game's <see cref="Data.World.KenshiCamera.DefaultRotateSpeed">6</see> tripled. The
    /// twist feed tops out at one rotate-key hold a frame, so a wrist turning faster than ~0.9° a frame already ran the camera at the key's own pace and
    /// no feeding rule could catch up (the pace's own history: 0.9° per hold, then 0.72°, then 0.48°, with the user still asking for more); the camera's
    /// degrees per key-second is the only lever left, and the slider carries it to 50. The phone took it to 12 on the report "make rotation 2x faster" of
    /// 2026-12-30, and to 18 on the same day's felt-good follow-up "another 50% faster". A finger's twist is range-limited where a mouse stroke is not,
    /// which is why the phone raises the game's rate rather than the desktop. The key is the settings' own Camera rotation speed
    /// (<see cref="UserConfig.CameraRotateSpeed"/>), so the menu edits the boot's default and an explicit value wins.
    /// </summary>
    const float MobileCameraRotateSpeed = 3 * Data.World.KenshiCamera.DefaultRotateSpeed;

    /// <summary>
    /// The rate the phone's first doubling shipped with, kept so a config still holding it reads as untouched and rides up to
    /// <see cref="MobileCameraRotateSpeed"/>; a value the settings menu or a launch flag set to anything else stays.
    /// </summary>
    const float EarlierMobileCameraRotateSpeed = 2 * Data.World.KenshiCamera.DefaultRotateSpeed;

    /// <summary>
    /// The value <see cref="UserConfig.CameraRotateSpeed"/> holds on a config whose Camera rotation speed no one moved, same rule as <see cref="DesktopFrameFps"/>.
    /// </summary>
    static readonly float DesktopCameraRotateSpeed = new UserConfig().CameraRotateSpeed;

    /// <summary>
    /// The camera pan rate a fresh phone config starts with: the game's <see cref="Data.World.KenshiCamera.DefaultMoveSpeed">500</see> raised to 700, the
    /// same story as <see cref="MobileCameraRotateSpeed"/> one axis over - the pan feed presses the move actions' keys with no analog speed of its own, so
    /// the Camera movement speed (the settings' own key) is the lever. The phone took it to the range's end 1000 on "make pan speed 2x faster" of
    /// 2026-12-30 and back down a fifth of the way on the same day's "a bit too fast ... 30 % slower", the turn meanwhile found good at 18.
    /// </summary>
    const float MobileCameraMoveSpeed = 1.4f * Data.World.KenshiCamera.DefaultMoveSpeed;

    /// <summary>
    /// The rate the phone's first pan doubling shipped with, kept so a config still holding it reads as untouched and rides down to
    /// <see cref="MobileCameraMoveSpeed"/>; a value the settings menu or a launch flag set to anything else stays.
    /// </summary>
    const float EarlierMobileCameraMoveSpeed = 2 * Data.World.KenshiCamera.DefaultMoveSpeed;

    /// <summary>
    /// The interface scale a fresh phone config starts with: 0.8 of the setting's plain 100%. The phone's factor
    /// (<see cref="PlayerInterface.MobileUiScale"/>) rides on top, so everything the setting paints — every faithful window, dialog and title
    /// screen, the layout texts and the frame's minimum text size — shrinks together: the user's 2026-12-30 ask after the inventory opened cut
    /// off at the screen's edges while the character sheet, painted at 0.8 then, "fits the phone perfectly". The corner cluster's own finger
    /// sizes ride no setting (docs/android-port.md "Mobile HUD"). Font size stays untouched: it is the text's pixel offset, not a multiplier,
    /// and every text that follows the interface scale already shrinks with this one key. The key is the settings' own Interface scale
    /// (<see cref="UserConfig.InterfaceScale"/>), so the menu shows and edits the boot's default and an explicit value always wins.
    /// </summary>
    const float MobileInterfaceScale = 0.8f;

    /// <summary>
    /// The value <see cref="UserConfig.InterfaceScale"/> holds on a config whose Interface scale no one moved, same rule as
    /// <see cref="DesktopFrameFps"/>: the phone has never shipped another default here, so the desktop's reads as nobody's choice.
    /// </summary>
    static readonly float DesktopInterfaceScale = new UserConfig().InterfaceScale;

    /// <summary>
    /// Whether the profile applies to <paramref name="config"/>: no graphics saved at all — the fresh or reset config the desktop would
    /// start at High (<see cref="QualityTiers.SavedPresetIndex"/>). A config with saved graphics keeps the desktop's behaviour.
    /// </summary>
    internal static bool Applies(UserConfig config) => QualityTiers.SavedPresetIndex(config) == QualityTiers.HighPreset;

    /// <summary>
    /// The profile's start-up keys, on <paramref name="world"/> before the world loads: the water's sizes (made once with them) and the
    /// Meitou cloud switches held Faithful — the cloud switches are the look's, so no tier lowers them, and the volumetric raymarch is the
    /// heaviest work the Low tier leaves running on a phone. These are the values <c>--water-waves</c>, <c>--water-grid</c> and
    /// <c>--faithful clouds,cloudshadows</c> set on the desktop, applied as the same session-only choices.
    /// </summary>
    internal static void ApplyStartupKeys(WorldOptions world)
    {
        world.WaterOcean = MobileWaveResolution;
        world.WaterGrid = MobileWaterGrid;
        world.MeitouClouds = false;
        world.CloudShadows = false;
        Console.WriteLine($"android   settings: start-up keys — water waves {MobileWaveResolution}, water grid {MobileWaterGrid}, clouds faithful");
    }

    /// <summary>
    /// The phone's frame cap on a fresh config: the Frame limit key set to <see cref="MobileFrameFps"/> and saved through the same
    /// <see cref="UserConfig.Save"/> the settings slider uses, so a later menu shows and edits the boot's default and an explicit value
    /// always wins (the key moves off the desktop default once either the boot or the player has touched it). It does not touch the saved
    /// graphics (<see cref="Applies"/> stays true), so the tier and start-up keys keep applying.
    /// </summary>
    internal static void ApplyFrameLimit(UserConfig config)
    {
        if (config.FpsLimit != DesktopFrameFps) return;

        config.FpsLimit = MobileFrameFps;
        config.Save();
        Console.WriteLine($"android   settings: frame limit {MobileFrameFps} saved for the phone");
    }

    /// <summary>
    /// The phone's camera turn rate on a fresh config: the Camera rotation speed key set to <see cref="MobileCameraRotateSpeed"/> and saved as
    /// <see cref="ApplyFrameLimit"/> saves the cap, so the settings menu shows and edits the boot's default and an explicit value always wins
    /// (a config still at the desktop's default or at the phone's earlier shipped default counts as nobody's choice, see
    /// <see cref="EarlierMobileCameraRotateSpeed"/>).
    /// </summary>
    internal static void ApplyCameraRotateSpeed(UserConfig config)
    {
        if (config.CameraRotateSpeed != DesktopCameraRotateSpeed && config.CameraRotateSpeed != EarlierMobileCameraRotateSpeed) return;

        config.CameraRotateSpeed = MobileCameraRotateSpeed;
        config.Save();
        Console.WriteLine($"android   settings: camera rotation speed {MobileCameraRotateSpeed} saved for the phone");
    }

    /// <summary>
    /// The phone's camera pan rate on a fresh config: the Camera movement speed key set to <see cref="MobileCameraMoveSpeed"/> and saved as
    /// <see cref="ApplyFrameLimit"/> saves the cap. Unset (the key seeds from the install's own camera speed) or at the game's default or at the phone's
    /// earlier shipped default reads as nobody's choice, see <see cref="EarlierMobileCameraMoveSpeed"/>; anything else the install or the menu set stays.
    /// </summary>
    internal static void ApplyCameraMoveSpeed(UserConfig config)
    {
        if (config.CameraMoveSpeed is { } speed && speed != Data.World.KenshiCamera.DefaultMoveSpeed && speed != EarlierMobileCameraMoveSpeed) return;

        config.CameraMoveSpeed = MobileCameraMoveSpeed;
        config.Save();
        Console.WriteLine($"android   settings: camera movement speed {MobileCameraMoveSpeed} saved for the phone");
    }

    /// <summary>
    /// The phone's interface scale on a fresh config: the Interface scale key set to <see cref="MobileInterfaceScale"/> and saved as
    /// <see cref="ApplyFrameLimit"/> saves the cap, so the settings menu shows and edits the boot's default and an explicit value always
    /// wins (the phone has shipped no other default, so the desktop's reads as nobody's choice, see <see cref="DesktopInterfaceScale"/>).
    /// </summary>
    internal static void ApplyInterfaceScale(UserConfig config)
    {
        if (config.InterfaceScale != DesktopInterfaceScale) return;

        config.InterfaceScale = MobileInterfaceScale;
        config.Save();
        Console.WriteLine($"android   settings: interface scale {MobileInterfaceScale:0.##} saved for the phone");
    }

    /// <summary>
    /// The Low tier, through the preset tables themselves: an off-screen settings menu (the settings showcase's own route,
    /// <see cref="QualityTiers.ShowcaseTier"/>) writes the tier's sliders and switches into the live options, as the Tab panel does on the
    /// desktop, and nothing is saved. Its switches take effect at once; the water's sizes came with the start-up keys
    /// (<see cref="ApplyStartupKeys"/>), and the tier's own anti-aliasing row — the game's FXAA at native scale,
    /// <see cref="LowTierSliders"/> — ends the temporal chain and its per-frame motion passes.
    /// </summary>
    internal static void ApplyTier(GameHost host, DebugOverlay overlay)
    {
        var values = WorldFrame.CreateSettingsPanel(overlay, host.Gpu, host.Render,
            switches: WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render));
        var menu = new SettingsMenu(host.Player, values, host.Session.Bindings, () => { },
            new Slider("Frame limit", 0, 360, () => 0, _ => { }, "0"), host.Config)
        { NoDiskWrites = true, ModFolders = host.Modding.EnabledModFolders };

        menu.Tiers.ShowcaseTier(QualityTiers.LowPreset);
        Console.WriteLine(menu.Tiers.StartLine());
        Console.WriteLine($"android   settings: tier {QualityTiers.PresetNames[QualityTiers.LowPreset]} applied for the phone");
    }
}
