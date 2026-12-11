// Port of Tesseract 5.5.5 src/ccstruct/split.h and src/ccstruct/split.cpp: SPLIT (a pair of edge
// points that cuts an outline in two), make_edgept and remove_edgept.
//
// Not ported:
// - SPLIT::Print: tprintf debug output of the coordinates.
// - SPLIT::Mark: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - The wordrec_display_splits parameter (BOOL_VAR in split.cpp): only the drawing code reads it.
//   It is defined with the other parameters in CCUtil/LstmParamsData.cs.
// - The delete calls (SplitOutlineList, remove_edgept, UnsplitOutlines): the managed objects are
//   collected. The links of the removed points are unchanged, as upstream.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - SPLIT is a struct like the C++ struct (a SEAM holds three of them by value).
// - float arithmetic and the types of intermediate values follow split.cpp: a float += double
//   expression is computed in double and rounded to float.

using System;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>A cut of an outline between two edge points (split.h: SPLIT).</summary>
internal struct SPLIT
{
    internal EDGEPT? point1;
    internal EDGEPT? point2;

    // split.h: SPLIT::SPLIT(EDGEPT *pt1, EDGEPT *pt2).
    internal SPLIT(EDGEPT? pt1, EDGEPT? pt2)
    {
        point1 = pt1;
        point2 = pt2;
    }

    // split.cpp: kCenterGradeCap. Limit on the amount of penalty for the chop being off-center.
    private const int kCenterGradeCap = 25;

    // split.cpp: kBadPriority. Ridiculously large priority for splits that are no use.
    private const double kBadPriority = 999.0;

    // split.h: SPLIT::bounding_box. Returns the bounding box of all the points in the split.
    internal readonly TBOX bounding_box()
    {
        return new TBOX(Math.Min(point1!.pos.x, point2!.pos.x), Math.Min(point1.pos.y, point2.pos.y),
                        Math.Max(point1.pos.x, point2.pos.x), Math.Max(point1.pos.y, point2.pos.y));
    }

    // split.h: SPLIT::Box12. Returns the bounding box of the outline from point1 to point2.
    internal readonly TBOX Box12()
    {
        return point1!.SegmentBox(point2!);
    }

    // split.h: SPLIT::Box21. Returns the bounding box of the outline from point2 to point1.
    internal readonly TBOX Box21()
    {
        return point2!.SegmentBox(point1!);
    }

    // split.cpp: SPLIT::Hide. Hides the SPLIT so the outlines appear not to be cut by it.
    internal readonly void Hide()
    {
        EDGEPT edgept = point1!;
        do
        {
            edgept.Hide();
            edgept = edgept.next!;
        } while (!edgept.EqualPos(point2!) && edgept != point1);
        edgept = point2!;
        do
        {
            edgept.Hide();
            edgept = edgept.next!;
        } while (!edgept.EqualPos(point1!) && edgept != point2);
    }

    // split.cpp: SPLIT::Reveal. Undoes hide, so the outlines are cut by the SPLIT.
    internal readonly void Reveal()
    {
        EDGEPT edgept = point1!;
        do
        {
            edgept.Reveal();
            edgept = edgept.next!;
        } while (!edgept.EqualPos(point2!) && edgept != point1);
        edgept = point2!;
        do
        {
            edgept.Reveal();
            edgept = edgept.next!;
        } while (!edgept.EqualPos(point1!) && edgept != point2);
    }

    // split.h: SPLIT::UsesPoint. Returns true if the given EDGEPT is used by this SPLIT, checking
    // only the EDGEPT pointer, not the coordinates.
    internal readonly bool UsesPoint(EDGEPT point)
    {
        return point1 == point || point2 == point;
    }

    // split.h: SPLIT::SharesPosition. Returns true if the other SPLIT has any position shared
    // with *this.
    internal readonly bool SharesPosition(SPLIT other)
    {
        return point1!.EqualPos(other.point1!) || point1.EqualPos(other.point2!) ||
               point2!.EqualPos(other.point1!) || point2.EqualPos(other.point2!);
    }

    // split.h: SPLIT::ContainedByBlob. Returns true if both points are contained within the blob.
    internal readonly bool ContainedByBlob(TBLOB blob)
    {
        return blob.Contains(point1!.pos) && blob.Contains(point2!.pos);
    }

    // split.h: SPLIT::ContainedByOutline. Returns true if both points are contained within the
    // outline.
    internal readonly bool ContainedByOutline(TESSLINE outline)
    {
        return outline.Contains(point1!.pos) && outline.Contains(point2!.pos);
    }

