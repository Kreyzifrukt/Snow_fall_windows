using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using WpfPoint = System.Windows.Point;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;

namespace Flake.Rendering;

internal enum WindowSnowEdge
{
    Top,
    Left,
    Right
}

internal readonly record struct WindowSnowHit(
    WindowSnowPatch Patch,
    WindowSnowEdge Edge,
    double Position,
    double Surface);

/// <summary>
/// Tracks visible top-level application windows and draws a thin snow layer on their
/// top and side edges. It never changes the native windows or their client areas.
/// </summary>
internal sealed class WindowSnowSurface : IDisposable
{
    private const double SampleSpacing = 8;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WinEventOutOfContext = 0;
    private const int ObjectIdWindow = 0;
    private const int ChildIdSelf = 0;
    private readonly WinEventProc _locationChangeCallback;
    private readonly IntPtr _locationChangeHook;
    private int _refreshRequested = 1;
    private const uint OwnerWindow = 4;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private readonly Dictionary<IntPtr, WindowSnowPatch> _patches = [];
    private List<WindowSnowPatch> _orderedPatches = [];

    public event Action<SnowRelease>? SnowDropped;

    public WindowSnowSurface()
    {
        _locationChangeCallback = HandleLocationChange;
        _locationChangeHook = SetWinEventHook(
            EventObjectLocationChange,
            EventObjectLocationChange,
            IntPtr.Zero,
            _locationChangeCallback,
            0,
            0,
            WinEventOutOfContext);
    }

    public bool HasLocationChangeHook => _locationChangeHook != IntPtr.Zero;

    /// <summary>Returns true once for each coalesced batch of top-level window movement events.</summary>
    public bool ConsumeRefreshRequest() => Interlocked.Exchange(ref _refreshRequested, 0) != 0;

    private void HandleLocationChange(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        if (window != IntPtr.Zero && objectId == ObjectIdWindow && childId == ChildIdSelf)
        {
            Interlocked.Exchange(ref _refreshRequested, 1);
        }
    }

    public void Dispose()
    {
        if (_locationChangeHook != IntPtr.Zero)
        {
            _ = UnhookWinEvent(_locationChangeHook);
        }
    }

