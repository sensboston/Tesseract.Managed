using System;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

// Integer coordinate from ccstruct/points.h. TDimension is int16_t upstream.
internal struct ICOORD : IEquatable<ICOORD>
{
    private short xcoord;
    private short ycoord;

    // ICOORD::ICOORD, points.h.
    internal ICOORD(short x, short y)
    {
        xcoord = x;
        ycoord = y;
    }

    // ICOORD::x, points.h.
    internal readonly short x() => xcoord;

    // ICOORD::y, points.h.
    internal readonly short y() => ycoord;

    // ICOORD::set_x, points.h.
    internal void set_x(short value) => xcoord = value;

    // ICOORD::set_y, points.h.
    internal void set_y(short value) => ycoord = value;

    // ICOORD::sqlength, points.h.
    internal readonly float sqlength() => unchecked((float)(xcoord * xcoord + ycoord * ycoord));

    // ICOORD::length, points.h.
    internal readonly float length() => MathF.Sqrt(sqlength());

    // ICOORD::pt_to_pt_sqdist, points.h.
    internal readonly float pt_to_pt_sqdist(ICOORD pt) => (this - pt).sqlength();

    // ICOORD::pt_to_pt_dist, points.h.
    internal readonly float pt_to_pt_dist(ICOORD pt) => MathF.Sqrt(pt_to_pt_sqdist(pt));

    // ICOORD::set_with_shrink, points.cpp.
    internal void set_with_shrink(int x, int y)
    {
        int max_extent = Math.Max(Math.Abs(x), Math.Abs(y));
        int factor = max_extent > short.MaxValue ? max_extent / short.MaxValue + 1 : 1;
        xcoord = (short)(x / factor);
        ycoord = (short)(y / factor);
    }

    // ICOORD::setup_render, points.cpp.
    internal readonly void setup_render(out ICOORD major_step, out ICOORD minor_step, out int major, out int minor)
    {
        int abs_x = Math.Abs((int)xcoord);
        int abs_y = Math.Abs((int)ycoord);
        if (abs_x >= abs_y)
        {
            major_step = new ICOORD((short)Math.Sign(xcoord), 0);
            minor_step = new ICOORD(0, (short)Math.Sign(ycoord));
            major = abs_x;
            minor = abs_y;
        }
        else
        {
            major_step = new ICOORD(0, (short)Math.Sign(ycoord));
            minor_step = new ICOORD((short)Math.Sign(xcoord), 0);
            major = abs_y;
            minor = abs_x;
        }
    }

    // ICOORD::rotate, points.h.
    internal void rotate(FCOORD vec)
    {
        float x = xcoord * vec.x() - ycoord * vec.y() + 0.5f;
        float y = ycoord * vec.x() + xcoord * vec.y() + 0.5f;
        xcoord = (short)Math.Clamp(MathF.Floor(x), -32767.0f, 32767.0f);
        ycoord = (short)Math.Clamp(MathF.Floor(y), -32767.0f, 32767.0f);
    }

    // ICOORD::angle, points.h.
    internal readonly float angle() => GlibcMath.Atan2f((float)ycoord, (float)xcoord);

    // operator!, points.h.
    public static ICOORD operator !(ICOORD value) => new(unchecked((short)-value.ycoord), value.xcoord);

    // operator-, points.h.
    public static ICOORD operator -(ICOORD value) => new(unchecked((short)-value.xcoord), unchecked((short)-value.ycoord));

    // operator+, points.h.
    public static ICOORD operator +(ICOORD left, ICOORD right) => new(unchecked((short)(left.xcoord + right.xcoord)), unchecked((short)(left.ycoord + right.ycoord)));

    // operator-, points.h.
    public static ICOORD operator -(ICOORD left, ICOORD right) => new(unchecked((short)(left.xcoord - right.xcoord)), unchecked((short)(left.ycoord - right.ycoord)));

    // operator%, points.h.
    public static int operator %(ICOORD left, ICOORD right) => unchecked(left.xcoord * right.xcoord + left.ycoord * right.ycoord);

    // operator*, points.h.
    public static int operator *(ICOORD left, ICOORD right) => unchecked(left.xcoord * right.ycoord - left.ycoord * right.xcoord);

    // operator*, points.h.
    public static ICOORD operator *(ICOORD value, short scale) => new(unchecked((short)(value.xcoord * scale)), unchecked((short)(value.ycoord * scale)));

    // operator*, points.h.
    public static ICOORD operator *(short scale, ICOORD value) => value * scale;

    // operator/, points.h.
    public static ICOORD operator /(ICOORD value, short scale) => new(unchecked((short)(value.xcoord / scale)), unchecked((short)(value.ycoord / scale)));

    // ICOORD::operator==, points.h.
    public static bool operator ==(ICOORD left, ICOORD right) => left.xcoord == right.xcoord && left.ycoord == right.ycoord;

    // ICOORD::operator!=, points.h.
    public static bool operator !=(ICOORD left, ICOORD right) => !(left == right);

    // ICOORD::operator==, points.h.
    public readonly bool Equals(ICOORD other) => this == other;

    // ICOORD::operator==, points.h.
    public override readonly bool Equals(object? other) => other is ICOORD value && Equals(value);

    // Hash derived from the coordinates used by ICOORD::operator==, points.h.
    public override readonly int GetHashCode() => HashCode.Combine(xcoord, ycoord);
}
