// Port of Tesseract 5.5.5 src/ccstruct/polyblk.h and polyblk.cpp: polygonal blocks.
//
// Not ported:
// - POLY_BLOCK::plot and POLY_BLOCK::fill: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - POLY_BLOCK::ColorForPolyBlockType: only used by the drawing code.
// - The destructor: the managed vertices are collected.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - int16_t / int32_t arithmetic wraps (the project builds unchecked), like the native build.
// - The default constructor leaves the type uninitialized upstream; here it is PT_UNKNOWN.
// - A POLY_BLOCK without vertices makes compute_bb dereference a null iterator element
//   upstream (undefined behavior); here it throws NullReferenceException.
// - The ICOORDELT_LIST passed to the list constructor is emptied (its elements are moved), as
//   upstream.

using Tesseract.CCUtil;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;

namespace Tesseract.CCStruct;

/// <summary>A polygonal block: a closed polygon with a type and a bounding box.</summary>
internal sealed class POLY_BLOCK
{
    // polyblk.cpp: INTERSECTING.
    private const short INTERSECTING = short.MaxValue;

    private readonly ICOORDELT_LIST vertices = new(); // vertices
    private TBOX box = new TBOX();                    // bounding box
    private PolyBlockType type;                       // Type of this region.

    // polyblk.h: POLY_BLOCK::POLY_BLOCK() = default.
    internal POLY_BLOCK()
    {
    }

    // polyblk.cpp: POLY_BLOCK::POLY_BLOCK(ICOORDELT_LIST*, PolyBlockType).
    internal POLY_BLOCK(ICOORDELT_LIST points, PolyBlockType t)
    {
        ICOORDELT_IT v = new ICOORDELT_IT(vertices);

        vertices.Clear();
        v.MoveToFirst();
        v.AddListBefore(points);
        compute_bb();
        type = t;
    }

    // polyblk.cpp: POLY_BLOCK::POLY_BLOCK(const TBOX&, PolyBlockType), initialize from box coordinates.
    internal POLY_BLOCK(TBOX tbox, PolyBlockType t)
    {
        vertices.Clear();
        ICOORDELT_IT v = new ICOORDELT_IT(vertices);
        v.MoveToFirst();
        v.AddToEnd(new ICOORDELT(tbox.left(), tbox.top()));
        v.AddToEnd(new ICOORDELT(tbox.left(), tbox.bottom()));
        v.AddToEnd(new ICOORDELT(tbox.right(), tbox.bottom()));
        v.AddToEnd(new ICOORDELT(tbox.right(), tbox.top()));
        compute_bb();
        type = t;
    }

    // polyblk.h: POLY_BLOCK::bounding_box (the upstream pointer is the box here, read it with ref).
    internal ref TBOX bounding_box()
    {
        return ref box;
    }

    // polyblk.h: POLY_BLOCK::points.
    internal ICOORDELT_LIST points()
    {
        return vertices;
    }

    // polyblk.h: POLY_BLOCK::isA.
    internal PolyBlockType isA()
    {
        return type;
    }

    // polyblk.h: POLY_BLOCK::IsText.
    internal bool IsText()
    {
        return PolyBlockTypes.PTIsTextType(type);
    }

    /// <summary>Compute the bounding box from the outline points.</summary>
    // polyblk.cpp: POLY_BLOCK::compute_bb.
    internal void compute_bb()
    {
        ICOORD ibl, itr;              // integer bb
        ICOORD botleft;               // bounding box
        ICOORD topright;
        ICOORD pos;                   // current pos;
        ICOORDELT_IT pts = new ICOORDELT_IT(vertices); // iterator

        botleft = pts.Data().coord;
        topright = botleft;
        do
        {
            pos = pts.Data().coord;
            if (pos.x() < botleft.x())
            {
                // get bounding box
                botleft = new ICOORD(pos.x(), botleft.y());
            }
            if (pos.y() < botleft.y())
            {
                botleft = new ICOORD(botleft.x(), pos.y());
            }
            if (pos.x() > topright.x())
            {
                topright = new ICOORD(pos.x(), topright.y());
            }
            if (pos.y() > topright.y())
            {
                topright = new ICOORD(topright.x(), pos.y());
            }
            pts.Forward();
        }
        while (!pts.AtFirst());
        ibl = new ICOORD(botleft.x(), botleft.y());
        itr = new ICOORD(topright.x(), topright.y());
        box = new TBOX(ibl, itr);
    }

