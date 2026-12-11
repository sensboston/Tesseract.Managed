// Port of Tesseract 5.5.5 src/textord/alignedblob.h and alignedblob.cpp: a BlobGrid that finds
// vertically aligned blobs (tab stops and vertical lines).
//
// Not ported, with reasons:
// - AlignedBlob::DisplayTabs and the ScrollView drawing: ScrollView is not ported and is not used.
// - The textord_debug_* and textord_testregion_* variables and the tprintf and box.print() debug
//   output: debug output is not ported. WithinTestRegion is a constant that returns false, so the
//   debug branches never run in the port and are not written out.
// - textord_debug_printable: a ScrollView-only flag, not ported.
// - The destructor (~AlignedBlob): the garbage collector's job.
//
// Deviations from the C++ code:
// - AlignedBlobParams is a class; upstream passes it by value and nothing mutates it.
// - FindVerticalAlignment returns null when the good points list is empty or when
//   TabVector::FitVector fails. Upstream dereferences the list iterator or the returned pointer in
//   those cases, which is undefined behaviour, so no reference output can contain them.
// - AlignTabs and FindAlignedBlob are internal (upstream private) so that the tests can call them.
// - AlignTabs sets end_y to 0 before its loop. FindAlignedBlob always assigns end_y before it
//   returns, so this only satisfies the definite-assignment rule of the out parameter.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Textord;

// alignedblob.cpp: kAlignedFraction. Fraction of resolution used as alignment tolerance for aligned tabs.
// alignedblob.cpp: kRaggedFraction. Fraction of resolution used as alignment tolerance for ragged tabs.
// alignedblob.cpp: kAlignedGapFraction. Fraction of height used as a minimum gutter gap for aligned blobs.
// alignedblob.cpp: kRaggedGapFraction. Fraction of height used as a minimum gutter gap for ragged tabs.
// alignedblob.cpp: kVLineAlignment. Constant number of pixels used as alignment tolerance for line finding.
// alignedblob.cpp: kVLineGutter. Constant number of pixels used as gutter gap tolerance for line finding.
// alignedblob.cpp: kVLineSearchSize. Constant number of pixels used as the search size for line finding.
// alignedblob.cpp: kMinRaggedTabs. Min number of points to accept for a ragged tab stop.
// alignedblob.cpp: kMinAlignedTabs. Min number of points to accept for an aligned tab stop.
// alignedblob.cpp: kVLineMinLength. Constant number of pixels minimum height of a vertical line.
// alignedblob.cpp: kMinTabGradient. Minimum gradient for a vertical tab vector, to prune junk tab vectors.
// alignedblob.cpp: kMaxSkewFactor. Tolerance to skew on top of the current estimate of skew.
internal static class AlignedBlobConstants
{
    internal const double kAlignedFraction = 0.03125;
    internal const double kRaggedFraction = 2.5;
    internal const double kAlignedGapFraction = 0.75;
    internal const double kRaggedGapFraction = 1.0;
    internal const int kVLineAlignment = 3;
    internal const int kVLineGutter = 1;
    internal const int kVLineSearchSize = 150;
    internal const int kMinRaggedTabs = 5;
    internal const int kMinAlignedTabs = 4;
    internal const int kVLineMinLength = 300;
    internal const double kMinTabGradient = 4.0;
    internal const int kMaxSkewFactor = 15;
}

