using System.Windows;
using Flake.Rendering;

namespace Flake.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("window profile follows resize", WindowProfileFollowsResize),
            ("shrinking window releases snow beyond its edge", ShrinkingWindowReleasesSnowBeyondNewEdge),
            ("resizing window preserves snow screen coordinates", ResizingWindowPreservesScreenCoordinates),
            ("shrinking window height releases snow beyond bottom edge", ShrinkingWindowHeightReleasesSnow),
            ("desktop shell windows are excluded from fullscreen detection", DesktopShellWindowsAreExcluded),
            ("snow falls when its window moves", WindowMoveReleasesAccumulatedSnow),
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

    private static void WindowProfileFollowsResize()
    {
        var patch = new WindowSnowPatch(new IntPtr(1), new Rect(100, 100, 400, 300));
        patch.DepositTop(300, 8);
        var before = patch.GetTopHeight(300);
        patch.UpdateBounds(new Rect(100, 100, 600, 300));
        AssertNear(before, patch.GetTopHeight(400), 0.8, "resized top profile");
    }

    private static void ShrinkingWindowReleasesSnowBeyondNewEdge()
    {
        var patch = new WindowSnowPatch(new IntPtr(10), new Rect(100, 100, 400, 300));
        patch.DepositTop(150, 8);
        patch.DepositTop(350, 8);
        var released = new List<(double X, double Y, double Amount)>();
        patch.SnowDropped += (x, y, amount) => released.Add((x, y, amount));

        patch.UpdateBounds(new Rect(100, 100, 200, 300));

        Assert(released.Any(drop => drop.X > 200 && drop.Amount > 0.25),
            "snow beyond the new right edge must be released as falling snow");
        Assert(patch.GetTopHeight(150) > 4,
            "snow still above the overlapping part of the window must remain in place");
    }

    private static void ResizingWindowPreservesScreenCoordinates()
    {
        var patch = new WindowSnowPatch(new IntPtr(11), new Rect(100, 100, 400, 300));
        patch.DepositTop(300, 8);
        var before = patch.GetTopHeight(300);

        patch.UpdateBounds(new Rect(100, 100, 600, 300));

        AssertNear(before, patch.GetTopHeight(300), 0.8,
            "snow must stay at the same screen coordinate when the window grows");
        Assert(patch.GetTopHeight(520) < 0.01,
            "newly exposed window area must not inherit stretched snow");
    }

    private static void ShrinkingWindowHeightReleasesSnow()
    {
        var patch = new WindowSnowPatch(new IntPtr(12), new Rect(100, 100, 400, 300));
        patch.DepositSide(150, 8, left: true);
        patch.DepositSide(350, 8, left: true);
        var released = new List<(double X, double Y, double Amount)>();
        patch.SnowDropped += (x, y, amount) => released.Add((x, y, amount));

        patch.UpdateBounds(new Rect(100, 100, 400, 200));

        Assert(released.Any(drop => drop.Y > 300 && drop.Amount > 0.25),
            "snow below the new bottom edge must be released");
        Assert(patch.GetSideHeight(150, left: true) > 4,
            "snow on the overlapping vertical edge must remain");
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

    private static void WindowMoveReleasesAccumulatedSnow()
    {
        var patch = new WindowSnowPatch(new IntPtr(2), new Rect(100, 100, 400, 300));
        patch.DepositTop(300, 8);
        var releasedAmount = 0.0;
        patch.SnowDropped += (_, _, amount) => releasedAmount += amount;
        patch.UpdateBounds(new Rect(180, 140, 400, 300));
        Assert(releasedAmount > 0, "moving a window must release snow at the old screen coordinates");
        Assert(patch.GetTopHeight(300) < 0.01, "the moved window must not carry old snow with it");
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
