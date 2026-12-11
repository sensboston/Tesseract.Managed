// Port of Tesseract 5.5.5 src/ccstruct/stepblob.h and stepblob.cpp: the compact blob (C_BLOB), a
// list of nested outlines, and the blob list types.
//
// Not ported:
// - C_BLOB::plot and C_BLOB::plot_normed, with the helpers plot_outline_list and
//   plot_normed_outline_list: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - The destructor and the delete calls: the managed objects are collected. Where upstream deletes
//   an object that is still reachable (the old outlines in RotateOutlineList), nothing is kept
//   that could observe it.
// Everything else is ported, including the functions the corpus never executes (the rotating
// constructor path of C_BLOB::rotate, FakeBlob, EstimateBaselinePosition, render, render_outline,
// ComputeEdgeOffsets).
//
// Notes on fidelity:
// - C_BLOB_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here.
// - The outline list of a blob is created in the field initializer: upstream default-constructs it
//   too.
// - The link is not copied by operator=; operator_assign leaves it alone, like the assignment of
//   an ELIST_LINK that does nothing to the list the blob is on.
// - pixCreate fails for a zero width or height and returns null; render and render_outline then
//   return an Image without a Pix and the outline renderers do nothing (upstream goes on with a
//   null Pix, which Leptonica reports and ignores).
// - SortByXMiddle returns the difference of two ints exactly as upstream.

using System;
using System.Collections.Generic;
using Leptonica;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;

namespace Tesseract.CCStruct;

/// <summary>Blob made of nested compact outlines.</summary>
internal sealed class C_BLOB : IntrusiveForwardList<C_BLOB>.Link
{
    // stepblob.cpp: kMaxPerimeterWidthRatio. Max perimeter to width ratio for a baseline position
    // above box bottom.
    private const double kMaxPerimeterWidthRatio = 8.0;

    private readonly C_OUTLINE_LIST outlines = new C_OUTLINE_LIST(); // master elements

    // stepblob.h: C_BLOB::C_BLOB() = default.
    internal C_BLOB()
    {
    }

