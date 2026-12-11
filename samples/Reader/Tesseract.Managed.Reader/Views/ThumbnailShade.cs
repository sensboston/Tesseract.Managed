using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// The shade over a thumbnail while the book is recognized: a page that waits is dark, the page that is being recognized
/// clears from the top as the engine goes on, with a line at the edge of the shade, and a page that is done is clear.
/// </summary>
public sealed class ThumbnailShade : Control
{
    /// <summary>The part of the page that is not recognized yet, 0 to 1 (1: waits, 0: done or not in the run).</summary>
    public static readonly StyledProperty<double> RemainingProperty =
        AvaloniaProperty.Register<ThumbnailShade, double>(nameof(Remaining));

    /// <summary>The page is being recognized now.</summary>
    public static readonly StyledProperty<bool> RunningProperty =
        AvaloniaProperty.Register<ThumbnailShade, bool>(nameof(Running));

    private static readonly IBrush Shade = new SolidColorBrush(Color.FromArgb(0x99, 0x18, 0x1C, 0x24));
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromRgb(0x3D, 0x8B, 0xFF)), 2);

    static ThumbnailShade()
    {
        AffectsRender<ThumbnailShade>(RemainingProperty, RunningProperty);
    }

    public double Remaining
    {
        get => GetValue(RemainingProperty);
        set => SetValue(RemainingProperty, value);
    }

    public bool Running
    {
        get => GetValue(RunningProperty);
        set => SetValue(RunningProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double remaining = System.Math.Clamp(Remaining, 0, 1);
        if (remaining <= 0)
        {
            return;
        }
        double w = Bounds.Width, h = Bounds.Height;
        double top = h * (1 - remaining);
        context.FillRectangle(Shade, new Rect(0, top, w, h - top));
        if (Running)
        {
            context.DrawLine(Edge, new Point(0, top), new Point(w, top));
        }
    }
}
