// Port of Tesseract 5.5.5 src/ccstruct/pdblock.h and pdblock.cpp: the page block (PDBLK), the
// rectangle iterator over its sides (BLOCK_RECT_IT) and the scanline iterator (BLOCK_LINE_IT).
//
// Not ported:
// - PDBLK::plot: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - CLISTIZEH(PDBLK) (PDBLK_CLIST, PDBLK_C_IT): no code of the LSTM build uses it.
// - The destructor (it deletes hand_poly): the managed polygon is collected.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - The protected members of PDBLK are internal here: BLOCK (a friend upstream) and
//   BLOCK_RECT_IT read them directly.
// - ERRCODE::error(..., ABORT) in BLOCK_LINE_IT::get_line terminates the native process; the
//   port throws TessErrorException.
// - A PDBLK made with the default constructor has empty side lists; BLOCK_RECT_IT::bounding_box
//   and BLOCK_LINE_IT::get_line then dereference a null iterator element upstream (undefined
//   behavior); here that throws NullReferenceException.
// - pixCreate fails for a zero width or height and returns null; render_mask then returns an
//   Image without a Pix (upstream goes on and pixRasterop on a null Pix is a no-op error).
// - PDBLK::operator= is operator_assign; like upstream it leaves hand_poly and index_ alone.

using Leptonica;
using Tesseract.CCUtil;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;

namespace Tesseract.CCStruct;

/// <summary>Page block.</summary>
internal sealed class PDBLK
{
    internal POLY_BLOCK? hand_poly;                                // weird as well
    internal readonly ICOORDELT_LIST leftside = new();             // left side vertices
    internal readonly ICOORDELT_LIST rightside = new();            // right side vertices
    internal TBOX box = new TBOX();                                // bounding box
    internal int index_;                                           // Serial number of this block.

    // pdblock.h: PDBLK::PDBLK(), empty constructor.
    internal PDBLK()
    {
        hand_poly = null;
        index_ = 0;
    }

    // pdblock.cpp: PDBLK::PDBLK(TDimension, TDimension, TDimension, TDimension), simple constructor.
    internal PDBLK(short xmin, short ymin, short xmax, short ymax)
    {
        box = new TBOX(new ICOORD(xmin, ymin), new ICOORD(xmax, ymax));
        // boundaries
        ICOORDELT_IT left_it = new ICOORDELT_IT(leftside);
        ICOORDELT_IT right_it = new ICOORDELT_IT(rightside);

        hand_poly = null;
        left_it.SetToList(leftside);
        right_it.SetToList(rightside);
        // make default box
        left_it.AddToEnd(new ICOORDELT(xmin, ymin));
        left_it.AddToEnd(new ICOORDELT(xmin, ymax));
        right_it.AddToEnd(new ICOORDELT(xmax, ymin));
        right_it.AddToEnd(new ICOORDELT(xmax, ymax));
        index_ = 0;
    }

    /// <summary>Sets left and right vertex lists (the elements are moved out of the arguments).</summary>
    // pdblock.cpp: PDBLK::set_sides.
    internal void set_sides(ICOORDELT_LIST left, ICOORDELT_LIST right)
    {
        // boundaries
        ICOORDELT_IT left_it = new ICOORDELT_IT(leftside);
        ICOORDELT_IT right_it = new ICOORDELT_IT(rightside);

        leftside.Clear();
        left_it.MoveToFirst();
        left_it.AddListBefore(left);
        rightside.Clear();
        right_it.MoveToFirst();
        right_it.AddListBefore(right);
    }

    // pdblock.h: PDBLK::poly_block.
    internal POLY_BLOCK? poly_block()
    {
        return hand_poly;
    }

    /// <summary>Set the poly block.</summary>
    // pdblock.h: PDBLK::set_poly_block.
    internal void set_poly_block(POLY_BLOCK? blk)
    {
        hand_poly = blk;
    }

    /// <summary>Get box.</summary>
    // pdblock.h: PDBLK::bounding_box(ICOORD&, ICOORD&) const.
    internal void bounding_box(out ICOORD bottom_left, out ICOORD top_right)
    {
        bottom_left = box.botleft();
        top_right = box.topright();
    }

    /// <summary>Get real box.</summary>
    // pdblock.h: PDBLK::bounding_box() const.
    internal TBOX bounding_box()
    {
        return box;
    }

    // pdblock.h: PDBLK::index.
    internal int index()
    {
        return index_;
    }

    // pdblock.h: PDBLK::set_index.
    internal void set_index(int value)
    {
        index_ = value;
    }

