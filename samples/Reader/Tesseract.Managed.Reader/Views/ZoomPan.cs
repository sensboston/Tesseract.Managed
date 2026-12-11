using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// Zoom with the mouse wheel and pan by dragging, applied to one control (the page with its overlay). Double click shows
/// the whole page again. The idea is the one of the Explorer sample of Leptonica.Managed.
/// </summary>
public sealed class ZoomPan
{
    private const double MaxScale = 32;

    private Control? target_;
    private Control? surface_;
    private double scale_ = 1;
    private Vector offset_;
    private Point? dragStart_;
    private Vector dragOffset_;

    /// <summary>Raised when the scale or the offset changes.</summary>
    public event Action? Changed;

    /// <summary>The scale over the whole page in the window: 1 is the whole page.</summary>
    public double Scale => scale_;

    /// <summary>Connects the mouse of <paramref name="surface"/> to the transform of <paramref name="target"/>.</summary>
    public void Attach(Control target, Control surface)
    {
        target_ = target;
        surface_ = surface;
        target.RenderTransformOrigin = RelativePoint.TopLeft;
        surface.ClipToBounds = true;
        surface.PointerWheelChanged += (_, e) => ZoomAt(e.GetPosition(surface), Math.Pow(1.2, e.Delta.Y));
        surface.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
            {
                return;
            }
            if (e.ClickCount == 2)
            {
                Reset();
                return;
            }
            dragStart_ = e.GetPosition(surface);
            dragOffset_ = offset_;
            e.Pointer.Capture(surface);
        };
        surface.PointerMoved += (_, e) =>
        {
            if (dragStart_ is Point start)
            {
                offset_ = dragOffset_ + (e.GetPosition(surface) - start);
                Apply();
            }
        };
        surface.PointerReleased += (_, e) =>
        {
            dragStart_ = null;
            e.Pointer.Capture(null);
        };
    }

    /// <summary>The whole page in the window.</summary>
    public void Reset()
    {
        scale_ = 1;
        offset_ = default;
        Apply();
    }

    /// <summary>Zooms around the middle of the window (the buttons).</summary>
    public void ZoomBy(double factor)
    {
        if (surface_ != null)
        {
            ZoomAt(new Point(surface_.Bounds.Width / 2, surface_.Bounds.Height / 2), factor);
        }
    }

    private void ZoomAt(Point p, double factor)
    {
        double scale = Math.Clamp(scale_ * factor, 1, MaxScale);
        factor = scale / scale_;
        // Keep the point under the mouse where it is.
        offset_ = new Vector(p.X - (p.X - offset_.X) * factor, p.Y - (p.Y - offset_.Y) * factor);
        scale_ = scale;
        if (scale_ == 1)
        {
            offset_ = default;
        }
        Apply();
    }

    private void Apply()
    {
        if (target_ != null)
        {
            target_.RenderTransform = new MatrixTransform(Matrix.CreateScale(scale_, scale_) * Matrix.CreateTranslation(offset_.X, offset_.Y));
        }
        Changed?.Invoke();
    }
}