// alignedblob.h: AlignedBlobParams. The parameters for finding aligned and ragged tabs.
internal sealed class AlignedBlobParams
{
    // alignedblob.cpp: AlignedBlobParams::AlignedBlobParams(int vertical_x, int vertical_y,
    // int height, int v_gap_multiple, int min_gutter_width, int resolution, TabAlignment align0).
    // Sets the tolerances according to the type of tab stop sought.
    internal AlignedBlobParams(int vertical_x, int vertical_y, int height, int v_gap_multiple,
                               int min_gutter_width, int resolution, TabAlignment align0)
    {
        right_tab = align0 == TabAlignment.TA_RIGHT_RAGGED || align0 == TabAlignment.TA_RIGHT_ALIGNED;
        ragged = align0 == TabAlignment.TA_LEFT_RAGGED || align0 == TabAlignment.TA_RIGHT_RAGGED;
        alignment = align0;
        confirmed_type = TabType.TT_CONFIRMED;
        min_length = 0;
        max_v_gap = height * v_gap_multiple;
        if (ragged)
        {
            gutter_fraction = AlignedBlobConstants.kRaggedGapFraction;
            if (alignment == TabAlignment.TA_RIGHT_RAGGED)
            {
                l_align_tolerance = (int)(resolution * AlignedBlobConstants.kRaggedFraction + 0.5);
                r_align_tolerance = (int)(resolution * AlignedBlobConstants.kAlignedFraction + 0.5);
            }
            else
            {
                l_align_tolerance = (int)(resolution * AlignedBlobConstants.kAlignedFraction + 0.5);
                r_align_tolerance = (int)(resolution * AlignedBlobConstants.kRaggedFraction + 0.5);
            }
            min_points = AlignedBlobConstants.kMinRaggedTabs;
        }
        else
        {
            gutter_fraction = AlignedBlobConstants.kAlignedGapFraction;
            l_align_tolerance = (int)(resolution * AlignedBlobConstants.kAlignedFraction + 0.5);
            r_align_tolerance = (int)(resolution * AlignedBlobConstants.kAlignedFraction + 0.5);
            min_points = AlignedBlobConstants.kMinAlignedTabs;
        }
        min_gutter = (int)(height * gutter_fraction + 0.5);
        if (min_gutter < min_gutter_width)
        {
            min_gutter = min_gutter_width;
        }
        set_vertical(vertical_x, vertical_y);
    }

    // alignedblob.cpp: AlignedBlobParams::AlignedBlobParams(int vertical_x, int vertical_y, int width).
    // Sets the parameters for finding vertical lines.
    internal AlignedBlobParams(int vertical_x, int vertical_y, int width)
    {
        gutter_fraction = 0.0;
        right_tab = false;
        ragged = false;
        alignment = TabAlignment.TA_SEPARATOR;
        confirmed_type = TabType.TT_VLINE;
        max_v_gap = AlignedBlobConstants.kVLineSearchSize;
        min_gutter = AlignedBlobConstants.kVLineGutter;
        min_points = 1;
        min_length = AlignedBlobConstants.kVLineMinLength;
        l_align_tolerance = Math.Max(AlignedBlobConstants.kVLineAlignment, width);
        r_align_tolerance = Math.Max(AlignedBlobConstants.kVLineAlignment, width);
        set_vertical(vertical_x, vertical_y);
    }

    internal double gutter_fraction;
    internal bool right_tab;
    internal bool ragged;
    internal TabAlignment alignment;
    internal TabType confirmed_type;
    internal int max_v_gap;
    internal int min_gutter;
    internal int l_align_tolerance;
    internal int r_align_tolerance;
    internal int min_points;
    internal int min_length;
    internal ICOORD vertical;

    // alignedblob.cpp: AlignedBlobParams::set_vertical. Fits the vertical vector into an ICOORD,
    // which is 16 bit.
    internal void set_vertical(int vertical_x, int vertical_y)
    {
        int factor = 1;
        if (vertical_y > short.MaxValue)
        {
            factor = vertical_y / short.MaxValue + 1;
        }
        vertical.set_x((short)(vertical_x / factor));
        vertical.set_y((short)(vertical_y / factor));
    }
}

// alignedblob.h: AlignedBlob.
internal class AlignedBlob : BlobGrid
{
    // alignedblob.cpp: AlignedBlob::AlignedBlob(int gridsize, const ICOORD &bleft, const ICOORD &tright).
    internal AlignedBlob(int gridsize, ICOORD bleft, ICOORD tright)
        : base(gridsize, bleft, tright)
    {
    }

    // alignedblob.cpp: AlignedBlob::WithinTestRegion. Debug output is not ported, so this is
    // always false.
    internal static bool WithinTestRegion(int detail_level, int x, int y)
    {
        return false;
    }

