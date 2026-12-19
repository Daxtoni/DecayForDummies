using System;
using System.Drawing;
using System.Numerics;

namespace DecayForDummies;

/// <summary>Where the bar under a monster goes, and its colors.</summary>
public static class Bar
{
    // In pixels at 1080p.
    private const float MinWidth = 50, MaxWidth = 130, Height = 6, Gap = 6;

    // Purple like Chayula, then through blue and teal: mixing purple and green directly gives grey.
    private const float StartHue = 282, EndHue = 120;
    private const float Saturation = 0.85f, Brightness = 0.95f;
    private const float DimmedBrightness = 0.65f;
    private const int DimmedAlpha = 130; // of 255

    /// <summary>Centered just below the feet of the monster, and about as wide as it is.</summary>
    /// <param name="feet">In the world.</param>
    /// <param name="radius">Of the monster, in the world.</param>
    /// <param name="toScreen">Projects a point of the world.</param>
    /// <param name="scale">1 = 1080p.</param>
    public static RectangleF Place(Vector3 feet, float radius, Func<Vector3, Vector2> toScreen, float scale)
    {
        // The circle on the ground around the feet is an ellipse on the screen, this is half of its size.
        var middle = toScreen(feet);
        var x = toScreen(feet + new Vector3(radius, 0, 0)) - middle;
        var y = toScreen(feet + new Vector3(0, radius, 0)) - middle;
        var half = new Vector2(MathF.Sqrt(x.X * x.X + y.X * y.X), MathF.Sqrt(x.Y * x.Y + y.Y * y.Y));

        var width = Math.Clamp(2 * half.X, MinWidth * scale, MaxWidth * scale);
        return new RectangleF(middle.X - width / 2, middle.Y + half.Y + Gap * scale, width, Height * scale);
    }

    /// <param name="share">Position on the bar, 0 = left, 1 = right.</param>
    /// <param name="dimmed">Darker and half transparent.</param>
    public static Color ColorAt(float share, bool dimmed = false)
    {
        var hue = (StartHue + (EndHue - StartHue) * Math.Clamp(share, 0, 1)) / 60;
        var brightness = dimmed ? DimmedBrightness : Brightness;
        return Color.FromArgb(dimmed ? DimmedAlpha : 255, Channel(5), Channel(3), Channel(1));

        // HSV to RGB
        int Channel(int n)
        {
            var k = (n + hue) % 6;
            return (int)MathF.Round(255 * brightness * (1 - Saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
    }
}
