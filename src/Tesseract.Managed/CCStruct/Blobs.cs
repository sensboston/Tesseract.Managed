// Port of Tesseract 5.5.5 src/ccstruct/blobs.h and src/ccstruct/blobs.cpp (without the polygonal
// approximation, which is in PolyAprx.cs): TPOINT, VECTOR, EDGEPT, TESSLINE, TBLOB, TWERD,
// divisible_blob and divide_blobs.
//
// Not ported, and why:
// - TESSLINE::plot, TBLOB::plot and TWERD::plot: ScrollView drawing, compiled out with
//   GRAPHICS_DISABLED.
// - CLISTIZEH(EDGEPT) (the EDGEPT_CLIST list type): used only by the chop and findseam code of
//   wordrec, which is the legacy segmentation search and is not part of the LSTM build.
// - The destructors and the delete calls (TESSLINE::Clear frees the EDGEPTs, TBLOB::Clear frees the
//   TESSLINEs): the managed objects are collected. Clear only drops the references.
// - The graphics macros and the includes that only serve them.
//
// Notes on fidelity:
// - VECTOR is an alias of TPOINT upstream; the port uses TPOINT for it.
// - TPOINT is a struct with 16-bit coordinates: the compound operators narrow like C++.
// - EDGEPT, TESSLINE, TBLOB and TWERD are classes. Upstream copy constructors and operator= are
//   the copy constructors here and operator_assign (TESSLINE, TBLOB, TWERD) or CopyFrom.
// - `fixed` is a C# keyword: the EDGEPT member is called @fixed.
// - TBLOB::CollectEdges has optional pointer arguments: nullptr is null here, the bounding box
//   argument is a StrongBox so that the callee can update it.
// - The DENORM of a TBLOB is a member object (as upstream): denorm_ is created once and assigned
//   in place, so a pointer to it (ClassifyNormalizeIfNeeded passes it as the predecessor) stays
//   valid.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;

namespace Tesseract.CCStruct;

/// <summary>A point with 16-bit coordinates (blobs.h: TPOINT; VECTOR is the same type).</summary>
internal struct TPOINT : IEquatable<TPOINT>
{
    internal short x; // absolute x coord.
    internal short y; // absolute y coord.

    // blobs.h: TPOINT::TPOINT(TDimension vx, TDimension vy).
    internal TPOINT(short vx, short vy)
    {
        x = vx;
        y = vy;
    }

    // blobs.h: TPOINT::TPOINT(const ICOORD &ic).
    internal TPOINT(ICOORD ic)
    {
        x = ic.x();
        y = ic.y();
    }

    // blobs.h: TPOINT::operator+=.
    internal void AddAssign(TPOINT other)
    {
        x = unchecked((short)(x + other.x));
        y = unchecked((short)(y + other.y));
    }

    // blobs.h: TPOINT::operator/=.
    internal void DivideAssign(int divisor)
    {
        x = unchecked((short)(x / divisor));
        y = unchecked((short)(y / divisor));
    }

    // blobs.h: TPOINT::operator==.
    public static bool operator ==(TPOINT a, TPOINT b)
    {
        return a.x == b.x && a.y == b.y;
    }

    public static bool operator !=(TPOINT a, TPOINT b)
    {
        return !(a == b);
    }

    public readonly bool Equals(TPOINT other)
    {
        return this == other;
    }

    public override readonly bool Equals(object? obj)
    {
        return obj is TPOINT other && this == other;
    }

    public override readonly int GetHashCode()
    {
        return HashCode.Combine(x, y);
    }

    // blobs.cpp: TPOINT::IsCrossed. Returns true when the two line segments cross each other.
    // (Moved from outlines.cpp).
    // Finds where the projected lines would cross and then checks to see if the
    // point of intersection lies on both of the line segments. If it does
    // then these two segments cross.
    internal static bool IsCrossed(TPOINT a0, TPOINT a1, TPOINT b0, TPOINT b1)
    {
        TPOINT b0a1 = default;
        TPOINT b0a0 = default;
        TPOINT a1b1 = default;
        TPOINT b0b1 = default;
        TPOINT a1a0 = default;

        b0a1.x = unchecked((short)(a1.x - b0.x));
        b0a0.x = unchecked((short)(a0.x - b0.x));
        a1b1.x = unchecked((short)(b1.x - a1.x));
        b0b1.x = unchecked((short)(b1.x - b0.x));
        a1a0.x = unchecked((short)(a0.x - a1.x));
        b0a1.y = unchecked((short)(a1.y - b0.y));
        b0a0.y = unchecked((short)(a0.y - b0.y));
        a1b1.y = unchecked((short)(b1.y - a1.y));
        b0b1.y = unchecked((short)(b1.y - b0.y));
        a1a0.y = unchecked((short)(a0.y - a1.y));

        int b0a1xb0b1 = b0a1.cross(b0b1);
        int b0b1xb0a0 = b0b1.cross(b0a0);
        int a1b1xa1a0 = a1b1.cross(a1a0);
        // For clarity, we want a1a0.cross(a1b0) here but we have b0a1 instead of a1b0
        // so use -a1b0.cross(b0a1) instead, which is the same.
        int a1a0xa1b0 = -a1a0.cross(b0a1);

        return ((b0a1xb0b1 > 0 && b0b1xb0a0 > 0) || (b0a1xb0b1 < 0 && b0b1xb0a0 < 0)) &&
               ((a1b1xa1a0 > 0 && a1a0xa1b0 > 0) || (a1b1xa1a0 < 0 && a1a0xa1b0 < 0));
    }

    // blobs.h: TPOINT::diff. Assign the difference from point p1 to point p2.
    internal void diff(TPOINT p1, TPOINT p2)
    {
        x = unchecked((short)(p1.x - p2.x));
        y = unchecked((short)(p1.y - p2.y));
    }

    // blobs.h: TPOINT::cross. Return cross product.
    internal readonly int cross(TPOINT other)
    {
        return x * other.y - y * other.x;
    }

    // blobs.h: TPOINT::dot. Return scalar or dot product.
    internal readonly int dot(TPOINT other)
    {
        return x * other.x + y * other.y;
    }

    // blobs.h: TPOINT::length2. Calculate square of vector length.
    internal readonly int length2()
    {
        return x * x + y * y;
    }
}

/// <summary>A point of an outline polygon (blobs.h: EDGEPT).</summary>
internal sealed class EDGEPT
{
    internal TPOINT pos;   // position
    internal TPOINT vec;   // vector to next point (VECTOR)
    internal bool is_hidden;
    internal byte runlength;
    internal sbyte dir;
    internal bool @fixed;
    internal EDGEPT? next;            // anticlockwise element
    internal EDGEPT? prev;            // clockwise element
    internal C_OUTLINE? src_outline;  // Outline it came from.
    // The following fields are not used if src_outline is null.
    internal int start_step; // Location of pos in src_outline.
    internal int step_count; // Number of steps used (may wrap around).