    // split.cpp: SPLIT::FullPriority. Compute a split priority based on the bounding boxes of the
    // parts. The arguments here are config parameters defined in Wordrec. Add chop_ to the
    // beginning of the name.
    internal readonly float FullPriority(int xmin, int xmax, double overlap_knob,
                                         int centered_maxwidth, double center_knob,
                                         double width_change_knob)
    {
        TBOX box1 = Box12();
        TBOX box2 = Box21();
        int min_left = Math.Min((int)box1.left(), (int)box2.left());
        int max_right = Math.Max((int)box1.right(), (int)box2.right());
        if (xmin < min_left && xmax > max_right)
        {
            return (float)kBadPriority;
        }

        float grade = 0.0f;
        // grade_overlap.
        int width1 = box1.width();
        int width2 = box2.width();
        int min_width = Math.Min(width1, width2);
        int overlap = -box1.x_gap(box2);
        if (overlap == min_width)
        {
            grade += 100.0f; // Total overlap.
        }
        else
        {
            if (2 * overlap > min_width)
            {
                overlap += 2 * overlap - min_width;
            }
            if (overlap > 0)
            {
                grade = (float)(grade + overlap_knob * overlap);
            }
        }
        // grade_center_of_blob.
        if (width1 <= centered_maxwidth || width2 <= centered_maxwidth)
        {
            grade = (float)(grade + Math.Min((double)kCenterGradeCap,
                                             center_knob * Math.Abs(width1 - width2)));
        }
        // grade_width_change.
        float width_change_grade = 20 - (max_right - min_left - Math.Max(width1, width2));
        if (width_change_grade > 0.0f)
        {
            grade = (float)(grade + width_change_grade * width_change_knob);
        }
        return grade;
    }

    // split.cpp: SPLIT::IsHealthy. Returns true if *this SPLIT appears OK in the sense that it
    // does not cross any outlines and does not chop off any ridiculously small pieces.
    internal readonly bool IsHealthy(TBLOB blob, int min_points, int min_area)
    {
        return !IsLittleChunk(min_points, min_area) &&
               !blob.SegmentCrossesOutline(point1!.pos, point2!.pos);
    }

    // split.cpp: SPLIT::IsLittleChunk. Returns true if the split generates a small chunk in terms
    // of either area or number of points.
    internal readonly bool IsLittleChunk(int min_points, int min_area)
    {
        EDGEPT p1 = point1!;
        EDGEPT p2 = point2!;
        if (p1.ShortNonCircularSegment(min_points, p2) &&
            p1.SegmentArea(p2) < min_area)
        {
            return true;
        }
        if (p2.ShortNonCircularSegment(min_points, p1) &&
            p2.SegmentArea(p1) < min_area)
        {
            return true;
        }
        return false;
    }

    // split.cpp: SPLIT::SplitOutlineList. Creates two outlines out of one by splitting the
    // original one in half. Inserts the resulting outlines into the given list.
    internal readonly void SplitOutlineList(TESSLINE outlines)
    {
        SplitOutline();
        while (outlines.next != null)
        {
            outlines = outlines.next;
        }

        outlines.next = new TESSLINE();
        outlines.next.loop = point1;
        outlines.next.ComputeBoundingBox();

        outlines = outlines.next;

        outlines.next = new TESSLINE();
        outlines.next.loop = point2;
        outlines.next.ComputeBoundingBox();

        outlines.next.next = null;
    }

    // split.cpp: SPLIT::SplitOutline. Makes a split between these two edge points, but does not
    // affect the outlines to which they belong.
    internal readonly void SplitOutline()
    {
        EDGEPT temp2 = point2!.next!;
        EDGEPT temp1 = point1!.next!;
        /* Create two new points */
        EDGEPT new_point1 = SplitFunctions.make_edgept(point1.pos.x, point1.pos.y, temp1, point2);
        EDGEPT new_point2 = SplitFunctions.make_edgept(point2.pos.x, point2.pos.y, temp2, point1);
        // point1 and 2 are now cross-over points, so they must have nullptr
        // src_outlines and give their src_outline information their new
        // replacements.
        new_point1.src_outline = point1.src_outline;
        new_point1.start_step = point1.start_step;
        new_point1.step_count = point1.step_count;
        new_point2.src_outline = point2.src_outline;
        new_point2.start_step = point2.start_step;
        new_point2.step_count = point2.step_count;
        point1.src_outline = null;
        point1.start_step = 0;
        point1.step_count = 0;
        point2.src_outline = null;
        point2.start_step = 0;
        point2.step_count = 0;
    }

    // split.cpp: SPLIT::UnsplitOutlineList. Undoes the effect of SplitOutlineList, correcting the
    // outlines for undoing the split, but possibly leaving some duplicate outlines.
    internal readonly void UnsplitOutlineList(TBLOB blob)
    {
        /* Modify edge points */
        UnsplitOutlines();

        var outline1 = new TESSLINE();
        outline1.next = blob.outlines;
        blob.outlines = outline1;
        outline1.loop = point1;

        var outline2 = new TESSLINE();
        outline2.next = blob.outlines;
        blob.outlines = outline2;
        outline2.loop = point2;
    }