    /// <summary>
    /// Return the winding number of the outline around the given point. Positive for
    /// anticlockwise, negative for clockwise, zero for a point outside; INT16_MAX when the
    /// point lies on the outline.
    /// </summary>
    // polyblk.cpp: POLY_BLOCK::winding_number.
    internal short winding_number(ICOORD point)
    {
        short count;                  // winding count
        ICOORD pt;                    // current point
        ICOORD vec;                   // point to current point
        ICOORD vvec;                  // current point to next point
        int cross;                    // cross product
        ICOORDELT_IT it = new ICOORDELT_IT(vertices); // iterator

        count = 0;
        do
        {
            pt = it.Data().coord;
            vec = pt - point;
            vvec = it.DataRelative(1).coord - pt;
            // crossing the line
            if (vec.y() <= 0 && vec.y() + vvec.y() > 0)
            {
                cross = vec * vvec; // cross product
                if (cross > 0)
                {
                    count++; // crossing right half
                }
                else if (cross == 0)
                {
                    return INTERSECTING; // going through point
                }
            }
            else if (vec.y() > 0 && vec.y() + vvec.y() <= 0)
            {
                cross = vec * vvec;
                if (cross < 0)
                {
                    count--; // crossing back
                }
                else if (cross == 0)
                {
                    return INTERSECTING; // illegal
                }
            }
            else if (vec.y() == 0 && vec.x() == 0)
            {
                return INTERSECTING;
            }
            it.Forward();
        }
        while (!it.AtFirst());
        return count; // winding number
    }

    /// <summary>Returns true if other is inside this.</summary>
    // polyblk.cpp: POLY_BLOCK::contains(POLY_BLOCK*).
    internal bool contains(POLY_BLOCK other)
    {
        short count;                  // winding count
        ICOORDELT_IT it = new ICOORDELT_IT(vertices); // iterator
        ICOORD vertex;

        if (!box.overlap(other.bounding_box()))
        {
            return false; // can't be contained
        }

        /* check that no vertex of this is inside other */

        do
        {
            vertex = it.Data().coord;
            // get winding number
            count = other.winding_number(vertex);
            if (count != INTERSECTING)
            {
                if (count != 0)
                {
                    return false;
                }
            }
            it.Forward();
        }
        while (!it.AtFirst());

        /* check that all vertices of other are inside this */

        // switch lists
        it.SetToList(other.points());
        do
        {
            vertex = it.Data().coord;
            // try other way round
            count = winding_number(vertex);
            if (count != INTERSECTING)
            {
                if (count == 0)
                {
                    return false;
                }
            }
            it.Forward();
        }
        while (!it.AtFirst());
        return true;
    }

    /// <summary>Rotate the POLY_BLOCK; rotation is cos, sin of the angle.</summary>
    // polyblk.cpp: POLY_BLOCK::rotate.
    internal void rotate(FCOORD rotation)
    {
        ICOORDELT_IT pts = new ICOORDELT_IT(vertices); // iterator

        do
        {
            // ICOORD::rotate rounds and clips the result to the range of TDimension.
            pts.Data().coord.rotate(rotation);
            pts.Forward();
        }
        while (!pts.AtFirst());
        compute_bb();
    }

    /// <summary>Reflect the coords of the polygon in the y-axis. (Flip the sign of x.)</summary>
    // polyblk.cpp: POLY_BLOCK::reflect_in_y_axis.
    internal void reflect_in_y_axis()
    {
        ICOORDELT pt;                 // current point
        ICOORDELT_IT pts = new ICOORDELT_IT(vertices); // Iterator.

        do
        {
            pt = pts.Data();
            pt.set_x(unchecked((short)-pt.x()));
            pts.Forward();
        }
        while (!pts.AtFirst());
        compute_bb();
    }