    // blobs.h: EDGEPT::EDGEPT() = default.
    internal EDGEPT()
    {
    }

    // Puts every field back to the default value of a new EDGEPT (for reuse of the object).
    internal void Reset()
    {
        pos = default;
        vec = default;
        is_hidden = false;
        runlength = 0;
        dir = 0;
        @fixed = false;
        next = null;
        prev = null;
        src_outline = null;
        start_step = 0;
        step_count = 0;
    }

    // blobs.h: EDGEPT::EDGEPT(const EDGEPT &src).
    internal EDGEPT(EDGEPT src)
    {
        next = null;
        prev = null;
        CopyFrom(src);
    }

    // blobs.h: EDGEPT::CopyFrom. Copies the data elements, but leaves the pointers untouched.
    internal void CopyFrom(EDGEPT src)
    {
        pos = src.pos;
        vec = src.vec;
        is_hidden = src.is_hidden;
        runlength = src.runlength;
        dir = src.dir;
        @fixed = src.@fixed;
        src_outline = src.src_outline;
        start_step = src.start_step;
        step_count = src.step_count;
    }

    // blobs.h: EDGEPT::WeightedDistance. Returns the squared distance between the points, with the
    // x-component weighted by x_factor.
    internal int WeightedDistance(EDGEPT other, int x_factor)
    {
        int x_dist = pos.x - other.pos.x;
        int y_dist = pos.y - other.pos.y;
        return x_dist * x_dist * x_factor + y_dist * y_dist;
    }

    // blobs.h: EDGEPT::EqualPos. Returns true if the positions are equal.
    internal bool EqualPos(EDGEPT other)
    {
        return pos == other.pos;
    }

    // blobs.h: EDGEPT::SegmentBox. Returns the bounding box of the outline segment from *this to
    // *end. Ignores hidden edge flags.
    internal TBOX SegmentBox(EDGEPT end)
    {
        TBOX box = new TBOX(pos.x, pos.y, pos.x, pos.y);
        EDGEPT pt = this;
        do
        {
            pt = pt.next!;
            if (pt.pos.x < box.left())
            {
                box.set_left(pt.pos.x);
            }
            if (pt.pos.x > box.right())
            {
                box.set_right(pt.pos.x);
            }
            if (pt.pos.y < box.bottom())
            {
                box.set_bottom(pt.pos.y);
            }
            if (pt.pos.y > box.top())
            {
                box.set_top(pt.pos.y);
            }
        }
        while (pt != end && pt != this);
        return box;
    }

    // blobs.h: EDGEPT::SegmentArea. Returns the area of the outline segment from *this to *end.
    // Ignores hidden edge flags.
    internal int SegmentArea(EDGEPT end)
    {
        int area = 0;
        EDGEPT pt = next!;
        do
        {
            TPOINT origin_vec = new TPOINT(unchecked((short)(pt.pos.x - pos.x)), unchecked((short)(pt.pos.y - pos.y)));
            area += origin_vec.cross(pt.vec);
            pt = pt.next!;
        }
        while (pt != end && pt != this);
        return area;
    }

    // blobs.h: EDGEPT::ShortNonCircularSegment. Returns true if the number of points in the outline
    // segment from *this to *end is less that min_points and false if we get back to *this first.
    // Ignores hidden edge flags.
    internal bool ShortNonCircularSegment(int min_points, EDGEPT end)
    {
        int count = 0;
        EDGEPT pt = this;
        do
        {
            if (pt == end)
            {
                return true;
            }
            pt = pt.next!;
            ++count;
        }
        while (pt != this && count <= min_points);
        return false;
    }

    // blobs.h: EDGEPT::Hide. Accessors to hide or reveal a cut edge from feature extractors.
    internal void Hide()
    {
        is_hidden = true;
    }

    // blobs.h: EDGEPT::Reveal.
    internal void Reveal()
    {
        is_hidden = false;
    }

    // blobs.h: EDGEPT::IsHidden.
    internal bool IsHidden()
    {
        return is_hidden;
    }

    // blobs.h: EDGEPT::MarkChop.
    internal void MarkChop()
    {
        dir = 1;
    }

    // blobs.h: EDGEPT::IsChopPt.
    internal bool IsChopPt()
    {
        return dir != 0;
    }
}

/// <summary>An outline: a loop of EDGEPTs with its bounding box (blobs.h: TESSLINE).</summary>
internal sealed class TESSLINE
{
    internal TPOINT topleft;  // Top left of loop.
    internal TPOINT botright; // Bottom right of loop.
    internal TPOINT start;    // Start of loop.
    internal bool is_hole;    // True if this is a hole/child outline.
    internal EDGEPT? loop;    // Edgeloop.
    internal TESSLINE? next;  // Next outline in blob.

    // blobs.h: TESSLINE::TESSLINE().
    internal TESSLINE()
    {
        is_hole = false;
        loop = null;
        next = null;
    }

    // blobs.h: TESSLINE::TESSLINE(const TESSLINE &src).
    internal TESSLINE(TESSLINE src)
    {
        loop = null;
        next = null;
        CopyFrom(src);
    }

    // blobs.h: TESSLINE::operator=.
    internal TESSLINE operator_assign(TESSLINE src)
    {
        CopyFrom(src);
        return this;
    }

    // blobs.cpp: TESSLINE::BuildFromOutlineList. Consume the circular list of EDGEPTs to make a
    // TESSLINE.
    internal static TESSLINE BuildFromOutlineList(EDGEPT outline)
    {
        TESSLINE result = new TESSLINE();
        result.loop = outline;
        if (outline.src_outline != null)
        {
            // ASSUMPTION: This function is only ever called from ApproximateOutline
            // and therefore either all points have a src_outline or all do not.
            // Just as SetupFromPos sets the vectors from the vertices, setup the
            // step_count members to indicate the (positive) number of original
            // C_OUTLINE steps to the next vertex.
            EDGEPT pt = outline;
            do
            {
                pt.step_count = pt.next!.start_step - pt.start_step;
                if (pt.step_count < 0)
                {
                    pt.step_count += pt.src_outline!.pathlength();
                }
                pt = pt.next!;
            }
            while (pt != outline);
        }
        result.SetupFromPos();
        return result;
    }

    // blobs.cpp: TESSLINE::CopyFrom. Copies the data and the outline, but leaves next untouched.
    internal void CopyFrom(TESSLINE src)
    {
        Clear();
        topleft = src.topleft;
        botright = src.botright;
        start = src.start;
        is_hole = src.is_hole;
        if (src.loop != null)
        {
            EDGEPT? prevpt = null;
            EDGEPT? newpt = null;
            EDGEPT srcpt = src.loop;
            do
            {
                newpt = new EDGEPT(srcpt);
                if (prevpt == null)
                {
                    loop = newpt;
                }
                else
                {
                    newpt.prev = prevpt;
                    prevpt.next = newpt;
                }
                prevpt = newpt;
                srcpt = srcpt.next!;
            }
            while (srcpt != src.loop);
            loop!.prev = newpt;
            newpt.next = loop;
        }
    }