    public static bool IsFullscreenForegroundWindow(int ownProcessId)
    {
        var handle = GetForegroundWindow();
        // The desktop shell itself covers the monitor, but it is not a fullscreen app.
        // Clicking an empty desktop can activate Progman or WorkerW.
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) || IsDesktopHostWindow(handle))
        {
            return false;
        }

        GetWindowThreadProcessId(handle, out var processId);
        if (processId == (uint)ownProcessId || !TryGetVisibleBounds(handle, out var windowBounds))
        {
            return false;
        }

        var monitor = MonitorFromWindow(handle, 2);
        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref monitorInfo))
        {
            return false;
        }

        var bounds = monitorInfo.Monitor;
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        return width > 0 && height > 0 &&
            windowBounds.Left <= bounds.Left + 2 && windowBounds.Top <= bounds.Top + 2 &&
            windowBounds.Right >= bounds.Right - 2 && windowBounds.Bottom >= bounds.Bottom - 2;
    }

    public void Refresh(Func<WpfPoint, WpfPoint> screenToLocal, int ownProcessId, double width, double height)
    {
        var ordered = new List<WindowSnowPatch>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsIconic(handle) || IsCloaked(handle) ||
                GetWindow(handle, OwnerWindow) != IntPtr.Zero ||
                IsDesktopHostWindow(handle))
            {
                return true;
            }

            GetWindowThreadProcessId(handle, out var processId);
            if (processId == (uint)ownProcessId || !TryGetVisibleBounds(handle, out var nativeRect))
            {
                return true;
            }

            var screenBounds = new Rect(
                nativeRect.Left,
                nativeRect.Top,
                nativeRect.Right - nativeRect.Left,
                nativeRect.Bottom - nativeRect.Top);
            var bounds = ConvertScreenBounds(screenBounds, screenToLocal);
            if (bounds.Width < 150 || bounds.Height < 90 ||
                bounds.Right < 0 || bounds.Bottom < 0 || bounds.Left > width || bounds.Top > height)
            {
                return true;
            }

            if (!_patches.TryGetValue(handle, out var patch))
            {
                patch = new WindowSnowPatch(handle, bounds);
                patch.SnowDropped += release => SnowDropped?.Invoke(release);
                _patches.Add(handle, patch);
            }
            else
            {
                patch.UpdateBounds(bounds);
            }

            ordered.Add(patch);
            return ordered.Count < 120;
        }, IntPtr.Zero);

        var activeHandles = ordered.Select(patch => patch.Handle).ToHashSet();
        foreach (var staleHandle in _patches.Keys.Where(handle => !activeHandles.Contains(handle)).ToArray())
        {
            _patches[staleHandle].ReleaseAllSnow();
            _patches.Remove(staleHandle);
        }

        _orderedPatches = ordered;
    }

    internal static Rect ConvertScreenBounds(Rect screenBounds, Func<WpfPoint, WpfPoint> screenToLocal)
    {
        var topLeft = screenToLocal(screenBounds.TopLeft);
        var bottomRight = screenToLocal(screenBounds.BottomRight);
        return new Rect(topLeft, bottomRight);
    }

    public bool TryGetTopSurfaceAt(double x, double centerY, double radius, out double surfaceY)
    {
        foreach (var patch in _orderedPatches)
        {
            if (x < patch.Bounds.Left || x > patch.Bounds.Right) continue;
            var candidate = patch.Bounds.Top - patch.GetTopHeight(x);
            if (Math.Abs(centerY + radius - candidate) <= 7)
            {
                surfaceY = candidate;
                return true;
            }
        }
        surfaceY = 0;
        return false;
    }

    public bool TryLandDrift(
        double oldX,
        double oldBottom,
        double newX,
        double newBottom,
        double driftWidth,
        double driftHeight,
        IntPtr excludedWindowHandle = default)
    {
        return TryLandDriftOnPatches(
            _orderedPatches,
            oldX,
            oldBottom,
            newX,
            newBottom,
            driftWidth,
            driftHeight,
            excludedWindowHandle);
    }

    internal static bool TryLandDriftOnPatches(
        IReadOnlyList<WindowSnowPatch> orderedPatches,
        double oldX,
        double oldBottom,
        double newX,
        double newBottom,
        double driftWidth,
        double driftHeight,
        IntPtr excludedWindowHandle)
    {
        var halfWidth = Math.Max(4, driftWidth * 0.5);
        var offsets = new[] { -halfWidth * 0.72, 0.0, halfWidth * 0.72 };
        WindowSnowPatch? landingPatch = null;
        var landingProgress = double.PositiveInfinity;
        var landingCenterX = 0.0;

        for (var patchIndex = 0; patchIndex < orderedPatches.Count; patchIndex++)
        {
            var patch = orderedPatches[patchIndex];
            if (excludedWindowHandle != IntPtr.Zero && patch.Handle == excludedWindowHandle)
            {
                continue;
            }

            foreach (var offset in offsets)
            {
                if (!patch.TryFindLanding(
                        oldX + offset, oldBottom, newX + offset, newBottom,
                        out var progress, out var crossingX, out var crossingY))
                {
                    continue;
                }

                var centerX = oldX + (newX - oldX) * progress;
                var isOccluded = false;
                for (var frontIndex = 0; frontIndex < patchIndex; frontIndex++)
                {
                    // The excluded source window still occupies its new bounds and
                    // therefore continues to occlude windows behind it.
                    if (orderedPatches[frontIndex].Bounds.Contains(new WpfPoint(crossingX, crossingY)))
                    {
                        isOccluded = true;
                        break;
                    }
                }

                if (!isOccluded && progress < landingProgress)
                {
                    landingPatch = patch;
                    landingProgress = progress;
                    landingCenterX = centerX;
                }
            }
        }

        if (landingPatch is null)
        {
            return false;
        }

        landingPatch.DepositDrift(landingCenterX, driftWidth, driftHeight);
        return true;
    }

    public bool TryLandFlake(double oldX, double oldBottom, double newX, double newBottom, double radius, double viewportWidth)
    {
        // A wrapped particle has crossed the whole viewport. It did not travel across
        // the intervening windows, so that segment must not participate in collision tests.
        if (viewportWidth > 0 && Math.Abs(newX - oldX) > viewportWidth * 0.5)
        {
            return false;
        }

        WindowSnowPatch? landingPatch = null;
        var landingProgress = double.PositiveInfinity;
        var landingX = 0.0;
        var landingY = 0.0;

        // EnumWindows supplies front-to-back order. Find the first physical surface
        // crossed by the particle, not merely the first window in the list.
        for (var patchIndex = 0; patchIndex < _orderedPatches.Count; patchIndex++)
        {
            var patch = _orderedPatches[patchIndex];
            if (!patch.TryFindLanding(oldX, oldBottom, newX, newBottom,
                    out var progress, out var candidateX, out var candidateY))
            {
                continue;
            }

            // A window behind a foreground window is not a landing surface at this point.
            var isOccluded = false;
            for (var frontIndex = 0; frontIndex < patchIndex; frontIndex++)
            {
                if (_orderedPatches[frontIndex].Bounds.Contains(new WpfPoint(candidateX, candidateY)))
                {
                    isOccluded = true;
                    break;
                }
            }

            if (!isOccluded && progress < landingProgress)
            {
                landingPatch = patch;
                landingProgress = progress;
                landingX = candidateX;
                landingY = candidateY;
            }
        }

        if (landingPatch is null)
        {
            return false;
        }

        landingPatch.DepositTop(landingX, Math.Max(0.45, radius * 0.22));
        return true;
    }

    public bool TryHitBallEdge(
        double oldX, double oldY, double newX, double newY, double radius, out WindowSnowHit hit)
    {
        foreach (var patch in _orderedPatches)
        {
            if (newX >= patch.Bounds.Left && newX <= patch.Bounds.Right &&
                oldY + radius <= patch.Bounds.Top - patch.GetTopHeight(newX) &&
                newY + radius >= patch.Bounds.Top - patch.GetTopHeight(newX) &&
                oldY < patch.Bounds.Top)
            {
                hit = new WindowSnowHit(
                    patch, WindowSnowEdge.Top, newX,
                    patch.Bounds.Top - patch.GetTopHeight(newX));
                return true;
            }

            var centerY = newY;
            if (centerY < patch.Bounds.Top || centerY > patch.Bounds.Bottom)
            {
                continue;
            }

            var leftSurface = patch.Bounds.Left - patch.GetSideHeight(centerY, left: true);
            if (oldX + radius <= leftSurface && newX + radius >= leftSurface)
            {
                hit = new WindowSnowHit(patch, WindowSnowEdge.Left, centerY, leftSurface);
                return true;
            }

            var rightSurface = patch.Bounds.Right + patch.GetSideHeight(centerY, left: false);
            if (oldX - radius >= rightSurface && newX - radius <= rightSurface)
            {
                hit = new WindowSnowHit(patch, WindowSnowEdge.Right, centerY, rightSurface);
                return true;
            }
        }

        hit = default;
        return false;
    }

    public void DepositImpact(WindowSnowHit hit, double amount)
    {
        if (hit.Edge == WindowSnowEdge.Top)
        {
            hit.Patch.DepositTop(hit.Position, amount);
        }
        else
        {
            hit.Patch.DepositSide(hit.Position, amount, hit.Edge == WindowSnowEdge.Left);
        }
    }

    public void Draw(DrawingContext context)
    {
        // EnumWindows returns front-to-back; draw back-to-front so foreground edges stay visible.
        for (var index = _orderedPatches.Count - 1; index >= 0; index--)
        {
            _orderedPatches[index].Draw(context);
        }
    }

    public void Clear()
    {
        foreach (var patch in _patches.Values)
        {
            patch.Clear();
        }
    }

    private static bool IsDesktopHostWindow(IntPtr handle)
    {
        var buffer = new System.Text.StringBuilder(128);
        _ = GetClassName(handle, buffer, buffer.Capacity);
        return IsDesktopHostWindowClass(buffer.ToString());
    }

    internal static bool IsDesktopHostWindowClass(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    private static bool IsCloaked(IntPtr handle)
    {
        int cloaked;
        return DwmGetWindowAttribute(handle, DwmwaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    private static bool TryGetVisibleBounds(IntPtr handle, out NativeRect bounds)
    {
        if (DwmGetWindowAttribute(handle, DwmwaExtendedFrameBounds, out bounds, Marshal.SizeOf<NativeRect>()) == 0 &&
            bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
        {
            return true;
        }

        return GetWindowRect(handle, out bounds);
    }

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    private delegate void WinEventProc(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr module,
        WinEventProc callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out NativeRect value, int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int valueSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

internal sealed class WindowSnowPatch
{
    private const double SampleSpacing = 8;
    private static readonly SolidColorBrush SnowBrush = CreateBrush();
    private static readonly WpfPen EdgePen = CreatePen();
    private double[] _top = [];
    private double[] _left = [];
    private double[] _right = [];

    public IntPtr Handle { get; }
    public Rect Bounds { get; private set; }
    public event Action<SnowRelease>? SnowDropped;

    public WindowSnowPatch(IntPtr handle, Rect bounds)
    {
        Handle = handle;
        Bounds = bounds;
        ResizeProfiles(bounds.Width, bounds.Height);
    }

    public void UpdateBounds(Rect bounds)
    {
        var previous = Bounds;
        var leftChanged = Math.Abs(bounds.Left - previous.Left) > 0.5;
        var topChanged = Math.Abs(bounds.Top - previous.Top) > 0.5;
        var rightChanged = Math.Abs(bounds.Right - previous.Right) > 0.5;
        var widthChanged = Math.Abs(bounds.Width - previous.Width) > 0.5;
        var heightChanged = Math.Abs(bounds.Height - previous.Height) > 0.5;
        var positionChanged = leftChanged || topChanged;

        if (positionChanged && !widthChanged && !heightChanged)
        {
            // A translated window no longer supports the snow at its old screen position.
            // Release before changing Bounds so every piece starts where it was resting.
            ReleaseAllSnow(Handle);
            Bounds = bounds;
            return;
        }

        // Keep snow at the same screen coordinates wherever the resized edge still exists.
        // Snow on a moved top edge or moved side edge is released instead of being stretched
        // onto a different part of the window.
        if (topChanged)
        {
            ReleaseTopSnow();
        }

        if (leftChanged)
        {
            ReleaseSideSnow(left: true);
        }

        if (rightChanged)
        {
            ReleaseSideSnow(left: false);
        }

        var topCount = Math.Max(2, (int)Math.Ceiling(bounds.Width / SampleSpacing) + 1);
        _top = RemapProfileByScreenCoordinate(
            _top,
            previous.Left,
            previous.Width,
            topCount,
            bounds.Left,
            bounds.Width,
            (x, amount, width) => SnowDropped?.Invoke(new SnowRelease(
                x,
                previous.Top - amount * 0.45,
                Math.Clamp(width * 0.5, 2.5, 4.5),
                Math.Clamp(amount * 0.25, 1, 2.5),
                0)));

        var sideCount = Math.Max(2, (int)Math.Ceiling(bounds.Height / SampleSpacing) + 1);
        if (!leftChanged)
        {
            _left = RemapProfileByScreenCoordinate(
                _left,
                previous.Top,
                previous.Height,
                sideCount,
                bounds.Top,
                bounds.Height,
                (y, amount, height) => SnowDropped?.Invoke(new SnowRelease(
                    previous.Left - amount * 0.45,
                    y,
                    Math.Clamp(amount * 0.3, 1.5, 3.5),
                    Math.Clamp(height * 0.25, 1, 2.5),
                    -12)));
        }

        if (!rightChanged)
        {
            _right = RemapProfileByScreenCoordinate(
                _right,
                previous.Top,
                previous.Height,
                sideCount,
                bounds.Top,
                bounds.Height,
                (y, amount, height) => SnowDropped?.Invoke(new SnowRelease(
                    previous.Right + amount * 0.45,
                    y,
                    Math.Clamp(amount * 0.3, 1.5, 3.5),
                    Math.Clamp(height * 0.25, 1, 2.5),
                    12)));
        }

        Bounds = bounds;
    }

    public double GetTopHeight(double x) => Sample(_top, x - Bounds.Left, Bounds.Width);
    public double GetSideHeight(double y, bool left) => Sample(left ? _left : _right, y - Bounds.Top, Bounds.Height);

    public void DepositTop(double x, double amount) => Deposit(_top, x - Bounds.Left, Bounds.Width, amount);
    public void DepositSide(double y, double amount, bool left) => Deposit(left ? _left : _right, y - Bounds.Top, Bounds.Height, amount);

    public void DepositDrift(double centerX, double width, double height)
    {
        var spacing = Bounds.Width / Math.Max(1, _top.Length - 1);
        var samples = Math.Max(2, (int)Math.Ceiling(width / Math.Max(spacing, 1)) + 1);
        var amount = Math.Clamp(height * 0.42, 0.8, 5.5);
        for (var index = 0; index < samples; index++)
        {
            var progress = (double)index / (samples - 1);
            var x = centerX - width * 0.5 + width * progress;
            DepositTop(Math.Clamp(x, Bounds.Left, Bounds.Right), amount);
        }
    }

    public bool TryLandFlake(double oldX, double oldBottom, double newX, double newBottom, double radius)
    {
        if (!TryFindLanding(oldX, oldBottom, newX, newBottom,
                out _, out var landingX, out _))
        {
            return false;
        }

        DepositTop(landingX, Math.Max(0.45, radius * 0.22));
        return true;
    }

    internal bool TryFindLanding(
        double oldX,
        double oldBottom,
        double newX,
        double newBottom,
        out double landingProgress,
        out double landingX,
        out double landingY)
    {
        landingProgress = 0;
        landingX = 0;
        landingY = 0;

        // Only a downward crossing can leave snow on the top edge.
        if (newBottom <= oldBottom + 0.0001 || Bounds.Width <= 0)
        {
            return false;
        }

        var span = Math.Max(Math.Abs(newX - oldX), Math.Abs(newBottom - oldBottom));
        var steps = Math.Clamp((int)Math.Ceiling(span / (SampleSpacing * 0.5)), 1, 256);

        var previousProgress = 0.0;
        var previousGap = oldBottom - (Bounds.Top - GetTopHeight(
            Math.Clamp(oldX, Bounds.Left, Bounds.Right)));

        for (var step = 1; step <= steps; step++)
        {
            var progress = (double)step / steps;
            var x = oldX + (newX - oldX) * progress;
            var bottom = oldBottom + (newBottom - oldBottom) * progress;
            var sampleX = Math.Clamp(x, Bounds.Left, Bounds.Right);
            var surfaceY = Bounds.Top - GetTopHeight(sampleX);
            var gap = bottom - surfaceY;

            // Keep evaluating the trajectory outside the window's horizontal span.
            // Otherwise entering the rectangle while already below its top is mistaken
            // for a collision, which makes flakes stick to invisible points in mid-air.
            if (previousGap <= 0 && gap >= 0 &&
                (previousGap < -0.0001 || gap > 0.0001))
            {
                var denominator = gap - previousGap;
                var segmentFraction = Math.Abs(denominator) < 0.0001
                    ? 0
                    : Math.Clamp(-previousGap / denominator, 0, 1);
                var crossingProgress = previousProgress +
                    (progress - previousProgress) * segmentFraction;
                var crossingX = oldX + (newX - oldX) * crossingProgress;

                if (crossingX >= Bounds.Left - 0.001 && crossingX <= Bounds.Right + 0.001)
                {
                    landingProgress = crossingProgress;
                    landingX = Math.Clamp(crossingX, Bounds.Left, Bounds.Right);
                    landingY = Bounds.Top - GetTopHeight(landingX);
                    return true;
                }
            }

            previousProgress = progress;
            previousGap = gap;
        }

        return false;
    }

    public void Draw(DrawingContext context)
    {
        var topStep = Bounds.Width / Math.Max(1, _top.Length - 1);
        for (var i = 0; i < _top.Length; i++)
        {
            var depth = _top[i];
            var x = Bounds.Left + i * topStep;
            var visibleWidth = Math.Min(topStep + 0.5, Bounds.Right - x);
            if (depth <= 0.15 || visibleWidth <= 0.01) continue;

            context.DrawRectangle(SnowBrush, null,
                new Rect(x, Bounds.Top - depth, visibleWidth, depth));
        }

        var sideStep = Bounds.Height / Math.Max(1, _left.Length - 1);
        for (var i = 0; i < _left.Length; i++)
        {
            var y = Bounds.Top + i * sideStep;
            var visibleHeight = Math.Min(sideStep + 0.5, Bounds.Bottom - y);
            if (visibleHeight <= 0.01) continue;

            if (_left[i] > 0.15)
            {
                context.DrawRectangle(SnowBrush, null,
                    new Rect(Bounds.Left - _left[i], y, _left[i], visibleHeight));
            }

            if (_right[i] > 0.15)
            {
                context.DrawRectangle(SnowBrush, null,
                    new Rect(Bounds.Right, y, _right[i], visibleHeight));
            }
        }
    }

    public void Clear()
    {
        Array.Clear(_top, 0, _top.Length);
        Array.Clear(_left, 0, _left.Length);
        Array.Clear(_right, 0, _right.Length);
    }

    public void ReleaseAllSnow(IntPtr excludedWindowHandle = default)
    {
        ReleaseTopSnow(excludedWindowHandle);
        ReleaseSideSnow(left: true, excludedWindowHandle);
        ReleaseSideSnow(left: false, excludedWindowHandle);
    }

    private void ReleaseTopSnow(IntPtr excludedWindowHandle = default)
    {
        var step = Bounds.Width / Math.Max(1, _top.Length - 1);
        ReleaseProfileInChunks(_top, step, (start, end, averageHeight, centerIndex, activeCount) =>
        {
            var centerX = Bounds.Left + centerIndex * step;
            var width = Math.Clamp(activeCount * step * 0.5, 2.5, 4.5);
            var height = Math.Clamp(averageHeight * 0.25, 1, 2.5);
            var centerY = Bounds.Top - averageHeight * 0.45;
            SnowDropped?.Invoke(new SnowRelease(centerX, centerY, width, height, 0, excludedWindowHandle));
        });

        Array.Clear(_top, 0, _top.Length);
    }

    private void ReleaseSideSnow(bool left, IntPtr excludedWindowHandle = default)
    {
        var profile = left ? _left : _right;
        var step = Bounds.Height / Math.Max(1, profile.Length - 1);
        var edgeX = left ? Bounds.Left : Bounds.Right;
        var outwardDirection = left ? -1 : 1;

        ReleaseProfileInChunks(profile, step, (start, end, averageHeight, centerIndex, activeCount) =>
        {
            var centerY = Bounds.Top + centerIndex * step;
            var width = Math.Clamp(averageHeight * 0.3, 1.5, 3.5);
            var height = Math.Clamp(activeCount * step * 0.25, 1, 2.5);
            var centerX = edgeX + outwardDirection * averageHeight * 0.45;
            SnowDropped?.Invoke(new SnowRelease(centerX, centerY, width, height, outwardDirection * 12, excludedWindowHandle));
        });

        Array.Clear(profile, 0, profile.Length);
    }

    private static void ReleaseProfileInChunks(
        double[] profile,
        double sampleSpacing,
        Action<int, int, double, int, int> releaseChunk)
    {
        const int samplesPerChunk = 1;
        for (var start = 0; start < profile.Length; start += samplesPerChunk)
        {
            var end = Math.Min(profile.Length - 1, start + samplesPerChunk - 1);
            var weightedPosition = 0.0;
            var totalHeight = 0.0;
            var activeCount = 0;

            for (var index = start; index <= end; index++)
            {
                var height = profile[index];
                if (height <= 0.25)
                {
                    continue;
                }

                weightedPosition += index * height;
                totalHeight += height;
                activeCount++;
            }

            if (activeCount == 0 || totalHeight <= 0)
            {
                continue;
            }

            var centerIndex = (int)Math.Round(weightedPosition / totalHeight);
            releaseChunk(start, end, totalHeight / activeCount, centerIndex, activeCount);
        }
    }

    private void ResizeProfiles(double width, double height)
    {
        _top = new double[Math.Max(2, (int)Math.Ceiling(width / SampleSpacing) + 1)];
        var sideCount = Math.Max(2, (int)Math.Ceiling(height / SampleSpacing) + 1);
        _left = new double[sideCount];
        _right = new double[sideCount];
    }

    private static double[] RemapProfileByScreenCoordinate(
        double[] source,
        double sourceStart,
        double sourceLength,
        int targetCount,
        double targetStart,
        double targetLength,
        Action<double, double, double> releaseOutsideTarget)
    {
        var result = new double[targetCount];
        if (source.Length < 2 || sourceLength <= 0 || targetLength <= 0)
        {
            return result;
        }

        var sourceEnd = sourceStart + sourceLength;
        var targetEnd = targetStart + targetLength;

        // Snow that no longer has a physical edge beneath it becomes falling snow.
        var sourceStep = sourceLength / (source.Length - 1);
        var outsideSamples = new List<(double Coordinate, double Amount)>();
        for (var i = 0; i < source.Length; i++)
        {
            var amount = source[i];
            var coordinate = sourceStart + i * sourceStep;
            if (amount > 0.25 &&
                (coordinate < targetStart - 0.5 || coordinate > targetEnd + 0.5))
            {
                outsideSamples.Add((coordinate, amount));
            }
        }

        for (var start = 0; start < outsideSamples.Count;)
        {
            var end = start;
            while (end + 1 < outsideSamples.Count &&
                   end - start + 1 < 1 &&
                   outsideSamples[end + 1].Coordinate - outsideSamples[end].Coordinate <= sourceStep * 1.5)
            {
                end++;
            }

            var count = end - start + 1;
            var weightedCoordinate = 0.0;
            var totalAmount = 0.0;
            for (var index = start; index <= end; index++)
            {
                var sample = outsideSamples[index];
                weightedCoordinate += sample.Coordinate * sample.Amount;
                totalAmount += sample.Amount;
            }

            if (totalAmount > 0.25)
            {
                releaseOutsideTarget(
                    weightedCoordinate / totalAmount,
                    totalAmount / count,
                    Math.Max(sourceStep, count * sourceStep));
            }

            start = end + 1;
        }

        // Sample the old height profile at the new edge's actual screen coordinates.
        // This preserves the existing pile instead of squeezing/stretching it to fit.
        for (var i = 0; i < result.Length; i++)
        {
            var coordinate = targetStart + i * targetLength / (result.Length - 1);
            if (coordinate >= sourceStart - 0.001 && coordinate <= sourceEnd + 0.001)
            {
                result[i] = Sample(source, coordinate - sourceStart, sourceLength);
            }
        }

        return result;
    }

    private static double Sample(double[] profile, double coordinate, double length)
    {
        if (profile.Length < 2 || length <= 0) return 0;
        var position = Math.Clamp(coordinate / length, 0, 1) * (profile.Length - 1);
        var first = (int)Math.Floor(position);
        var second = Math.Min(first + 1, profile.Length - 1);
        return profile[first] + (profile[second] - profile[first]) * (position - first);
    }

    private static void Deposit(double[] profile, double coordinate, double length, double amount)
    {
        if (profile.Length < 2 || length <= 0 || amount <= 0) return;
        var center = Math.Clamp(coordinate / length, 0, 1) * (profile.Length - 1);
        var centerIndex = (int)Math.Round(center);
        const double sigma = 1.6;
        for (var i = Math.Max(0, centerIndex - 5); i <= Math.Min(profile.Length - 1, centerIndex + 5); i++)
        {
            var distance = i - center;
            profile[i] = Math.Min(24, profile[i] + amount * Math.Exp(-(distance * distance) / (2 * sigma * sigma)));
        }
    }

    private static SolidColorBrush CreateBrush()
    {
        var brush = new SolidColorBrush(WpfColor.FromArgb(238, 246, 251, 255));
        brush.Freeze();
        return brush;
    }

    private static WpfPen CreatePen()
    {
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(180, 205, 226, 246)), 0.8);
        pen.Freeze();
        return pen;
    }
}
