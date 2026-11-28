namespace Flake.Rendering;

internal readonly record struct SnowRelease(
    double X,
    double Y,
    double Width,
    double Height,
    double HorizontalVelocity);

/// <summary>
/// A compact mass of accumulated snow released from a disappearing or resized window edge.
/// Unlike a snowflake, it falls as a soft clump and deposits a small drift when it lands.
/// </summary>
internal sealed class SnowDrift
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; private set; }
    public double Height { get; private set; }
    public double VelocityX { get; set; }
    public double VelocityY { get; set; }
    public double Rotation { get; set; }
    public double AngularVelocity { get; }
    public double Phase { get; }
    public double Delay { get; set; }

    public SnowDrift(SnowRelease release, Random random)
    {
        X = release.X;
        Y = release.Y;
        Width = Math.Clamp(release.Width, 8, 64);
        Height = Math.Clamp(release.Height, 2, 18);
        VelocityX = release.HorizontalVelocity + (random.NextDouble() - 0.5) * 18;
        VelocityY = 12 + random.NextDouble() * 24;
        Rotation = (random.NextDouble() - 0.5) * 0.18;
        AngularVelocity = (random.NextDouble() - 0.5) * 0.8;
        Phase = random.NextDouble() * Math.PI * 2;
        Delay = random.NextDouble() * 0.09;
    }

    public void Absorb(SnowRelease release)
    {
        var incomingWidth = Math.Clamp(release.Width, 8, 64);
        var incomingHeight = Math.Clamp(release.Height, 2, 18);
        var currentMass = Width * Height;
        var incomingMass = incomingWidth * incomingHeight;
        var totalMass = currentMass + incomingMass;

        X = (X * currentMass + release.X * incomingMass) / totalMass;
        Y = (Y * currentMass + release.Y * incomingMass) / totalMass;
        Width = Math.Clamp(Math.Sqrt(totalMass * 1.8), 12, 96);
        Height = Math.Clamp(totalMass / Width, 2, 22);
        VelocityX = (VelocityX * currentMass + release.HorizontalVelocity * incomingMass) / totalMass;
    }
}
