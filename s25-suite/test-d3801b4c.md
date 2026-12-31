# S25 device suite — build-mode tap fix (build `d3801b4c` + follow-up)

Device: Samsung Galaxy S25 (`R3CY902R0MV`), app `com.meitou.android`, Debug apk `install -r` (no `pm clear`), interfaceScale 0.8.
Evidence: `gameplay/fix-buildtap/` (raw screencaps 2340×1080 + `log-actions-01..06.txt` pulls).
Load: title CONTINUE (autosave2, Day 2, 1 member, bar scene, Flick selected).

## Checks

| # | Check | Result |
|---|-------|--------|
| 1 | Boot → CONTINUE loads the save to the bar scene, Flick selected | PASS (`35-relaunch.png`, `37-loaded.png`) |
| 2 | Cog drawer opens; Build tile opens the lifted build window | PASS (prior run same build, `02-drawer.png`…`05-build-open.png`) |
| 3 | CAMPING rail row holds Torch Post (window title, ghost follows) | PASS (`08-held.png`) |
| 4 | **Ground tap with a building in hand places the ghost AT the finger point** (press-time placement) | PASS — ghost stood at every probe point (`10-after-tap1`, `16-pan-open-tap`, `33-x-close` red ghost at the X-tap point) |
| 5 | **The tap answers with the placement's refusal, never a walk** — red ghost + notice "Can't build too close to another town."; no `Flick #0: ... GoTo` line in the log diff while build mode held the item | PASS — log diffs 0 Flick lines across all in-build taps (`log-actions-01/02` diff, `log-actions-03/04`) |
| 6 | Long-press (right click) in build mode: drops the held building; no walk issued (desktop-faithful) | PASS — unchanged path, exercised in prior suite (`fix-p2`) |
| 7 | Tap-to-walk regression: building not held (build window closed), Flick selected, ground tap → `Flick #0: Idle -> GoTo, started by an order as Move order` → `GoTo -> Idle` | PASS (`log-actions-05/06` diff, day 2 22:07 tick 1/40) |
| 8 | CONFIRM flow on device (green ghost → queue → CONFIRM starts a construction job) | **NOT EXERCISED** — every visible ground pixel in the bar scene is inside the town block radius (25-point tap sweep + top-band sweep: uniform "Can't build too close to another town.", zero green-ghost pixels detected in any screencap). The CONFIRM button is correctly disabled with the empty queue throughout. Queue/Confirm logic is unit-tested (`dotnet test`, 480 passed) |
| 9 | Tutorial popup (Building gates and walls) renders and blocks its area; taps land on its buttons where the cog disc does not overlay them | PASS (`22-buildings-cat.png`, `crop-popup.png`) |

## Procedure (repeat)

1. CONTINUE at (200,425). 2. Cog (98,86) → Build tile (491,211). 3. Close drawer. 4. Rail CAMPING row (81,607) → Torch Post held.
5. Tap ground points (raw coords = input tap coords 1:1) — expect ghost at the finger + refusal notice inside town radius, no GoTo lines.
6. Tap CONFIRM (≈2065,447) with empty queue — expect nothing (disabled). 7. Close window X (481,422); tap open ground (600,560) + 1x speed (1980,94) — expect the GoTo log lines and a walk.

Do NOT send KEYCODE_BACK while the game is frontmost — it backgrounds the game to the phone's previous app (`34-back.png`).

## Notes for retest

- Re-run check 8 outside a town block radius (a free world spot or a town-less save) to close it; queue-then-CONFIRM is otherwise fully covered by unit tests.
- The bar scene's whole viewport is town-blocked (TownBlock = 1× town radius; PlacementRules.cs), and adb `input swipe` did not pan the camera (swipe gestures are not taken as camera drags) — a legal spot needs a different save or a longer walk.
