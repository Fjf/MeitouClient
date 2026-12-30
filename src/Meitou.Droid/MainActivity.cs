using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Java.Interop;
using Environment = System.Environment;

namespace Meitou.Droid;

/// <summary>
/// The only Activity and the launcher: full-screen landscape in either direction the phone is turned (<c>SensorLandscape</c>), the screen kept
/// on, one SurfaceView filling the window. The engine lives with that surface — booted on its surfaceCreated, stopped before its
/// surfaceDestroyed, its swapchain remade for surfaceChanged — and runs on a thread of its own (<see cref="AndroidRenderLoop"/>). The app
/// itself only sets the engine's environment (<see cref="PrepareEngine"/>), hands the surface over and closes with the game's own exit; the
/// menus and controls are the engine's. The other landscape direction is a 180° turn at the same surface size: the compositor rotates the
/// presented frames and pre-rotates the touches, so the engine sees one unchanged surface and needs nothing of its own for the flip.
/// </summary>
[Activity(Label = "Meitou", MainLauncher = true, Theme = "@android:style/Theme.Material.Light.NoActionBar.Fullscreen",
    ScreenOrientation = ScreenOrientation.SensorLandscape, ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public sealed partial class MainActivity : Activity, ISurfaceHolderCallback
{
    /// <summary>
    /// The logcat tag the engine's console lines carry.
    /// </summary>
    const string LogTag = "Meitou";

    /// <summary>
    /// The Java <c>WindowInsets.Type</c> bit for the navigation bars, as the insets controller's hide and show take the raw mask.
    /// </summary>
    const int NavigationBarsType = 2;

    /// <summary>
    /// The engine thread over the surface; null between surfaceDestroyed and the next surfaceCreated.
    /// </summary>
    AndroidRenderLoop? _loop;

    /// <summary>
    /// Sets up the window (keep-screen-on over the full-screen theme) and the one SurfaceView whose holder the Activity watches, with the
    /// IME's hidden edit field over it (<see cref="SetTextInputContent"/>).
    /// </summary>
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        PrepareEngine();
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen);

        var view = new SurfaceView(this);
        view.Holder!.AddCallback(this);
        SetTextInputContent(view);
    }

    /// <summary>
    /// The bars stay hidden while the game owns the screen. The first focus arrives with the content attached — before it the window has no
    /// decor view, and its insets controller (the crash this placement avoids) does not exist yet.
    /// </summary>
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (!hasFocus) return;

        GoImmersive();
        RestoreIme();
    }

    /// <summary>
    /// The screen turned while the game owns it (the Activity declares it handles orientation and screen-size changes, so none recreates it): the
    /// system can bring the bars back with the new configuration, so the hiding is re-asserted as on focus. A 180° turn between the two landscape
    /// directions changes no surface size, so nothing else needs doing — the compositor rotates the frames and the touches with them.
    /// </summary>
    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        GoImmersive();
    }

    /// <summary>
    /// Hides the navigation bar and draws under it, so nothing of the game's corner controls sits under the system's buttons (the corner
    /// hotkey discs reach the screen's edge). A swipe still shows the bars for a moment (the sticky behaviour), and the game takes their
    /// whole strip meanwhile. API 30 uses the insets controller; before it, the decor's sticky-immersive visibility flags.
    /// </summary>
    void GoImmersive()
    {
        if (Window is not { } window) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            GoImmersive30(window);
            return;
        }

        GoImmersiveLegacy(window);
    }

    /// <summary>
    /// Before API 30: the decor's sticky-immersive visibility flags (the insets controller does not exist yet).
    /// </summary>
    void GoImmersiveLegacy(Window window)
    {
#pragma warning disable CA1422   // obsoleted at 30, where GoImmersive takes the controller path instead; the guard there is deliberate
        window.DecorView.SystemUiFlags = SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky;
#pragma warning restore CA1422
    }

    /// <summary>
    /// From API 30: the insets controller hides the navigation bar with sticky re-show. Drawing under the bars needs the decor call below 35,
    /// where it became the default and the call itself was obsoleted (the version check is the guard).
    /// </summary>
    [SupportedOSPlatform("android30.0")]
    void GoImmersive30(Window window)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422   // obsoleted at 35, which draws under the bars by default; guarded by the line above
            window.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
        }

        var controller = window.InsetsController;
        if (controller is null) return;

        controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        controller.Hide(NavigationBarsType);
    }

    /// <summary>
    /// The surface exists: its ANativeWindow starts the engine thread, which boots the device and the loading screen on it. The game ending on
    /// its own (its exit button) closes the Activity too; a teardown the Activity drives never reaches that notice.
    /// </summary>
    public void SurfaceCreated(ISurfaceHolder? holder)
    {
        Android.Views.Surface? surface = holder?.Surface;
        if (surface is null) return;

        var frame = holder!.SurfaceFrame;
        _loop?.Dispose();
        _loop = AndroidRenderLoop.Start(WindowHandle(surface), frame?.Width() ?? 0, frame?.Height() ?? 0);
        _loop.GameExited += () => RunOnUiThread(Finish);
    }

    /// <summary>
    /// The surface changed size or format: the engine remakes the swapchain for the new one at its next frame.
    /// </summary>
    public void SurfaceChanged(ISurfaceHolder? holder, Format format, int width, int height) => _loop?.SetSize(width, height);

    /// <summary>
    /// The surface is about to go: stop the engine first, so no Vulkan object outlives it.
    /// </summary>
    public void SurfaceDestroyed(ISurfaceHolder? holder)
    {
        _loop?.Dispose();
        _loop = null;
    }

    /// <summary>
    /// And when the Activity itself goes, the same teardown in case the surface callback was skipped, and the IME bridge's unhooking
    /// (<see cref="ReleaseIme"/>) so the engine's static event does not outlive the UI thread it marshals to.
    /// </summary>
    protected override void OnDestroy()
    {
        ReleaseIme();
        _loop?.Dispose();
        _loop = null;
        base.OnDestroy();
    }

    /// <summary>
    /// The engine's environment, set once before any of it reads: the console goes to logcat (its terminal), and the three variables that place
    /// the run — the staged content as the Kenshi install, the writable files dir as the data folder, and log.txt as the log file's name next to
    /// the engine's base directory (which on Android is that files dir).
    /// </summary>
    void PrepareEngine()
    {
        if (Console.Out is LogcatWriter) return;

        Console.SetOut(new LogcatWriter(LogTag));
        Console.SetError(Console.Out);
        string files = FilesDir!.Path!;   // the app's writable files dir, as a path the engine can use
        Environment.SetEnvironmentVariable("KENSHI_PATH", System.IO.Path.Combine(files, "kenshi"));
        Environment.SetEnvironmentVariable("MEITOU_DATA_DIR", files);
        Environment.SetEnvironmentVariable("MEITOU_LOG_NAME", "log.txt");
        Log.WriteLine(LogPriority.Info, LogTag, $"engine prepared: files {files}");
    }

    /// <summary>
    /// The surface's ANativeWindow pointer, which <see cref="Meitou.Game.Rendering.Display.AndroidSurfaceFactory"/> turns into a Vulkan surface.
    /// Mono.Android binds no <c>ANativeWindow</c> (the Java class that would wrap it is API 30 only and exposes no pointer), so this is the NDK's
    /// <c>ANativeWindow_fromSurface</c> (public since API 9): it takes a reference, which <see cref="AndroidRenderLoop"/> releases.
    /// </summary>
    static nint WindowHandle(Android.Views.Surface surface) => ANativeWindowFromSurface(JniEnvironment.EnvironmentPointer, surface.Handle);

    /// <summary>
    /// The NDK's <c>ANativeWindow_fromSurface</c> (libandroid.so, public since API 9): a JNI call here, on the UI thread's environment.
    /// </summary>
    [DllImport("libandroid.so", EntryPoint = "ANativeWindow_fromSurface")]
    static extern nint ANativeWindowFromSurface(nint env, nint surface);
}
