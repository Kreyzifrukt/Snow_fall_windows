using System.Windows;
using System.Windows.Media;
using Flake.Rendering;

namespace Flake.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("window profile preserves screen coordinates when resized", WindowProfilePreservesScreenCoordinates),
            ("released window snow is grouped into small drift chunks", ReleasedWindowSnowIsGroupedIntoDrifts),
            ("a small edge shrink releases a small snow piece", SmallEdgeShrinkReleasesSnowPiece),
            ("released snow masses stay small", ReleasedSnowMassesStaySmall),
            ("resizing both window edges releases separate snowdrifts", ResizingBothEdgesKeepsDriftsSeparate),
            ("falling drift deposits a wide snow mound on a window", FallingDriftDepositsWideWindowMound),
            ("falling drift deposits a soft mound on desktop", FallingDriftDepositsSoftGroundMound),
            ("shrinking window releases snow beyond its edge", ShrinkingWindowReleasesSnowBeyondNewEdge),
            ("shrinking window height releases snow beyond bottom edge", ShrinkingWindowHeightReleasesSnow),
            ("last snow profile segments stay inside resized window bounds", WindowSnowSegmentsStayWithinResizedBounds),
            ("desktop shell windows are excluded from fullscreen detection", DesktopShellWindowsAreExcluded),
            ("moving a window releases snow at its old screen coordinates", WindowMoveReleasesSnowAtOldScreenCoordinates),
            ("released snow cannot land back on its moved window", ReleasedSnowCannotLandOnItsMovedWindow),
            ("fast flake path lands on window surface", FastFlakePathLands),
            ("entering a window below its top does not land", EnteringWindowBelowTopDoesNotLand),
            ("window collision only accepts downward motion", WindowCollisionRequiresDownwardMotion),
            ("window top crossing at horizontal entry is detected", WindowTopCrossingAtHorizontalEntryIsDetected),
            ("desktop profile survives viewport resize", DesktopProfileSurvivesResize),
            ("screen bounds convert through WPF transform", ScreenBoundsConvertThroughTransform),
            ("stopping emission keeps existing particles active", StopEmissionKeepsExistingParticlesActive)
        };

        var failures = 0;
        foreach (var (name, run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {exception.Message}");
            }
        }

        Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
        return failures == 0 ? 0 : 1;
    }

    private static void WindowProfilePreservesScreenCoordinates()
    {
        var patch = new WindowSnowPatch(new IntPtr(1), new Rect(100, 100, 400, 300));
        patch.DepositTop(300, 8);
        var before = patch.GetTopHeight(300);
        patch.UpdateBounds(new Rect(100, 100, 600, 300));
        AssertNear(before, patch.GetTopHeight(300), 0.8, "screen-space top profile");
        Assert(patch.GetTopHeight(520) < 0.01,
            "newly exposed window area must not inherit stretched snow");
    }

    private static void ReleasedWindowSnowIsGroupedIntoDrifts()
    {
        var patch = new WindowSnowPatch(new IntPtr(40), new Rect(100, 100, 320, 240));
        for (var x = 112.0; x <= 408; x += 8)
        {
            patch.DepositTop(x, 5);
        }

        var releases = new List<SnowRelease>();
        patch.SnowDropped += releases.Add;
        patch.ReleaseAllSnow();

        Assert(releases.Count > 0, "removing a window must release its snow");
        Assert(releases.Count > 10 && releases.Count < 50,
            "snow should release in several small pieces instead of a few large clumps");
        Assert(releases.All(release => release.Width <= 4.5),
            "released pieces must stay narrow and separated instead of forming a continuous falling curtain");
    }

    private static void ResizingBothEdgesKeepsDriftsSeparate()
    {
        var patch = new WindowSnowPatch(new IntPtr(42), new Rect(100, 100, 400, 240));
        patch.DepositTop(105, 8);
        patch.DepositTop(495, 8);
        var releases = new List<SnowRelease>();
        patch.SnowDropped += releases.Add;

        patch.UpdateBounds(new Rect(110, 100, 380, 240));

        Assert(releases.Count >= 2, "snow lost from both edges must form separate falling masses");
        var minX = releases.Min(release => release.X);
        var maxX = releases.Max(release => release.X);
        Assert(maxX - minX > 300, "snow from opposite edges must not be merged into one clump in the middle");
    }

    private static void SmallEdgeShrinkReleasesSnowPiece()
    {
        var patch = new WindowSnowPatch(new IntPtr(43), new Rect(100, 100, 400, 240));
        patch.DepositTop(496, 6);
        var releases = new List<SnowRelease>();
        patch.SnowDropped += releases.Add;

        patch.UpdateBounds(new Rect(100, 100, 396, 240));

        Assert(releases.Count > 0,
            "a small amount of surface removed by a resize must release immediately");
        Assert(releases.All(release => release.Width <= 4.1),
            "a single lost sample must not wait for a large chunk to form");
    }

    private static void ReleasedSnowMassesStaySmall()
    {
        var drift = new SnowDrift(new SnowRelease(50, 50, 48, 20, 0), new Random(1));

        Assert(drift.Width <= 6,
            "a released snow mass must not become a large clump");
        Assert(drift.Height <= 3,
            "a released snow mass must keep a thin snow-like profile");

        for (var index = 0; index < 32; index++)
        {
            drift.Absorb(new SnowRelease(50 + index * 0.2, 50, 48, 20, 0));
        }

        Assert(drift.Width <= 6 && drift.Height <= 3,
            "repeated nearby releases must not turn a small falling piece into a huge clump");
    }

    private static void FallingDriftDepositsWideWindowMound()
    {
        var patch = new WindowSnowPatch(new IntPtr(41), new Rect(100, 100, 320, 240));
        patch.DepositDrift(260, 40, 8);

        Assert(patch.GetTopHeight(245) > 0.5, "the left side of the clump must deposit snow");
        Assert(patch.GetTopHeight(275) > 0.5, "the right side of the clump must deposit snow");
        Assert(patch.GetTopHeight(260) > patch.GetTopHeight(300),
            "the deposited snow should form a centered mound");
    }

    private static void FallingDriftDepositsSoftGroundMound()
    {
        var surface = new SnowSurface();
        surface.Resize(400, 300);
        surface.AccumulateDrift(200, 40, 8);

        Assert(surface.GetHeightAt(200) > 1, "a falling drift must add visible snow");
        Assert(surface.GetHeightAt(200) > surface.GetHeightAt(150),
            "the deposited drift should form a soft mound rather than a flat strip");
    }

    private static void ShrinkingWindowReleasesSnowBeyondNewEdge()
    {
        var patch = new WindowSnowPatch(new IntPtr(10), new Rect(100, 100, 400, 300));
        patch.DepositTop(150, 8);
        patch.DepositTop(350, 8);
        var released = new List<SnowRelease>();
        patch.SnowDropped += released.Add;

        patch.UpdateBounds(new Rect(100, 100, 200, 300));

        Assert(released.Any(drop => drop.X > 200 && drop.Height > 0.25),
            "snow beyond the new right edge must be released as falling snow");
        Assert(patch.GetTopHeight(150) > 4,
            "snow still above the overlapping part of the window must remain in place");
    }

    private static void ShrinkingWindowHeightReleasesSnow()
    {
        var patch = new WindowSnowPatch(new IntPtr(12), new Rect(100, 100, 400, 300));
        patch.DepositSide(150, 8, left: true);
        patch.DepositSide(350, 8, left: true);
        var released = new List<SnowRelease>();
        patch.SnowDropped += released.Add;

        patch.UpdateBounds(new Rect(100, 100, 400, 200));

        Assert(released.Any(drop => drop.Y > 300 && drop.Height > 0.25),
            "snow below the new bottom edge must be released");
        Assert(patch.GetSideHeight(150, left: true) > 4,
            "snow on the overlapping vertical edge must remain");
    }

    private static void WindowSnowSegmentsStayWithinResizedBounds()
    {
        var bounds = new Rect(100, 100, 403, 307);
        var patch = new WindowSnowPatch(new IntPtr(44), bounds);
        patch.DepositTop(bounds.Right, 8);
        patch.DepositSide(bounds.Bottom, 8, left: true);

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            patch.Draw(context);
        }

        var drawing = VisualTreeHelper.GetDrawing(visual);
        Assert(drawing is not null, "the snow profile must produce drawing geometry");
        var segments = drawing!.Children.OfType<GeometryDrawing>().ToArray();
        Assert(segments.Length > 0, "the edge samples must produce visible snow segments");
        Assert(segments.All(segment => segment.Bounds.Right <= bounds.Right + 0.01),
            "the final top segment must not extend beyond the right window edge");
        Assert(segments.All(segment => segment.Bounds.Bottom <= bounds.Bottom + 0.01),
            "the final side segment must not extend beyond the bottom window edge");
    }

    private static void DesktopShellWindowsAreExcluded()
    {
        Assert(WindowSnowSurface.IsDesktopHostWindowClass("Progman"),
            "Progman must not be classified as a fullscreen application");
        Assert(WindowSnowSurface.IsDesktopHostWindowClass("WorkerW"),
            "WorkerW must not be classified as a fullscreen application");
        Assert(WindowSnowSurface.IsDesktopHostWindowClass("Shell_TrayWnd"),
            "the taskbar must not be classified as a fullscreen application");
        Assert(!WindowSnowSurface.IsDesktopHostWindowClass("Chrome_WidgetWin_1"),
            "ordinary application windows must remain eligible for fullscreen detection");
    }

    private static void WindowMoveReleasesSnowAtOldScreenCoordinates()
    {
        var patch = new WindowSnowPatch(new IntPtr(2), new Rect(100, 100, 400, 300));
        patch.DepositTop(300, 8);
        patch.DepositSide(200, 6, left: true);
        var releases = new List<SnowRelease>();
        patch.SnowDropped += releases.Add;

        patch.UpdateBounds(new Rect(180, 140, 400, 300));

        Assert(releases.Count > 0, "moving a window must release its accumulated snow");
        Assert(releases.All(release => release.ExcludedWindowHandle == patch.Handle),
            "every released piece must retain the handle of the window that moved");
        Assert(releases.Any(release => Math.Abs(release.X - 300) < 12),
            "top snow must fall from the old screen-space position");
        Assert(releases.Any(release => Math.Abs(release.X - 100) < 12 && Math.Abs(release.Y - 200) < 12),
            "side snow must fall from the old screen-space position");
        Assert(patch.GetTopHeight(300) < 0.01,
            "the moved window must not carry its old top snow");
        Assert(patch.GetSideHeight(200, left: true) < 0.01,
            "the moved window must not carry its old side snow");
    }

    private static void ReleasedSnowCannotLandOnItsMovedWindow()
    {
        var handle = new IntPtr(45);
        var release = new SnowRelease(150, 100, 4, 2, 0, handle);
        var drift = new SnowDrift(release, new Random(1));
        Assert(drift.ExcludedWindowHandle == handle,
            "a falling piece must remember which moving window released it");

        var patch = new WindowSnowPatch(handle, new Rect(100, 100, 300, 200));
        var landedBackOnSource = WindowSnowSurface.TryLandDriftOnPatches(
            new[] { patch }, 150, 90, 150, 110, 4, 2, drift.ExcludedWindowHandle);

        Assert(!landedBackOnSource,
            "released snow must ignore the same window after that window has moved");
        Assert(patch.GetTopHeight(150) < 0.01,
            "the moving source window must not receive its released snow again");

        var landedOnAnotherSurface = WindowSnowSurface.TryLandDriftOnPatches(
            new[] { patch }, 150, 90, 150, 110, 4, 2, IntPtr.Zero);
        Assert(landedOnAnotherSurface,
            "the same falling path must still land when the surface is not excluded");
    }

    private static void FastFlakePathLands()
    {
        var patch = new WindowSnowPatch(new IntPtr(3), new Rect(100, 100, 400, 300));
        var landed = patch.TryLandFlake(200, 80, 350, 130, 3);
        Assert(landed, "a diagonal path crossing the top edge must register a landing");
        Assert(patch.GetTopHeight(300) > 0, "landing must deposit snow at the crossing location");
    }

    private static void EnteringWindowBelowTopDoesNotLand()
    {
        var patch = new WindowSnowPatch(new IntPtr(30), new Rect(100, 100, 400, 300));
        var landed = patch.TryLandFlake(50, 120, 150, 125, 3);
        Assert(!landed, "moving horizontally into a window below its top edge must not register a landing");
        Assert(patch.GetTopHeight(120) < 0.01, "a false collision must not deposit snow");
    }

    private static void WindowCollisionRequiresDownwardMotion()
    {
        var patch = new WindowSnowPatch(new IntPtr(31), new Rect(100, 100, 400, 300));
        var landed = patch.TryLandFlake(150, 130, 150, 80, 3);
        Assert(!landed, "an upward-moving flake must not land on a top edge");
    }

    private static void WindowTopCrossingAtHorizontalEntryIsDetected()
    {
        var patch = new WindowSnowPatch(new IntPtr(32), new Rect(100, 100, 400, 300));
        var landed = patch.TryLandFlake(50, 80, 150, 120, 3);
        Assert(landed, "a falling path crossing the top edge at the window boundary must land");
        Assert(patch.GetTopHeight(100) > 0, "snow must be deposited at the actual crossing point");
    }

    private static void DesktopProfileSurvivesResize()
    {
        var surface = new SnowSurface();
        surface.Resize(400, 300);
        surface.Accumulate(200, 3);
        var before = surface.GetHeightAt(200);
        surface.Resize(800, 300);
        AssertNear(before, surface.GetHeightAt(400), 0.5, "resized desktop profile");
    }

    private static void ScreenBoundsConvertThroughTransform()
    {
        var local = WindowSnowSurface.ConvertScreenBounds(
            new Rect(-1920, 0, 1280, 1024),
            point => new Point((point.X + 1920) / 2, point.Y / 1.5));
        AssertNear(0, local.Left, 0.01, "transformed left");
        AssertNear(0, local.Top, 0.01, "transformed top");
        AssertNear(640, local.Width, 0.01, "transformed width");
        AssertNear(1024 / 1.5, local.Height, 0.01, "transformed height");
    }

    private static void StopEmissionKeepsExistingParticlesActive()
    {
        var state = new SnowfallState();
        Assert(state.ToggleGeneration() == false, "generation must turn off");
        Assert(state.ShouldAdvanceExistingParticles, "existing particles must continue updating");
        Assert(!state.ShouldRespawnLandedParticles, "landed particles must not respawn after stopping");
        Assert(state.TogglePause(), "pause remains a separate control");
        Assert(!state.ShouldAdvanceExistingParticles, "an explicit pause must still stop updates");
    }

    private static void AssertNear(double expected, double actual, double tolerance, string label)
    {
        if (Math.Abs(expected - actual) > tolerance)
        {
            throw new InvalidOperationException($"{label}: expected {expected:F2}, got {actual:F2} (tolerance {tolerance:F2})");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