    // stepblob.cpp: C_BLOB::C_BLOB(C_OUTLINE_LIST *outline_list).
    // Constructor to build a C_BLOB from a list of C_OUTLINEs. The C_OUTLINEs are not copied so the
    // source list is emptied. The C_OUTLINEs are nested correctly in the blob.
    internal C_BLOB(C_OUTLINE_LIST outline_list)
    {
        for (C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outline_list); !ol_it.Empty(); ol_it.Forward())
        {
            C_OUTLINE outline = ol_it.Extract()!;
            // Position this outline in appropriate position in the hierarchy.
            position_outline(outline, outlines);
        }
        CheckInverseFlagAndDirection();
    }

    // M3.5 adapter for callers that have outline fragments in a managed List. The native intrusive
    // list constructor remains the canonical implementation of nesting and orientation handling.
    internal C_BLOB(List<C_OUTLINE> outline_list)
        : this(ToOutlineList(outline_list))
    {
    }

    private static C_OUTLINE_LIST ToOutlineList(List<C_OUTLINE> outline_list)
    {
        ArgumentNullException.ThrowIfNull(outline_list);
        C_OUTLINE_LIST outlines = new C_OUTLINE_LIST();
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines);
        foreach (C_OUTLINE outline in outline_list)
        {
            it.AddToEnd(outline);
        }
        outline_list.Clear();
        return outlines;
    }

    // stepblob.cpp: C_BLOB::C_BLOB(C_OUTLINE *outline).
    // Simpler constructor to build a blob from a single outline that has already been fully
    // initialized.
    internal C_BLOB(C_OUTLINE outline)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines);
        it.AddToEnd(outline);
    }

    // stepblob.cpp: position_outline.
    // Position the outline in the given list at the relevant place according to its nesting.
    private static void position_outline(C_OUTLINE outline, C_OUTLINE_LIST destlist)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(destlist); // iterator
        // iterator on children
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(outline.child());

        if (!it.Empty())
        {
            do
            {
                // outline from dest list
                C_OUTLINE dest_outline = it.Data(); // get destination
                // encloses dest
                if (dest_outline < outline)
                {
                    // take off list
                    dest_outline = it.Extract()!;
                    // put this in place
                    it.AddAfterThenMove(outline);
                    // make it a child
                    child_it.AddToEnd(dest_outline);
                    while (!it.AtLast())
                    {
                        it.Forward(); // do rest of list
                        // check for other children
                        dest_outline = it.Data();
                        if (dest_outline < outline)
                        {
                            // take off list
                            dest_outline = it.Extract()!;
                            child_it.AddToEnd(dest_outline);
                            // make it a child
                            if (it.Empty())
                            {
                                break;
                            }
                        }
                    }
                    return; // finished
                }
                // enclosed by dest
                else if (outline < dest_outline)
                {
                    position_outline(outline, dest_outline.child());
                    // place in child list
                    return; // finished
                }
                it.Forward();
            }
            while (!it.AtFirst());
        }
        it.AddToEnd(outline); // at outer level
    }

    // stepblob.cpp: reverse_outline_list.
    // Reverse a list of outlines and their children.
    private static void reverse_outline_list(C_OUTLINE_LIST list)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(list); // iterator

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            outline.reverse(); // reverse it
            outline.set_flag(C_OUTLINE_FLAGS.COUT_INVERSE, true);
            if (!outline.child().Empty())
            {
                reverse_outline_list(outline.child());
            }
        }
    }

    // stepblob.cpp: C_BLOB::ConstructBlobsFromOutlines.
    // Builds a set of one or more blobs from a list of outlines.
    // Input: one outline on outline_list contains all the others, but the nesting and order are
    // undefined.
    // If good_blob is true, the blob is added to good_blobs_it, unless an illegal
    // (generation-skipping) parent-child relationship is found. If so, the parent blob goes to
    // bad_blobs_it, and the immediate children are promoted to the top level, recursively being
    // sent to good_blobs_it.
    // If good_blob is false, all created blobs will go to the bad_blobs_it.
    // Output: outline_list is empty. One or more blobs are added to good_blobs_it and/or
    // bad_blobs_it.
    internal static void ConstructBlobsFromOutlines(bool good_blob, C_OUTLINE_LIST outline_list,
                                                    C_BLOB_IT good_blobs_it, C_BLOB_IT? bad_blobs_it)
    {
        // List of top-level outlines with correctly nested children.
        C_OUTLINE_LIST nested_outlines = new C_OUTLINE_LIST();
        for (C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outline_list); !ol_it.Empty(); ol_it.Forward())
        {
            C_OUTLINE outline = ol_it.Extract()!;
            // Position this outline in appropriate position in the hierarchy.
            position_outline(outline, nested_outlines);
        }
        // Check for legal nesting and reassign as required.
        for (C_OUTLINE_IT ol_it = new C_OUTLINE_IT(nested_outlines); !ol_it.Empty(); ol_it.Forward())
        {
            C_OUTLINE outline = ol_it.Extract()!;
            bool blob_is_good = good_blob;
            if (!outline.IsLegallyNested())
            {
                // The blob is illegally nested.
                // Mark it bad, and add all its children to the top-level list.
                blob_is_good = false;
                ol_it.AddListAfter(outline.child());
            }
            C_BLOB blob = new C_BLOB(outline);
            // Set inverse flag and reverse if needed.
            blob.CheckInverseFlagAndDirection();
            // Put on appropriate list.
            if (!blob_is_good && bad_blobs_it != null)
            {
                bad_blobs_it.AddAfterThenMove(blob);
            }
            else
            {
                good_blobs_it.AddAfterThenMove(blob);
            }
        }
    }

    // stepblob.cpp: C_BLOB::CheckInverseFlagAndDirection.
    // Sets the COUT_INVERSE flag appropriately on the outlines and their children recursively,
    // reversing the outlines if needed so that everything has an anticlockwise top-level.
    internal void CheckInverseFlagAndDirection()
    {
        C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outlines);
        for (ol_it.MarkCyclePt(); !ol_it.CycledList(); ol_it.Forward())
        {
            C_OUTLINE outline = ol_it.Data();
            if (outline.turn_direction() < 0)
            {
                outline.reverse();
                reverse_outline_list(outline.child());
                outline.set_flag(C_OUTLINE_FLAGS.COUT_INVERSE, true);
            }
            else
            {
                outline.set_flag(C_OUTLINE_FLAGS.COUT_INVERSE, false);
            }
        }
    }

    // stepblob.cpp: C_BLOB::FakeBlob.
    // Build and return a fake blob containing a single fake outline with no steps.
    internal static C_BLOB FakeBlob(TBOX box)
    {
        C_OUTLINE_LIST outlines = new C_OUTLINE_LIST();
        C_OUTLINE.FakeOutline(box, outlines);
        return new C_BLOB(outlines);
    }

    // stepblob.h: C_BLOB::out_list. Get outline list.
    internal C_OUTLINE_LIST out_list()
    {
        return outlines;
    }

    // stepblob.cpp: C_BLOB::bounding_box. Return the bounding box of the blob.
    internal TBOX bounding_box()
    {
        // This is a read-only iteration of the outlines.
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines);
        TBOX box = new TBOX(); // bounding box

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            box += outline.bounding_box();
        }
        return box;
    }

    // stepblob.cpp: C_BLOB::area. Return the area of the blob.
    internal int area()
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines); // outlines of blob
        int total = 0;                                // total area

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            total += outline.area();
        }
        return total;
    }

    // stepblob.cpp: C_BLOB::perimeter. Return the perimeter of the top and 2nd level outlines.
    internal int perimeter()
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines); // outlines of blob
        int total = 0;                                // total perimeter

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            total += outline.perimeter();
        }
        return total;
    }

    // stepblob.cpp: C_BLOB::outer_area. Return the area of the blob.
    internal int outer_area()
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines); // outlines of blob
        int total = 0;                                // total area

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            total += outline.outer_area();
        }
        return total;
    }

    // stepblob.cpp: C_BLOB::count_transitions.
    // Return the total x and y maxes and mins in the blob. Child outlines are not counted.
    internal int count_transitions(int threshold)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines); // outlines of blob
        int total = 0;                                // total area

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            total += outline.count_transitions(threshold);
        }
        return total;
    }

    // stepblob.cpp: C_BLOB::move. Move C_BLOB by vector.
    internal void move(ICOORD vec)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines); // iterator

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().move(vec); // move each outline
        }
    }

    // stepblob.cpp: RotateOutlineList. Static helper for C_BLOB::rotate to allow recursion of
    // child outlines.
    private static void RotateOutlineList(FCOORD rotation, C_OUTLINE_LIST outlines)
    {
        C_OUTLINE_LIST new_outlines = new C_OUTLINE_LIST();
        C_OUTLINE_IT src_it = new C_OUTLINE_IT(outlines);
        C_OUTLINE_IT dest_it = new C_OUTLINE_IT(new_outlines);
        while (!src_it.Empty())
        {
            C_OUTLINE old_outline = src_it.Extract()!;
            src_it.Forward();
            C_OUTLINE new_outline = new C_OUTLINE(old_outline, rotation);
            if (!old_outline.child().Empty())
            {
                RotateOutlineList(rotation, old_outline.child());
                C_OUTLINE_IT child_it = new C_OUTLINE_IT(new_outline.child());
                child_it.AddListAfter(old_outline.child());
            }
            dest_it.AddToEnd(new_outline);
        }
        src_it.AddListAfter(new_outlines);
    }

    // stepblob.cpp: C_BLOB::rotate. Rotate C_BLOB by rotation.
    // Warning! has to rebuild all the C_OUTLINEs.
    internal void rotate(FCOORD rotation)
    {
        RotateOutlineList(rotation, outlines);
    }

    // stepblob.cpp: ComputeEdgeOffsetsOutlineList. Helper calls ComputeEdgeOffsets or
    // ComputeBinaryOffsets recursively on the outline list and its children.
    private static void ComputeEdgeOffsetsOutlineList(int threshold, Image? pix, C_OUTLINE_LIST list)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(list);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            if (pix != null && pix.Pix != null && pix.Pix.Depth == 8)
            {
                outline.ComputeEdgeOffsets(threshold, pix);
            }
            else
            {
                outline.ComputeBinaryOffsets();
            }
            if (!outline.child().Empty())
            {
                ComputeEdgeOffsetsOutlineList(threshold, pix, outline.child());
            }
        }
    }

    // stepblob.cpp: C_BLOB::ComputeEdgeOffsets.
    // Adds sub-pixel resolution EdgeOffsets for the outlines using greyscale if the supplied pix is
    // 8-bit or the binary edges if null.
    internal void ComputeEdgeOffsets(int threshold, Image? pix)
    {
        ComputeEdgeOffsetsOutlineList(threshold, pix, outlines);
    }

    // stepblob.cpp: C_BLOB::EstimateBaselinePosition.
    // Estimates and returns the baseline position based on the shape of the outlines.
    // We first find the minimum y-coord (y_mins) at each x-coord within the blob. If there is a run
    // of some y or y+1 in y_mins that is longer than the total number of positions at bottom or
    // bottom+1, subject to the additional condition that at least one side of the y/y+1 run is
    // higher than y+1, so it is not a local minimum, then y, not the bottom, makes a good candidate
    // baseline position for this blob.
    internal short EstimateBaselinePosition()
    {
        TBOX box = bounding_box();
        int left = box.left();
        int width = box.width();
        int bottom = box.bottom();
        if (outlines.Empty() || perimeter() > width * kMaxPerimeterWidthRatio)
        {
            return (short)bottom; // This is only for non-CJK blobs.
        }
        // Get the minimum y coordinate at each x-coordinate.
        int[] y_mins = new int[width + 1];
        for (int i = 0; i < y_mins.Length; ++i)
        {
            y_mins[i] = box.top();
        }
        C_OUTLINE_IT it = new C_OUTLINE_IT(outlines);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            ICOORD pos = outline.start_pos();
            for (int s = 0; s < outline.pathlength(); ++s)
            {
                if (pos.y() < y_mins[pos.x() - left])
                {
                    y_mins[pos.x() - left] = pos.y();
                }
                pos += outline.step(s);
            }
        }
        // Find the total extent of the bottom or bottom + 1.
        int bottom_extent = 0;
        for (int x = 0; x <= width; ++x)
        {
            if (y_mins[x] == bottom || y_mins[x] == bottom + 1)
            {
                ++bottom_extent;
            }
        }
        // Find the lowest run longer than the bottom extent that is not the bottom.
        int best_min = box.top();
        int prev_run = 0;
        int prev_y = box.top();
        int prev_prev_y = box.top();
        for (int x = 0; x < width; x += prev_run)
        {
            // Find the length of the current run.
            int y_at_x = y_mins[x];
            int run = 1;
            while (x + run <= width && y_mins[x + run] == y_at_x)
            {
                ++run;
            }
            if (y_at_x > bottom + 1)
            {
                // Possible contender.
                int total_run = run;
                // Find extent of current value or +1 to the right of x.
                while (x + total_run <= width &&
                       (y_mins[x + total_run] == y_at_x || y_mins[x + total_run] == y_at_x + 1))
                {
                    ++total_run;
                }
                // At least one end has to be higher so it is not a local max.
                if (prev_prev_y > y_at_x + 1 || x + total_run > width || y_mins[x + total_run] > y_at_x + 1)
                {
                    // If the prev_run is at y + 1, then we can add that too. There cannot be a
                    // suitable run at y before that or we would have found it already.
                    if (prev_run > 0 && prev_y == y_at_x + 1)
                    {
                        total_run += prev_run;
                    }
                    if (total_run > bottom_extent && y_at_x < best_min)
                    {
                        best_min = y_at_x;
                    }
                }
            }
            prev_run = run;
            prev_prev_y = prev_y;
            prev_y = y_at_x;
        }
        return best_min == box.top() ? (short)bottom : (short)best_min;
    }

    // stepblob.cpp: render_outline_list.
    private static void render_outline_list(C_OUTLINE_LIST list, int left, int top, Image pix)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(list);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            outline.render(left, top, pix);
            if (!outline.child().Empty())
            {
                render_outline_list(outline.child(), left, top, pix);
            }
        }
    }

    // stepblob.cpp: render_outline_list_outline.
    private static void render_outline_list_outline(C_OUTLINE_LIST list, int left, int top, Image pix)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(list);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            C_OUTLINE outline = it.Data();
            outline.render_outline(left, top, pix);
        }
    }

    // pixCreate(width, height, 1) as the callers below use it: null for an empty size.
    private static Image CreateBinaryImage(TBOX box)
    {
        // The callers do not check the result: pixCreate returns NULL for an empty size and the later
        // calls get the NULL pix.
        Pix? pix = LeptCompat.CallOrNull(() => Pix.Create(box.width(), box.height(), 1));
        return new Image(pix);
    }

    // stepblob.cpp: C_BLOB::render. Returns a Pix rendering of the blob.
    internal Image render()
    {
        TBOX box = bounding_box();
        Image pix = CreateBinaryImage(box);
        render_outline_list(outlines, box.left(), box.top(), pix);
        return pix;
    }

    // stepblob.cpp: C_BLOB::render_outline. Returns a Pix rendering of the outline of the blob (no fill).
    internal Image render_outline()
    {
        TBOX box = bounding_box();
        Image pix = CreateBinaryImage(box);
        render_outline_list_outline(outlines, box.left(), box.top(), pix);
        return pix;
    }

    // stepblob.h: C_BLOB::operator=(const C_BLOB &source). Deep copy of the outlines.
    internal C_BLOB operator_assign(C_BLOB source)
    {
        if (!outlines.Empty())
        {
            outlines.Clear();
        }
        outlines.DeepCopy(source.outlines, C_OUTLINE.deep_copy);
        return this;
    }

    // stepblob.h: C_BLOB::deep_copy.
    internal static C_BLOB deep_copy(C_BLOB src)
    {
        C_BLOB blob = new C_BLOB();
        blob.operator_assign(src);
        return blob;
    }

    // stepblob.h: C_BLOB::SortByXMiddle.
    internal static int SortByXMiddle(C_BLOB blob1, C_BLOB blob2)
    {
        return blob1.bounding_box().x_middle() - blob2.bounding_box().x_middle();
    }
}