    // blobs.cpp: TESSLINE::Clear. Deletes owned data (here: drops the loop).
    internal void Clear()
    {
        loop = null;
    }

    // blobs.cpp: TESSLINE::Normalize. Normalize in-place using the DENORM.
    internal void Normalize(DENORM denorm)
    {
        EDGEPT pt = loop!;
        do
        {
            denorm.LocalNormTransform(pt.pos, out TPOINT transformed);
            pt.pos = transformed;
            pt = pt.next!;
        }
        while (pt != loop);
        SetupFromPos();
    }

    // blobs.cpp: TESSLINE::Rotate. Rotates by the given rotation in place.
    internal void Rotate(FCOORD rot)
    {
        EDGEPT pt = loop!;
        do
        {
            int tmp = (int)Math.Floor(pt.pos.x * rot.x() - pt.pos.y * rot.y() + 0.5);
            pt.pos.y = unchecked((short)(int)Math.Floor(pt.pos.y * rot.x() + pt.pos.x * rot.y() + 0.5));
            pt.pos.x = unchecked((short)tmp);
            pt = pt.next!;
        }
        while (pt != loop);
        SetupFromPos();
    }

    // blobs.cpp: TESSLINE::Move. Moves by the given vec in place.
    internal void Move(ICOORD vec)
    {
        EDGEPT pt = loop!;
        do
        {
            pt.pos.x = unchecked((short)(pt.pos.x + vec.x()));
            pt.pos.y = unchecked((short)(pt.pos.y + vec.y()));
            pt = pt.next!;
        }
        while (pt != loop);
        SetupFromPos();
    }

    // blobs.cpp: TESSLINE::Scale. Scales by the given factor in place.
    internal void Scale(float factor)
    {
        EDGEPT pt = loop!;
        do
        {
            pt.pos.x = unchecked((short)(int)Math.Floor(pt.pos.x * factor + 0.5));
            pt.pos.y = unchecked((short)(int)Math.Floor(pt.pos.y * factor + 0.5));
            pt = pt.next!;
        }
        while (pt != loop);
        SetupFromPos();
    }

    // blobs.cpp: TESSLINE::SetupFromPos. Sets up the start and vec members of the loop from the pos
    // members.
    internal void SetupFromPos()
    {
        EDGEPT pt = loop!;
        do
        {
            pt.vec.x = unchecked((short)(pt.next!.pos.x - pt.pos.x));
            pt.vec.y = unchecked((short)(pt.next!.pos.y - pt.pos.y));
            pt = pt.next!;
        }
        while (pt != loop);
        start = pt.pos;
        ComputeBoundingBox();
    }

    // blobs.cpp: TESSLINE::ComputeBoundingBox. Recomputes the bounding box from the points in the
    // loop.
    internal void ComputeBoundingBox()
    {
        int minx = int.MaxValue;
        int miny = int.MaxValue;
        int maxx = -int.MaxValue;
        int maxy = -int.MaxValue;

        // Find boundaries.
        start = loop!.pos;
        EDGEPT this_edge = loop;
        do
        {
            if (!this_edge.IsHidden() || !this_edge.prev!.IsHidden())
            {
                if (this_edge.pos.x < minx)
                {
                    minx = this_edge.pos.x;
                }
                if (this_edge.pos.y < miny)
                {
                    miny = this_edge.pos.y;
                }
                if (this_edge.pos.x > maxx)
                {
                    maxx = this_edge.pos.x;
                }
                if (this_edge.pos.y > maxy)
                {
                    maxy = this_edge.pos.y;
                }
            }
            this_edge = this_edge.next!;
        }
        while (this_edge != loop);
        // Reset bounds.
        topleft.x = unchecked((short)minx);
        topleft.y = unchecked((short)maxy);
        botright.x = unchecked((short)maxx);
        botright.y = unchecked((short)miny);
    }

    // blobs.cpp: TESSLINE::MinMaxCrossProduct. Computes the min and max cross product of the outline
    // points with the given vec and returns the results in min_xp and max_xp. Geometrically
    // this is the left and right edge of the outline perpendicular to the
    // given direction, but to get the distance units correct, you would
    // have to divide by the modulus of vec.
    internal void MinMaxCrossProduct(TPOINT vec, out int min_xp, out int max_xp)
    {
        min_xp = int.MaxValue;
        max_xp = int.MinValue;
        EDGEPT this_edge = loop!;
        do
        {
            if (!this_edge.IsHidden() || !this_edge.prev!.IsHidden())
            {
                int product = this_edge.pos.cross(vec);
                Helpers.UpdateRange(product, ref min_xp, ref max_xp);
            }
            this_edge = this_edge.next!;
        }
        while (this_edge != loop);
    }

    // blobs.cpp: TESSLINE::bounding_box.
    internal TBOX bounding_box()
    {
        return new TBOX(topleft.x, botright.y, botright.x, topleft.y);
    }

    // blobs.h: TESSLINE::SameBox. Returns true if *this and other have equal bounding boxes.
    internal bool SameBox(TESSLINE other)
    {
        return topleft == other.topleft && botright == other.botright;
    }

    // blobs.h: TESSLINE::SameOutlineCycle. Returns true if *this and other walk the same cycle of
    // edge points, i.e. other.loop is one of the points of *this's loop. Note that two outlines
    // with the same bounding box do not necessarily share their edge points
    // (after splitting thin outlines into many small pieces, different cycles
    // can end up with identical bounding boxes), and only outlines of the same
    // cycle are safe to treat as duplicates of each other.
    internal bool SameOutlineCycle(TESSLINE other)
    {
        if (loop == null || other.loop == null)
        {
            return false;
        }
        EDGEPT pt = loop;
        do
        {
            if (pt == other.loop)
            {
                return true;
            }
            pt = pt.next!;
        }
        while (pt != loop);
        return false;
    }

    // blobs.h: TESSLINE::SegmentCrosses. Returns true if the given line segment crosses any outline
    // of this blob.
    internal bool SegmentCrosses(TPOINT pt1, TPOINT pt2)
    {
        if (Contains(pt1) && Contains(pt2))
        {
            EDGEPT pt = loop!;
            do
            {
                if (TPOINT.IsCrossed(pt1, pt2, pt.pos, pt.next!.pos))
                {
                    return true;
                }
                pt = pt.next!;
            }
            while (pt != loop);
        }
        return false;
    }

    // blobs.h: TESSLINE::Contains. Returns true if the point is contained within the outline box.
    internal bool Contains(TPOINT pt)
    {
        return topleft.x <= pt.x && pt.x <= botright.x && botright.y <= pt.y && pt.y <= topleft.y;
    }

