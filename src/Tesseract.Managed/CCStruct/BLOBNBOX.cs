// Port of Tesseract 5.5.5 src/ccstruct/blobbox.h and blobbox.cpp, part 1: the enums and BLOBNBOX.
// TO_ROW is in TO_ROW.cs, TO_BLOCK in TO_BLOCK.cs and the free functions of blobbox.cpp
// (find_cblob_limits and the others) in BlobBoxFunctions.cs.
//
// Not ported:
// - BLOBNBOX::PlotBlobs, PlotNoiseBlobs, TextlineColor, BoxColor and plot: ScrollView drawing,
//   compiled out with GRAPHICS_DISABLED.
// - The destructor (~BLOBNBOX deletes the blob when owns_cblob_ is set): the managed objects are
//   collected. The flag itself is kept (set_owns_cblob, owns_cblob_) because remove_cblob resets it.
// - BLOBNBOX_CLIST and BLOBNBOX_C_IT: they are declared in textord/blobgrid.h (M4.2), not in
//   blobbox.h; ConsList<BLOBNBOX> is that type.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - BLOBNBOX_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here.
// - owner_ is a pointer to a textord/ColPartition. ColPartition is ported in M4.8; until then
//   Tesseract.Textord.ColPartition is an empty placeholder class (Textord/ColPartition.cs). The
//   blob only stores the reference and compares it with null.
// - BLOBNBOX() with no blob: box and red_box are default TBOX (empty box), cblob_ptr is null.
// - Members that C++ leaves uninitialized (spt_type_, the crossing rules) are set by ReInit, which
//   every constructor calls, so no value is ever read before it is written.
// - The int16_t members (left_rule_, base_char_top_, ...) are short here and narrow like the C++
//   assignments.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using Tesseract.CCUtil;
using Tesseract.Textord;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;

namespace Tesseract.CCStruct;

// blobbox.h: PITCH_TYPE.
internal enum PITCH_TYPE
{
    PITCH_DUNNO,       // insufficient data
    PITCH_DEF_FIXED,   // definitely fixed
    PITCH_MAYBE_FIXED, // could be
    PITCH_DEF_PROP,
    PITCH_MAYBE_PROP,
    PITCH_CORR_FIXED,
    PITCH_CORR_PROP,
}

// blobbox.h: TabType.
// The possible tab-stop types of each side of a BLOBNBOX.
// The ordering is important, as it is used for deleting dead-ends in the
// search. ALIGNED, CONFIRMED and VLINE should remain greater than the
// non-aligned, unset, or deleted members.
internal enum TabType
{
    TT_NONE,          // Not a tab.
    TT_DELETED,       // Not a tab after detailed analysis.
    TT_MAYBE_RAGGED,  // Initial designation of a tab-stop candidate.
    TT_MAYBE_ALIGNED, // Initial designation of a tab-stop candidate.
    TT_CONFIRMED,     // Aligned with neighbours.
    TT_VLINE,         // Detected as a vertical line.
}

// blobbox.h: BlobRegionType.
// The possible region types of a BLOBNBOX.
// Note: keep all the text types > BRT_UNKNOWN and all the image types less.
// Keep in sync with kBlobTypes in colpartition.cpp and BoxColor, and the
// *Type static functions below.
internal enum BlobRegionType
{
    BRT_NOISE,     // Neither text nor image.
    BRT_HLINE,     // Horizontal separator line.
    BRT_VLINE,     // Vertical separator line.
    BRT_RECTIMAGE, // Rectangular image.
    BRT_POLYIMAGE, // Non-rectangular image.
    BRT_UNKNOWN,   // Not determined yet.
    BRT_VERT_TEXT, // Vertical alignment, not necessarily vertically oriented.
    BRT_TEXT,      // Convincing text.

    BRT_COUNT,     // Number of possibilities.
}

// blobbox.h: BlobNeighbourDir.
// enum for elements of arrays that refer to neighbours.
// NOTE: keep in this order, so ^2 can be used to flip direction.
internal enum BlobNeighbourDir
{
    BND_LEFT,
    BND_BELOW,
    BND_RIGHT,
    BND_ABOVE,
    BND_COUNT,
}

// blobbox.h: BlobSpecialTextType.
// enum for special type of text characters, such as math symbol or italic.
internal enum BlobSpecialTextType
{
    BSTT_NONE,    // No special.
    BSTT_ITALIC,  // Italic style.
    BSTT_DIGIT,   // Digit symbols.
    BSTT_MATH,    // Mathematical symbols (not including digit).
    BSTT_UNCLEAR, // Characters with low recognition rate.
    BSTT_SKIP,    // Characters that we skip labeling (usually too small).
    BSTT_COUNT,
}

