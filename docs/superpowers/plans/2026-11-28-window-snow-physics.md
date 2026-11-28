# Window Snow Physics Implementation Plan

> **For agentic workers:** Implement in the order below. Each task uses test-first changes and is verified by the Windows GitHub Actions workflow.

**Goal:** Keep snow stationary on stationary windows, release it at its previous screen position when a window moves, and keep resize releases small, sparse, and inside the remaining surface bounds.

**Architecture:** Keep window snow profiles in `WindowSnowPatch`, but treat a translated window as loss of support: release its accumulated profile before updating bounds. Use WinEvent location-change notifications to refresh tracked window geometry promptly, with a low-frequency polling fallback. Keep falling fragments as independent small white particles and clip each rendered profile segment to the actual remaining window edge.

**Tech Stack:** C# / .NET 10, WPF, Win32 User32 WinEvent hooks, existing executable geometry test harness.

**Spec:** User-confirmed behavior in conversation, 2026-11-28.

## Global Constraints

- Keep changes on `recovery/stabilize-snowfall`; do not modify `main`.
- Do not alter the appearance of ordinary falling snowflakes.
- Released snow remains white and visually distinct from the snowball objects.
- A stationary window retains its snow.
- A translated window releases snow at its previous screen-space coordinates.
- Resizing releases only snow that loses physical support.
- No new external packages.

## Review Focus

- DWM geometry notifications must not leave the window profile stale during fast dragging.
- Tiny integer/DPI coordinate changes must not accidentally release snow repeatedly.
- Resizing from the left/top edge must preserve only the portions that still have support.
- A narrow window or last partial sample must not render outside its new bounds.
- A full snow-covered window must not create a visually continuous oversized curtain of falling pieces.

---

### Task 1: Detach snow on real window movement and refresh geometry smoothly

**Files:**
- Modify: `src/Flake.App/Rendering/WindowSnowSurface.cs`
- Modify: `src/Flake.App/Rendering/SnowField.cs`
- Test: `tests/Flake.Tests/Program.cs`

**Interfaces:**
- Consumes: existing `WindowSnowPatch.UpdateBounds(Rect)`, `WindowSnowSurface.Refresh(...)`, and `SnowRelease`.
- Produces: `WindowSnowSurface : IDisposable` with a coalesced geometry-change notification and an explicit polling fallback.

- [ ] Add tests proving pure translation emits releases at the previous window coordinates and clears both top and side profiles.
- [ ] Add a test proving a pure resize does not release snow that remains supported.
- [ ] Confirm the movement test fails against the current implementation.
- [ ] Make translation release accumulated snow before updating `Bounds`.
- [ ] Add a top-level `EVENT_OBJECT_LOCATIONCHANGE` WinEvent hook, filter to window objects, coalesce events, and unhook on dispose.
- [ ] Refresh tracked windows on the next render after a location event; retain a slower periodic fallback for newly opened windows and z-order changes.
- [ ] Run the full geometry test suite and inspect the Actions result.

### Task 2: Reduce and separate released snow fragments

**Files:**
- Modify: `src/Flake.App/Rendering/WindowSnowSurface.cs`
- Modify: `src/Flake.App/Rendering/SnowDrift.cs`
- Modify: `src/Flake.App/Rendering/SnowField.cs`
- Test: `tests/Flake.Tests/Program.cs`

**Interfaces:**
- Consumes: `SnowRelease` and the existing snow profile arrays.
- Produces: compact fragments with maximum dimensions of 6 × 3 DIP; profile spacing returns to 8 DIP and a release chunk contains one profile sample.

- [ ] Add tests for full-profile release count, fragment dimensions after repeated absorption, and small resize releases.
- [ ] Confirm the tighter size tests fail against the current implementation.
- [ ] Restore an 8 DIP profile sampling interval; keep a single lost sample as an independent small fragment with gaps between adjacent fragments.
- [ ] Cap fragment dimensions at 6 × 3 DIP and reduce the global fragment cap to 180.
- [ ] Remove any behavior that converts distant releases into a single large or displaced mass.
- [ ] Preserve plain white rendering; do not modify the ordinary snowflake brush or rendering.
- [ ] Run the full geometry test suite and inspect the Actions result.

### Task 3: Clip edge samples to the actual resized window

**Files:**
- Modify: `src/Flake.App/Rendering/WindowSnowSurface.cs`
- Test: `tests/Flake.Tests/Program.cs`

**Interfaces:**
- Consumes: current `Bounds`, top/side profile arrays, and their sample spacing.
- Produces: profile rectangles whose horizontal/vertical segment extents never exceed the remaining window width/height.

- [ ] Add tests for the final top and side segments when the window width/height is not divisible by the sample spacing.
- [ ] Confirm the tests fail because the current last segment extends beyond the window bounds.
- [ ] Clip each top segment to `Bounds.Right - x` and each side segment to `Bounds.Bottom - y`; do not clip the snow's intentional outward depth.
- [ ] Run the full build and geometry suite; verify all tests pass.

## Final verification

- [ ] Inspect the complete branch diff and recent commits.
- [ ] Confirm `main` is unchanged.
- [ ] Confirm the latest Windows build and all geometry tests pass.
- [ ] Report that real visual testing still requires running the app on Windows.
