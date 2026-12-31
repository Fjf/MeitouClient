# Android

The port is an APK host: a .NET-for-Android app hands the engine's Vulkan layer a window surface and the engine boots the world on it: the scene
read behind the loading screen, `GameBoot`, then session ticks and world frames presented until the surface goes (`AndroidGameLoop`). Each frame
draws the interface over the world through the loading screen's `DebugOverlay`: after the boot, `CreateUiPainter` gives the built screens their
faithful painter (the desktop's `CreateDebugTools` UI part), and the frame runs the desktop's showing rule, `Steer` and `PlayerInterface.Draw`
under the loading cover. Touch reaches the widgets through `TouchInputAdapter`'s press/move/release into `PlayerInterface`. The faithful interface
builds from the original's `.layout` files, which the Tier-C stage carries (`data/gui`). **Observed** on a Samsung Galaxy S25 (Adreno 830) and
the x64 emulator (Vulkan 1.3 gfxstream); device facts below carry that unless marked otherwise.

- The APK packs the game as its plain **desktop** assembly, so the `TargetPlatformIdentifier == 'Android'` gates in `Meitou.Game.csproj`
  (`MEITOU_ANDROID`, `MEITOU_NO_ADMIN`, the `Administration` compiles it drops) do not fire in it: the shipped binary is the desktop engine, and
  Android divergence lives in runtime checks (`OperatingSystem.IsAndroid()`) and in the host seam, not in `#if`. **Verified** on the emulator
  2026-12-28: `LoadUi` ran its desktop body (its `MEITOU_ANDROID` stub never logged) and built the faithful screens from the staged `data/gui`.

## APK host

- `src/Meitou.Droid`: a `net11.0-android` Debug APK host, id `com.meitou.android`, assembly `meitou-android`, min API 26. One `MainActivity`
  (full-screen landscape, `SensorLandscape`: it follows the phone into either landscape direction) holds one `SurfaceView`; the engine thread its
  **first** surface starts (`AndroidRenderLoop`) then lives with the Activity, not the surface (background and foreground below), so the Vulkan
  device and world survive the surface losses Android forces on a stopped Activity and later surfaces re-attach to the parked engine. Only
  `OnDestroy`, the game's own exit, and — until the world booted — a lost surface end it (`Console` goes to logcat through `LogcatWriter`, tag
  `Meitou`). The navigation bar is hidden while the game runs (the corner hotkeys reach
  the screen's edge): the insets controller from API 30, the decor's sticky-immersive flags below it, re-asserted on every window focus and on
  the configuration change the Activity takes from turning the phone (it declares `Orientation`/`ScreenSize`, so a turn never recreates it). It
  must not run inside `OnCreate`: the window has no decor view or insets controller before its content is attached, and the call crashes the
  launch (observed on the S25).
  - The 180° turn between the landscape directions keeps the surface's size: the compositor rotates the presented frames and pre-rotates the
    touches, so the engine keeps one live surface — no swapchain recreate, no freeze, and a tap at the same view pixels hits the same control in
    either direction. **Verified** on the S25 2026-12-30: a live flip inside one boot kept the `alive:` beats running, `log.txt` held one
    `swapchain` line per boot across both directions (which the driver reports as the surface's `Rotate90BitKhr`/`Rotate270BitKhr`), and the
    drawer cog answered a tap at view (76,76) in both. Testing gotcha on this device: `settings put system user_rotation` cannot steer a
    `sensorLandscape` app (the physical sensor decides) and Samsung's shell has no `freeze-display-rotation` override — drive the flip by turning
    the phone, or test the two states by their own boots.
- Deliberately out of `MeitouClient.slnx`: the repo-root solution build (CI's `dotnet test`) must never require the .NET-for-Android workload.
  Precedent: `Meitou.References.csproj`, likewise packed outside the solution (`tools/scripts/package-references.ps1`).
  `.github/workflows/android-apk.yml` is the one CI path that installs the `android` workload, builds the project with `-p:MeitouMetal=false`
  and uploads the debug-signed APK. `MeitouMetal` is off because the Android path is Vulkan-only (the flag matters on macOS builds, where it
  defaults on). Building by hand needs a dotnet SDK with the `android` workload installed (`global.json` pins SDK 11).
- The APK must stand alone: `EmbedAssembliesIntoApk` (a Debug fast-deploy APK carries no managed assemblies otherwise) and
  `AndroidLinkMode=None` — nothing is trimmed from the shipped assemblies.

## Background and foreground

- Android destroys the `SurfaceView`'s surface whenever the Activity stops (HOME, screen-off, another app in front). The engine loop separates that
  window's going from the run's end: after the world boots (`AndroidGameLoop` signals `IAndroidSurfaceHost.EngineBooted`), a lost surface **parks**
  the frames instead of ending them, and the next surface draws the same world again — no re-boot, no loading screen. Before the boot there is
  nothing to keep, and a surface lost while loading still ends the run as it always did (the loading steps cancel on `IsClosed`; the next surface
  starts a fresh loop and a fresh boot).
- The park (all on the engine thread, inside `AndroidGameLoop.RunFrames`): `VulkanPresenter.DropSwapchain()` then `VulkanDevice.ReplaceSurface(default)`
  leave no Vulkan object naming the window, the host acknowledges (`SurfaceReleased`) and may release its `ANativeWindow` reference, the mixer's master
  gain (`WwisePlayer.Gain`) goes to 0 so nothing is heard behind the home screen, the desktop's focus-loss trio releases input (Highlight cancel,
  `CancelSharedPress`, `ReleaseAll`), and no frame runs — no `Session.Advance`, so no game time passes and the world stands still. The parked engine
  waits on `WaitForSurfaceChange`; the resume makes the new window's `CreateSurface` on the live device, restores the gain, and the presenter rebuilds
  its swapchain at the next `BeginFrame` (it was marked stale by the drop). The paused stretch spends no frame `dt`: the clock reads on from where the
  player left it. `IAndroidSurfaceHost` carries the news (attach/detach, boot verdict, release ack, the wait); `AndroidRenderLoop` owns one engine
  thread and its window reference for the Activity's whole life, and the window reference is only ever released on the UI thread after the ack.
- A swipe-kill from recents or a low-memory kill ends the process and the next start is a full cold boot — Android's own doing, not the port's.
- **Observed** on the x64 emulator (API 36) 2026-12-30: HOME-45 s and screen-off cycles each logged `surface lost: frames paused` then
  `surface back ... (no boot)` — one `engine start` line throughout, the same PID, one extra `swapchain` line per return, the title menu drawn
  unchanged, and the frame counter frozen for the parked stretch (a relaunch took 376 ms against 4.5 s cold); `dumpsys meminfo` while parked held
  TOTAL PSS ~2.3 GB with the world alive; a mid-boot HOME cancelled cleanly (`loading cancelled: the surface was closed`, `engine ended, exit 0`)
  and the next surface logged `this surface gets a fresh boot`; `am kill` while parked brought back a full cold boot.
- **Verified** on the S25 2026-12-30 (quickloaded world, Day 3): HOME and screen-off/doze cycles each logged `surface lost: frames paused` then
  `surface back ... (no boot)` with one `engine start` line and the same PID throughout, one extra `swapchain` line per return, and a foreground in
  37–47 ms against ~790 ms cold; 60 s parked moved the HUD clock only ~4 game minutes (the ~5 s of foreground around it at 1x — the park's own share
  is nil; the foreground control moves ~12 game min per real min); `dumpsys meminfo` parked held TOTAL PSS 4.3–5.2 GB; taps drive the interface after
  the re-attach (the speed plate toggled 2x/1x on it); the backgrounded track reads `mutedState:opControlAudio` besides the loop's own gain-0 mute;
  a mid-boot HOME cancelled and re-booted fresh as on the emulator; swipe-killing the parked card in recents brought the full cold boot back.
  The phone's pre-change `log.txt` held 94 `engine start` lines across one install — the every-alt-tab reload this removes.

## The surface seam

- `VulkanDeviceOptions.CreateSurface` + `InstanceExtensions` (`Rendering/Gpu/Core/`) let a host app give the device its surface.
  `AndroidSurfaceFactory` (`Rendering/Display/AndroidVulkan.cs`) adds `VK_KHR_android_surface` and makes the surface from an `ANativeWindow`
  pointer; `IAndroidSurfaceHost` (`Rendering/Display/AndroidSurface.cs`) is what the host app implements — the surface, its size, and the
  background-and-foreground news above. `MainActivity` takes the pointer with
  the NDK's `ANativeWindow_fromSurface` (Mono.Android binds no `ANativeWindow`).
- `VulkanDevice.RequireLoader` names `libvulkan.so` on Android (its linker namespace's soname; desktop keeps `libvulkan.so.1` et al.).
- `GameHost.Run` takes the `AndroidGameLoop` when `RunExternalSurface` was handed a surface (`GameHost.Android.cs`) — runtime dispatch, since
  the loop is pure Vulkan and managed and compiles unused on desktop.

## Meitou.Game's Android gates (one line each; `Meitou.Game.csproj`)

- The `Microsoft.AspNetCore.App` `FrameworkReference` is conditioned off Android: ASP.NET has no android runtime pack, and the condition also
  reads `RuntimeIdentifier` because the app's per-ABI inner build names an android RID on this desktop-targeted project.
- These gates key on `TargetPlatformIdentifier == 'Android'`: they fire only when the game itself is compiled for Android, which today's
  packaging never does (see the note under the intro). They stand for a future Android-TFM build; today's shipped behaviour must not rely on
  them, so the `MEITOU_*`-guarded code and the `Administration` compiles they drop ride in the APK as plain desktop code and never run.
- The app's `ProjectReference` to the game sets `UndefineProperties="RuntimeIdentifier;SelfContained"`: the per-ABI packaging build's RID and
  self-contained flag must not flow into the referenced desktop build, which stays plain framework-dependent (`SelfContained=false`).
- The app's `DropTransitiveAspNetCore` target removes the AspNetCore `FrameworkReference` and runtime-pack entries from every list just before
  `ResolveRuntimePackAssets`: NuGet's graph hands the app the desktop game's reference, and the resolver would otherwise ask for an android
  pack that does not exist (NETSDK1082).

## Running on a device

- The app sets the engine's environment in-process before boot (`MainActivity.PrepareEngine`): `KENSHI_PATH` to the staged content under the
  app's files dir, `MEITOU_DATA_DIR` to that files dir (`DataFolder`), `MEITOU_LOG_NAME` to `log.txt`. Android's base directory is the app's
  writable files dir, so the engine's usual log tee writes `log.txt` there while `Console.Out` (the logcat writer) is its other half.
- `AndroidEngine.Run` (`Host/`) is the entry: `GameInstall.Locate` against `KENSHI_PATH` (exit 1 without `data/gamedata.base`), then the world
  boot in Faithful UI mode with `NoPrecompile` (`AndroidGameLoop`: the scene read and `GameBoot` behind the loading screen, then game frames).
- The loop hooks the interface's screen actions to the host as the other loops do (`ConnectScreenActions`): saves, loads, new games and main-menu
  and feedback requests are the host's, and the exit button ends the run — `AndroidRenderLoop.GameExited` (an engine return while the surface
  still lives) closes the Activity with it. The options button opens the phone's settings window: the loop hosts the desktop's own `SettingsMenu`
  over its frames (`CreateSettingsMenu`, built like `MobileProfile.ApplyTier`'s panel over the boot's overlay and wired by `SettingsLink.Connect`,
  so the drawer's Options tile shares the same live menu); a press while it is up goes to the panel alone (`TouchInputAdapter`'s `SettingsPress`
  gesture, no world tap or long-press under it) and a pinch scrolls it before the camera's zoom, the desktop's wheel order; closing the window runs
  the loop's `SaveSettings` (Lua settings, graphics sliders and switches, the kept preset, the frame limit once moved, the key bindings). Where no
  overlay came to build the menu with, the tap says so in the log.
- The game frame runs the character editor's three steps (`EditorCamera`, `OpenPendingEditor`, `ResumeAfterCreation`) beside the camera's per-frame
  apply, as the desktop's `PlaceSceneCameras` does: a new game opens the creation editor on the squad once its world is there, and closing it warms
  the world. **Verified** on the S25: NEW GAME opens the faithful creation editor (tabs, sliders, CONFIRM all touch-operable; a slider's thumb drags
  and its arrows step).
- The same per-frame steps carry `TitleScreen.ApplyTitleCamera`: while the title shows it swaps the character renderer's source to the title's
  staged actors, and the desktop's every-frame call is what hands the gameplay source back when the title closes. Left out of the Android loop,
  the swap never returned and no world character ever drew: the title's few parked actors were all the renderer listed, far off-screen.
  **Verified** on the S25: after a Quickload the bar at The Hub filled with patrons and Flick's roster portrait drew his face.
- The frame calls `CameraSync.UpdateView(width, height)` before the interface draws, as `GameLoop` does: it hands the interface the picking view
  (`ViewProjection`), the eye's ground height and the frame size it projects with. Left out, the interface kept its defaults — the eye at `Vector3.Zero`
  and an identity `ViewProjection` — and every world-projected UI died on the phone: the name tags and task bars' range check measured ~49 000 units
  from the origin (over the original's tag range of ~10 954) and projected to absurd pixels, so the tag pass was dead; the probe that showed it logged
  `eye-dist2=2.53e9, project=-58701600,-902382 of 2340x1080`. Faithful behaviour is restored, not special-cased: the tags are the desktop's own
  `StealthView` pass and scale with the mobile UI scale like every other control, through `player.UiScale` (`Height / 1080 × InterfaceScale`, the
  mobile factor inside `InterfaceScale`). **Verified** on the S25: after a Quickload the selected character walks with the white bracketed name
  (`[Flick]`) centred over its head at the mobile scale, the `[Mu]`-style clan tag rides under it in multiplayer, and the idle names show grey
  — as on the desktop; screenshots `docs/images/android-nametags-before.png` (nothing over the characters) and
  `docs/images/android-nametags-after.png`.
- The game frame steps the agent channel's timed camera move (`AgentWorld.ControlCameraMoveTick`) before it applies the rig camera, where
  `GameLoop.MoveCamera` calls it (`HeadlessGameLoop` and `MetalGameLoop` do likewise): a `camera ... --over <s>` command only registers the move,
  and this tick is what eases it frame by frame and at its end writes the command's deferred reply. Left out, the move never advanced or finished,
  the command never answered, and every later command queued behind the unanswered one. The touch camera rode the bug out untouched either way:
  its twist, pan and pinch easings are key injections the rig's own tick inside `Session.Advance` spends. **Observed** on the S25 2026-12-31
  (the perf matrix: `--over` commands parsed and logged, never executed; instant commands worked). **Verified** on the same day on a real S25:
  a `--over 5` focus eased to its target and answered ok at 5.3 s, a follow-up command answered immediately, and a `--over 3` orbit completed.
- A phone's boot has no command line, so its agent control channel opens from a `meitou.dev` marker file in the data folder
  (`AndroidDevHooks.Read`, whose `port=` names the port to bind; without the marker nothing binds, so a shipped build cannot be steered).
  `BootWorld` sits `InitControl` where the desktop and Metal loops sit theirs, and `RunGameFrame` runs `PollControl` once a frame like every
  other loop: the socket, its queued commands and the deferred replies are spent there.
- Android's base directory has no content tree, so Meitou's own loose assets (the ones the desktop build copies beside the exe: `Assets/Christmas`,
  `Assets/Kenshmas`, `locale/`) must sit under the files dir with the names the code asks for (`Assets/Christmas`, capital: the Linux filesystem is
  case-sensitive). Without them the boot fails in `MarkerRenderer.Create` (`ChristmasModels` reads them unconditionally).
- The text painter (`DebugOverlay`) tries desktop system-font paths, then the game's Exo2; those paths do not exist on Android, so
  `data/gui/fonts/Exo2-*.ttf` in the staged content is the only hard content requirement — without a font it logs and draws nothing.
- The interface draws at the phone's mobile scale (see "Mobile HUD" below); the game's cursor sprite is not drawn and there is no pointer position until
  the first touch, and the keyboard's tools (settings panel, hotkey overview, debug panels) are not wired. A later scene load re-shows the
  loading screen over the UI (`ReleaseWhenGone` frees only its pictures; the next showing loads them again).
- An installed package that lacks `INTERNET` bricks the game for every later install: Android denies the app's `socket()` (EACCES), the agent's
  control listener cannot bind, `BootWorld` treats that failure as fatal, and the boot sits on the loading screen forever. The bad package state
  rides through `install -r` — even an APK that carries the permission boots EACCES until a full `pm uninstall` clears the package
  (device, x64 emulator, 2026-12-31: `ListenFailedException: port 48410 ... Permission denied` across every build installed over it).
  Nothing in the repo declares the permission — no committed `AndroidManifest.xml`, no source or project item names it — so whether one build's
  APK carries it is that machine's merge-cache state: the shared tree's cached build did, clean-cache builds of the same tree did not.
- `pm uninstall` also deletes the emulator's staged game content (it lives under the app's files dir, as `KENSHI_PATH`); the next boot logs
  `KENSHI_PATH names no Kenshi folder with data/gamedata.base` and the engine exits 1. Restaging proven on that AVD: bake the Tier-C pack with
  `tools/Meitou.MobilePack`, mirror the install beside it (minus the launcher's pruned dirs and the files the pack replaces) with `Assets/` and
  `locale/`, and tar it into one archive; `toybox tar` cannot read an archive from stdin (it ends quietly at 0 bytes), so push the archive to
  `/data/local/tmp` and extract it as the app: `run-as com.meitou.android tar xzf /data/local/tmp/stage.tgz -C files`, then delete it. The guest
  reuses the freed blocks, so the host-side disk image grows by far less than the content's size.

## Launcher Android page

- The launcher's ANDROID page is the one-place setup for the recipe above (see [launcher](launcher.md#android)): adb and device discovery,
  APK pick/build/install/launch, the `tools/Meitou.MobilePack` bake run as a child process (the launcher is Native AOT single-file, so it cannot
  load the tool in-process), and the transfer. It ships no content; the phone only ever receives the user's own files.
- The transfer stages a local tree that already mirrors the app's files layout (names and all) and pushes it whole; a pushed POSIX script then
  copies it into the internal files dir as the app (`run-as`'s cwd is `/data/data/<pkg>`, so the destination rides as the relative `files`).
  The script is the launcher's embedded `meitou-sync.sh`, LF-normalized at load (CRLF ends `sh` mid-line).
- `adb push <dir> <existing dir>` nests the tree as `<existing>/<basename>`; to a **missing** destination it instead creates that path as a
  copy of the source (rename), and pushing again over a leftover staging dir would nest `meitou-stage` inside itself. The launcher therefore
  names its local staging folder `meitou-stage` (the remote dir's basename) and pushes it into the always-existing external files parent.
  **Verified** on the connected device (SM-S931B): both push shapes, the `run-as` copy with its per-file SKIP on the second run, byte counts
  through `du -s -b`, and full cleanup, on a scratch folder under the app's files dir.

## Mobile HUD

- The Android boot sets `PlayerInterface.MobileUi` once (the loop's `BootWorld`; the property logs `android   ui: mobile scale 2`). The flag rides a
  factor (`MobileUiScale`, 2) onto the Interface scale setting through the `InterfaceScale` getter, and the saved config value never changes. What
  rides that path is what the setting *paints* — baked captions and skinned text, tooltips, the settings window, `WindowScale` and the windows bound
  through it (load and save, `FrontendScreens.PlaceSlotWindow`) — and the front-end screens' layout *rects*, which the code places at the same factor:
  it turns the layouts' fractions and pixel sizes into screen rects times `InterfaceScale` wherever it sizes a screen itself — the Meitou title column
  scales its whole kit with the setting (`TitleMenu.MenuScale`, anchored at its bottom-left so the stack grows up and stays on screen), and the New
  game window and its options panel take the layout's size times the factor (`AdvancedOptions.BindAdvancedPanels`), the window yielding room to the
  options panel (down to a third of it) where the two scaled no longer stack on a short screen. Plates and their baked captions therefore ride one
  factor: a tap at a visible label presses that button. At scale 1 (every desktop run: only the Android boot sets the flag) every term is today's
  exactly. The classic HUD keeps its `HudScale` clamp (to 100%): its layout panels stay at their 1080p size, and the phone's own cluster widgets bake
  their geometry at `MobileUiScale` (a `null` `UiControl.InterfaceScale`: the setting paints none of them) and keep pixel-sized text (`FontPixels`),
  so the cluster's finger sizes hold whatever the setting is.
- A fresh phone config starts the **Interface scale setting itself at 80%** (`MobileProfile.ApplyInterfaceScale`, the frame cap's own
  fresh-config-and-explicit-wins persist; the phone's factor rides on top of it): every window, dialog and title screen the setting paints, and the
  layout texts and the frame's minimum text size with them, land at 0.8 of what the plain default drew — the user's 2026-12-30 ask after the
  inventory opened cut off at the screen's edges while the character sheet, painted at 0.8 then, "fits the phone perfectly". The settings menu edits
  it afterwards and a saved value of one's own always wins (the boot's line: `android   settings: interface scale 0.8 saved for the phone`). At any
  scale but 1 the windows' keep-on-screen clamps hold an **edge margin** (`InventoryPlacement.LiftMargin`: 2% of the screen's width, at least 20 px
  — 47 px on the S25): a window the scale pushed against an edge stands a visible gap off it (the lift's whole intent), and a window taller or wider
  than the screen keeps the margin at its left / top; at 100% the clamps reach the edges exactly as ever (`MyGuiScreenHost.OnScreen`,
  `InventoryLayout`). Font
  size stays untouched: it is the text's pixel offset, no multiplier, and every text that follows the interface scale already shrinks with the one
  key. The corner cluster's own sizes ride no setting (the bullet above): they are finger targets — at the S25's density the 120 px disc is ~46 dp,
  already the size Android recommends, and 0.8 of it would sit under a comfortable tap — and nothing corner-anchored is ever cut off; where faithful
  panels reach the cluster's yielding elements, those give the press away rather than shrink out of the way (the layering bullet below).
- The mobile HUD (`Ui/Mobile/MobileHud`, the faithful in-game HUD only, under the same `UiVisible` rule as the HUD; finger-sized controls, 120 px on
  the 2400×1080 panel) is five elements:
  - **Menu drawer** (top-left, a round **cog** button — `UiPainter`'s `MobileDisc`'s `cog` glyph): the hub for most one-tap actions, in a panel anchored
    under the button and growing down/right: quicksave and quickload (the F5/F9 keys' own paths — the host menu's save where the game has no local
    saves), build, the two floor arrows, help, **Feedback** (the report form the desktop's in-play button opens, reached by raising the same
    `feedback-open` screen action — on the phone there is no in-play button, this tile is its entry; the host takes a screenshot before the form
    opens, and the Android loop answers that by reading the frame's backbuffer back before presenting it), **Server** (shown only while a server connection offers it; it opens the settings window, which on a
    connection is also where that server's world settings are read and edited — there is no separate in-play server-settings window), **Options**,
    **Menu** (the Esc key's own path: close-all first, then the pause menu) and the inventory, map, squad and research windows. Tapping the cog toggles
    the drawer; a tap on a tile runs its action through the same bindings the desktop buttons use, and closes the drawer.
  - **Time & speed plate** (flush with the top-right corner, its own always-visible plate the painter fills — `UiPainter`'s `MobilePlate`, no MyGUI
    skin involved): one row of buttons tall — the money right-aligned over the clock (both the very strings the classic HUD binds) at its left, the
    pause toggle and the speed steps 0-3 beside it as the cluster's own square plates flush right (captions from the buttons' own speed table —
    "II" for the pause, `1x/2x/5x`-style for the steps, never a layout's baked captions; the lit one as the HUD lights it, pause its first step),
    each firing the same `TimeSpeedButton` action the classic buttons do. The plate reserves its width by the widest of the money line, the clock
    line and the speed row, so no amount or date makes two texts share pixels; the header lines measure at the pixels the caption pass will paint
    them at — their `FontPixels` size raised to the frame's minimum text size, as `UiPainter` raises them — and a measure that skipped the raise
    came out under the painted width and the painter's `FitText` ellipsized the money. **Verified** on the S25: `c.1,000` and the clock draw in
    full beside `II 1x 2x 5x`, and `MobileHud.TopRightBottom` sits at the plate's bottom. Both header lines wear the cluster's white caption ink
    (`ClusterInk`, the discs' and roster names' white): the text box skin's ink they first took is dark, and dark on the plate's dark fill was
    unreadable on the phone. The one-finger drag needs no mode switch (touch
    gestures below), so the plate carries no drag disc; a mode toggle would sit on the game's own marquee, which every drag is. The plate is one of
    the two elements that **yield to the faithful screens** (the layering bullet below): it is arranged and painted under the open windows, and a
    panel that reaches it covers it and takes the presses there.
  - **Stats + actions popups** (bottom-left, two round discs): the stats popup is the phone's copy of the faithful HUD's medical panel — the original
    shows a character's blood, its bleeding (a run of `<`, one per 0.05 of the bleed rate), its per-part health and its hunger on that panel's rows
    and nowhere else (the character sheet carries no health, [ui-screens](game/ui-screens.md) "Medical rows" and the
    [stats window's panels](game/ui-screens.md#character-stats-runtime-layout)); that panel is a layout corner panel riding the HUD's ≤100% scale,
    so the phone paints the rows itself: the very rows, arrows, values and life-bar skins the panel binds, names through the game's catalogue, and
    — with no wheel for the panel's nine-row window on a phone — **every** row, the panel binding its bars grown to the rows while the popup is
    open (`HudPanels.BindMedicalBars`). Every line in the popup draws in the cluster's white caption ink (`ClusterInk`, the arrows' too: the
    original's Alert ink is black, made for the parchment): the text box skin's ink the rows first took was dark on the plate's dark fill and
    unreadable on the phone (S25). The desktop's own row words ride the layout as widgets beside the medical panel, so hiding the panel by name does
    not reach them: under `MobileUi` `BindMedicalBars` hides each row's name, arrows and value widgets and the header's name and word by name too,
    or the very same lines draw doubled under the cluster (device, x64 emulator: the rows stood over the world with the popup closed). While the
    popup or its own
    window is up a third round disc appears **beside the stats button, to its right**, and opens and closes the character's stats window through the
    desktop's own stats-button path (`ToggleWindow("stats")` — the faithful `Kenshi_StatsWindow` with all its panels, at the mobile interface scale,
    the host fitting it to the screen as every window's); opening it closes the medical popup (no double state), the disc stays lit while the window
    is open, and the window's own X closes it as on the desktop, the disc's light following. The sheet rides the phone's own interface scale as every
    other window does — its per-window 0.8 mark of 2026-12-30 folded away when the fresh phone config took the setting itself to 0.8 (the bullet
    above) — and at that scale every skill column shows all its lines on the S25 without scrolling (the attribute row pitch measures 32 px, 0.8 of
    the 40 px the plain default draws); a finger press-drag inside the window feeds the sheet's own wheel (`StatsWindow.StatsWheel`) a line per
    40 px, which
    is what scrolls a column or a long description that still overflows. The actions
    popup holds the squad orders — medic, rescue, rest, block, hold,
    passive, ranged (aim), sneak, taunt, the run/walk/crawl cycle, select all and attack move — each firing the same `InputAction` its desktop key or
    numpad binding does (numpad orders per `InputBindings`: block KP0, hold KP1, passive KP2, aim KP3, sneak KP4, taunt KP5, cycle run KP6, medic
    KP7/H, rescue KP8/J, rest L, ` = select all, X = attack move). Popups anchor at the bottom-left and grow up from the buttons; with both open the
    actions popup sits right of the stats popup (defined non-overlap); open state shows as a brighter disc fill and rim (fills and rims, never a side
    bar). The order toggles light as the orders panel lights them. Attack move has no armed state on the engine's side, so its tile arms
    it: while armed a tap on open ground orders the desktop's Attack-move key plus right click (the move and its marker), one order per
    tap, no formation drag; the tile stays lit until tapped again and follows the Attack-move option. (The still hold's right click, in the
    touch gestures below, also quick-orders whatever it lands on.)
  - **Roster** (bottom-middle, `Ui/Mobile/MobileRoster`): the squad bar's own cells (`PortraitBar.AddSquadCells`: plate, hurt state, the renderer's
    portrait, name, selectable frame) laid out on a `MobilePlate` of the bar's grey flush with the bottom edge as the layout's bar is, in centred
    rows of at most 8 cells between the corner zones and growing upward in further rows when the squad outgrows one, the members in the squad's own
    order; a tap selects that character through the desktop's own path (`meitou:member` with the member's index, double-tap centres). The rows
    shrink to stay between the corners; a one-cell squad looks exactly as the single row did. **Observed** on the S25 (one-cell squad): the bar
    sits where the single row sat; the row's cell answers a drifting tap as a selection.
  - **Hotkey row** (bottom-right, `Ui/Mobile/MobileSlots`): three **bindable slots** as a triangle anchored at the corner — B and C along the bottom
    edge (C nearest the corner), A nestled above between them - and the smaller **set switch** disc at the cluster's top-right, its right edge with C's
and its height tangent clear of A's rim (flush-above-C sat on A's rim and read as an overlap). Four sets of three; a bound
    disc shows its action's picture and caption - `Ui/Mobile/MobileIcons` maps the actions to embedded game-icons.net art (`assets/mobile-icons`,
    CC-BY 3.0 per its `LICENSES.md`) over the keybind list's `SettingsMenu.ActionLabel` text, word-wrapped to at most two readable lines
    (`UiPainter.MaxTextLines`, shrinking before it ellipsizes); the floors, the pause and any control whose art is absent stay caption-only -
    and a tap presses the action's plain key exactly as a desktop press does (`PlayerInterface.UiKey` first, then the input state's
    press edge plus `GameHotkeys`, same-frame release). An empty disc's `+`, or a bound disc's rim badge, opens a picker of ~21 curated actions over a
    screen-wide tap-outside catcher; a row rebinds (the slot's current action clears it). Bindings save to `UserConfig.MobileHotkeys`
    (`meitou.user.json`, four sets of three `InputAction` names, unknown names dropped at load) and load at the world boot. The triangle and its set
    switch are the second of the two elements that yield to the faithful screens (the layering bullet below): they draw under the open windows and
    give the presses there to the covering panel; the open picker, once up, is the phone's own modal and rides over the screens like the drawer.
  - The HUD layers in two tiers over the faithful screens. Two elements **yield**: the time & speed plate and the hotkey triangle are arranged and
  painted **under** the open windows and are no part of the cluster's press rule (`ClusterAt` only scans what rides over the screens) — where a
  faithful panel covers them the panel draws over them and takes the tap, uncovered they answer through the ordinary hit test. The user's
  2026-12-30 ask: the shop and the other popup panels must hide the time plate and the bottom-right action buttons where they overlap, and the
  tap must land on the panel. The rest keeps the pre-consume that makes the drawer work over a window (the drawer fix's contract): the cog and
  drawer, the stats and actions popups with their corner discs, the roster and the open slot picker are the phone's own navigation and never die
  under a covering panel. Because the bottom-**left** corner discs keep their priority, a faithful window that hangs its panels on the screen's
  bottom edge still needs room above the band (the build window keeps its lift there); the bottom-**right** elements yield and need none.
- The panels all this replaces — the information group (`InformationPanel`, `ExtendingPanel`, `MedicalPanel`, `BountyPanel`), the time/floor/speed
    panels (`TimeMoneyPanel`, `FloorPanel`, `SpeedButtonsPanel`), the squad bar (`SquadPanel`: its squad tabs, its translucent page and its own
    cells all go; the roster draws its cells itself) and every bottom-half panel past `RightHudPanels` — are hidden by the bindings while the flag
    runs. A dark plate with a fading line across the bottom middle is not leftover layout but the game's own message roller (`MessageRoller`,
    placed at the `MessagePanel` slot; `MessagePanel`, `TooltipPanel` and `TownPanel` hide of themselves on every faithful HUD). While the flag runs
    the top-right banner stack starts under the time & speed plate (`MobileHud.TopRightBottom`) so no card lands on it; the phone shows no in-play
    Feedback button at all (`FeedbackPanel.ShowFeedback` hides it: the corner is the plate's) and its drawer tile opens that form — the button is
    kept on the title and menu screens. The mobile HUD touches no title or menu screen: those ride the seam's first bullet — hit rects at the same factor as their baked
    captions — except the credits panel and the multiplayer dialog's options panel, which still take the layout's scale-1 fractions
    (`FrontendScreens.BindCredits`, `AdvancedOptions.BindMultiplayerAdvancedPanel`).
- The faithful **build window** rides above the bottom cluster while the flag runs (`BuildMode.LiftAboveMobileCluster`, the `RelativePositions`
  pattern the stats window uses): the faithful layout hangs all its panels — categories rail, buildings list, CONFIRM/UNDO plate, commands panel,
  floor arrows — on the screen's bottom edge, exactly where the discs ride, and the cluster takes the presses over the open screen, so the category
  rail (the original starts the building list empty, [buildings-production](game/buildings-production.md#build-menu)) can never be tapped. The whole
  window therefore rides up above `MobileHud.BottomBandTop` plus a gap, its panels keeping their own offsets; a category tap then fills the list as
  on the desktop. The desktop never runs the flag.
- Plates, buttons and bars are the game's own skins (`Kenshi_FloatingPanelSkin`, `Kenshi_Button1Skin`, `Kenshi_FloorArrow*Skin`,
  `Kenshi_LifeBar*Skin`); discs are drawn vectors (a 24-sided wheel: `UiPainter`'s `MobileDisc` control type) and so are the time & speed plate
  and its speed buttons, the roster's bar plate and the square cluster buttons (`UiPainter`'s `MobilePlate`: a rounded rect and its rim in the same
  state colours, the time & speed plate drawn wholly in it because a skinned plate proved unreliable on the phone), so the HUD adds no art assets. Captions
  reuse existing catalog keys; **Aim**, **Quicksave**, **Quickload** and an uncontexted **Rest** are hand-written entries added to every built-in
  catalog.
- Two fingers are the camera (`TouchGestureRecognizer` + `TouchInputAdapter`, driven by the Android loop's per-frame `Advance`), all through the
  injection path (synthetic key/wheel state, so rebinding and mods see normal input). Both camera feeds **count only past the press's slop**
  — nothing pans until the pair's net centroid travel clears `PanSlopDp` (5 dp, ~14 px at the S25) and nothing turns until its net line angle
  clears `TwistSlopDeg` (3°), boot-logged in this screen's px like the tap slops (the user's 2026-12-31 report: the tiniest drift moved the
  camera, and an intended rotation rode with a slight pan). The gates are **sticky** (a stroke that crosses keeps feeding even if it drifts
  back) and **snap-free** (the gated frames' deltas are consumed and dropped, so motion proceeds from the crossing, not from the press's
  start); the measure is net travel, not per-axis, because a wobbling pair nets nothing while a flick nets everything. Past the slops both
  feeds run until the press **latches** to one: net centroid travel past `PanLatchDp` 24 dp (boot-logged in
  this screen's px, like the tap slops) locks the **pan** — the rotate feed goes quiet for the press's rest — and net line angle past
  `TwistLatchDeg` 12° locks the **rotation** — the pan feed goes quiet and any pan key held before the lock releases. The first threshold
  crossed owns the press until the last finger lifts; the angle wins the tie of a same-move double crossing (the bigger-net
  `MultiDeadzonePx`/`TwistStartDeg` rule this replaced decided a lone twist the same way). Pinch answers to **no latch**: the wheel feeds a
  notch per 200 px whenever the pair's net spread clears the recognizer's 15 px pinch gate, before either lock and during either one. Pan
  presses the move actions' own keys per axis. Every frame of a not-yet-muted hold spends its twist degrees on the rotate actions' own keys
  (Q / E) at one frame's hold per **0.48°** — a third of the key's own step (its ~54°/s covers ~0.9° in a 60 fps frame), so the camera turns
  nearly twice as fast as the fingers turn (1:1 felt sluggish, and the `0.72°` first cut still lagged the user's turns).
   A fresh phone config also raises the key's own step to 3x the game's (the settings' Camera rotation speed starts at **18**, `MobileProfile`; the phone-only "make rotation 2x faster" of 2026-12-30, then "another 50 %" the same day - one hold a frame is the most any feeding gives, so the camera's degrees per key-second is the lever), and the menu's slider edits it. The pan likewise starts raised on a fresh phone config (Camera movement speed **700**, the game's 500 at 1.4x:
   the user's 2x report the same day took it to 1000, then "a bit too fast... 30 % slower" brought it back, `MobileProfile`). The direction is the
  camera's, not the fingers': a screen-clockwise twist presses its **rotate-right** key, so the world swings the other way under the fingers
  the way a map app's two-finger turn reads. **Observed** (recognizer probe and builds, 2026-12-30): latch, gate and paces are probe-proved
  and tuned from the phone's first look round; a real two-finger stroke still waits for a hand on the S25, adb injecting one pointer only.
- A **third finger takes the frame from the pair** (`TouchGesture.CameraPitch`): while three or more are down the pair's pan, pinch and twist
  feeds all stop, and the centre's **vertical drag tilts the camera** on the pitch actions' own keys (`,` and `.` by default), one frame's key
  hold spent per 3 px banked (the same accumulator shape as the twist's; a held tilt key is 12°/s, so a 200 px drag is ~13° of tilt and a
  screen-height swipe covers the whole pitch range). Horizontal travel is nothing to it — pitch is vertical-only, yaw stays the pair's.
  Dragging down the screen presses **pitch-down** (`camera_tilt+`, `,`): with the game's invert Y on (its default, and Meitou's) that is the
  desktop's own mouse tilt-drag direction — the view gets **steeper**, the camera rising toward top-down; dragging up flattens it
  (**Verified** against `StrategyCamera.TurnAndTilt` and [camera.md "Tilt"](formats/camera.md), and against the shipped key meanings).
  The triple owns the gesture until every finger leaves (the pair it leaves behind drives nothing, as after a finished pair), and a fourth
  finger joining or one leaving re-bases the centre without feeding a jump. **Observed** (recognizer probe only, 2026-12-30 — adb injects one
  pointer, so a real three-finger stroke waits for a hand on the S25): a decided pair flips to the triple at the third finger's down, a 200 px
  drag feeds exactly 200 px, a horizontal triple feeds 0, and join/leave mid-drag feeds no centre jump.
- One finger is the game's own mouse, with two tolerances from the screen's density (the view's own `DisplayMetrics`; the boot logs the
  pixels they came to once, for a misread tap to be checked against). A world press **waits for the finger to say what it means**: travel
  within `TapSlopDp` (16 dp — ~42 px at the S25, double Android's own 8 dp slop: a held finger's wobble never clears it, a deliberate flick
  clears it inside the flick) releases a **tap**, the click at the point through the mouse's own press/release, because the game's 5 px
  `DragThreshold` inside the click cycle would else see that wobble first; the interface gets a press at once, so widgets keep their live
  drag. Past the slop the stroke is a **selection marquee** for good: the game's press is synthesized at the original press point, so the box
  spans the whole stroke rather than the pixels past a threshold, and the release runs the game's own selection drag — its release clicks
  nothing. The furthest travel of the stroke decides (a wobble that came back does not make the stroke a tap again). There is no drag mode
  to toggle: `TouchDragMode`, `MobileControls` and their HUD disc are gone; every drag is the marquee. **Verified** on the S25: adb swipes
  with 8-14 px of drift land as taps (roster selection, ground click); a 400 px drag draws the live marquee box mid-stroke and its release
  clicked nothing.
- A finger held **still on the world** for `TouchInputAdapter.LongPressMs` (0.5 s) — its furthest travel under `LongPressSlopDp` (12 dp,
  ~32 px at the S25: tighter than the tap slop, so a hold drifting with the skin becomes a marquee, never a surprise right click) — and
  lifted answers with the **right button**: a quick right-click at the press point, the desktop's quick right button. The world press was
  still waiting (the bullet above), so it fires as the right click alone — no left click travels with it to clear the selection behind the
  order. The fire gate is the interface's own hit test: the faithful HUD's rects are HUD, not world. This gives the phone the desktop's
  right-button verbs: the quick order on a target (trade with a trader, move on the ground) and the inventory's right-click verbs inside its
  windows (buy one of a stock cell). The context menu's own 0.2 s held-right path is not fed by touch yet: the quick order is the phone's
  right verb for now. **Verified** on the S25: a still hold (10 px of adb drift) on open ground logs the Move order in `log_actions.txt`
  and leaves the selection standing.
- A **tap on open ground while characters are selected** is a **Move order** to the point under the finger, not the left click (`WorldTapMoves`): a
  right-button `Move` with the desktop's marker, the phone's tap-to-walk. It takes over the click cycle only when the squad is selected, the press
  began on the world and the picking's `PickAt` finds nothing but ground under the tap; a tap on a character, an object or with no selection keeps
  the normal click (inspect, select, clear). It stands down like the context-menu guard before it: with the build screen open **and a building in
  hand** (`BuildMode.HoldsBuilding`) the tap is the build's left click, because on the desktop's right button no building walks then either —
  `BuildDiscard` and `BuildPickUp` consume the press and the world's move never sees it. The ghost itself is judged and placed at the press's own
  point (`BuildMode.PlaceGhostUnderCursor`, called from `BuildClick`), so the queue's ghost stands under the finger: the phone's tap delivers its
  point with the press, before the frame's follow could have run at it. **Verified** on the S25 (2026-12-31): with a torch post in hand a ground tap
  answers with the placement's red refusal (the notice, not a walk; the ghost stands at the finger) and `log_actions.txt` gains no `GoTo` for the
  character while the same tap outside build mode logs `Idle -> GoTo ... Move order` and walks.

## Soft keyboard

- The game's text fields have no window of their own, so the Activity keeps one hidden 1-pixel `EditText` (`src/Meitou.Droid/ImeBridge.cs`) over the
  SurfaceView as the window's only edit field. The engine's half (`Host/Input/ImeInputAdapter.cs`) polls both edit systems every frame — the kit UI's
  keyboard capture (`HudComposer.CapturesKeyboard`), the chat line, and the faithful MyGUI screens' focused edit box (hints from
  `MyGuiScreenHost.EditHints`: multi-line, password, read-only) — and reports a focus change; the app then shows the IME over that field (read-only
  boxes, which MyGUI focuses to select, get no keyboard). What the IME commits rides a queue drained by the Android loop beside the touch adapter and
  enters the game through the desktop's own entries, `PlayerInterface.UiText`/`UiKey`, so caret, length limits and per-field character rules apply
  unchanged and desktop runs cannot change. **Verified** on the S25 (Honeyboard and Gboard): the multiplayer dialog's name box takes focus, typed
  characters appear in the game's field, its delete removes them, and the IME's Done key is the field's Enter (on the set-username prompt Enter
  presses Save; on the dialog's box it only commits the edit, which is what Enter does there on desktop).
- The keyboard's delete must reach the game even though the field's real text lives in the game: the bridge forwards a diff of the buffer against the
  change it last saw — gained characters type, lost ones are the game's Backspace — and the buffer always keeps one zero-width-space phantom so it is
  never empty to the keyboard. That is load-bearing: Samsung's keyboard answers a delete on a field it believes empty with nothing at all (no key
  event, no input-connection call — **Observed**), and the phantom must stay invisible (a visible letter joins the keyboard's suggestion strip) and
  be no digit (that keyboard then treats the field as a number to reformat).
  A physical keyboard's keys land as ordinary edits on the same buffer while a field is open and ride the same forward.
- Two focus facts keep the delete key alive, both in the field: `RequestFocus` must come **after** `ShowSoftInput` (the show call re-drops focus raised
  before it within milliseconds, and typing rides on through the bound connection while the delete key — whose edit the IME only performs against a
  focused view — goes silent), and the field must have non-empty
  bounds (the framework's focus search when the keyboard appears skips empty-rect views, so a 0×0 field loses focus the same way — hence 1 pixel).
  The field also takes itself back once (`OnFocusChanged`) if anything else takes it while a game field is open.
- Show and hide never disturb the picture: the window's soft-input mode is `adjustNothing | stateAlwaysHidden` with `noExtractUi|noFullscreen` IME
  flags, so the surface is never resized and the swapchain never rebuilds — **Verified** on the S25: across boots and dozens of show/hide/focus
  cycles (including mid-field IME switches) `log.txt` shows the swapchain line once per boot only, at boot (a background and its return adds one
  more each, Background and foreground above). The engine's focus edge catches every way
  a field closes (click-outside commit, Enter, Escape, the window closing, backgrounding), so the keyboard never outlives its field by more than a
  frame; the back key closes the keyboard without the game seeing it, and the next touch re-raises it while a field is still open.
- While a typing session runs the phone shows a console-style entry overlay (`Ui/Mobile/ImeOverlay`, added last in the arrangement so it sits
  over the screens themselves): the whole view under a 30 %-black plane and one plate of the cluster's plate language, 60 % of the screen's
  width, showing the focused field's **live** text and a caret — the same white and caption ellipsis rule as the cluster, a password box
  mirrored as bullets. It mirrors, never edits: its controls are never pickable, touches and typing go to the real field exactly as without
  it, and it leaves with the session. The plate centres in the space left above the keyboard, whose height the app reports from the window's
  **ime insets** (still dispatched under `adjustNothing`; the S25's Honeyboard reports 638 px in landscape); a device that reports no height
  gets the plate at 40 % of the screen height instead.
- Caveats, all **Observed** on the S25: under `adjustNothing` the landscape keyboard covers the screen's bottom half, and the dialog fields that sit
  there (the name box) are hidden while typing — the caret keeps working under the cover; a field's caret stays at the game's end of the text (the
  IME always edits at its own caret, which the bridge parks at the end, so mid-word editing stays a desktop gesture); and Honeyboard swallows the
  very first key tap right after its keyboard appears (second tap lands). A composing keyboard's (CJK, untested on the phone) intermediate text
  arrives as buffer edits too, so the diff forwards it and then forwards the committed replacement around it.

## Content tiers (Verified on the S25)

- Tier A (minimal boot): `data/gamedata.base`, `resources.cfg` and `data/gui/fonts/Exo2-*.ttf` under `KENSHI_PATH` boot to the spinner-only
  loading screen with the log advancing.
- Tier C (full content): the base install minus every `audio` and `editor` folder and minus the files the pack replaces (those ride in the
  mod), plus the `MeitouMobilePack` mod. One full bake run against a base install projected a ~5.2 GB phone install, ~56% below the full
  install. Everything the pack leaves in the base must actually be staged there — that is its only copy on the phone.
- Sound stages `data/audio` over Tier C, which skips it (**Verified** on the S25, 2026-12-29): the 24 `.bnk` (387 MB) plus the desktop's cached `codebooks.bin` (73 KB) as `data/audio/codebooks.bin` — the Wwise codebook library lives in the exe the tier does not carry, and
  `WwiseCodebookLibrary.FromStagedFile` now reads that staged file when the exe is missing ([wwise-bnk](formats/wwise-bnk.md#codebook-library)). Before it the start logged `audio     off: no Wwise codebook library in …/kenshi_x64.exe (the exe is missing)` and the phone was
  silent; after, it logs `audio     OpenSL, ambience and music from the Wwise banks` and `dumpsys media.audio_flinger` holds the app's 48 kHz stereo track Active with 0 underruns from the title through the ticking world.
- The phone's `KENSHI_PATH` is the app's **internal** files dir (`/data/data/com.meitou.android/files`, seen as `files/` through `run-as`) —
  **Observed** (S25, 2026-12-29): the app never reads the external `/sdcard/Android/data/...` tree for game content. `adb push` cannot write
  internal files; stage under the app's external dir and copy with `run-as sh` (a pushed script beats nested quoting, which mangles
  space-containing names). The exempted gui files (`loading_screen1-6/9/10`, `GUI_Map` both copies, `Kenshi_UI.png`) sit in base
  `data/gui/gfx` (15 files there, 5 dds left in the pack's `gui/gfx`).
- The tool (`tools/Meitou.MobilePack`; unlike the APK host, it is in the solution):
  `meitou-mobilepack [--install <path>] [--out <path>] [--max-size 1024] [--dry-run] [--only <data-prefix>]... [--jobs n]`, plus
  `--verify <baked mod> [--decode-checks n]` which reopens the baked `.dds` with the repo's reader and checks the pass-through contract.
- What it bakes: it walks the install's `data\` (never entering `audio`, `editor`, `workshop`, `locale`, `icons`; the install is never written
  to) and re-encodes desktop art into the loose-file mod `<out>\mods\MeitouMobilePack` under the same relative names: sides above `--max-size`
  are halved to it with mip-step filtering, formats land on BC1/BC3/BC4/BC5 (the repo has no BC7 encoder, so BC7 sources fall to BC1/BC3; each
  conversion's cost is tabled in `BAKE-REPORT.md`), and every file gets the full mip chain down to 1x1 because
  `WorldTextureCache.CanUploadCompressed` uploads a stored BCn image straight to the GPU only with the full chain. As a mod it overrides base
  files by name (the last registered location wins, [formats/overview](formats/overview.md) "Resource lookup and mod overrides").
- Art under `gui\` is exempt from `--max-size` (`Options.MaxSizeFor`): MyGUI XML addresses it with declared pixel rectangles that every
  consumer divides by the loaded texture's **actual** size (as the original MyGUI does — `MeitouControlPainter.PaintImage`,
  `UiPainter.DrawImageBox`/`PaintSkinPart`), so a resized copy silently samples wrong pixels instead of scaling. A gui file keeps its source
  size; one the phone cannot upload as stored still re-encodes (format only, full size), the rest ride in the base copy whole.
  **Verified** (S25 + the Steam install, 2026-12-29): the pre-exemption pack halved the 1920x1080 `loading_screenN.dds` to 960x540, and the
  loading screen then painted only its widget's top-left half and smeared the clamp edge across the rest (the same capture's
  `Kenshi_UI.png` atlas was halved and the roster cells drew broken with it). The renderer was right and was not changed — the pack was.

## Natives

- Only two natives are staged in the repo, NDK r28-built arm64: `libshaderc_shared.so` and `libopenal.so`, under
  `src/Meitou.Droid/native/arm64-v8a/` — the SDK packages that ABI-named-folder convention (`AndroidNativeLibrary`; the older
  `EmbeddedNativeLibrary` action is refused in an app project). The APK workflow checks the built APK actually contains
  `libshaderc_shared.so`, since a broken native stage shows no build error. `libopenal.so` is OpenAL Soft 1.23.1 rebuilt with the OpenSL ES
  backend (**Verified** on the S25, 2026-12-29: logcat `Supported backends: opensl, null, wave`, `Created device … "OpenSL"`); the copy it
  replaced shipped no output backend at all (Observed, its strings).
- FreeType ships in FreeTypeSharp's own AAR (`libfreetype.so`), `e_sqlite3` in SQLitePCLRaw's android runtime assets, and `libvulkan.so` is an
  AOSP public library — nothing to carry.
- No `libzstd.so` rides with ZstdNet (Observed: `dlopen failed: library "libzstd.so" not found`, emulator, 2026-12-29): `SegmentPacking` probes
  it once and runs unpacked — replays and replication work, only the wire's compression is gone. A packed segment a compressing peer sends
  cannot be read there (a `WireException`, not a fault).
- 16 KB page size: every `.so` in the APK is compliant (`p_align ≥ 0x4000`, `p_offset ≡ p_vaddr (mod 16384)` on every LOAD — measured per
  library against the installed `base.apk`, 2026-12-29) except XA's own `libmain.so` (0x1000, upstream tooling). The S25's install dialog
  still lists three libs as 'Unknown error': `extractNativeLibs=true` ships them DEFLATE-packed and the checker cannot parse compressed zip
  entries, so it flags parse failure, not misalignment; debuggable installs only, dismissible. Silk's SDL2 libraries are dropped from the
  package outright (`DropUnusedSdlNative` item target; the host takes no SDL path).

## Device and emulator

- The device gate (Vulkan 1.3 with dynamic rendering and Synchronization2 core; `VulkanDevice` picks no device without them) passes on the
  S25's Adreno 830.
- The `meitou-api36` emulator AVD (x86_64, gfxstream) is capped at Vulkan 1.3 — exactly at the gate — and serves as the test bed. A native
  x86_64 APK comes from `-p:MeitouAndroidAbis=android-x64`: it stages the x86_64 shaderc and OpenAL rebuilds (FreeType and `e_sqlite3` arrive
  from their packages' own x86_64 assets), and the APK's `lib/x86_64` is the check that they rode. (The arm64 APK also installs there, through
  Android's ARM translation.)
- The emulator's gfxstream ICD (`vulkan.ranchu.so`) answers `vkSetDebugUtilsObjectNameEXT` with a version-skewed guest blob call that segfaults,
  and it fakes the Vulkan driver strings with the host driver's identity (`'NVIDIA 610.88'` under `vulkan.ranchu.so`, measured 2026-12-28) —
  so `VulkanDevice` detects the emulator from the Android property `ro.hardware.vulkan` (= `ranchu`) and skips all debug-utils naming there
  (`IsRanchu`; naming is otherwise validation-only and costs nothing to skip).
- Pre-rotation is not honoured yet: the presenter always creates its swapchain `PreTransform: Identity` (its final blit cannot rotate), so on
  a rotated Android surface (which reports e.g. `ROTATE_90`) the compositor rotates the presented images instead — the swapchain log line says
  `pre Identity`, and acquire and present report `Suboptimal` for the whole run (that permanent hint must not recreate the swapchain). Making
  the presenter honour `currentTransform` is not implemented.

## Performance

- A fresh or reset `meitou.user.json` (a phone install's usual state: no graphics saved) boots with the phone profile (`Host/MobileProfile.cs`):
  the **Low quality tier** through the preset tables themselves — an off-screen `SettingsMenu` applied with
  `QualityTiers.ShowcaseTier`, the settings showcase's own route, between the interface's painter and the shaders' precompile as the desktop
  applies its saved settings there — with the start-up-only keys the tier tables cannot carry: `--water-waves 128`, `--water-grid 256` and
  the session-only `--faithful clouds,cloudshadows`. Session-only means: the profile neither reads nor writes `meitou.user.json`'s graphics,
  the settings menu (when its keys are wired) still changes and saves everything it always could, and a config with saved graphics boots the
  plain defaults as before, skipping the profile. Both call sites sit on paths only the APK host reaches (`AndroidEngine.Run`,
  `AndroidGameLoop.BootWorld`), so desktop runs cannot change. **Verified** on the `meitou-api36` emulator 2026-12-29: the start's log shows
  the start-up-keys line, the standard `settings  preset Low …` start line and `android   settings: tier Low applied for the phone`; the
  title scene runs with the game's own flat water, and the clean shutdown's cost lines show `0 motion passes` and no `water wind waves`
  steps (at the desktop defaults the same scene stepped the FFT and drew a motion pass every frame).
- Low is the tier for a GTX 1050 Ti class GPU (`QualityTiers`), the S25's Adreno 830's class. Its Low cut takes off Meitou's water whole (the
  CPU FFT wind-wave maps and the GPU water passes — the phone measured 31.8 ms of pooled CPU per step at the default 256² cascades, 3684
  steps in 6 min at desktop defaults), the Meitou shadows (the game's own cascades draw, with the simple filter), ambient occlusion, light
  shafts, ground relief and every traced effect, and shortens the distances to 0.45–0.5×; the `LowTierSliders` rows set the game's FXAA at
  native scale, which ends the temporal upscaler's per-frame object-motion passes (4026 in the same 6 min). Nothing tiers offer below Low was
  taken: Potato drops shadows wholly and shortens the game's simulation-visible NPC View Range (`LowTierSliders`, Potato only).
- The start-up keys, because the tier lands after the world has loaded and the water is made once with its sizes (the desktop's `Program`
  reads the saved ones before the start the same way): 128² wave maps stand ready for a player who turns Meitou's water on — no tier lowers
  the wave resolution because on desktop its cost stays within the noise (`QualityTiers.OutsideTiers`), while on a phone it is core-eating
  work — and 256 is the Low tier's own water-grid row's value. The cloud switches are the look's, so no tier lowers them (`--low-end`'s
  Potato keeps them on too): the volumetric cloud raymarch is the heaviest work Low still pays on a phone, so the profile holds clouds and
  cloud shadows Faithful (the game's own cloud layer draws).
- The APK runs **CoreCLR** (the SDK's default runtime for a non-AOT net11 android app): the package carries `libcoreclr.so` and `libclrjit.so`, the
  process starts from the app's `meitou-android.runtimeconfig.json`, and the game's own runtimeconfig rides in the APK unused. The app project
  therefore sets the game's measured runtime tuning itself (`src/Meitou.Droid`): the 16 MB gen0 budget, `NoAffinitize`, and `TieredCompilation`/
  `TieredPGO` off, so no method runs quick-compiled or re-JITs mid-play on the phone (DECISIONS 11 and 19, the desktop's own choices). The
  Android runtime ignores `System.GC.Server` — with the key set, the boot's `gc` line still reads `workstation` (**Observed** at the
  `meitou-api36` emulator 2026-12-29) — so server GC is not the phone's tool; the gen0 budget and the single-pass JIT are what land there.
  **Observed** at that emulator 2026-12-29 (3 boots each side): the start's collections fell from ~188/112/12 gen0/gen1/gen2 to ~160/106/12 and
  the boot's CPU-s from ~107 to ~100, at unchanged wall.
- A fresh or reset config boots with the settings' **Frame limit key at 30 fps** (`MobileProfile.ApplyFrameLimit`): the slider's own
  `meitou.user.json` key, written once while the value is still the untouched desktop default, so an explicit choice always wins and the future
  phone settings menu edits the boot's default like any other. `AndroidGameLoop` presents vsync-locked, and it waits the rest of each capped
  game frame's span (counted from the frame's start, with 4 ms of slack so the swapchain's acquire rounds the present to a whole refresh): the
  cap lands as a vsync multiple at any panel rate, never a busy spin, and a scene that cannot reach the cap is paced by its own work as before.
  The cap is what stops a phone rendering frames past 30 that only cost heat and battery. **Observed** at the emulator 2026-12-29: the key
  writes, loads and paces — at a 15 fps test cap the title's `alive:` beats ran 16–141 frames per 10 s against the uncapped ~220–250 (the
  emulator's own GPU load made its frames too irregular for a tighter number; the cap was never crossed). The phone's heat and battery upside
  of the 30 fps default waits for the S25's own battery and thermal-service readings.
- The before-profile phone run (S25, Adreno 830, **Observed** 2026-12-29): the title scene ran 60–90 ms frames (11–16 fps) at ~1.5 A
  sustained (≈6.5 W); the battery climbed 27.4 → 42.6 °C in ~20 min and `thermalservice` reported SKIN 42 °C, thermal status MODERATE. What
  the profile leaves running: the game's own rendering at the surface's native size (cascades, ground, objects, characters, FXAA), the
  interface's desktop-scale draw over it, and the first-run disk-cache bakes (the object LODs took 51.2 s of worker time, one-off — later
  boots read the cache). The cost lines to read for A/B runs: the `android   alive:` beats every 10 s give fps, and a clean shutdown's
  dispose prints the water's (`WaterRenderer.Dispose`) and the characters' (`CharacterRenderer`) costs.
- **Meitou bug, fixed** (shared Vulkan renderer, not Android-only; **Observed** twice on the S25, 2026-12-31): restoring a live `gfx` switch
  mid-session — hit on the perf A/B's `Tone map and grade` off→on restore, once per session — SIGSEGVed the loop thread in
  `vkDestroyImageView` (read at address 0) and killed the process; the off side and boot-time values were fine, only the live restore path
  crashed. The teardown hole (found at the device seam, `VulkanDevice`): a released post-chain target stopped owning its views — a stale
  holder could still look one up from the view cache and name it in a later frame, whose work the release's deferred destroy (tied to the
  release frame's fence) does not wait for, and a view newly asked for after the destroy ran was cut on the texture's empty entry and
  recorded nowhere, so it outlived its image. Either leaves the driver a view whose image is gone, which is what its next
  `vkDestroyImageView` dereferences at 0. The fix is the release itself (contract in [resource-layer](resource-layer.md) "The handle's
  shape"): a texture whose release has begun hands out no views — its cached lookups drop the moment the release registers and further asks
  answer the null view — so no frame after the release can name a doomed view; the deferred destroy of the view objects is unchanged.
  A/B evidence: the desktop (RTX 3060, `--headless`, fault tracking on) never reproduced the crash across 8244 channel `gfx` flips of every
  post-chain switch with camera motion between rounds, and an earlier round of single and combined tone-map waves (**not yet reproducible on
  desktop** — the device's tighter memory and present timing is what made the window land); the fixed build soaked 8 min of random
  off→on restore waves over 16 post-chain rows — 5272 flips, ~165 of them a `Tone map and grade` off→on restore — with frames running,
  zero crashes, picture unharmed (before/after at a pinned camera pose identical). Metal: same shared contract at its own backend seam,
  unchanged and untested here.

## Code mods

Code mods and Harmony are unsupported on Android: patching methods needs a JIT, and Android gives no app process one (an app process cannot
make writable memory executable); the game's JIT publish is a standing modding contract
([modding](modding.md) "Loading") that Android cannot meet.