    // blobs.cpp: TESSLINE::FindBestStartPt. Returns the first non-hidden EDGEPT that has a different
    // src_outline to its predecessor, or, if all the same, the lowest indexed point.
    internal EDGEPT FindBestStartPt()
    {
        EDGEPT best_start = loop!;
        int best_step = loop!.start_step;
        // Iterate the polygon.
        EDGEPT pt = loop;
        do
        {
            if (pt.IsHidden())
            {
                // C++ continue in a do-while: the condition below still runs.
                pt = pt.next!;
                continue;
            }
            if (pt.prev!.IsHidden() || pt.prev.src_outline != pt.src_outline)
            {
                return pt; // Qualifies as the best.
            }
            if (pt.start_step < best_step)
            {
                best_step = pt.start_step;
                best_start = pt;
            }
            pt = pt.next!;
        }
        while (pt != loop);
        return best_start;
    }

    // blobs.h: TESSLINE::BBArea.
    internal int BBArea()
    {
        return (botright.x - topleft.x) * (topleft.y - botright.y);
    }
}

/// <summary>A blob: a list of outlines and the DENORM of its normalization (blobs.h: TBLOB).</summary>
internal sealed class TBLOB
{
    internal TESSLINE? outlines; // List of outlines in blob.

    // DENORM indicating the transformations that this blob has undergone so far.
    private readonly DENORM denorm_ = new DENORM();

    // blobs.h: TBLOB::TBLOB().
    internal TBLOB()
    {
        outlines = null;
    }

    // blobs.h: TBLOB::TBLOB(const TBLOB &src).
    internal TBLOB(TBLOB src)
    {
        outlines = null;
        CopyFrom(src);
    }

    // blobs.h: TBLOB::operator=.
    internal TBLOB operator_assign(TBLOB src)
    {
        CopyFrom(src);
        return this;
    }

    // blobs.cpp: TBLOB::PolygonalCopy. Factory to build a TBLOB from a C_BLOB with polygonal
    // approximation along the way. If allow_detailed_fx is true, the EDGEPTs in the returned TBLOB
    // contain pointers to the input C_OUTLINEs that enable higher-resolution
    // feature extraction that does not use the polygonal approximation.
    internal static TBLOB PolygonalCopy(bool allow_detailed_fx, C_BLOB src, EdgeptScratch? scratch = null)
    {
        TBLOB tblob = new TBLOB();
        List<TESSLINE> lines = new List<TESSLINE>();
        PolyAprx.ApproximateOutlineList(allow_detailed_fx, src.out_list(), false, lines, scratch);
        // The tail pointer of upstream links the outlines in the order they were made.
        for (int i = 0; i < lines.Count; ++i)
        {
            if (i == 0)
            {
                tblob.outlines = lines[i];
            }
            else
            {
                lines[i - 1].next = lines[i];
            }
        }
        return tblob;
    }

    // blobs.cpp: TBLOB::ShallowCopy. Factory builds a blob with no outlines, but copies the other
    // member data.
    internal static TBLOB ShallowCopy(TBLOB src)
    {
        TBLOB blob = new TBLOB();
        blob.denorm_.operator_assign(src.denorm_);
        return blob;
    }

    // blobs.cpp: TBLOB::ClassifyNormalizeIfNeeded. Normalizes the blob for classification only if
    // needed. (Normally this means a non-zero classify rotation.)
    // If no Normalization is needed, then null is returned, and the input blob
    // can be used directly. Otherwise a new TBLOB is returned.
    internal TBLOB? ClassifyNormalizeIfNeeded()
    {
        TBLOB? rotated_blob = null;
        // If necessary, copy the blob and rotate it. The rotation is always
        // +/- 90 degrees, as 180 was already taken care of.
        if (denorm_.block() != null && denorm_.block()!.classify_rotation().y() != 0.0)
        {
            TBOX box = bounding_box();
            int x_middle = (box.left() + box.right()) / 2;
            int y_middle = (box.top() + box.bottom()) / 2;
            rotated_blob = new TBLOB(this);
            FCOORD rotation = denorm_.block()!.classify_rotation();
            // Move the rotated blob back to the same y-position so that we
            // can still distinguish similar glyphs with different y-position.
            float target_y =
                DENORM.kBlnBaselineOffset + (rotation.y() > 0 ? x_middle - box.left() : box.right() - x_middle);
            rotated_blob.Normalize(null, rotation, denorm_, x_middle, y_middle, 1.0f, 1.0f, 0.0f,
                                   target_y, denorm_.inverse(), denorm_.pix());
        }
        return rotated_blob;
    }

    // blobs.cpp: TBLOB::CopyFrom. Copies the data and the outlines, but leaves next untouched.
    internal void CopyFrom(TBLOB src)
    {
        Clear();
        TESSLINE? prev_outline = null;
        for (TESSLINE? srcline = src.outlines; srcline != null; srcline = srcline.next)
        {
            TESSLINE new_outline = new TESSLINE(srcline);
            if (outlines == null)
            {
                outlines = new_outline;
            }
            else
            {
                prev_outline!.next = new_outline;
            }
            prev_outline = new_outline;
        }
        denorm_.operator_assign(src.denorm_);
    }

    // blobs.cpp: TBLOB::Clear. Deletes owned data (here: drops the outlines).
    internal void Clear()
    {
        outlines = null;
    }

    // blobs.cpp: TBLOB::Normalize. Sets up the built-in DENORM and normalizes the blob in-place.
    // For parameters see DENORM::SetupNormalization, plus the inverse flag for
    // this blob and the Pix for the full image.
    internal void Normalize(BLOCK? block, FCOORD? rotation, DENORM? predecessor,
                            float x_origin, float y_origin, float x_scale, float y_scale,
                            float final_xshift, float final_yshift, bool inverse, Image? pix)
    {
        denorm_.SetupNormalization(block, rotation, predecessor, x_origin, y_origin, x_scale, y_scale,
                                   final_xshift, final_yshift);
        denorm_.set_inverse(inverse);
        denorm_.set_pix(pix);
        // Upstream has an alternative (#if 0): outline->Normalize for every outline. It is not
        // compiled in, only LocalNormBlob is.
        denorm_.LocalNormBlob(this);
    }