// blobbox.h: BlobTextFlowType.
// BlobTextFlowType indicates the quality of neighbouring information
// related to a chain of connected components, either horizontally or
// vertically. Also used by ColPartition for the collection of blobs
// within, which should all have the same value in most cases.
internal enum BlobTextFlowType
{
    BTFT_NONE,          // No text flow set yet.
    BTFT_NONTEXT,       // Flow too poor to be likely text.
    BTFT_NEIGHBOURS,    // Neighbours support flow in this direction.
    BTFT_CHAIN,         // There is a weak chain of text in this direction.
    BTFT_STRONG_CHAIN,  // There is a strong chain of text in this direction.
    BTFT_TEXT_ON_IMAGE, // There is a strong chain of text on an image.
    BTFT_LEADER,        // Leader dots/dashes etc.
    BTFT_COUNT,
}

/// <summary>A blob and its box, the unit of textord (blobbox.h: BLOBNBOX).</summary>
internal sealed class BLOBNBOX : IntrusiveForwardList<BLOBNBOX>.Link, IBBox
{
    // blobbox.cpp: kCosSmallAngle. Up to 30 degrees is allowed for rotations of diacritic blobs.
    private const double kCosSmallAngle = 0.866;
    // blobbox.cpp: kDefiniteAspectRatio. Min aspect ratio for a joined word to indicate an obvious
    // flow direction.
    private const double kDefiniteAspectRatio = 2.0;
    // blobbox.cpp: kComplexShapePerimeterRatio. Multiple of short length in perimeter to make a
    // joined word.
    private const double kComplexShapePerimeterRatio = 1.5;

    private C_BLOB? cblob_ptr;                    // edgestep blob
    private TBOX box = new TBOX();                // bounding box
    private TBOX red_box = new TBOX();            // bounding box
    private int area;                             // enclosed area
    private int repeated_set_;                    // id of the set of repeated blobs
    private TabType left_tab_type_;               // Indicates tab-stop assessment
    private TabType right_tab_type_;              // Indicates tab-stop assessment
    private BlobRegionType region_type_;          // Type of region this blob belongs to
    private BlobTextFlowType flow_;               // Quality of text flow.
    internal BlobSpecialTextType spt_type_;       // Special text type.
    internal bool joined;                         // joined to prev
    internal bool reduced;                        // reduced box set
    private short left_rule_;                     // x-coord of nearest but not crossing rule line
    private short right_rule_;                    // x-coord of nearest but not crossing rule line
    private short left_crossing_rule_;            // x-coord of nearest or crossing rule line
    private short right_crossing_rule_;           // x-coord of nearest or crossing rule line
    private short base_char_top_;                 // y-coord of top/bottom of diacritic base,
    private short base_char_bottom_;              // if it exists else top/bottom of this blob.
    internal short baseline_y_;                   // Estimate of baseline position.
    private int line_crossings_;                  // Number of line intersections touched.
    private BLOBNBOX? base_char_blob_;            // The blob that was the base char.
    private ColPartition? owner_;                 // Who will delete me when I am not needed
    private readonly BLOBNBOX?[] neighbours_ = new BLOBNBOX?[(int)BlobNeighbourDir.BND_COUNT];
    private float horz_stroke_width_;             // Median horizontal stroke width
    private float vert_stroke_width_;             // Median vertical stroke width
    private float area_stroke_width_;             // Stroke width from area/perimeter ratio.
    private readonly bool[] good_stroke_neighbours_ = new bool[(int)BlobNeighbourDir.BND_COUNT];
    private bool horz_possible_;                  // Could be part of horizontal flow.
    private bool vert_possible_;                  // Could be part of vertical flow.
    private bool leader_on_left_;                 // There is a leader to the left.
    private bool leader_on_right_;                // There is a leader to the right.
    // Iff true, then the destructor should delete the cblob_ptr.
    internal bool owns_cblob_;

    // blobbox.h: BLOBNBOX::BLOBNBOX().
    internal BLOBNBOX()
    {
        ReInit();
    }

    // blobbox.h: BLOBNBOX::BLOBNBOX(C_BLOB *srcblob).
    internal BLOBNBOX(C_BLOB srcblob)
    {
        box = srcblob.bounding_box();
        ReInit();
        cblob_ptr = srcblob;
        area = (int)srcblob.area();
    }