    // split.cpp: SPLIT::UnsplitOutlines. Removes the split that was put between these two points.
    internal readonly void UnsplitOutlines()
    {
        EDGEPT tmp1 = point1!.next!;
        EDGEPT tmp2 = point2!.next!;

        tmp1.next!.prev = point2;
        tmp2.next!.prev = point1;

        // tmp2 is coincident with point1. point1 takes tmp2's place as tmp2 is
        // deleted.
        point1.next = tmp2.next;
        point1.src_outline = tmp2.src_outline;
        point1.start_step = tmp2.start_step;
        point1.step_count = tmp2.step_count;
        // Likewise point2 takes tmp1's place.
        point2.next = tmp1.next;
        point2.src_outline = tmp1.src_outline;
        point2.start_step = tmp1.start_step;
        point2.step_count = tmp1.step_count;

        point1.vec.x = unchecked((short)(point1.next!.pos.x - point1.pos.x));
        point1.vec.y = unchecked((short)(point1.next.pos.y - point1.pos.y));

        point2.vec.x = unchecked((short)(point2.next!.pos.x - point2.pos.x));
        point2.vec.y = unchecked((short)(point2.next.pos.y - point2.pos.y));
    }
}

/// <summary>The free functions of split.h and split.cpp.</summary>
internal static class SplitFunctions
{
    // split.cpp: make_edgept. Create an EDGEPT and hook it into an existing list of edge points.
    internal static EDGEPT make_edgept(short x, short y, EDGEPT next, EDGEPT prev)
    {
        EDGEPT this_edgept;
        /* Create point */
        this_edgept = new EDGEPT();
        this_edgept.pos.x = x;
        this_edgept.pos.y = y;
        // Now deal with the src_outline steps.
        C_OUTLINE? prev_ol = prev.src_outline;
        if (prev_ol != null && prev.next == next)
        {
            // Compute the fraction of the segment that is being cut.
            var segment_vec = new FCOORD(next.pos.x - prev.pos.x, next.pos.y - prev.pos.y);
            var target_vec = new FCOORD(x - prev.pos.x, y - prev.pos.y);
            double cut_fraction = target_vec.length() / segment_vec.length();
            // Get the start and end at the step level.
            ICOORD step_start = prev_ol.position_at_index(prev.start_step);
            int end_step = prev.start_step + prev.step_count;
            int step_length = prev_ol.pathlength();
            ICOORD step_end = prev_ol.position_at_index(end_step % step_length);
            ICOORD step_vec = step_end - step_start;
            double target_length = step_vec.length() * cut_fraction;
            // Find the point on the segment that gives the length nearest to target.
            int best_step = prev.start_step;
            var total_step = new ICOORD(0, 0);
            double best_dist = target_length;
            for (int s = prev.start_step; s < end_step; ++s)
            {
                total_step += prev_ol.step(s % step_length);
                double dist = Math.Abs(target_length - total_step.length());
                if (dist < best_dist)
                {
                    best_dist = dist;
                    best_step = s + 1;
                }
            }
            // The new point is an intermediate point.
            this_edgept.src_outline = prev_ol;
            this_edgept.step_count = end_step - best_step;
            this_edgept.start_step = best_step % step_length;
            prev.step_count = best_step - prev.start_step;
        }
        else
        {
            // The new point is poly only.
            this_edgept.src_outline = null;
            this_edgept.step_count = 0;
            this_edgept.start_step = 0;
        }
        /* Hook it up */
        this_edgept.next = next;
        this_edgept.prev = prev;
        prev.next = this_edgept;
        next.prev = this_edgept;
        /* Set up vec entries */
        this_edgept.vec.x = unchecked((short)(this_edgept.next.pos.x - x));
        this_edgept.vec.y = unchecked((short)(this_edgept.next.pos.y - y));
        this_edgept.prev.vec.x = unchecked((short)(x - this_edgept.prev.pos.x));
        this_edgept.prev.vec.y = unchecked((short)(y - this_edgept.prev.pos.y));
        return this_edgept;
    }

    // split.cpp: remove_edgept. Remove a given EDGEPT from its list and delete it.
    internal static void remove_edgept(EDGEPT point)
    {
        EDGEPT prev = point.prev!;
        EDGEPT next = point.next!;
        // Add point's steps onto prev's steps if they are from the same outline.
        if (prev.src_outline == point.src_outline && prev.src_outline != null)
        {
            prev.step_count += point.step_count;
        }
        prev.next = next;
        next.prev = prev;
        prev.vec.x = unchecked((short)(next.pos.x - prev.pos.x));
        prev.vec.y = unchecked((short)(next.pos.y - prev.pos.y));
    }
}