    // blobs.cpp: TBLOB::Rotate. Rotates by the given rotation in place.
    internal void Rotate(FCOORD rotation)
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            outline.Rotate(rotation);
        }
    }

    // blobs.cpp: TBLOB::Move. Moves by the given vec in place.
    internal void Move(ICOORD vec)
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            outline.Move(vec);
        }
    }

    // blobs.cpp: TBLOB::Scale. Scales by the given factor in place.
    internal void Scale(float factor)
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            outline.Scale(factor);
        }
    }

    // blobs.cpp: TBLOB::ComputeBoundingBoxes. Recomputes the bounding boxes of the outlines.
    internal void ComputeBoundingBoxes()
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            outline.ComputeBoundingBox();
        }
    }

    // blobs.cpp: TBLOB::NumOutlines. Returns the number of outlines.
    internal int NumOutlines()
    {
        int result = 0;
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            ++result;
        }
        return result;
    }

    // blobs.cpp: TBLOB::bounding_box. Compute the bounding_box of a compound blob, defined to be the
    // bounding box of the union of all top-level outlines in the blob.
    internal TBOX bounding_box()
    {
        if (outlines == null)
        {
            return new TBOX(0, 0, 0, 0);
        }
        TESSLINE outline = outlines;
        TBOX box = outline.bounding_box();
        for (TESSLINE? o = outline.next; o != null; o = o.next)
        {
            box += o.bounding_box();
        }
        return box;
    }

    // blobs.h: TBLOB::SegmentCrossesOutline. Returns true if the given line segment crosses any
    // outline of this blob.
    internal bool SegmentCrossesOutline(TPOINT pt1, TPOINT pt2)
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            if (outline.SegmentCrosses(pt1, pt2))
            {
                return true;
            }
        }
        return false;
    }

    // blobs.h: TBLOB::Contains. Returns true if the point is contained within any of the outline
    // boxes.
    internal bool Contains(TPOINT pt)
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            if (outline.Contains(pt))
            {
                return true;
            }
        }
        return false;
    }

    // blobs.cpp: TBLOB::EliminateDuplicateOutlines. Finds and deletes any duplicate outlines in this
    // blob, without deleting their EDGEPTs.
    internal void EliminateDuplicateOutlines()
    {
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            TESSLINE last_outline = outline;
            for (TESSLINE? other_outline = outline.next; other_outline != null;
                 last_outline = other_outline!, other_outline = other_outline.next)
            {
                // Note: The same bounding box is not sufficient to detect duplicate
                // outlines: different outline cycles can have identical bounding boxes (this happens
                // when thin outlines are split into small pieces), and the EDGEPTs of different
                // cycles must not be confused. Only outlines walking the same cycle share their
                // EDGEPTs and may be eliminated.
                if (outline.SameBox(other_outline) && outline.SameOutlineCycle(other_outline))
                {
                    last_outline.next = other_outline.next;
                    // This doesn't leak - the outlines share the EDGEPTs.
                    other_outline.loop = null;
                    other_outline = last_outline;
                    // If it is part of a cut, then it can't be a hole any more.
                    outline.is_hole = false;
                }
            }
        }
    }

    // blobs.cpp: TBLOB::CorrectBlobOrder. Swaps the outlines of *this and next if needed to keep
    // the centers in increasing x.
    internal void CorrectBlobOrder(TBLOB next)
    {
        TBOX box = bounding_box();
        TBOX next_box = next.bounding_box();
        if (box.x_middle() > next_box.x_middle())
        {
            (outlines, next.outlines) = (next.outlines, outlines);
        }
    }

    // blobs.h: TBLOB::denorm.
    internal DENORM denorm()
    {
        return denorm_;
    }

    // blobs.h: TBLOB::BBArea.
    internal int BBArea()
    {
        int total_area = 0;
        for (TESSLINE? outline = outlines; outline != null; outline = outline.next)
        {
            total_area += outline.BBArea();
        }
        return total_area;
    }

    // blobs.cpp: TBLOB::ComputeMoments. Computes the center of mass and second moments for the old
    // baseline and 2nd moment normalizations. Returns the outline length.
    // The input denorm should be the normalizations that have been applied from
    // the image to the current state of this TBLOB.
    internal int ComputeMoments(out FCOORD center, out FCOORD second_moments)
    {
        // Compute 1st and 2nd moments of the original outline.
        LLSQ accumulator = new LLSQ();
        TBOX box = bounding_box();
        // Iterate the outlines, accumulating edges relative the box.botleft().
        CollectEdges(box, null, accumulator, null, null);
        center = accumulator.mean_point() + new FCOORD(box.botleft());
        // The 2nd moments are just the standard deviation of the point positions.
        double x2nd = Math.Sqrt(accumulator.x_variance());
        double y2nd = Math.Sqrt(accumulator.y_variance());
        if (x2nd < 1.0)
        {
            x2nd = 1.0;
        }
        if (y2nd < 1.0)
        {
            y2nd = 1.0;
        }
        second_moments = default;
        second_moments.set_x((float)x2nd);
        second_moments.set_y((float)y2nd);
        return accumulator.count();
    }

    // blobs.cpp: TBLOB::GetPreciseBoundingBox. Computes the precise bounding box of the coords that
    // are generated by GetEdgeCoords. This may be different from the bounding box of the polygon.
    internal void GetPreciseBoundingBox(out TBOX precise_box)
    {
        TBOX box = bounding_box();
        StrongBox<TBOX> precise = new StrongBox<TBOX>(new TBOX());
        CollectEdges(box, precise, null, null, null);
        precise_box = precise.Value;
        precise_box.move(box.botleft());
    }

    // blobs.cpp: TBLOB::GetEdgeCoords. Adds edges to the given vectors.
    // For all the edge steps in all the outlines, or polygonal approximation
    // where there are no edge steps, collects the steps into x_coords/y_coords.
    // x_coords is a collection of the x-coords of vertical edges for each
    // y-coord starting at box.bottom().
    // y_coords is a collection of the y-coords of horizontal edges for each
    // x-coord starting at box.left().
    // Eg x_coords[0] is a collection of the x-coords of edges at y=bottom.
    // Eg x_coords[1] is a collection of the x-coords of edges at y=bottom + 1.
    internal void GetEdgeCoords(TBOX box, List<List<int>> x_coords, List<List<int>> y_coords)
    {
        x_coords.Clear();
        for (int i = 0; i < box.height(); ++i)
        {
            x_coords.Add(new List<int>());
        }
        y_coords.Clear();
        for (int i = 0; i < box.width(); ++i)
        {
            y_coords.Add(new List<int>());
        }
        CollectEdges(box, null, null, x_coords, y_coords);
        // Sort the output vectors.
        foreach (List<int> coord in x_coords)
        {
            StdAlgorithms.Sort(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(coord));
        }
        foreach (List<int> coord in y_coords)
        {
            StdAlgorithms.Sort(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(coord));
        }
    }

    // blobs.cpp: SegmentLLSQ. Accumulates the segment between pt1 and pt2 in the LLSQ, quantizing
    // over the integer coordinate grid to properly weight long vectors.
    private static void SegmentLLSQ(FCOORD pt1, FCOORD pt2, LLSQ accumulator)
    {
        FCOORD step = pt2;
        step -= pt1;
        int xstart = Helpers.IntCastRounded(Math.Min(pt1.x(), pt2.x()));
        int xend = Helpers.IntCastRounded(Math.Max(pt1.x(), pt2.x()));
        int ystart = Helpers.IntCastRounded(Math.Min(pt1.y(), pt2.y()));
        int yend = Helpers.IntCastRounded(Math.Max(pt1.y(), pt2.y()));
        if (xstart == xend && ystart == yend)
        {
            return; // Nothing to do.
        }
        double weight = step.length() / (xend - xstart + yend - ystart);
        // Compute and save the y-position at the middle of each x-step.
        for (int x = xstart; x < xend; ++x)
        {
            double y = pt1.y() + step.y() * (x + 0.5 - pt1.x()) / step.x();
            accumulator.add(x + 0.5, y, weight);
        }
        // Compute and save the x-position at the middle of each y-step.
        for (int y = ystart; y < yend; ++y)
        {
            double x = pt1.x() + step.x() * (y + 0.5 - pt1.y()) / step.y();
            accumulator.add(x, y + 0.5, weight);
        }
    }

    // blobs.cpp: SegmentCoords. Adds any edges from a single segment of outline between pt1 and pt2
    // to the x_coords, y_coords vectors. pt1 and pt2 should be relative to the
    // bottom-left of the bounding box, hence indices to x_coords, y_coords
    // are clipped to ([0,x_limit], [0,y_limit]).
    // See GetEdgeCoords above for a description of x_coords, y_coords.
    private static void SegmentCoords(FCOORD pt1, FCOORD pt2, int x_limit, int y_limit,
                                      List<List<int>> x_coords, List<List<int>> y_coords)
    {
        FCOORD step = pt2;
        step -= pt1;
        int start = Helpers.ClipToRange(Helpers.IntCastRounded(Math.Min(pt1.x(), pt2.x())), 0, x_limit);
        int end = Helpers.ClipToRange(Helpers.IntCastRounded(Math.Max(pt1.x(), pt2.x())), 0, x_limit);
        for (int x = start; x < end; ++x)
        {
            int y = Helpers.IntCastRounded(pt1.y() + step.y() * (x + 0.5 - pt1.x()) / step.x());
            y_coords[x].Add(y);
        }
        start = Helpers.ClipToRange(Helpers.IntCastRounded(Math.Min(pt1.y(), pt2.y())), 0, y_limit);
        end = Helpers.ClipToRange(Helpers.IntCastRounded(Math.Max(pt1.y(), pt2.y())), 0, y_limit);
        for (int y = start; y < end; ++y)
        {
            int x = Helpers.IntCastRounded(pt1.x() + step.x() * (y + 0.5 - pt1.y()) / step.y());
            x_coords[y].Add(x);
        }
    }

    // blobs.cpp: SegmentBBox. Adds any edges from a single segment of outline between pt1 and pt2 to
    // the bbox such that it guarantees to contain anything produced by SegmentCoords.
    private static void SegmentBBox(FCOORD pt1, FCOORD pt2, StrongBox<TBOX> bbox)
    {
        FCOORD step = pt2;
        step -= pt1;
        int x1 = Helpers.IntCastRounded(Math.Min(pt1.x(), pt2.x()));
        int x2 = Helpers.IntCastRounded(Math.Max(pt1.x(), pt2.x()));
        if (x2 > x1)
        {
            int y1 = Helpers.IntCastRounded(pt1.y() + step.y() * (x1 + 0.5 - pt1.x()) / step.x());
            int y2 = Helpers.IntCastRounded(pt1.y() + step.y() * (x2 - 0.5 - pt1.x()) / step.x());
            TBOX point = new TBOX(unchecked((short)x1), unchecked((short)Math.Min(y1, y2)),
                                  unchecked((short)x2), unchecked((short)Math.Max(y1, y2)));
            bbox.Value += point;
        }
        int ya = Helpers.IntCastRounded(Math.Min(pt1.y(), pt2.y()));
        int yb = Helpers.IntCastRounded(Math.Max(pt1.y(), pt2.y()));
        if (yb > ya)
        {
            int xa = Helpers.IntCastRounded(pt1.x() + step.x() * (ya + 0.5 - pt1.y()) / step.y());
            int xb = Helpers.IntCastRounded(pt1.x() + step.x() * (yb - 0.5 - pt1.y()) / step.y());
            TBOX point = new TBOX(unchecked((short)Math.Min(xa, xb)), unchecked((short)ya),
                                  unchecked((short)Math.Max(xa, xb)), unchecked((short)yb));
            bbox.Value += point;
        }
    }

    // blobs.cpp: CollectEdgesOfRun. Collects edges into the given bounding box, LLSQ accumulator
    // and/or x_coords, y_coords vectors.
    // For a description of x_coords/y_coords, see GetEdgeCoords above.
    // Startpt to lastpt, inclusive, MUST have the same src_outline member,
    // which may be null. The vector from lastpt to its next is included in
    // the accumulation. Hidden edges should be excluded by the caller.
    // The input denorm should be the normalizations that have been applied from
    // the image to the current state of the TBLOB from which startpt, lastpt come.
    // box is the bounding box of the blob from which the EDGEPTs are taken and
    // indices into x_coords, y_coords are offset by box.botleft().
    private static void CollectEdgesOfRun(EDGEPT startpt, EDGEPT lastpt, DENORM denorm,
                                          TBOX box, StrongBox<TBOX>? bounding_box, LLSQ? accumulator,
                                          List<List<int>>? x_coords, List<List<int>>? y_coords)
    {
        C_OUTLINE? outline = startpt.src_outline;
        int x_limit = box.width() - 1;
        int y_limit = box.height() - 1;
        if (outline != null)
        {
            // Use higher-resolution edge points stored on the outline.
            // The outline coordinates may not match the binary image because of the
            // rotation for vertical text lines, but the root_denorm IS the matching
            // start of the DENORM chain.
            DENORM root_denorm = denorm.RootDenorm();
            int step_length = outline.pathlength();
            int start_index = startpt.start_step;
            // Note that if this run straddles the wrap-around point of the outline,
            // that lastpt->start_step may have a lower index than startpt->start_step,
            // and we want to use an end_index that allows us to use a positive
            // increment, so we add step_length if necessary, but that may be beyond the
            // bounds of the outline steps/ due to wrap-around, so we use % step_length
            // everywhere, except for start_index.
            int end_index = lastpt.start_step + lastpt.step_count;
            if (end_index <= start_index)
            {
                end_index += step_length;
            }
            // pos is the integer coordinates of the binary image steps.
            ICOORD pos = outline.position_at_index(start_index);
            FCOORD origin = new FCOORD(box.left(), box.bottom());
            // f_pos is a floating-point version of pos that offers improved edge
            // positioning using greyscale information or smoothing of edge steps.
            FCOORD f_pos = outline.sub_pixel_pos_at_index(pos, start_index);
            // pos_normed is f_pos after the appropriate normalization, and relative
            // to origin.
            // prev_normed is the previous value of pos_normed.
            FCOORD prev_normed;
            denorm.NormTransform(root_denorm, f_pos, out prev_normed);
            prev_normed -= origin;
            for (int index = start_index; index < end_index; ++index)
            {
                ICOORD step = outline.step(index % step_length);
                // Only use the point if its edge strength is positive. This excludes
                // points that don't provide useful information, eg
                // ___________
                //            |___________
                // The vertical step provides only noisy, damaging information, as even
                // with a greyscale image, the positioning of the edge there may be a
                // fictitious extrapolation, so previous processing has eliminated it.
                if (outline.edge_strength_at_index(index % step_length) > 0)
                {
                    FCOORD f_pos_i = outline.sub_pixel_pos_at_index(pos, index % step_length);
                    FCOORD pos_normed;
                    denorm.NormTransform(root_denorm, f_pos_i, out pos_normed);
                    pos_normed -= origin;
                    // Accumulate the information that is selected by the caller.
                    if (bounding_box != null)
                    {
                        SegmentBBox(pos_normed, prev_normed, bounding_box);
                    }
                    if (accumulator != null)
                    {
                        SegmentLLSQ(pos_normed, prev_normed, accumulator);
                    }
                    if (x_coords != null && y_coords != null)
                    {
                        SegmentCoords(pos_normed, prev_normed, x_limit, y_limit, x_coords, y_coords);
                    }
                    prev_normed = pos_normed;
                }
                pos += step;
            }
        }
        else
        {
            // There is no outline, so we are forced to use the polygonal approximation.
            EDGEPT endpt = lastpt.next!;
            EDGEPT pt = startpt;
            do
            {
                FCOORD next_pos = new FCOORD(pt.next!.pos.x - box.left(), pt.next.pos.y - box.bottom());
                FCOORD pos = new FCOORD(pt.pos.x - box.left(), pt.pos.y - box.bottom());
                if (bounding_box != null)
                {
                    SegmentBBox(next_pos, pos, bounding_box);
                }
                if (accumulator != null)
                {
                    SegmentLLSQ(next_pos, pos, accumulator);
                }
                if (x_coords != null && y_coords != null)
                {
                    SegmentCoords(next_pos, pos, x_limit, y_limit, x_coords, y_coords);
                }
                pt = pt.next!;
            }
            while (pt != endpt);
        }
    }

    // blobs.cpp: TBLOB::CollectEdges. For all the edge steps in all the outlines, or polygonal
    // approximation where there are no edge steps, collects the steps into the bounding_box,
    // llsq and/or the x_coords/y_coords. Both are used in different kinds of
    // normalization.
    // For a description of x_coords, y_coords, see GetEdgeCoords above.
    private void CollectEdges(TBOX box, StrongBox<TBOX>? bounding_box, LLSQ? llsq,
                              List<List<int>>? x_coords, List<List<int>>? y_coords)
    {
        // Iterate the outlines.
        for (TESSLINE? ol = outlines; ol != null; ol = ol.next)
        {
            // Iterate the polygon.
            EDGEPT loop_pt = ol.FindBestStartPt();
            EDGEPT pt = loop_pt;
            do
            {
                if (pt.IsHidden())
                {
                    // C++ continue in a do-while: the condition below still runs.
                    pt = pt.next!;
                    continue;
                }
                // Find a run of equal src_outline.
                EDGEPT last_pt = pt;
                do
                {
                    last_pt = last_pt.next!;
                }
                while (last_pt != loop_pt && !last_pt.IsHidden() && last_pt.src_outline == pt.src_outline);
                last_pt = last_pt.prev!;
                CollectEdgesOfRun(pt, last_pt, denorm_, box, bounding_box, llsq, x_coords, y_coords);
                pt = last_pt;
                pt = pt.next!;
            }
            while (pt != loop_pt);
        }
    }
}