    // blobbox.h: BLOBNBOX::clear_blobnboxes.
    internal static void clear_blobnboxes(BLOBNBOX_LIST boxes)
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(boxes);
        // A BLOBNBOX generally doesn't own its blobs, so if they do, you
        // have to delete them explicitly.
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX box = it.Data();
            // TODO: remove next line, currently still needed for resultiterator_test.
            box.remove_cblob();
        }
    }

    // blobbox.h: BLOBNBOX::RealBlob.
    internal static BLOBNBOX RealBlob(C_OUTLINE outline)
    {
        C_BLOB blob = new C_BLOB(outline);
        return new BLOBNBOX(blob);
    }

    // blobbox.cpp: BLOBNBOX::rotate. Rotates the box and the underlying blob.
    internal void rotate(FCOORD rotation)
    {
        cblob_ptr!.rotate(rotation);
        rotate_box(rotation);
        compute_bounding_box();
    }

    // blobbox.cpp: BLOBNBOX::reflect_box_in_y_axis.
    // Reflect the box in the y-axis, leaving the underlying blob untouched.
    internal void reflect_box_in_y_axis()
    {
        int left = -box.right();
        box.set_right(-box.left());
        box.set_left(left);
    }

    // blobbox.cpp: BLOBNBOX::rotate_box.
    // Rotates the box by the angle given by rotation.
    // If the blob is a diacritic, then only small rotations for skew
    // correction can be applied.
    internal void rotate_box(FCOORD rotation)
    {
        if (IsDiacritic())
        {
            AssertHost(rotation.x() >= kCosSmallAngle, "rotation.x() >= kCosSmallAngle");
            ICOORD top_pt = new ICOORD((short)((box.left() + box.right()) / 2), base_char_top_);
            ICOORD bottom_pt = new ICOORD(top_pt.x(), base_char_bottom_);
            top_pt.rotate(rotation);
            base_char_top_ = top_pt.y();
            bottom_pt.rotate(rotation);
            base_char_bottom_ = bottom_pt.y();
            box.rotate(rotation);
        }
        else
        {
            box.rotate(rotation);
            set_diacritic_box(box);
        }
    }

    // blobbox.h: BLOBNBOX::translate_box. Moves just the box by the given vector.
    internal void translate_box(ICOORD v)
    {
        if (IsDiacritic())
        {
            box.move(v);
            base_char_top_ += v.y();
            base_char_bottom_ += v.y();
        }
        else
        {
            box.move(v);
            set_diacritic_box(box);
        }
    }

    // blobbox.cpp: BLOBNBOX::merge.
    // Merge this blob with the given blob, which should be after this.
    internal void merge(BLOBNBOX nextblob)
    {
        box += nextblob.box; // merge boxes
        set_diacritic_box(box);
        nextblob.joined = true;
    }

    // blobbox.cpp: BLOBNBOX::really_merge.
    // Merge this with other, taking the outlines from other.
    // Other is not deleted, but left for the caller to handle.
    internal void really_merge(BLOBNBOX other)
    {
        if (other.cblob_ptr != null)
        {
            C_OUTLINE_IT ol_it = new C_OUTLINE_IT(cblob_ptr!.out_list());
            ol_it.AddListAfter(other.cblob_ptr.out_list());
        }
        compute_bounding_box();
    }

    // blobbox.cpp: BLOBNBOX::chop.
    // Chop this blob into equal sized pieces using the x height as a guide.
    // The blob is not actually chopped. Instead, fake blobs are inserted
    // with the relevant bounding boxes.
    internal void chop(BLOBNBOX_IT start_it, // location of this
                       BLOBNBOX_IT end_it,   // iterator
                       float xheight)        // of line
    {
        short blobcount;            // no of blobs
        BLOBNBOX newblob;           // fake blob
        BLOBNBOX blob;              // current blob
        short blobindex;            // number of chop
        short leftx;                // left edge of blob
        float blobwidth;            // width of each
        float rightx;               // right edge to scan
        float ymin, ymax;           // limits of new blob
        float test_ymin, test_ymax; // limits of part blob
        ICOORD bl, tr;              // corners of box
        BLOBNBOX_IT blob_it;        // blob iterator

        // get no of chops
        blobcount = (short)MathF.Floor(box.width() / xheight);
        if (blobcount > 1 && cblob_ptr != null)
        {
            // width of each
            blobwidth = (float)(box.width() + 1) / blobcount;
            for (blobindex = (short)(blobcount - 1), rightx = box.right(); blobindex >= 0;
                 blobindex--, rightx -= blobwidth)
            {
                ymin = (float)int.MaxValue;
                ymax = (float)-int.MaxValue;
                blob_it = new BLOBNBOX_IT(start_it);
                do
                {
                    blob = blob_it.Data();
                    BlobBoxFunctions.find_cblob_vlimits(blob.cblob_ptr!, rightx - blobwidth, rightx,
                                                        /*rotation, */ out test_ymin, out test_ymax);
                    blob_it.Forward();
                    Helpers.UpdateRange(test_ymin, test_ymax, ref ymin, ref ymax);
                }
                while (blob != end_it.Data());
                if (ymin < ymax)
                {
                    leftx = (short)MathF.Floor(rightx - blobwidth);
                    if (leftx < box.left())
                    {
                        leftx = box.left(); // clip to real box
                    }
                    bl = new ICOORD(leftx, (short)MathF.Floor(ymin));
                    tr = new ICOORD((short)MathF.Ceiling(rightx), (short)MathF.Ceiling(ymax));
                    if (blobindex == 0)
                    {
                        box = new TBOX(bl, tr); // change box
                    }
                    else
                    {
                        newblob = new BLOBNBOX();
                        // box is all it has
                        newblob.box = new TBOX(bl, tr);
                        // stay on current
                        newblob.base_char_top_ = tr.y();
                        newblob.base_char_bottom_ = bl.y();
                        end_it.AddAfterStayPut(newblob);
                    }
                }
            }
        }
    }

    // blobbox.cpp: BLOBNBOX::NeighbourGaps.
    // Returns the box gaps between this and its neighbours_ in an array
    // indexed by BlobNeighbourDir.
    internal void NeighbourGaps(int[] gaps)
    {
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            gaps[dir] = short.MaxValue;
            BLOBNBOX? neighbour = neighbours_[dir];
            if (neighbour != null)
            {
                TBOX n_box = neighbour.bounding_box();
                if (dir == (int)BlobNeighbourDir.BND_LEFT || dir == (int)BlobNeighbourDir.BND_RIGHT)
                {
                    gaps[dir] = box.x_gap(n_box);
                }
                else
                {
                    gaps[dir] = box.y_gap(n_box);
                }
            }
        }
    }

    // blobbox.cpp: BLOBNBOX::MinMaxGapsClipped.
    // Returns the min and max horizontal and vertical gaps (from NeighbourGaps)
    // modified so that if the max exceeds the max dimension of the blob, and
    // the min is less, the max is replaced with the min.
    // The objective is to catch cases where there is only a single neighbour
    // and avoid reporting the other gap as a ridiculously large number
    internal void MinMaxGapsClipped(out int h_min, out int h_max, out int v_min, out int v_max)
    {
        int max_dimension = Math.Max(box.width(), box.height());
        int[] gaps = new int[(int)BlobNeighbourDir.BND_COUNT];
        NeighbourGaps(gaps);
        h_min = Math.Min(gaps[(int)BlobNeighbourDir.BND_LEFT], gaps[(int)BlobNeighbourDir.BND_RIGHT]);
        h_max = Math.Max(gaps[(int)BlobNeighbourDir.BND_LEFT], gaps[(int)BlobNeighbourDir.BND_RIGHT]);
        if (h_max > max_dimension && h_min < max_dimension)
        {
            h_max = h_min;
        }
        v_min = Math.Min(gaps[(int)BlobNeighbourDir.BND_ABOVE], gaps[(int)BlobNeighbourDir.BND_BELOW]);
        v_max = Math.Max(gaps[(int)BlobNeighbourDir.BND_ABOVE], gaps[(int)BlobNeighbourDir.BND_BELOW]);
        if (v_max > max_dimension && v_min < max_dimension)
        {
            v_max = v_min;
        }
    }

    // blobbox.cpp: BLOBNBOX::CleanNeighbours.
    // Nulls out any neighbours that are DeletableNoise to remove references.
    internal void CleanNeighbours()
    {
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BLOBNBOX? neighbour = neighbours_[dir];
            if (neighbour != null && neighbour.DeletableNoise())
            {
                neighbours_[dir] = null;
                good_stroke_neighbours_[dir] = false;
            }
        }
    }

    // blobbox.cpp: BLOBNBOX::GoodTextBlob.
    // Returns positive if there is at least one side neighbour that has a similar
    // stroke width and is not on the other side of a rule line.
    internal int GoodTextBlob()
    {
        int score = 0;
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            if (good_stroke_neighbour(bnd))
            {
                ++score;
            }
        }
        return score;
    }

    // blobbox.cpp: BLOBNBOX::NoisyNeighbours.
    // Returns the number of side neighbours that are of type BRT_NOISE.
    internal int NoisyNeighbours()
    {
        int count = 0;
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            BLOBNBOX? blob = neighbour(bnd);
            if (blob != null && blob.region_type() == BlobRegionType.BRT_NOISE)
            {
                ++count;
            }
        }
        return count;
    }

    // blobbox.h: BLOBNBOX::DeletableNoise.
    // Returns true if the blob is noise and has no owner.
    internal bool DeletableNoise()
    {
        return owner() == null && region_type() == BlobRegionType.BRT_NOISE;
    }

    // blobbox.cpp: BLOBNBOX::DefiniteIndividualFlow.
    // Returns true, and sets vert_possible/horz_possible if the blob has some
    // feature that makes it individually appear to flow one way.
    // eg if it has a high aspect ratio, yet has a complex shape, such as a
    // joined word in Latin, Arabic, or Hindi, rather than being a -, I, l, 1 etc.
    internal bool DefiniteIndividualFlow()
    {
        if (cblob() == null)
        {
            return false;
        }
        int box_perimeter = 2 * (box.height() + box.width());
        if (box.width() > box.height() * kDefiniteAspectRatio)
        {
            // Attempt to distinguish a wide joined word from a dash.
            // If it is a dash, then its perimeter is approximately
            // 2 * (box width + stroke width), but more if the outline is noisy,
            // so perimeter - 2*(box width + stroke width) should be close to zero.
            // A complex shape such as a joined word should have a much larger value.
            int perimeter = cblob()!.perimeter();
            if (vert_stroke_width() > 0 || perimeter <= 0)
            {
                perimeter = (int)(perimeter - 2 * vert_stroke_width());
            }
            else
            {
                perimeter -= 4 * cblob()!.area() / perimeter;
            }
            perimeter -= 2 * box.width();
            // Use a multiple of the box perimeter as a threshold.
            if (perimeter > kComplexShapePerimeterRatio * box_perimeter)
            {
                set_vert_possible(false);
                set_horz_possible(true);
                return true;
            }
        }
        if (box.height() > box.width() * kDefiniteAspectRatio)
        {
            // As above, but for a putative vertical word vs a I/1/l.
            int perimeter = cblob()!.perimeter();
            if (horz_stroke_width() > 0 || perimeter <= 0)
            {
                perimeter = (int)(perimeter - 2 * horz_stroke_width());
            }
            else
            {
                perimeter -= 4 * cblob()!.area() / perimeter;
            }
            perimeter -= 2 * box.height();
            if (perimeter > kComplexShapePerimeterRatio * box_perimeter)
            {
                set_vert_possible(true);
                set_horz_possible(false);
                return true;
            }
        }
        return false;
    }

    // blobbox.cpp: BLOBNBOX::ConfirmNoTabViolation.
    // Returns true if there is no tabstop violation in merging this and other.
    internal bool ConfirmNoTabViolation(BLOBNBOX other)
    {
        if (box.left() < other.box.left() && box.left() < other.left_rule_)
        {
            return false;
        }
        if (other.box.left() < box.left() && other.box.left() < left_rule_)
        {
            return false;
        }
        if (box.right() > other.box.right() && box.right() > other.right_rule_)
        {
            return false;
        }
        if (other.box.right() > box.right() && other.box.right() > right_rule_)
        {
            return false;
        }
        return true;
    }

    // blobbox.cpp: BLOBNBOX::MatchingStrokeWidth.
    // Returns true if other has a similar stroke width to this.
    internal bool MatchingStrokeWidth(BLOBNBOX other, double fractional_tolerance,
                                      double constant_tolerance)
    {
        // The perimeter-based width is used as a backup in case there is
        // no information in the blob.
        double p_width = area_stroke_width();
        double n_p_width = other.area_stroke_width();
        float h_tolerance = (float)(horz_stroke_width_ * fractional_tolerance + constant_tolerance);
        float v_tolerance = (float)(vert_stroke_width_ * fractional_tolerance + constant_tolerance);
        double p_tolerance = p_width * fractional_tolerance + constant_tolerance;
        bool h_zero = horz_stroke_width_ == 0.0f || other.horz_stroke_width_ == 0.0f;
        bool v_zero = vert_stroke_width_ == 0.0f || other.vert_stroke_width_ == 0.0f;
        bool h_ok = !h_zero && NearlyEqual(horz_stroke_width_, other.horz_stroke_width_, h_tolerance);
        bool v_ok = !v_zero && NearlyEqual(vert_stroke_width_, other.vert_stroke_width_, v_tolerance);
        bool p_ok = h_zero && v_zero && NearlyEqual(p_width, n_p_width, p_tolerance);
        // For a match, at least one of the horizontal and vertical widths
        // must match, and the other one must either match or be zero.
        // Only if both are zero will we look at the perimeter metric.
        return p_ok || ((v_ok || h_ok) && (h_ok || h_zero) && (v_ok || v_zero));
    }

    // host.h: NearlyEqual<float>.
    private static bool NearlyEqual(float x, float y, float tolerance)
    {
        float diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }

    // host.h: NearlyEqual<double>.
    private static bool NearlyEqual(double x, double y, double tolerance)
    {
        double diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }

    // blobbox.cpp: BLOBNBOX::BoundsWithinLimits.
    // Returns a bounding box of the outline contained within the
    // given horizontal range.
    internal TBOX BoundsWithinLimits(int left, int right)
    {
        FCOORD no_rotation = new FCOORD(1.0f, 0.0f);
        float top = box.top();
        float bottom = box.bottom();
        if (cblob_ptr != null)
        {
            BlobBoxFunctions.find_cblob_limits(cblob_ptr, (float)left, (float)right, no_rotation,
                                               out bottom, out top);
        }

        if (top < bottom)
        {
            top = box.top();
            bottom = box.bottom();
        }
        FCOORD bot_left = new FCOORD(left, bottom);
        FCOORD top_right = new FCOORD(right, top);
        TBOX shrunken_box = new TBOX(bot_left);
        TBOX shrunken_box2 = new TBOX(top_right);
        shrunken_box += shrunken_box2;
        return shrunken_box;
    }

    // blobbox.cpp: BLOBNBOX::EstimateBaselinePosition.
    // Estimates and stores the baseline position based on the shape of the
    // outline.
    internal void EstimateBaselinePosition()
    {
        baseline_y_ = box.bottom(); // The default.
        if (cblob_ptr == null)
        {
            return;
        }
        baseline_y_ = cblob_ptr.EstimateBaselinePosition();
    }

    // blobbox.h: BLOBNBOX::bounding_box. Simple accessors. Public for IBBox (BBGrid).
    public TBOX bounding_box()
    {
        return box;
    }

    // blobbox.h: BLOBNBOX::set_bounding_box.
    // Set the bounding box. Use with caution.
    // Normally use compute_bounding_box instead.
    internal void set_bounding_box(TBOX new_box)
    {
        box = new_box;
        base_char_top_ = box.top();
        base_char_bottom_ = box.bottom();
    }

    // blobbox.h: BLOBNBOX::compute_bounding_box.
    internal void compute_bounding_box()
    {
        box = cblob_ptr!.bounding_box();
        base_char_top_ = box.top();
        base_char_bottom_ = box.bottom();
        baseline_y_ = box.bottom();
    }

    // blobbox.h: BLOBNBOX::reduced_box.
    internal TBOX reduced_box()
    {
        return red_box;
    }

    // blobbox.h: BLOBNBOX::set_reduced_box.
    internal void set_reduced_box(TBOX new_box)
    {
        red_box = new_box;
        reduced = true;
    }

    // blobbox.h: BLOBNBOX::enclosed_area.
    internal int enclosed_area()
    {
        return area;
    }

    // blobbox.h: BLOBNBOX::joined_to_prev.
    internal bool joined_to_prev()
    {
        return joined;
    }

    // blobbox.h: BLOBNBOX::red_box_set.
    internal bool red_box_set()
    {
        return reduced;
    }

    // blobbox.h: BLOBNBOX::repeated_set.
    internal int repeated_set()
    {
        return repeated_set_;
    }

    // blobbox.h: BLOBNBOX::set_repeated_set.
    internal void set_repeated_set(int set_id)
    {
        repeated_set_ = set_id;
    }

    // blobbox.h: BLOBNBOX::cblob.
    internal C_BLOB? cblob()
    {
        return cblob_ptr;
    }

    // blobbox.h: BLOBNBOX::remove_cblob.
    internal C_BLOB? remove_cblob()
    {
        C_BLOB? blob = cblob_ptr;
        cblob_ptr = null;
        owns_cblob_ = false;
        return blob;
    }

    // blobbox.h: BLOBNBOX::left_tab_type.
    internal TabType left_tab_type()
    {
        return left_tab_type_;
    }

    // blobbox.h: BLOBNBOX::set_left_tab_type.
    internal void set_left_tab_type(TabType new_type)
    {
        left_tab_type_ = new_type;
    }

    // blobbox.h: BLOBNBOX::right_tab_type.
    internal TabType right_tab_type()
    {
        return right_tab_type_;
    }

    // blobbox.h: BLOBNBOX::set_right_tab_type.
    internal void set_right_tab_type(TabType new_type)
    {
        right_tab_type_ = new_type;
    }

    // blobbox.h: BLOBNBOX::region_type.
    internal BlobRegionType region_type()
    {
        return region_type_;
    }

    // blobbox.h: BLOBNBOX::set_region_type.
    internal void set_region_type(BlobRegionType new_type)
    {
        region_type_ = new_type;
    }

    // blobbox.h: BLOBNBOX::special_text_type.
    internal BlobSpecialTextType special_text_type()
    {
        return spt_type_;
    }

    // blobbox.h: BLOBNBOX::set_special_text_type.
    internal void set_special_text_type(BlobSpecialTextType new_type)
    {
        spt_type_ = new_type;
    }

    // blobbox.h: BLOBNBOX::flow.
    internal BlobTextFlowType flow()
    {
        return flow_;
    }

    // blobbox.h: BLOBNBOX::set_flow.
    internal void set_flow(BlobTextFlowType value)
    {
        flow_ = value;
    }

    // blobbox.h: BLOBNBOX::vert_possible.
    internal bool vert_possible()
    {
        return vert_possible_;
    }

    // blobbox.h: BLOBNBOX::set_vert_possible.
    internal void set_vert_possible(bool value)
    {
        vert_possible_ = value;
    }

    // blobbox.h: BLOBNBOX::horz_possible.
    internal bool horz_possible()
    {
        return horz_possible_;
    }

    // blobbox.h: BLOBNBOX::set_horz_possible.
    internal void set_horz_possible(bool value)
    {
        horz_possible_ = value;
    }

    // blobbox.h: BLOBNBOX::left_rule.
    internal int left_rule()
    {
        return left_rule_;
    }

    // blobbox.h: BLOBNBOX::set_left_rule.
    internal void set_left_rule(int new_left)
    {
        left_rule_ = (short)new_left;
    }

    // blobbox.h: BLOBNBOX::right_rule.
    internal int right_rule()
    {
        return right_rule_;
    }

    // blobbox.h: BLOBNBOX::set_right_rule.
    internal void set_right_rule(int new_right)
    {
        right_rule_ = (short)new_right;
    }

    // blobbox.h: BLOBNBOX::left_crossing_rule.
    internal int left_crossing_rule()
    {
        return left_crossing_rule_;
    }

    // blobbox.h: BLOBNBOX::set_left_crossing_rule.
    internal void set_left_crossing_rule(int new_left)
    {
        left_crossing_rule_ = (short)new_left;
    }

    // blobbox.h: BLOBNBOX::right_crossing_rule.
    internal int right_crossing_rule()
    {
        return right_crossing_rule_;
    }

    // blobbox.h: BLOBNBOX::set_right_crossing_rule.
    internal void set_right_crossing_rule(int new_right)
    {
        right_crossing_rule_ = (short)new_right;
    }

    // blobbox.h: BLOBNBOX::horz_stroke_width.
    internal float horz_stroke_width()
    {
        return horz_stroke_width_;
    }

    // blobbox.h: BLOBNBOX::set_horz_stroke_width.
    internal void set_horz_stroke_width(float width)
    {
        horz_stroke_width_ = width;
    }

    // blobbox.h: BLOBNBOX::vert_stroke_width.
    internal float vert_stroke_width()
    {
        return vert_stroke_width_;
    }

    // blobbox.h: BLOBNBOX::set_vert_stroke_width.
    internal void set_vert_stroke_width(float width)
    {
        vert_stroke_width_ = width;
    }

    // blobbox.h: BLOBNBOX::area_stroke_width.
    internal float area_stroke_width()
    {
        return area_stroke_width_;
    }

    // blobbox.h: BLOBNBOX::owner.
    internal ColPartition? owner()
    {
        return owner_;
    }

    // blobbox.h: BLOBNBOX::set_owner.
    internal void set_owner(ColPartition? new_owner)
    {
        owner_ = new_owner;
    }

    // blobbox.h: BLOBNBOX::leader_on_left.
    internal bool leader_on_left()
    {
        return leader_on_left_;
    }

    // blobbox.h: BLOBNBOX::set_leader_on_left.
    internal void set_leader_on_left(bool flag)
    {
        leader_on_left_ = flag;
    }

    // blobbox.h: BLOBNBOX::leader_on_right.
    internal bool leader_on_right()
    {
        return leader_on_right_;
    }

    // blobbox.h: BLOBNBOX::set_leader_on_right.
    internal void set_leader_on_right(bool flag)
    {
        leader_on_right_ = flag;
    }

    // blobbox.h: BLOBNBOX::neighbour.
    internal BLOBNBOX? neighbour(BlobNeighbourDir n)
    {
        return neighbours_[(int)n];
    }

    // blobbox.h: BLOBNBOX::good_stroke_neighbour.
    internal bool good_stroke_neighbour(BlobNeighbourDir n)
    {
        return good_stroke_neighbours_[(int)n];
    }

    // blobbox.h: BLOBNBOX::set_neighbour.
    internal void set_neighbour(BlobNeighbourDir n, BLOBNBOX? neighbour, bool good)
    {
        neighbours_[(int)n] = neighbour;
        good_stroke_neighbours_[(int)n] = good;
    }

    // blobbox.h: BLOBNBOX::IsDiacritic.
    internal bool IsDiacritic()
    {
        return base_char_top_ != box.top() || base_char_bottom_ != box.bottom();
    }

    // blobbox.h: BLOBNBOX::base_char_top.
    internal int base_char_top()
    {
        return base_char_top_;
    }

    // blobbox.h: BLOBNBOX::base_char_bottom.
    internal int base_char_bottom()
    {
        return base_char_bottom_;
    }

    // blobbox.h: BLOBNBOX::baseline_position.
    internal int baseline_position()
    {
        return baseline_y_;
    }

    // blobbox.h: BLOBNBOX::line_crossings.
    internal int line_crossings()
    {
        return line_crossings_;
    }

    // blobbox.h: BLOBNBOX::set_line_crossings.
    internal void set_line_crossings(int value)
    {
        line_crossings_ = value;
    }

    // blobbox.h: BLOBNBOX::set_diacritic_box.
    internal void set_diacritic_box(TBOX diacritic_box)
    {
        base_char_top_ = diacritic_box.top();
        base_char_bottom_ = diacritic_box.bottom();
    }

    // blobbox.h: BLOBNBOX::base_char_blob.
    internal BLOBNBOX? base_char_blob()
    {
        return base_char_blob_;
    }

    // blobbox.h: BLOBNBOX::set_base_char_blob.
    internal void set_base_char_blob(BLOBNBOX? blob)
    {
        base_char_blob_ = blob;
    }

    // blobbox.h: BLOBNBOX::set_owns_cblob.
    internal void set_owns_cblob(bool value)
    {
        owns_cblob_ = value;
    }

    // blobbox.h: BLOBNBOX::UniquelyVertical.
    internal bool UniquelyVertical()
    {
        return vert_possible_ && !horz_possible_;
    }

    // blobbox.h: BLOBNBOX::UniquelyHorizontal.
    internal bool UniquelyHorizontal()
    {
        return horz_possible_ && !vert_possible_;
    }

    // blobbox.h: BLOBNBOX::IsTextType. Returns true if the region type is text.
    internal static bool IsTextType(BlobRegionType type)
    {
        return type == BlobRegionType.BRT_TEXT || type == BlobRegionType.BRT_VERT_TEXT;
    }

    // blobbox.h: BLOBNBOX::IsImageType. Returns true if the region type is image.
    internal static bool IsImageType(BlobRegionType type)
    {
        return type == BlobRegionType.BRT_RECTIMAGE || type == BlobRegionType.BRT_POLYIMAGE;
    }

    // blobbox.h: BLOBNBOX::IsLineType. Returns true if the region type is line.
    internal static bool IsLineType(BlobRegionType type)
    {
        return type == BlobRegionType.BRT_HLINE || type == BlobRegionType.BRT_VLINE;
    }

    // blobbox.h: BLOBNBOX::UnMergeableType. Returns true if the region type cannot be merged.
    internal static bool UnMergeableType(BlobRegionType type)
    {
        return IsLineType(type) || IsImageType(type);
    }

    // blobbox.cpp: BLOBNBOX::CleanNeighbours(BLOBNBOX_LIST *).
    // Helper to call CleanNeighbours on all blobs on the list.
    internal static void CleanNeighbours(BLOBNBOX_LIST blobs)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob_it.Data().CleanNeighbours();
        }
    }

    // blobbox.cpp: BLOBNBOX::DeleteNoiseBlobs.
    // Helper to delete all the deletable blobs on the list.
    internal static void DeleteNoiseBlobs(BLOBNBOX_LIST blobs)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.DeletableNoise())
            {
                blob.remove_cblob();
                blob_it.Extract();
            }
        }
    }

    // blobbox.cpp: BLOBNBOX::ComputeEdgeOffsets(Image, Image, BLOBNBOX_LIST *).
    // Helper to compute edge offsets for  all the blobs on the list.
    // See coutln.h for an explanation of edge offsets.
    internal static void ComputeEdgeOffsets(Image? thresholds, Image? grey, BLOBNBOX_LIST blobs)
    {
        bool have_pix = thresholds?.Pix != null && grey?.Pix != null;
        int grey_height = 0;
        int thr_height = 0;
        int scale_factor = 1;
        if (have_pix)
        {
            grey_height = grey!.Pix!.Height;
            thr_height = thresholds!.Pix!.Height;
            scale_factor = Helpers.IntCastRounded((double)grey_height / thr_height);
        }
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.cblob() != null)
            {
                // Get the threshold that applies to this blob.
                uint threshold = 128;
                if (have_pix)
                {
                    TBOX box = blob.cblob()!.bounding_box();
                    // Transform the coordinates if required.
                    TPOINT pt = new TPOINT((short)((box.left() + box.right()) / 2),
                                           (short)((box.top() + box.bottom()) / 2));
                    thresholds!.Pix!.GetPixel(pt.x / scale_factor, thr_height - 1 - pt.y / scale_factor,
                                              out threshold);
                }
                blob.cblob()!.ComputeEdgeOffsets((int)threshold, grey);
            }
        }
    }

    // blobbox.h: BLOBNBOX::ReInit.
    // Initializes members set by StrokeWidth and beyond, without discarding
    // stored area and strokewidth values, which are expensive to calculate.
    internal void ReInit()
    {
        joined = false;
        reduced = false;
        repeated_set_ = 0;
        left_tab_type_ = TabType.TT_NONE;
        right_tab_type_ = TabType.TT_NONE;
        region_type_ = BlobRegionType.BRT_UNKNOWN;
        flow_ = BlobTextFlowType.BTFT_NONE;
        spt_type_ = BlobSpecialTextType.BSTT_SKIP;
        left_rule_ = 0;
        right_rule_ = 0;
        left_crossing_rule_ = 0;
        right_crossing_rule_ = 0;
        if (area_stroke_width_ == 0.0f && area > 0 && cblob() != null && cblob()!.perimeter() != 0)
        {
            area_stroke_width_ = 2.0f * area / cblob()!.perimeter();
        }
        owner_ = null;
        base_char_top_ = box.top();
        base_char_bottom_ = box.bottom();
        baseline_y_ = box.bottom();
        line_crossings_ = 0;
        base_char_blob_ = null;
        horz_possible_ = false;
        vert_possible_ = false;
        leader_on_left_ = false;
        leader_on_right_ = false;
        ClearNeighbours();
    }

    // blobbox.h: BLOBNBOX::ClearNeighbours.
    internal void ClearNeighbours()
    {
        for (int n = 0; n < (int)BlobNeighbourDir.BND_COUNT; ++n)
        {
            neighbours_[n] = null;
            good_stroke_neighbours_[n] = false;
        }
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("BLOBNBOX: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
