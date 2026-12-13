using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// Zoom with the mouse wheel and pan a zoomed page by dragging, applied to one control (the page with its overlay); a drag
/// across the whole page turns it. Double click shows the whole page again. The idea is the one of the Explorer sample of
/// Leptonica.Managed.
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

    /// <summary>A horizontal swipe over the whole page (not zoomed in): -1 to the left (next page), +1 to the right.</summary>
    public event Action<int>? Swiped;

    /// <summary>
    /// A tap on the whole page (not zoomed in), with where it was across the page, 0 at the left to 1 at the right. Phones
    /// turn pages with taps at the edges: a browser never takes a tap over for its own gestures, as it may a swipe.
    /// </summary>
    public event Action<double>? Tapped;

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
            if (e.Pointer.Type == PointerType.Touch)
            {
                touches_[e.Pointer.Id] = e.GetPosition(surface);
                if (touches_.Count == 2)
                {
                    // A second finger: a pinch, not a drag.
                    dragStart_ = null;
                    return;
                }
            }
            // A finger counts whatever buttons it reports (a phone browser may report none); the mouse with its left button.
            if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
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
            if (touches_.Count == 2 && touches_.ContainsKey(e.Pointer.Id))
            {
                Pinch(e.Pointer.Id, e.GetPosition(surface));
                return;
            }
            if (dragStart_ is not Point start)
            {
                return;
            }
            Vector moved = e.GetPosition(surface) - start;
            if (scale_ > 1)
            {
                // A zoomed page is dragged around.
                offset_ = dragOffset_ + moved;
                Apply();
            }
            else if (Math.Abs(moved.X) > 60 && Math.Abs(moved.X) > 2 * Math.Abs(moved.Y))
            {
                // The whole page does not move: a drag across it turns the page, as soon as it is long enough. Not on the
                // release: a phone browser may take the finger over for its own gesture and never report it.
                dragStart_ = null;
                Swiped?.Invoke(moved.X < 0 ? -1 : +1);
            }
        };
        surface.PointerReleased += (_, e) =>
        {
            touches_.Remove(e.Pointer.Id);
            if (dragStart_ is Point from && scale_ <= 1 && touches_.Count == 0)
            {
                Point at = e.GetPosition(surface);
                Vector moved = at - from;
                if (Math.Abs(moved.X) < 12 && Math.Abs(moved.Y) < 12 && surface.Bounds.Width > 0)
                {
                    Tapped?.Invoke(at.X / surface.Bounds.Width);
                }
            }
            dragStart_ = null;
            e.Pointer.Capture(null);
        };
        // A finger that the browser took over: forgotten, or the next touch would be taken for a pinch with it.
        surface.PointerCaptureLost += (_, e) =>
        {
            touches_.Remove(e.Pointer.Id);
            dragStart_ = null;
        };
    }

    // The fingers on the screen (phones): two of them zoom by the change of their distance, around their middle, and move the
    // page with their middle.
    private readonly System.Collections.Generic.Dictionary<int, Point> touches_ = new();

    private void Pinch(int id, Point moved)
    {
        Point a = default, b = default;
        int i = 0;
        foreach (Point p in touches_.Values)
        {
            if (i++ == 0) { a = p; } else { b = p; }
        }
        Point oldMiddle = (a + b) / 2;
        double oldDistance = Distance(a, b);
        touches_[id] = moved;
        i = 0;
        foreach (Point p in touches_.Values)
        {
            if (i++ == 0) { a = p; } else { b = p; }
        }
        Point middle = (a + b) / 2;
        double distance = Distance(a, b);
        offset_ += middle - oldMiddle;
        Apply();
        if (oldDistance > 1 && distance > 1)
        {
            ZoomAt(middle, distance / oldDistance);
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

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