/// <summary>A word as a list of blobs (blobs.h: TWERD).</summary>
internal sealed class TWERD
{
    internal List<TBLOB?> blobs = new List<TBLOB?>(); // Blobs in word.
    internal bool latin_script;                        // This word is in a latin-based script.

    // blobs.h: TWERD::TWERD().
    internal TWERD()
    {
        latin_script = false;
    }

    // blobs.h: TWERD::TWERD(const TWERD &src).
    internal TWERD(TWERD src)
    {
        CopyFrom(src);
    }

    // blobs.h: TWERD::operator=.
    internal TWERD operator_assign(TWERD src)
    {
        CopyFrom(src);
        return this;
    }

    // blobs.cpp: TWERD::PolygonalCopy. Factory to build a TWERD from a (C_BLOB) WERD, with
    // polygonal approximation along the way.
    internal static TWERD PolygonalCopy(bool allow_detailed_fx, WERD src)
    {
        TWERD tessword = new TWERD();
        tessword.latin_script = src.flag(WERD_FLAGS.W_SCRIPT_IS_LATIN);
        EdgeptScratch scratch = new EdgeptScratch();
        C_BLOB_IT b_it = new C_BLOB_IT(src.cblob_list());
        for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
        {
            C_BLOB blob = b_it.Data();
            TBLOB tblob = TBLOB.PolygonalCopy(allow_detailed_fx, blob, scratch);
            tessword.blobs.Add(tblob);
        }
        return tessword;
    }

