# MERGE-NOTES — M5b mobile HUD (android-ui worktree)

Branch `android-ui` @ 158a4bd93 + uncommitted working tree. NEVER committed (dispatch rule). No tests added (repo rule).

## What is here (files)

| File | Change | Why |
|---|---|---|
| `src/Meitou.Game/Ui/Mobile/MobileControls.cs` | new | `IMobileControls` + static `MobileControls.Active` — the seam the touch workstream's drag mode plugs into. |
| `src/Meitou.Game/Ui/Mobile/MobileHud.cs` | new | The corner cluster: hides the desktop corner panels on mobile, shifts the squad bar clear, composes the two popups + three round buttons. |
| `src/Meitou.Game/PlayerInterface.cs` | edit | `MobileUi` flag (set by the Android boot; logs `android   ui: mobile scale 2`), `MobileUiScale` const (=2), `MobileScale`, `InterfaceScale` getter = setting × factor (setter/painter get the effective value). Flag off ⇒ factor 1 ⇒ every expression identical to before. |
| `src/Meitou.Game/PlayerInterface.Ui.cs` | edit | Painter created at the effective scale; `MobileStatsOpen`/`MobileActionsOpen` state; `MobileHud.BindHud` in `BindUi`; cluster add in `ArrangeBase`; cluster clicks branch in `ClickHudControl` + `MobileHudPress`; `ToggleOverviewTab(int)` extraction (name-based path unchanged); `UiBaseKey` gains 3 bools (false on desktop ⇒ same key); `RightHudPanels` now `internal`. |
| `src/Meitou.Game/Rendering/Ui/UiPainter.cs` | edit | `MobileDisc` control type + `DiscIcon` property: coded 24-side disc + rim + pan/select glyph (dispatch allowed "UiPainter drawing hooks OK"; precedent: the vector `SpeakerIcon` type). Untouched for every other control type. |
| `src/Meitou.Game/Ui/HudPanels.cs` | edit | `MedicalRowsFrame` accessor (read-only view of the rows already bound this frame — the popup shows the panel's exact rows, no data copy). |
| `docs/android-port.md` | edit | "Mobile HUD" section; the "desktop scale" note updated. |

Desktop regression proof (read-verified): every new draw/bind path is behind `MobileUi` (set only by the Android boot) or a control type/name that only
`MobileHud` creates. `InterfaceScale` getter ×1 with the flag off ⇒ identity; `HudScale`/`HudUiScale`/`PlaceHudPanels` math unchanged; the faithful HUD's
controls get no `InterfaceScale` mark differently than today (`MarkHudScale` gate is `HudScale != InterfaceScale`, same values when flag off).

## AndroidGameLoop.cs lines to add (the orchestrator/gesture worktree applies — this worktree did not touch the loop)

Anchor: `AndroidGameLoop.BootWorld()` —

```csharp
            if (!ReadScene()) return;
            host.BootHost.Boot(_context, interactive: true);
            host.Sound.AttachAudio();
            CreateInterfacePainter();
            host.Player.MobileUi = true;                     // <-- 1: mobile scale + corner cluster (logs 'android ui: mobile scale 2')
            ApplyMobileProfile();
```

No draw-order line is needed anywhere: the cluster is composed inside `ArrangeUi`, which `host.Player.Draw` (already called by `DrawInterface`)
arranges and the existing `UiPainter.Draw` draws.

## MobileControls wiring (at the gesture-agent merge)

Seam shape (this worktree, `Meitou.Game.Ui.Mobile`):

```csharp
public interface IMobileControls
{
    bool DragPansCamera { get; }      // mode the button shows (icon)
    bool ToggleDragMode();            // what the button press calls
}

public static class MobileControls
{
    public static IMobileControls? Active { get; set; }     // unset: mode reads 'select', toggle is a no-op
}
```

Gesture worktree adds a thin adapter over its own mode (names are theirs — implement the interface, don't change it), e.g.:

```csharp
sealed class TouchDragModeControls : IMobileControls
{
    public bool DragPansCamera => TouchInputAdapter.Mode == TouchMode.Pan;   // their enum
    public bool ToggleDragMode()
    {
        TouchInputAdapter.ToggleMode();                                      // their toggle
        return TouchInputAdapter.Mode == TouchMode.Pan;
    }
}
```

Assignment line, same `BootWorld` anchor (order vs. line 1 irrelevant; idempotent):

```csharp
            Ui.Mobile.MobileControls.Active = new Ui.Mobile.TouchDragModeControls();   // or wherever the adapter lives
```

Before this merge the bottom-right button still draws (select-marquee icon) and its click is safely consumed.

## Layout at 2400×1080 (scale factor 2, all derived from base×s in MobileHud)

- [Actions] disc 120×120 at (24, 780); [Stats] disc 120×120 at (24, 928) (bottom-left corner stack, 20 px apart, 24 px margins).
- Drag-mode disc 120×120 at (2248, 928) (bottom-right corner).
- Stats popup (open): x 24, bottom y 776, 608 wide, ~466 tall (11 medical rows) — grows up.
- Actions popup alone: x 24, bottom y 776, 540×620. Both open: actions at x 660 (stats width + 24 gap), no overlap; total span 1200 < 2400.
- Tiles/buttons 112×112 (spec 96–128), speed row of 4 (pause bars + "1x/2x/5x" from `ButtonSpeed`), floor arrows 68×26 pair in the header.
- Hit targets: title menu buttons ride `WindowScale` = 2 (the ~15 px CANCEL → ~30 px); full finger size for the screens is the device round's
  verdict on `MobileUiScale` (one const to raise).

## Semantics decided (dispatch left ambiguous; documented choice)

Each corner button toggles **its own** panel; both open = side-by-side layout above. "Tapping the other hides" is realised by the per-button toggle
(tap a button again ⇒ its panel hides); the "both open at once" requirement makes mutual exclusion unreachable-by-design, so the stacking rule wins.

## Gates (all 0 warnings)

- `dotnet build MeitouClient.slnx -c Release` → 0 W / 0 E. **PASS**
- `dotnet build src\Meitou.Droid -p:MeitouMetal=false` (arm64) → 0 W / 0 E. **PASS**
- `dotnet build src\Meitou.Droid -p:MeitouMetal=false -p:MeitouAndroidAbis=android-x64` → 0 W / 0 E. **PASS**
