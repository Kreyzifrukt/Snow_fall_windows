namespace Flake.Rendering;

internal readonly record struct SnowRelease(
    double X,
    double Y,
    double Width,
    double Height,
    double HorizontalVelocity,
    IntPtr ExcludedWindowHandle = default);

/// <summary>
/// A small piece of released snow. Its dimensions stay close to those of a snow clump,
/// rather than growing into a snowball when several releases overlap.
/// </summary>
internal sealed class SnowDrift
{
    private const double MinimumWidth = 2.5;
    private const double MaximumWidth = 6;
    private const double MinimumHeight = 1;
    private const double MaximumHeight = 3;

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; private set; }
    public double Height { get; private set; }
    public double VelocityX { get; set; }
    public double VelocityY { get; set; }
    public double Phase { get; }
    public double Delay { get; set; }
    public IntPtr ExcludedWindowHandle { get; }

    public SnowDrift(SnowRelease release, Random random)
    {
        X = release.X;
        Y = release.Y;
        ExcludedWindowHandle = release.ExcludedWindowHandle;
        Width = Math.Clamp(release.Width, MinimumWidth, MaximumWidth);
        Height = Math.Clamp(release.Height, MinimumHeight, MaximumHeight);
        VelocityX = release.HorizontalVelocity + (random.NextDouble() - 0.5) * 6;
        VelocityY = 8 + random.NextDouble() * 12;
        Phase = random.NextDouble() * Math.PI * 2;
        Delay = random.NextDouble() * 0.05;
    }

    public void Absorb(SnowRelease release)
    {
        var incomingWidth = Math.Clamp(release.Width, MinimumWidth, MaximumWidth);
        var incomingHeight = Math.Clamp(release.Height, MinimumHeight, MaximumHeight);
        var currentMass = Width * Height;
        var incomingMass = incomingWidth * incomingHeight;
        var totalMass = currentMass + incomingMass;

        X = (X * currentMass + release.X * incomingMass) / totalMass;
        Y = (Y * currentMass + release.Y * incomingMass) / totalMass;
        Width = Math.Clamp(Math.Sqrt(totalMass * 1.35), MinimumWidth, MaximumWidth);
        Height = Math.Clamp(totalMass / Width, MinimumHeight, MaximumHeight);
        VelocityX = (VelocityX * currentMass + release.HorizontalVelocity * incomingMass) / totalMass;
    }
}