    /// <summary>Return true if the given point is within the block.</summary>
    // pdblock.cpp: PDBLK::contains.
    internal bool contains(ICOORD pt)
    {
        BLOCK_RECT_IT it = new BLOCK_RECT_IT(this); // rectangle iterator
        ICOORD bleft, tright;                       // corners of rectangle

        for (it.start_block(); !it.cycled_rects(); it.forward())
        {
            // get rectangle
            it.bounding_box(out bleft, out tright);
            // inside rect
            if (pt.x() >= bleft.x() && pt.x() <= tright.x() && pt.y() >= bleft.y() &&
                pt.y() <= tright.y())
            {
                return true; // is inside
            }
        }
        return false; // not inside
    }

    /// <summary>Reposition block by a vector.</summary>
    // pdblock.cpp: PDBLK::move.
    internal void move(ICOORD vec)
    {
        ICOORDELT_IT it = new ICOORDELT_IT(leftside);

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().coord += vec;
        }

        it.SetToList(rightside);

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().coord += vec;
        }

        box.move(vec);
    }

    /// <summary>
    /// Returns a binary Pix mask with a 1 pixel for every pixel within the block. Rotates the
    /// coordinate system by rerotation prior to rendering. If not null, mask_box is filled with
    /// the position box of the returned mask image.
    /// </summary>
    // pdblock.cpp: PDBLK::render_mask.
    internal Image render_mask(FCOORD rerotation, out TBOX mask_box)
    {
        TBOX rotated_box = box;
        rotated_box.rotate(rerotation);
        // pixCreate returns NULL for an empty size; the callers do not check the result and pixRasterop of a NULL
        // pix is an error that is ignored.
        Pix? pix = LeptCompat.CallOrNull(() => Pix.Create(rotated_box.width(), rotated_box.height(), 1));
        if (hand_poly != null)
        {
            // We are going to rotate, so get a deep copy of the points and
            // make a new POLY_BLOCK with it.
            ICOORDELT_LIST polygon = new ICOORDELT_LIST();
            polygon.DeepCopy(hand_poly.points(), ICOORDELT.deep_copy);
            POLY_BLOCK image_block = new POLY_BLOCK(polygon, hand_poly.isA());
            image_block.rotate(rerotation);
            // Block outline is a polygon, so use a PB_LINE_IT to get the
            // rasterized interior. (Runs of interior pixels on a line.)
            PB_LINE_IT lines = new PB_LINE_IT(image_block);
            for (int y = box.bottom(); y < box.top(); ++y)
            {
                ICOORDELT_LIST segments = lines.get_line(unchecked((short)y));
                if (!segments.Empty())
                {
                    ICOORDELT_IT s_it = new ICOORDELT_IT(segments);
                    // Each element of segments is a start x and x size of the
                    // run of interior pixels.
                    for (s_it.MarkCyclePt(); !s_it.CycledList(); s_it.Forward())
                    {
                        int start = s_it.Data().x();
                        int xext = s_it.Data().y();
                        // Set the run of pixels to 1.
                        pix?.Rasterop(start - rotated_box.left(),
                                      rotated_box.height() - 1 - (y - rotated_box.bottom()), xext, 1,
                                      L.PIX_SET, null, 0, 0);
                    }
                }
            }
        }
        else
        {
            // Just fill the whole block as there is only a bounding box.
            pix?.Rasterop(0, 0, rotated_box.width(), rotated_box.height(), L.PIX_SET, null, 0, 0);
        }
        mask_box = rotated_box;
        return new Image(pix);
    }

    /// <summary>Assignment: duplicate the block structure, but with an EMPTY row list.</summary>
    // pdblock.cpp: PDBLK::operator=.
    internal PDBLK operator_assign(PDBLK source)
    {
        if (!leftside.Empty())
        {
            leftside.Clear();
        }
        if (!rightside.Empty())
        {
            rightside.Clear();
        }
        leftside.DeepCopy(source.leftside, ICOORDELT.deep_copy);
        rightside.DeepCopy(source.rightside, ICOORDELT.deep_copy);
        box = source.box;
        return this;
    }
}

/// <summary>Rectangle iterator over the left and right sides of a PDBLK.</summary>
internal sealed class BLOCK_RECT_IT
{
    private short ymin = 0;                     // bottom of rectangle
    private short ymax = 0;                     // top of rectangle
    private PDBLK? block = null;                // block to iterate
    private readonly ICOORDELT_IT left_it;      // boundary iterators
    private readonly ICOORDELT_IT right_it;

    /// <summary>Construct a block rectangle iterator.</summary>
    // pdblock.cpp: BLOCK_RECT_IT::BLOCK_RECT_IT.
    internal BLOCK_RECT_IT(PDBLK blkptr)
    {
        left_it = new ICOORDELT_IT(blkptr.leftside);
        right_it = new ICOORDELT_IT(blkptr.rightside);
        block = blkptr; // remember block
                        // non empty list
        if (!blkptr.leftside.Empty())
        {
            start_block(); // ready for iteration
        }
    }

