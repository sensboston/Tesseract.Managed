using System;

namespace Tesseract.CCStruct;

// Bounding box from ccstruct/rect.h and rect.cpp.
internal struct TBOX : IEquatable<TBOX>
{
    private ICOORD bot_left;
    private ICOORD top_right;

    // TBOX::TBOX, rect.h.
    public TBOX()
    {
        bot_left = new ICOORD(short.MaxValue, short.MaxValue);
        top_right = new ICOORD(-short.MaxValue, -short.MaxValue);
    }

    // TBOX::TBOX, rect.h.
    internal TBOX(short left, short bottom, short right, short top)
    {
        bot_left = new ICOORD(left, bottom);
        top_right = new ICOORD(right, top);
    }

    // TBOX::TBOX, rect.cpp.
    internal TBOX(ICOORD a, ICOORD b)
    {
        bot_left = new ICOORD(Math.Min(a.x(), b.x()), Math.Min(a.y(), b.y()));
        top_right = new ICOORD(Math.Max(a.x(), b.x()), Math.Max(a.y(), b.y()));
    }

    // TBOX::TBOX, rect.h.
    internal TBOX(FCOORD pt)
    {
        bot_left = new ICOORD((short)MathF.Floor(pt.x()), (short)MathF.Floor(pt.y()));
        top_right = new ICOORD((short)MathF.Ceiling(pt.x()), (short)MathF.Ceiling(pt.y()));
    }

    // TBOX::null_box, rect.h.
    internal readonly bool null_box() => left() >= right() || top() <= bottom();
    // TBOX::left, rect.h.
    internal readonly short left() => bot_left.x();
    // TBOX::right, rect.h.
    internal readonly short right() => top_right.x();
    // TBOX::bottom, rect.h.
    internal readonly short bottom() => bot_left.y();
    // TBOX::top, rect.h.
    internal readonly short top() => top_right.y();
    // TBOX::set_left, rect.h.
    internal void set_left(int x) => bot_left.set_x(unchecked((short)x));
    // TBOX::set_right, rect.h.
    internal void set_right(int x) => top_right.set_x(unchecked((short)x));
    // TBOX::set_bottom, rect.h.
    internal void set_bottom(int y) => bot_left.set_y(unchecked((short)y));
    // TBOX::set_top, rect.h.
    internal void set_top(int y) => top_right.set_y(unchecked((short)y));
    // TBOX::x_middle, rect.h.
    internal readonly int x_middle() => (left() + right()) / 2;
    // TBOX::y_middle, rect.h.
    internal readonly int y_middle() => (bottom() + top()) / 2;
    // TBOX::botleft, rect.h.
    internal readonly ICOORD botleft() => bot_left;
    // TBOX::botright, rect.h.
    internal readonly ICOORD botright() => new(right(), bottom());
    // TBOX::topleft, rect.h.
    internal readonly ICOORD topleft() => new(left(), top());
    // TBOX::topright, rect.h.
    internal readonly ICOORD topright() => top_right;
    // TBOX::width, rect.h.
    internal readonly short width() => null_box() ? (short)0 : unchecked((short)(right() - left()));
    // TBOX::height, rect.h.
    internal readonly short height() => null_box() ? (short)0 : unchecked((short)(top() - bottom()));
    // TBOX::area, rect.h.
    internal readonly int area() => null_box() ? 0 : width() * height();

