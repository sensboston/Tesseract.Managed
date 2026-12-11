using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

// ICOORDELT, points.h: an ICOORD stored in an ELIST link.
internal sealed class ICOORDELT : IntrusiveForwardList<ICOORDELT>.Link
{
    internal ICOORD coord;

    // ICOORDELT::ICOORDELT, points.h.
    internal ICOORDELT(ICOORD value)
    {
        coord = value;
    }

    // ICOORDELT::ICOORDELT, points.h.
    internal ICOORDELT(short x, short y) : this(new ICOORD(x, y)) { }

    // ICOORD::x, points.h.
    internal short x() => coord.x();

    // ICOORD::y, points.h.
    internal short y() => coord.y();

    // ICOORD::set_x, points.h.
    internal void set_x(short x) => coord.set_x(x);

    // ICOORD::set_y, points.h.
    internal void set_y(short y) => coord.set_y(y);

    // ICOORDELT::ICOORDELT, points.h.
    internal ICOORDELT() { }

    // ICOORDELT::deep_copy, points.h.
    internal static ICOORDELT deep_copy(ICOORDELT source)
    {
        return new ICOORDELT(source.coord);
    }
}