    // blobs.cpp: TWERD::BLNormalize. Baseline normalizes the blobs in-place, recording the
    // normalization in the DENORMs in the blobs.
    internal void BLNormalize(BLOCK? block, ROW? row, Image? pix, bool inverse, float x_height,
                              float baseline_shift, bool numeric_mode,
                              TBOX? norm_box, DENORM? word_denorm)
    {
        TBOX word_box = bounding_box();
        if (norm_box != null)
        {
            word_box = norm_box.Value;
        }
        float word_middle = (word_box.left() + word_box.right()) / 2.0f;
        float input_y_offset = 0.0f;
        float final_y_offset = (float)DENORM.kBlnBaselineOffset;
        float scale = DENORM.kBlnXHeight / x_height;
        if (row == null)
        {
            word_middle = word_box.left();
            input_y_offset = word_box.bottom();
            final_y_offset = 0.0f;
        }
        else
        {
            input_y_offset = row.base_line(word_middle) + baseline_shift;
        }
        foreach (TBLOB? blob in blobs)
        {
            TBOX blob_box = blob!.bounding_box();
            float mid_x = (blob_box.left() + blob_box.right()) / 2.0f;
            float baseline = input_y_offset;
            float blob_scale = scale;
            if (numeric_mode)
            {
                baseline = blob_box.bottom();
                blob_scale = Helpers.ClipToRange(DENORM.kBlnXHeight * 4.0f / (3 * blob_box.height()), scale, scale * 1.5f);
            }
            else if (row != null)
            {
                baseline = row.base_line(mid_x) + baseline_shift;
            }
            // The image will be 8-bit grey if the input was grey or color. Note that in
            // a grey image 0 is black and 255 is white. If the input was binary, then
            // the pix will be binary and 0 is white, with 1 being black.
            // To tell the difference pixGetDepth() will return 8 or 1.
            // The inverse flag will be true iff the word has been determined to be
            // white on black, and is independent of whether the pix is 8 bit or 1 bit.
            blob.Normalize(block, null, null, word_middle, baseline, blob_scale, blob_scale, 0.0f,
                           final_y_offset, inverse, pix);
        }
        if (word_denorm != null)
        {
            word_denorm.SetupNormalization(block, null, null, word_middle, input_y_offset, scale,
                                           scale, 0.0f, final_y_offset);
            word_denorm.set_inverse(inverse);
            word_denorm.set_pix(pix);
        }
    }