    /// <summary>Start a new block.</summary>
    // pdblock.cpp: BLOCK_RECT_IT::set_to_block.
    internal void set_to_block(PDBLK blkptr)
    {
        block = blkptr; // remember block
                        // set iterators
        left_it.SetToList(blkptr.leftside);
        right_it.SetToList(blkptr.rightside);
        if (!blkptr.leftside.Empty())
        {
            start_block(); // ready for iteration
        }
    }

    /// <summary>Restart a block.</summary>
    // pdblock.cpp: BLOCK_RECT_IT::start_block.
    internal void start_block()
    {
        left_it.MoveToFirst();
        right_it.MoveToFirst();
        left_it.MarkCyclePt();
        right_it.MarkCyclePt();
        ymin = left_it.Data().y(); // bottom of first box
        ymax = left_it.DataRelative(1).y();
        if (right_it.DataRelative(1).y() < ymax)
        {
            // smallest step
            ymax = right_it.DataRelative(1).y();
        }
    }

    /// <summary>Move to the next rectangle in the block.</summary>
    // pdblock.cpp: BLOCK_RECT_IT::forward.
    internal void forward()
    {
        if (!left_it.Empty())
        {
            // non-empty list
            if (left_it.DataRelative(1).y() == ymax)
            {
                left_it.Forward(); // move to meet top
            }
            if (right_it.DataRelative(1).y() == ymax)
            {
                right_it.Forward();
            }
            // last is special
            if (left_it.AtLast() || right_it.AtLast())
            {
                left_it.MoveToFirst(); // restart
                right_it.MoveToFirst();
                // now at bottom
                ymin = left_it.Data().y();
            }
            else
            {
                ymin = ymax; // new bottom
            }
            // next point
            ymax = left_it.DataRelative(1).y();
            if (right_it.DataRelative(1).y() < ymax)
            {
                // least step forward
                ymax = right_it.DataRelative(1).y();
            }
        }
    }

    /// <summary>Test end.</summary>
    // pdblock.h: BLOCK_RECT_IT::cycled_rects.
    internal bool cycled_rects()
    {
        return left_it.CycledList() && right_it.CycledList();
    }

    /// <summary>Current rectangle: bottom left and top right.</summary>
    // pdblock.h: BLOCK_RECT_IT::bounding_box.
    internal void bounding_box(out ICOORD bleft, out ICOORD tright)
    {
        // bottom left
        bleft = new ICOORD(left_it.Data().x(), ymin);
        // top right
        tright = new ICOORD(right_it.Data().x(), ymax);
    }
}

/// <summary>Scanline iterator over a PDBLK.</summary>
internal sealed class BLOCK_LINE_IT
{
    private const string BADBLOCKLINE = "Y coordinate in block out of bounds";
    private const string LOSTBLOCKLINE = "Can't find rectangle for line";

    private PDBLK block;               // block to iterate
    private readonly BLOCK_RECT_IT rect_it; // rectangle iterator

    // pdblock.h: BLOCK_LINE_IT::BLOCK_LINE_IT.
    internal BLOCK_LINE_IT(PDBLK blkptr)
    {
        rect_it = new BLOCK_RECT_IT(blkptr);
        block = blkptr; // remember block
    }

    /// <summary>Start (new) block.</summary>
    // pdblock.h: BLOCK_LINE_IT::set_to_block.
    internal void set_to_block(PDBLK blkptr)
    {
        block = blkptr; // remember block
                        // set iterator
        rect_it.set_to_block(blkptr);
    }

    /// <summary>Get the start and width (xext) of line y in the block.</summary>
    // pdblock.cpp: BLOCK_LINE_IT::get_line.
    internal short get_line(short y, out short xext)
    {
        ICOORD bleft;  // bounding box
        ICOORD tright; // of block & rect

        // get block box
        block.bounding_box(out bleft, out tright);
        if (y < bleft.y() || y >= tright.y())
        {
            throw new TessErrorException(BADBLOCKLINE + " BLOCK_LINE_IT::get_line Y=" + y);
        }

        // get rectangle box
        rect_it.bounding_box(out bleft, out tright);
        // inside rectangle
        if (y >= bleft.y() && y < tright.y())
        {
            // width of line
            xext = unchecked((short)(tright.x() - bleft.x()));
            return bleft.x(); // start of line
        }
        for (rect_it.start_block(); !rect_it.cycled_rects(); rect_it.forward())
        {
            // get rectangle box
            rect_it.bounding_box(out bleft, out tright);
            // inside rectangle
            if (y >= bleft.y() && y < tright.y())
            {
                // width of line
                xext = unchecked((short)(tright.x() - bleft.x()));
                return bleft.x(); // start of line
            }
        }
        throw new TessErrorException(LOSTBLOCKLINE + " BLOCK_LINE_IT::get_line Y=" + y);
    }
}
