using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;

namespace Meitou.Game.Host;

/// <summary>
/// The Android boot's graphics profile (docs/android-port.md "Performance"): the <see cref="QualityTiers.LowPreset">Low quality tier</see>,
/// applied through the preset tables themselves, with the start-up-only keys the tier tables cannot carry. It applies to a fresh or reset
/// config (<see cref="Applies"/>, the one the desktop starts at High) and is session-only: nothing here reads or writes
/// <c>meitou.user.json</c>'s graphics, and the game's settings menu can still change and save everything it always could. Both entry points
/// sit on paths only the Android host reaches (<see cref="AndroidEngine"/>, <see cref="AndroidGameLoop"/>), so a desktop run cannot change.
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