    // blobs.cpp: TWERD::CopyFrom. Copies the data and the blobs, but leaves next untouched.
    internal void CopyFrom(TWERD src)
    {
        Clear();
        latin_script = src.latin_script;
        foreach (TBLOB? blob in src.blobs)
        {
            TBLOB new_blob = new TBLOB(blob!);
            blobs.Add(new_blob);
        }
    }

    // blobs.cpp: TWERD::Clear. Deletes owned data.
    internal void Clear()
    {
        blobs.Clear();
    }

    // blobs.cpp: TWERD::ComputeBoundingBoxes. Recomputes the bounding boxes of the blobs.
    internal void ComputeBoundingBoxes()
    {
        foreach (TBLOB? blob in blobs)
        {
            blob!.ComputeBoundingBoxes();
        }
    }

    // blobs.h: TWERD::NumBlobs. Returns the number of blobs in the word.
    internal uint NumBlobs()
    {
        return (uint)blobs.Count;
    }

    // blobs.cpp: TWERD::bounding_box.
    internal TBOX bounding_box()
    {
        TBOX result = new TBOX();
        foreach (TBLOB? blob in blobs)
        {
            TBOX box = blob!.bounding_box();
            result += box;
        }
        return result;
    }

    // blobs.cpp: TWERD::MergeBlobs. Merges the blobs from start to end, not including end, and
    // deletes the blobs between start and end.
    internal void MergeBlobs(uint start, uint end)
    {
        if (end > blobs.Count)
        {
            end = (uint)blobs.Count;
        }
        if (start >= end)
        {
            return; // Nothing to do.
        }
        TESSLINE? outline = blobs[(int)start]!.outlines;
        for (uint i = start + 1; i < end; ++i)
        {
            TBLOB next_blob = blobs[(int)i]!;
            // Take the outlines from the next blob.
            if (outline == null)
            {
                blobs[(int)start]!.outlines = next_blob.outlines;
                outline = blobs[(int)start]!.outlines;
            }
            else
            {
                while (outline.next != null)
                {
                    outline = outline.next;
                }
                outline.next = next_blob.outlines;
                next_blob.outlines = null;
            }
            // Delete the next blob and move on.
            blobs[(int)i] = null;
        }
        // Remove dead blobs from the vector.
        // TODO: optimize.
        for (uint i = start + 1; i < end && start + 1 < blobs.Count; ++i)
        {
            blobs.RemoveAt((int)start + 1);
        }
    }
}

/// <summary>The free functions of blobs.cpp.</summary>
internal static class BlobsFunctions
{
    // blobs.cpp: kDivisibleVerticalUpright. A Vector representing the "vertical" direction when
    // measuring the divisiblity of blobs into multiple blobs just by separating outlines.
    // See divisible_blob below for the use.
    private static readonly TPOINT kDivisibleVerticalUpright = new TPOINT(0, 1);

    // blobs.cpp: kDivisibleVerticalItalic. A vector representing the "vertical" direction for italic
    // text for use when separating outlines. Using it actually deteriorates final accuracy,
    // so it is only used for ApplyBoxes chopping to get a better segmentation.
    private static readonly TPOINT kDivisibleVerticalItalic = new TPOINT(1, 5);

    // blobs.cpp: divisible_blob. Returns true if the blob contains multiple outlines than can be
    // separated using divide_blobs. Sets the location to be used in the
    // call to divide_blobs.
    internal static bool divisible_blob(TBLOB blob, bool italic_blob, ref TPOINT location)
    {
        if (blob.outlines == null || blob.outlines.next == null)
        {
            return false; // Need at least 2 outlines for it to be possible.
        }
        int max_gap = 0;
        TPOINT vertical = italic_blob ? kDivisibleVerticalItalic : kDivisibleVerticalUpright;
        for (TESSLINE? outline1 = blob.outlines; outline1 != null; outline1 = outline1.next)
        {
            if (outline1.is_hole)
            {
                continue; // Holes do not count as separable.
            }
            TPOINT mid_pt1 = new TPOINT(unchecked((short)((outline1.topleft.x + outline1.botright.x) / 2)),
                                        unchecked((short)((outline1.topleft.y + outline1.botright.y) / 2)));
            int mid_prod1 = mid_pt1.cross(vertical);
            outline1.MinMaxCrossProduct(vertical, out int min_prod1, out int max_prod1);
            for (TESSLINE? outline2 = outline1.next; outline2 != null; outline2 = outline2.next)
            {
                if (outline2.is_hole)
                {
                    continue; // Holes do not count as separable.
                }
                TPOINT mid_pt2 = new TPOINT(unchecked((short)((outline2.topleft.x + outline2.botright.x) / 2)),
                                            unchecked((short)((outline2.topleft.y + outline2.botright.y) / 2)));
                int mid_prod2 = mid_pt2.cross(vertical);
                outline2.MinMaxCrossProduct(vertical, out int min_prod2, out int max_prod2);
                int mid_gap = Math.Abs(mid_prod2 - mid_prod1);
                int overlap = Math.Min(max_prod1, max_prod2) - Math.Max(min_prod1, min_prod2);
                if (mid_gap - overlap / 4 > max_gap)
                {
                    max_gap = mid_gap - overlap / 4;
                    location = mid_pt1;
                    location.AddAssign(mid_pt2);
                    location.DivideAssign(2);
                }
            }
        }
        // Use the y component of the vertical vector as an approximation to its
        // length.
        return max_gap > vertical.y;
    }

    // blobs.cpp: divide_blobs. Create two blobs by grouping the outlines in the appropriate blob.
    // The outlines that are beyond the location point are moved to the
    // other blob.  The ones whose x location is less than that point are
    // retained in the original blob.
    internal static void divide_blobs(TBLOB blob, TBLOB other_blob, bool italic_blob, TPOINT location)
    {
        TPOINT vertical = italic_blob ? kDivisibleVerticalItalic : kDivisibleVerticalUpright;
        TESSLINE? outline1 = null;
        TESSLINE? outline2 = null;

        TESSLINE? outline = blob.outlines;
        blob.outlines = null;
        int location_prod = location.cross(vertical);

        while (outline != null)
        {
            TPOINT mid_pt = new TPOINT(unchecked((short)((outline.topleft.x + outline.botright.x) / 2)),
                                       unchecked((short)((outline.topleft.y + outline.botright.y) / 2)));
            int mid_prod = mid_pt.cross(vertical);
            if (mid_prod < location_prod)
            {
                // Outline is in left blob.
                if (outline1 != null)
                {
                    outline1.next = outline;
                }
                else
                {
                    blob.outlines = outline;
                }
                outline1 = outline;
            }
            else
            {
                // Outline is in right blob.
                if (outline2 != null)
                {
                    outline2.next = outline;
                }
                else
                {
                    other_blob.outlines = outline;
                }
                outline2 = outline;
            }
            outline = outline.next;
        }

        if (outline1 != null)
        {
            outline1.next = null;
        }
        if (outline2 != null)
        {
            outline2.next = null;
        }
    }
}
