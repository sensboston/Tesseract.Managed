using System;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

// Floating point coordinate from ccstruct/points.h.
internal struct FCOORD : IEquatable<FCOORD>
{
    private float xcoord;
    private float ycoord;

    // FCOORD::FCOORD, points.h.
    internal FCOORD(float x, float y)
    {
        xcoord = x;
        ycoord = y;
    }

    // FCOORD::FCOORD, points.h.
    internal FCOORD(ICOORD value) : this(value.x(), value.y()) { }

    // FCOORD::x, points.h.
    internal readonly float x() => xcoord;
    // FCOORD::y, points.h.
    internal readonly float y() => ycoord;
    // FCOORD::set_x, points.h.
    internal void set_x(float x) => xcoord = x;
    // FCOORD::set_y, points.h.
    internal void set_y(float y) => ycoord = y;
    // FCOORD::sqlength, points.h.
    internal readonly float sqlength() => xcoord * xcoord + ycoord * ycoord;
    // FCOORD::length, points.h.
    internal readonly float length() => MathF.Sqrt(sqlength());
    // FCOORD::pt_to_pt_sqdist, points.h.
    internal readonly float pt_to_pt_sqdist(FCOORD pt) => (this - pt).sqlength();
    // FCOORD::pt_to_pt_dist, points.h.
    internal readonly float pt_to_pt_dist(FCOORD pt) => MathF.Sqrt(pt_to_pt_sqdist(pt));

    // FCOORD::to_direction, points.cpp.
    internal readonly byte to_direction() => binary_angle_plus_pi(angle());

    // FCOORD::binary_angle_plus_pi, points.cpp.
    internal static byte binary_angle_plus_pi(double radians)
    {
        return (byte)Helpers.Modulo(Helpers.IntCastRounded((radians + Math.PI) * 128.0 / Math.PI), 256);
    }

    // FCOORD::angle_from_direction, points.cpp.
    internal static double angle_from_direction(byte direction) => direction * Math.PI / 128.0 - Math.PI;

    // FCOORD::normalise, points.cpp.
    internal bool normalise()
    {
        float len = length();
        if (len < 0.0000000001)
        {
            return false;
        }
        xcoord /= len;
        ycoord /= len;
        return true;
    }

    // FCOORD::rotate, points.h.
    internal void rotate(FCOORD vec)
    {
        float tmp = xcoord * vec.xcoord - ycoord * vec.ycoord;
        ycoord = ycoord * vec.xcoord + xcoord * vec.ycoord;
        xcoord = tmp;
    }

    // FCOORD::unrotate, points.h.
    internal void unrotate(FCOORD vec)
    {
        rotate(new FCOORD(vec.xcoord, -vec.ycoord));
    }

    // FCOORD::nearest_pt_on_line, points.cpp.
    internal readonly FCOORD nearest_pt_on_line(FCOORD line_point, FCOORD dir_vector)
    {
        FCOORD point_vector = this - line_point;
        double lambda = (point_vector % dir_vector) / dir_vector.sqlength();
        return line_point + dir_vector * (float)lambda;
    }

    // FCOORD::angle, points.h.
    internal readonly float angle() => GlibcMath.Atan2f(ycoord, xcoord);

    // operator!, points.h.
    public static FCOORD operator !(FCOORD v) => new(-v.ycoord, v.xcoord);
    // operator-, points.h.
    public static FCOORD operator -(FCOORD v) => new(-v.xcoord, -v.ycoord);
    // operator+, points.h.
    public static FCOORD operator +(FCOORD a, FCOORD b) => new(a.xcoord + b.xcoord, a.ycoord + b.ycoord);
    // operator-, points.h.
    public static FCOORD operator -(FCOORD a, FCOORD b) => new(a.xcoord - b.xcoord, a.ycoord - b.ycoord);
    // operator%, points.h.
    public static float operator %(FCOORD a, FCOORD b) => a.xcoord * b.xcoord + a.ycoord * b.ycoord;
    // operator*, points.h.
    public static float operator *(FCOORD a, FCOORD b) => a.xcoord * b.ycoord - a.ycoord * b.xcoord;
    // operator*, points.h.
    public static FCOORD operator *(FCOORD a, float scale) => new(a.xcoord * scale, a.ycoord * scale);
    // operator*, points.h.
    public static FCOORD operator *(float scale, FCOORD a) => a * scale;
    // operator/, points.h.
    public static FCOORD operator /(FCOORD a, float scale) => new(a.xcoord / scale, a.ycoord / scale);
    // FCOORD::operator==, points.h.
    public static bool operator ==(FCOORD a, FCOORD b) => a.xcoord == b.xcoord && a.ycoord == b.ycoord;
    // FCOORD::operator!=, points.h.
    public static bool operator !=(FCOORD a, FCOORD b) => a.xcoord != b.xcoord || a.ycoord != b.ycoord;
    // FCOORD::operator==, points.h.
    public readonly bool Equals(FCOORD other) => this == other;
    // FCOORD::operator==, points.h.
    public override readonly bool Equals(object? other) => other is FCOORD value && Equals(value);
    // Hash derived from the coordinates used by FCOORD::operator==, points.h.
    public override readonly int GetHashCode() => HashCode.Combine(xcoord, ycoord);
}
