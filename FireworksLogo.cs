using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace NexusUsageWidget;

internal static class FireworksLogo
{
    // Official Fireworks mark from https://nexus.fireworks.ai/images/fireworks-logos/icon.svg
    private const string MarkPathData =
        "M81.7059 54.1818C78.5142 54.6039 55.4095 56.7847 55.4095 56.7847" +
        "C55.4095 56.7847 73.5555 41.8118 75.8594 40.0496L72.5652 32.0864L53.2692 51.3455" +
        "C47.3171 57.2857 49.3284 62.1476 57.7376 62.1466L85 62.1447L81.7059 54.1818Z" +
        "M12.4348 32.0864L9.14057 40.0496C11.4445 41.8118 29.5906 56.7847 29.5906 56.7847" +
        "C29.5906 56.7847 6.48583 54.6039 3.29425 54.1818L0 62.1447L27.2625 62.1466" +
        "C35.6717 62.1476 37.683 57.2857 31.7308 51.3455L12.4348 32.0864Z" +
        "M58.7645 22.8534L48.3445 48.046C45.1308 55.8169 39.8694 55.8169 36.6556 48.046" +
        "L26.2356 22.8534H34.8532C35.6009 25.6561 42.5 48.1476 42.5 48.1476" +
        "C42.5 48.1476 49.3169 25.9641 50.147 22.8534H58.7645Z";

    public static Path CreateMark(double width, double height, Brush fill)
    {
        return new Path
        {
            Data = Geometry.Parse(MarkPathData),
            Fill = fill,
            Width = width,
            Height = height,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
        };
    }
}