    // TBOX::pad, rect.h.
    internal void pad(int xpad, int ypad)
    {
        ICOORD padding = new(unchecked((short)xpad), unchecked((short)ypad));
        bot_left -= padding;
        top_right += padding;
    }
    // TBOX::move_bottom_edge, rect.h.
    internal void move_bottom_edge(short y) => bot_left += new ICOORD(0, y);
    // TBOX::move_left_edge, rect.h.
    internal void move_left_edge(short x) => bot_left += new ICOORD(x, 0);
    // TBOX::move_right_edge, rect.h.
    internal void move_right_edge(short x) => top_right += new ICOORD(x, 0);
    // TBOX::move_top_edge, rect.h.
    internal void move_top_edge(short y) => top_right += new ICOORD(0, y);
    // TBOX::move, rect.h.
    internal void move(ICOORD vec)
    {
        bot_left += vec;
        top_right += vec;
    }
    // TBOX::move, rect.h.
    internal void move(FCOORD vec)
    {
        bot_left.set_x((short)MathF.Floor(left() + vec.x()));
        bot_left.set_y((short)MathF.Floor(bottom() + vec.y()));
        top_right.set_x((short)MathF.Ceiling(right() + vec.x()));
        top_right.set_y((short)MathF.Ceiling(top() + vec.y()));
    }
    // TBOX::scale, rect.h.
    internal void scale(float value)
    {
        bot_left.set_x((short)MathF.Floor(left() * value));
        bot_left.set_y((short)MathF.Floor(bottom() * value));
        top_right.set_x((short)MathF.Ceiling(right() * value));
        top_right.set_y((short)MathF.Ceiling(top() * value));
    }
    // TBOX::scale, rect.h.
    internal void scale(FCOORD vec)
    {
        bot_left.set_x((short)MathF.Floor(left() * vec.x()));
        bot_left.set_y((short)MathF.Floor(bottom() * vec.y()));
        top_right.set_x((short)MathF.Ceiling(right() * vec.x()));
        top_right.set_y((short)MathF.Ceiling(top() * vec.y()));
    }
    // TBOX::rotate, rect.h.
    internal void rotate(FCOORD vec)
    {
        bot_left.rotate(vec);
        top_right.rotate(vec);
        this = new TBOX(bot_left, top_right);
    }
    // TBOX::rotate_large, rect.cpp.
    internal void rotate_large(FCOORD vec)
    {
        ICOORD tl = topleft();
        ICOORD br = botright();
        tl.rotate(vec);
        br.rotate(vec);
        rotate(vec);
        this += new TBOX(tl, br);
    }
    // TBOX::set_to_given_coords, rect.h.
    internal void set_to_given_coords(int x_min, int y_min, int x_max, int y_max)
    {
        set_left(x_min);
        set_bottom(y_min);
        set_right(x_max);
        set_top(y_max);
    }
    // TBOX::contains, rect.h.
    internal readonly bool contains(FCOORD pt) => pt.x() >= left() && pt.x() <= right() && pt.y() >= bottom() && pt.y() <= top();
    // TBOX::contains, rect.h.
    internal readonly bool contains(TBOX box) => contains(new FCOORD(box.bot_left)) && contains(new FCOORD(box.top_right));
    // TBOX::overlap, rect.h.
    internal readonly bool overlap(TBOX box) => box.left() <= right() && box.right() >= left() && box.bottom() <= top() && box.top() >= bottom();
    // TBOX::x_overlap, rect.h.
    internal readonly bool x_overlap(TBOX box) => box.left() <= right() && box.right() >= left();
    // TBOX::y_overlap, rect.h.
    internal readonly bool y_overlap(TBOX box) => box.bottom() <= top() && box.top() >= bottom();
    // TBOX::x_gap, rect.h.
    internal readonly int x_gap(TBOX box) => Math.Max(left(), box.left()) - Math.Min(right(), box.right());
    // TBOX::y_gap, rect.h.
    internal readonly int y_gap(TBOX box) => Math.Max(bottom(), box.bottom()) - Math.Min(top(), box.top());
    // TBOX::major_overlap, rect.h.
    internal readonly bool major_overlap(TBOX box)
    {
        // rect.h: coordinates and TDimension sizes promote to signed int here.
        int right_edge = Math.Min((int)box.right(), (int)right());
        int left_edge = Math.Max((int)box.left(), (int)left());
        int overlap = right_edge - left_edge;
        overlap += overlap;
        int box_width = box.width();
        int this_width = width();
        if (overlap < Math.Min(box_width, this_width))
        {
            return false;
        }
        int top_edge = Math.Min((int)box.top(), (int)top());
        int bottom_edge = Math.Max((int)box.bottom(), (int)bottom());
        overlap = top_edge - bottom_edge;
        overlap += overlap;
        int box_height = box.height();
        int this_height = height();
        if (overlap < Math.Min(box_height, this_height))
        {
            return false;
        }
        return true;
    }
    // TBOX::major_x_overlap, rect.h.
    internal readonly bool major_x_overlap(TBOX box)
    {
        short overlap = box.width();
        if (left() > box.left())
        {
            overlap = unchecked((short)(overlap - (left() - box.left())));
        }
        if (right() < box.right())
        {
            overlap = unchecked((short)(overlap - (box.right() - right())));
        }
        return overlap >= box.width() / 2 || overlap >= width() / 2;
    }
    // TBOX::major_y_overlap, rect.h.
    internal readonly bool major_y_overlap(TBOX box)
    {
        short overlap = box.height();
        if (bottom() > box.bottom())
        {
            overlap = unchecked((short)(overlap - (bottom() - box.bottom())));
        }
        if (top() < box.top())
        {
            overlap = unchecked((short)(overlap - (box.top() - top())));
        }
        return overlap >= box.height() / 2 || overlap >= height() / 2;
    }
    // TBOX::intersection, rect.cpp.
    internal readonly TBOX intersection(TBOX box)
    {
        if (!overlap(box))
        {
            return new TBOX();
        }
        return new TBOX(Math.Max(left(), box.left()), Math.Max(bottom(), box.bottom()), Math.Min(right(), box.right()), Math.Min(top(), box.top()));
    }
    // TBOX::bounding_union, rect.cpp.
    internal readonly TBOX bounding_union(TBOX box) => new(new ICOORD(Math.Min(left(), box.left()), Math.Min(bottom(), box.bottom())), new ICOORD(Math.Max(right(), box.right()), Math.Max(top(), box.top())));
    // TBOX::overlap_fraction, rect.h.
    internal readonly double overlap_fraction(TBOX box) => area() != 0 ? intersection(box).area() * 1.0 / area() : 0.0;
    // TBOX::x_overlap_fraction, rect.h.
    internal readonly double x_overlap_fraction(TBOX other)
    {
        int low = Math.Max(left(), other.left());
        int high = Math.Min(right(), other.right());
        int w = right() - left();
        return w == 0 ? (other.left() <= left() && left() <= other.right() ? 1.0 : 0.0) : Math.Max(0.0, (double)(high - low) / w);
    }
    // TBOX::y_overlap_fraction, rect.h.
    internal readonly double y_overlap_fraction(TBOX other)
    {
        int low = Math.Max(bottom(), other.bottom());
        int high = Math.Min(top(), other.top());
        int h = top() - bottom();
        return h == 0 ? (other.bottom() <= bottom() && bottom() <= other.top() ? 1.0 : 0.0) : Math.Max(0.0, (double)(high - low) / h);
    }
    // TBOX::x_almost_equal, rect.cpp.
    internal readonly bool x_almost_equal(TBOX box, int tolerance) => Math.Abs(left() - box.left()) <= tolerance && Math.Abs(right() - box.right()) <= tolerance;
    // TBOX::almost_equal, rect.cpp.
    internal readonly bool almost_equal(TBOX box, int tolerance) => x_almost_equal(box, tolerance) && Math.Abs(top() - box.top()) <= tolerance && Math.Abs(bottom() - box.bottom()) <= tolerance;
    // operator+=, rect.cpp.
    public static TBOX operator +(TBOX a, TBOX b) => new(Math.Min(a.left(), b.left()), Math.Min(a.bottom(), b.bottom()), Math.Max(a.right(), b.right()), Math.Max(a.top(), b.top()));
    // operator&=, rect.cpp.
    public static TBOX operator &(TBOX a, TBOX b) => a.intersection(b);
    // TBOX::operator==, rect.h.
    public static bool operator ==(TBOX a, TBOX b) => a.bot_left == b.bot_left && a.top_right == b.top_right;
    // TBOX::operator==, rect.h.
    public static bool operator !=(TBOX a, TBOX b) => !(a == b);
    // TBOX::operator==, rect.h.
    public readonly bool Equals(TBOX other) => this == other;
    // TBOX::operator==, rect.h.
    public override readonly bool Equals(object? obj) => obj is TBOX value && Equals(value);
    // Hash derived from the coordinates used by TBOX::operator==, rect.h.
    public override readonly int GetHashCode() => HashCode.Combine(bot_left, top_right);
}