    /// <summary>Move the POLY_BLOCK by the translation vector shift.</summary>
    // polyblk.cpp: POLY_BLOCK::move.
    internal void move(ICOORD shift)
    {
        ICOORDELT pt;                 // current point
        ICOORDELT_IT pts = new ICOORDELT_IT(vertices); // iterator

        do
        {
            pt = pts.Data();
            pt.coord += shift;
            pts.Forward();
        }
        while (!pts.AtFirst());
        compute_bb();
    }

    /// <summary>Returns true if the polygons of other and this overlap.</summary>
    // polyblk.cpp: POLY_BLOCK::overlap.
    internal bool overlap(POLY_BLOCK other)
    {
        short count;                  // winding count
        ICOORDELT_IT it = new ICOORDELT_IT(vertices); // iterator
        ICOORD vertex;

        if (!box.overlap(other.bounding_box()))
        {
            return false; // can't be any overlap.
        }

        /* see if a vertex of this is inside other */

        do
        {
            vertex = it.Data().coord;
            // get winding number
            count = other.winding_number(vertex);
            if (count != INTERSECTING)
            {
                if (count != 0)
                {
                    return true;
                }
            }
            it.Forward();
        }
        while (!it.AtFirst());

        /* see if a vertex of other is inside this */

        // switch lists
        it.SetToList(other.points());
        do
        {
            vertex = it.Data().coord;
            // try other way round
            count = winding_number(vertex);
            if (count != INTERSECTING)
            {
                if (count != 0)
                {
                    return true;
                }
            }
            it.Forward();
        }
        while (!it.AtFirst());
        return false;
    }
}

/// <summary>Class to iterate the scanlines of a polygon.</summary>
internal sealed class PB_LINE_IT
{
    private POLY_BLOCK block;

    // polyblk.h: PB_LINE_IT::PB_LINE_IT.
    internal PB_LINE_IT(POLY_BLOCK blkptr)
    {
        block = blkptr;
    }

    // polyblk.h: PB_LINE_IT::set_to_block.
    internal void set_to_block(POLY_BLOCK blkptr)
    {
        block = blkptr;
    }

    /// <summary>
    /// Returns a list of runs of pixels for the given y coord. Each element of the returned
    /// list is the start (x) and extent (y) of a run inside the region.
    /// </summary>
    // polyblk.cpp: PB_LINE_IT::get_line.
    internal ICOORDELT_LIST get_line(short y)
    {
        ICOORDELT_IT v, r;
        ICOORDELT_LIST result;
        ICOORDELT x, current, previous;
        float fy = y + 0.5f;
        result = new ICOORDELT_LIST();
        r = new ICOORDELT_IT(result);
        v = new ICOORDELT_IT(block.points());

        for (v.MarkCyclePt(); !v.CycledList(); v.Forward())
        {
            if (((v.DataRelative(-1).y() > y) && (v.Data().y() <= y)) ||
                ((v.DataRelative(-1).y() <= y) && (v.Data().y() > y)))
            {
                previous = v.DataRelative(-1);
                current = v.Data();
                float fx =
                    0.5f + previous.x() +
                    (current.x() - previous.x()) * (fy - previous.y()) / (current.y() - previous.y());
                x = new ICOORDELT(unchecked((short)fx), 0);
                r.AddToEnd(x);
            }
        }

        if (!r.Empty())
        {
            r.Sort((p1, p2) =>
            {
                if (p1.x() < p2.x())
                {
                    return -1;
                }
                else if (p1.x() > p2.x())
                {
                    return 1;
                }
                else
                {
                    return 0;
                }
            });
            for (r.MarkCyclePt(); !r.CycledList(); r.Forward())
            {
                x = r.Data();
            }
            for (r.MarkCyclePt(); !r.CycledList(); r.Forward())
            {
                r.Data().set_y(unchecked((short)(r.DataRelative(1).x() - r.Data().x())));
                r.Forward();
                r.Extract();
            }
        }

        return result;
    }
}