    // alignedblob.cpp: AtLeast2LineCrossings (static helper).
    private static bool AtLeast2LineCrossings(ConsList<BLOBNBOX> blobs)
    {
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(blobs);
        int total_crossings = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            total_crossings += it.Data().line_crossings();
        }
        return total_crossings >= 2;
    }

    // alignedblob.cpp: AlignedBlob::FindVerticalAlignment.
    // Returns a new TabVector for the aligned blobs found from bbox, or null when the blobs do not
    // qualify. vertical_x and vertical_y are updated by TabVector::FitVector.
    internal TabVector? FindVerticalAlignment(AlignedBlobParams align_params, BLOBNBOX bbox,
                                              ref int vertical_x, ref int vertical_y)
    {
        int ext_start_y;
        int ext_end_y;
        ConsList<BLOBNBOX> good_points = new ConsList<BLOBNBOX>();
        int pt_count = AlignTabs(align_params, false, bbox, good_points, out ext_end_y);
        pt_count += AlignTabs(align_params, true, bbox, good_points, out ext_start_y);
        if (good_points.Empty())
        {
            return null;
        }
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(good_points);
        it.MoveToLast();
        TBOX box = it.Data().bounding_box();
        int end_y = box.top();
        int end_x = align_params.right_tab ? box.right() : box.left();
        it.MoveToFirst();
        box = it.Data().bounding_box();
        int start_x = align_params.right_tab ? box.right() : box.left();
        int start_y = box.bottom();
        bool at_least_2_crossings = AtLeast2LineCrossings(good_points);
        if ((pt_count >= align_params.min_points && end_y - start_y >= align_params.min_length &&
             (align_params.ragged || end_y - start_y >= Math.Abs(end_x - start_x) * AlignedBlobConstants.kMinTabGradient)) ||
            at_least_2_crossings)
        {
            int confirmed_points = 0;
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                BLOBNBOX cur = it.Data();
                if (align_params.right_tab)
                {
                    if (cur.right_tab_type() == align_params.confirmed_type)
                    {
                        ++confirmed_points;
                    }
                }
                else
                {
                    if (cur.left_tab_type() == align_params.confirmed_type)
                    {
                        ++confirmed_points;
                    }
                }
            }
            if (!align_params.ragged || confirmed_points + confirmed_points < pt_count)
            {
                for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
                {
                    BLOBNBOX cur = it.Data();
                    if (align_params.right_tab)
                    {
                        cur.set_right_tab_type(align_params.confirmed_type);
                    }
                    else
                    {
                        cur.set_left_tab_type(align_params.confirmed_type);
                    }
                }
                TabVector? result = TabVector.FitVector(align_params.alignment, align_params.vertical, ext_start_y,
                                                        ext_end_y, good_points, ref vertical_x, ref vertical_y);
                if (result == null)
                {
                    return null;
                }
                result.set_intersects_other_lines(at_least_2_crossings);
                return result;
            }
        }
        return null;
    }

    // alignedblob.cpp: AlignedBlob::AlignTabs.
    // Walks from bbox in the given direction, collecting the aligned blobs into good_points.
    // Returns the number of points added and sets end_y to the last y reached.
    internal int AlignTabs(AlignedBlobParams params_, bool top_to_bottom, BLOBNBOX? bbox, ConsList<BLOBNBOX> good_points,
                          out int end_y)
    {
        end_y = 0;
        int ptcount = 0;
        ConsList<BLOBNBOX>.Iterator it = new ConsList<BLOBNBOX>.Iterator(good_points);
        TBOX box = bbox!.bounding_box();
        int x_start = params_.right_tab ? box.right() : box.left();
        while (bbox != null)
        {
            TabType type = params_.right_tab ? bbox.right_tab_type() : bbox.left_tab_type();
            if (((type != TabType.TT_NONE && type != TabType.TT_MAYBE_RAGGED) || params_.ragged) &&
                (it.Empty() || !ReferenceEquals(it.Data(), bbox)))
            {
                if (top_to_bottom)
                {
                    it.AddBeforeThenMove(bbox);
                }
                else
                {
                    it.AddAfterThenMove(bbox);
                }
                ++ptcount;
            }
            bbox = FindAlignedBlob(params_, top_to_bottom, bbox, x_start, out end_y);
            if (bbox != null)
            {
                box = bbox.bounding_box();
                if (!params_.ragged)
                {
                    x_start = params_.right_tab ? box.right() : box.left();
                }
            }
        }
        return ptcount;
    }

    // alignedblob.cpp: AlignedBlob::FindAlignedBlob.
    // Finds the next blob in the given direction from bbox that is aligned with it at x_start.
    // Sets end_y to the far limit of the search. Returns null when no aligned blob is found.
    internal BLOBNBOX? FindAlignedBlob(AlignedBlobParams p, bool top_to_bottom, BLOBNBOX bbox, int x_start, out int end_y)
    {
        TBOX box = bbox.bounding_box();
        int start_y = top_to_bottom ? box.bottom() : box.top();
        int skew_tolerance = p.max_v_gap / AlignedBlobConstants.kMaxSkewFactor;
        int x2 = (p.max_v_gap * p.vertical.x() + p.vertical.y() / 2) / p.vertical.y();
        if (top_to_bottom)
        {
            x2 = x_start - x2;
            end_y = start_y - p.max_v_gap;
        }
        else
        {
            x2 = x_start + x2;
            end_y = start_y + p.max_v_gap;
        }
        int xmin = Math.Min(x_start, x2) - skew_tolerance;
        int xmax = Math.Max(x_start, x2) + skew_tolerance;
        if (p.right_tab)
        {
            xmax += p.min_gutter;
            xmin -= p.l_align_tolerance;
        }
        else
        {
            xmax += p.r_align_tolerance;
            xmin -= p.min_gutter;
        }
        GridSearch<BLOBNBOX> vsearch = new GridSearch<BLOBNBOX>(this);
        vsearch.StartVerticalSearch(xmin, xmax, start_y);
        BLOBNBOX? result = null;
        BLOBNBOX? backup_result = null;
        BLOBNBOX? neighbour;
        while ((neighbour = vsearch.NextVerticalSearch(top_to_bottom)) != null)
        {
            if (ReferenceEquals(neighbour, bbox))
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            int n_y = (nbox.top() + nbox.bottom()) / 2;
            if ((!top_to_bottom && n_y > start_y + p.max_v_gap) ||
                (top_to_bottom && n_y < start_y - p.max_v_gap))
            {
                break;
            }
            if ((n_y < start_y) != top_to_bottom || nbox.y_overlap(box))
            {
                continue;
            }
            if (result != null && result.bounding_box().y_gap(nbox) > gridsize())
            {
                return result;
            }
            if (backup_result != null && p.ragged && result == null &&
                backup_result.bounding_box().y_gap(nbox) > gridsize())
            {
                return backup_result;
            }
            int x_at_n_y = x_start + (n_y - start_y) * p.vertical.x() / p.vertical.y();
            if (x_at_n_y < neighbour.left_crossing_rule() || x_at_n_y > neighbour.right_crossing_rule())
            {
                continue;
            }
            int n_left = nbox.left();
            int n_right = nbox.right();
            int n_x = p.right_tab ? n_right : n_left;
            if (p.right_tab && n_left < x_at_n_y + p.min_gutter &&
                n_right > x_at_n_y + p.r_align_tolerance &&
                (p.ragged || n_left < x_at_n_y + p.gutter_fraction * nbox.height()))
            {
                if (bbox.right_tab_type() >= TabType.TT_MAYBE_ALIGNED)
                {
                    bbox.set_right_tab_type(TabType.TT_DELETED);
                }
                end_y = top_to_bottom ? nbox.top() : nbox.bottom();
                return null;
            }
            if (!p.right_tab && n_left < x_at_n_y - p.l_align_tolerance &&
                n_right > x_at_n_y - p.min_gutter &&
                (p.ragged || n_right > x_at_n_y - p.gutter_fraction * nbox.height()))
            {
                if (bbox.left_tab_type() >= TabType.TT_MAYBE_ALIGNED)
                {
                    bbox.set_left_tab_type(TabType.TT_DELETED);
                }
                end_y = top_to_bottom ? nbox.top() : nbox.bottom();
                return null;
            }
            if ((p.right_tab && neighbour.leader_on_right()) ||
                (!p.right_tab && neighbour.leader_on_left()))
            {
                continue;
            }
            if (n_x <= x_at_n_y + p.r_align_tolerance && n_x >= x_at_n_y - p.l_align_tolerance)
            {
                TabType n_type = p.right_tab ? neighbour.right_tab_type() : neighbour.left_tab_type();
                if (n_type != TabType.TT_NONE && (p.ragged || n_type != TabType.TT_MAYBE_RAGGED))
                {
                    if (result == null)
                    {
                        result = neighbour;
                    }
                    else
                    {
                        TBOX old_box = result.bounding_box();
                        int x_diff = p.right_tab ? old_box.right() : old_box.left();
                        x_diff -= x_at_n_y;
                        int y_diff = (old_box.top() + old_box.bottom()) / 2 - start_y;
                        int old_dist = x_diff * x_diff + y_diff * y_diff;
                        x_diff = n_x - x_at_n_y;
                        y_diff = n_y - start_y;
                        int new_dist = x_diff * x_diff + y_diff * y_diff;
                        if (new_dist < old_dist)
                        {
                            result = neighbour;
                        }
                    }
                }
                else if (backup_result == null)
                {
                    backup_result = neighbour;
                }
                else
                {
                    TBOX backup_box = backup_result.bounding_box();
                    if ((p.right_tab && backup_box.right() < nbox.right()) ||
                        (!p.right_tab && backup_box.left() > nbox.left()))
                    {
                        backup_result = neighbour;
                    }
                }
            }
        }
        return result ?? backup_result;
    }
}
