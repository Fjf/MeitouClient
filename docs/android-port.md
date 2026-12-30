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
  (full-screen landscape, `SensorLandscape`: it follows the phone into either landscape direction) holds one `SurfaceView`; each live surface
  gets a render thread (`AndroidRenderLoop`) running the engine, so the Vulkan device is created and released inside the surface's lifetime
  (`Console` goes to logcat through `LogcatWriter`, tag `Meitou`). The navigation bar is hidden while the game runs (the corner hotkeys reach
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

## The surface seam

- `VulkanDeviceOptions.CreateSurface` + `InstanceExtensions` (`Rendering/Gpu/Core/`) let a host app give the device its surface.
  `AndroidSurfaceFactory` (`Rendering/Display/AndroidVulkan.cs`) adds `VK_KHR_android_surface` and makes the surface from an `ANativeWindow`
  pointer; `IAndroidSurfaceHost` (`Rendering/Display/AndroidSurface.cs`) is what the host app implements. `MainActivity` takes the pointer with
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
- Android's base directory has no content tree, so Meitou's own loose assets (the ones the desktop build copies beside the exe: `Assets/Christmas`,
  `Assets/Kenshmas`, `locale/`) must sit under the files dir with the names the code asks for (`Assets/Christmas`, capital: the Linux filesystem is
  case-sensitive). Without them the boot fails in `MarkerRenderer.Create` (`ChristmasModels` reads them unconditionally).
- The text painter (`DebugOverlay`) tries desktop system-font paths, then the game's Exo2; those paths do not exist on Android, so
  `data/gui/fonts/Exo2-*.ttf` in the staged content is the only hard content requirement — without a font it logs and draws nothing.
- The interface draws at the phone's mobile scale (see "Mobile HUD" below); the game's cursor sprite is not drawn and there is no pointer position until
  the first touch, and the keyboard's tools (settings panel, hotkey overview, debug panels) are not wired. A later scene load re-shows the
  loading screen over the UI (`ReleaseWhenGone` frees only its pictures; the next showing loads them again).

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
  factor (`MobileUiScale`, 2) onto the Interface scale setting through the `InterfaceScale` getter, so everything that setting already drives — the
  faithful screens and their `WindowScale`, the title menu, tooltips, the settings window, the painter's text — grows along the desktop's own
  Interface-scale path while the saved config value never changes. The classic HUD keeps its `HudScale` clamp (to 100%): its layout panels stay at
  their 1080p size, and the phone's own widgets carry their own `UiControl.InterfaceScale` mark and pixel-sized text (`FontPixels`), so the cluster's
  finger sizes hold whatever the setting is. Desktop runs never set the flag; every path is then today's exactly. **Observed** (builds only,
  2026-12-29): the three build gates pass; the sizes and text pixels are constants to tune in the phone's first look round.
- The mobile HUD (`Ui/Mobile/MobileHud`, the faithful in-game HUD only, under the same `UiVisible` rule as the HUD; finger-sized controls, 120 px on
  the 2400×1080 panel) is five elements:
  - **Menu drawer** (top-left, a cogwheel disc): the hub for most one-tap actions — quicksave, quickload, build, floor up/down, help, server settings
    (shown on a server), game settings and the game menu (whatever path the Escape binding opens: save, load, options, quit). Tapping the cog toggles
    the drawer; another tap on a tile runs its action through the same bindings the desktop buttons use, and closes the drawer.
  - **Time element** (top-right, its own compact plate): the clock and money the HUD binds, the pause toggle and the speed steps 0-3 (the lit one as
    the HUD lights it), and to the right of the speed steps its own **drag-mode button** (crossed arrows panning, marquee box selecting; it reads and
    toggles `Ui/Mobile/MobileControls.Active` (`IMobileControls`), the seam the touch workstream assigns its drag mode to; state shows as a brighter
    fill and rim). Always visible; the clock and money move out of the old popup headers here.
  - **Stats + actions popups** (bottom-left, two round discs): the stats popup shows the lead's name, state word and the medical rows (the very rows
    and values the panel binds, in the game's own life-bar skins). The actions popup holds the squad orders — medic, rescue, rest, block, hold,
    passive, ranged (aim), sneak, taunt, the run/walk/crawl cycle, select all and attack move — each firing the same `InputAction` its desktop key or
    numpad binding does (numpad orders per `InputBindings`: block KP0, hold KP1, passive KP2, aim KP3, sneak KP4, taunt KP5, cycle run KP6, medic
    KP7/H, rescue KP8/J, rest L, ` = select all, X = attack move). Popups anchor at the bottom-left and grow up from the buttons; with both open the
    actions popup sits right of the stats popup (defined non-overlap); open state shows as a brighter disc fill and rim (fills and rims, never a side
    bar).
  - **Roster** (bottom-middle): the squad's portraits in a row; tapping a portrait selects that character, as the squad bar's portraits do.
  - **Hotkey row** (bottom-right): three **bindable slots** in a triangle anchored at the corner — two along the bottom edge, the third nestled above
    them — with a smaller **set switch** to their upper-right. A slot taps as its bound action's press and draws that action's **text caption**
    (icon art may replace the text later, so caption painting is one named step); a press on its corner badge opens a picker listing the
    mobile-suitable actions; four
    sets cycle through the switch. The slots and sets persist in the user's config; a slot with no binding shows a `+` and only opens the picker.
  - The panels all this replaces — the information group (`InformationPanel`, `ExtendingPanel`, `MedicalPanel`, `BountyPanel`) and every bottom-half
    panel past `RightHudPanels` — are hidden by the bindings while the flag runs; the squad bar keeps its place unless an element sits in it, which it
    then clears. The title and menu screens are untouched but ride the larger scale (the title's ~15 px buttons double with the window).
- Plates, buttons and bars are the game's own skins (`Kenshi_FloatingPanelSkin`, `Kenshi_Button1Skin`, `Kenshi_FloorArrow*Skin`,
  `Kenshi_LifeBar*Skin`); discs are drawn vectors (a 24-sided wheel: `UiPainter`'s `MobileDisc` control type), so the HUD adds no art assets. New
  captions go through `Loc.Tr` and every built-in catalog.
- Two-finger gestures ride the injection path (the adapter injects the engine's own keys, so bindings and mods see them): pan (WASD), pinch = wheel
  zoom, and twist about the pair's midpoint rotates the camera (`RotateLeft` / `RotateRight`, the Q / E actions).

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
  cycles (including mid-field IME switches) `log.txt` shows the swapchain line once per boot only, at boot. The engine's focus edge catches every way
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

## Code mods

Code mods and Harmony are unsupported on Android: patching methods needs a JIT, and Android gives no app process one (an app process cannot
make writable memory executable); the game's JIT publish is a standing modding contract
([modding](modding.md) "Loading") that Android cannot meet.
