// Port of Tesseract 5.5.5 src/textord/tabfind.h and tabfind.cpp: TabFind, a subclass of AlignedBlob
// that finds tab stops and maintains the list of tab vectors.
//
// Not ported, with reasons:
// - The ScrollView drawing: DisplayTabVectors, DisplayBoxVector, the MakeWindow and DisplayTabs
//   calls, and the tab_win and initial_win return values of FindInitialTabVectors,
//   FindTabBoxes, ComputeColumnWidths and DisplayTabs. ScrollView is not ported. The return values
//   are only used for drawing, so the C# methods return nothing.
// - The textord_tabfind_show_initialtabs and textord_tabfind_show_finaltabs variables: they only
//   control drawing, and the C++ defaults are false.
// - All textord_debug_tabfind output and the WithinTestRegion-guarded tprintf and Print calls.
//   WithinTestRegion is constant false in the port, so none of these
//   run in C++ with the default settings used by the corpus.
// - The TidyBlobs debug window (the MakeWindow and plot calls under textord_debug_tabfind).
//   TidyBlobs keeps the list moves and the DeleteUnownedNoise call.
// - The destructor (~TabFind): the garbage collector's job.
//
// Deviations from the C++ code:
// - The C++ ColPartitionGridSearch is GridSearch<ColPartition> here, since ColPartitionGrid is a
//   BBGrid<ColPartition>.
// - BlobGridSearch (blobgrid.h typedef) is GridSearch<BLOBNBOX> here.
// - Deskew and RotateBlobList skip a null image_blobs list. FindInitialTabVectors and
//   DontFindTabVectors check for null as upstream does. The C++ Deskew would dereference a null
//   list, so that path cannot be reached from upstream callers.
// - Pointers to TBOX (const TBOX &box in Evaluate and FindTabBoxes) are copied, since TBOX is a
//   struct. Nothing changes the boxes between the copy and the use.
// - TabVector_LIST and TabVector_IT are ConsList<TabVector> and ConsList<TabVector>.Iterator in
//   this port. ConsList.Iterator.Backward (added for this file) provides backward().

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using TabVector_LIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.TabVector>;
using TabVector_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.TabVector>.Iterator;

namespace Tesseract.Textord;

// tabfind.h: using WidthCallback = std::function<bool(int)>.
internal delegate bool WidthCallback(int width);

// tabfind.h: TabFind. Class to find tab-stops and maintain the vectors_ list of tab vectors.
internal class TabFind : AlignedBlob
{
    // tabfind.h: kColumnWidthFactor. Pixel resolution of column width estimates.
    internal const int kColumnWidthFactor = 20;

    // tabfind.cpp: kTabRadiusFactor. Multiple of box size to search for initial gaps.
    private const int kTabRadiusFactor = 5;

    // tabfind.cpp: kMinVerticalSearch. Min multiple of height to search vertically when extrapolating.
    private const int kMinVerticalSearch = 3;

    // tabfind.cpp: kMaxVerticalSearch. Max multiple of height to search vertically when extrapolating.
    private const int kMaxVerticalSearch = 12;

    // tabfind.cpp: kMaxRaggedSearch. Max multiple of height to search for ragged tabs.
    private const int kMaxRaggedSearch = 25;

    // tabfind.cpp: kMinLinesInColumn. Minimum number of lines in a column width to make it interesting.
    private const int kMinLinesInColumn = 10;

    // tabfind.cpp: kMinColumnWidth. Minimum width of a column to be interesting.
    private const int kMinColumnWidth = 200;

    // tabfind.cpp: kMinFractionalLinesInColumn. Minimum fraction of total column lines for a column
    // to be interesting.
    private const double kMinFractionalLinesInColumn = 0.125;

    // tabfind.cpp: kAlignedFraction. Fraction of height used as alignment tolerance for aligned tabs.
    private const double kAlignedFraction = 0.03125;

    // tabfind.cpp: kMaxGutterWidthAbsolute. Maximum gutter width (in absolute inch) that we care about.
    private const double kMaxGutterWidthAbsolute = 2.00;

    // tabfind.cpp: kRaggedGutterMultiple. Multiplier of gridsize for min gutter width of
    // TT_MAYBE_RAGGED blobs.
    private const int kRaggedGutterMultiple = 5;

    // tabfind.cpp: kLineFragmentAspectRatio. Min aspect ratio of tall objects to be considered a
    // separator line.
    private const double kLineFragmentAspectRatio = 10.0;

    // tabfind.cpp: kMinEvaluatedTabs. Min number of points to accept after evaluation.
    private const int kMinEvaluatedTabs = 3;

    // tabfind.cpp: kCosMaxSkewAngle. Up to 30 degrees is allowed for rotations of diacritic blobs.
    private const double kCosMaxSkewAngle = 0.866025;

    // tabfind.h: vertical_skew_. Estimate of true vertical in this image.
    internal ICOORD vertical_skew_;

    // tabfind.h: resolution_. Of source image in pixels per inch.
    internal int resolution_;

    // tabfind.h: image_origin_. Top-left of image in deskewed coords.
    private ICOORD image_origin_;

    // tabfind.h: vectors_. List of rule line and tabstops.
    private readonly TabVector_LIST vectors_;

    // tabfind.h: v_it_. Iterator for searching vectors_.
    private readonly TabVector_IT v_it_;

    // tabfind.h: dead_vectors_. Separators and unpartnered tab vectors.
    private readonly TabVector_LIST dead_vectors_;

    // tabfind.h: column_widths_. List of commonly occurring width ranges with x=min and y=max.
    internal readonly ICOORDELT_LIST column_widths_;

    // tabfind.h: width_cb_. Callback to test an int for being a common width.
    private readonly WidthCallback width_cb_;

    // tabfind.h: left_tab_boxes_. Sets of bounding boxes that are candidate tab stops.
    private readonly List<BLOBNBOX> left_tab_boxes_ = new List<BLOBNBOX>();

    // tabfind.h: right_tab_boxes_. Sets of bounding boxes that are candidate tab stops.
    private readonly List<BLOBNBOX> right_tab_boxes_ = new List<BLOBNBOX>();

    // tabfind.cpp: TabFind::TabFind(int gridsize, const ICOORD &bleft, const ICOORD &tright,
    // TabVector_LIST *vlines, int vertical_x, int vertical_y, int resolution).
    internal TabFind(int gridsize, ICOORD bleft, ICOORD tright, TabVector_LIST vlines,
                     int vertical_x, int vertical_y, int resolution)
        : base(gridsize, bleft, tright)
    {
        resolution_ = resolution;
        image_origin_ = new ICOORD(0, (short)(tright.y() - 1));
        vectors_ = new TabVector_LIST();
        v_it_ = new TabVector_IT(vectors_);
        dead_vectors_ = new TabVector_LIST();
        column_widths_ = new ICOORDELT_LIST();
        v_it_.AddListAfter(vlines);
        SetVerticalSkewAndParallelize(vertical_x, vertical_y);
        width_cb_ = CommonWidth;
    }

    // ////////////// PUBLIC functions (mostly used by TabVector). //////////////

    // tabfind.cpp: TabFind::InsertBlobsToGrid. Insert a list of blobs into the given grid (not
    // necessarily this). See InsertBlob for the other arguments.
    internal void InsertBlobsToGrid(bool h_spread, bool v_spread, BLOBNBOX_LIST blobs,
                                    BBGrid<BLOBNBOX> grid)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            InsertBlob(h_spread, v_spread, blob, grid);
        }
    }

    // tabfind.cpp: TabFind::InsertBlob. Insert a single blob into the given grid (not necessarily
    // this). A side effect is that the left and right rule edges of the blob are set according to
    // the tab vectors in this (not grid).
    internal bool InsertBlob(bool h_spread, bool v_spread, BLOBNBOX blob, BBGrid<BLOBNBOX> grid)
    {
        TBOX box = blob.bounding_box();
        blob.set_left_rule(LeftEdgeForBox(box, false, false));
        blob.set_right_rule(RightEdgeForBox(box, false, false));
        blob.set_left_crossing_rule(LeftEdgeForBox(box, true, false));
        blob.set_right_crossing_rule(RightEdgeForBox(box, true, false));
        if (blob.joined_to_prev())
        {
            return false;
        }
        grid.InsertBBox(h_spread, v_spread, blob);
        return true;
    }

    // tabfind.cpp: TabFind::SetBlockRuleEdges. Calls SetBlobRuleEdges for all the blobs in the given
    // block.
    internal void SetBlockRuleEdges(TO_BLOCK block)
    {
        SetBlobRuleEdges(block.blobs);
        SetBlobRuleEdges(block.small_blobs);
        SetBlobRuleEdges(block.noise_blobs);
        SetBlobRuleEdges(block.large_blobs);
    }

    // tabfind.cpp: TabFind::SetBlobRuleEdges. Sets the left and right rule and crossing_rules for
    // the blobs in the given list by finding the next outermost tabvectors for each blob.
    internal void SetBlobRuleEdges(BLOBNBOX_LIST blobs)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX box = blob.bounding_box();
            blob.set_left_rule(LeftEdgeForBox(box, false, false));
            blob.set_right_rule(RightEdgeForBox(box, false, false));
            blob.set_left_crossing_rule(LeftEdgeForBox(box, true, false));
            blob.set_right_crossing_rule(RightEdgeForBox(box, true, false));
        }
    }

    // tabfind.cpp: TabFind::GutterWidth. Returns the gutter width of the given TabVector between the
    // given y limits. Also returns x-shift to be added to the vector to clear any intersecting
    // blobs. The shift is deducted from the returned gutter.
    internal int GutterWidth(int bottom_y, int top_y, TabVector v, bool ignore_unmergeables,
                             int max_gutter_width, out int required_shift)
    {
        bool right_to_left = v.IsLeftTab();
        int bottom_x = v.XAtY(bottom_y);
        int top_x = v.XAtY(top_y);
        int start_x = right_to_left ? Math.Max(top_x, bottom_x) : Math.Min(top_x, bottom_x);
        GridSearch<BLOBNBOX> sidesearch = new GridSearch<BLOBNBOX>(this);
        sidesearch.StartSideSearch(start_x, bottom_y, top_y);
        int min_gap = max_gutter_width;
        required_shift = 0;
        BLOBNBOX? blob;
        while ((blob = sidesearch.NextSideSearch(right_to_left)) != null)
        {
            TBOX box = blob.bounding_box();
            if (box.bottom() >= top_y || box.top() <= bottom_y)
            {
                continue; // Doesn't overlap enough.
            }
            if (box.height() >= gridsize() * 2 && box.height() > box.width() * kLineFragmentAspectRatio)
            {
                // Skip likely separator line residue.
                continue;
            }
            if (ignore_unmergeables && BLOBNBOX.UnMergeableType(blob.region_type()))
            {
                continue; // Skip non-text if required.
            }
            int mid_y = (box.bottom() + box.top()) / 2;
            // We use the x at the mid-y so that the required_shift guarantees
            // to clear all the blobs on the tab-stop. If we use the min/max
            // of x at top/bottom of the blob, then exactness would be required,
            // which is not a good thing.
            int tab_x = v.XAtY(mid_y);
            int gap;
            if (right_to_left)
            {
                gap = tab_x - box.right();
                if (gap < 0 && box.left() - tab_x < required_shift)
                {
                    required_shift = box.left() - tab_x;
                }
            }
            else
            {
                gap = box.left() - tab_x;
                if (gap < 0 && box.right() - tab_x > required_shift)
                {
                    required_shift = box.right() - tab_x;
                }
            }
            if (gap > 0 && gap < min_gap)
            {
                min_gap = gap;
            }
        }
        // Result may be negative, in which case,  this is a really bad tabstop.
        return min_gap - Math.Abs(required_shift);
    }

    // tabfind.cpp: TabFind::GutterWidthAndNeighbourGap. Find the gutter width and distance to inner
    // neighbour for the given blob.
    internal void GutterWidthAndNeighbourGap(int tab_x, int max_gutter, bool left, BLOBNBOX bbox,
                                             out int gutter_width, out int neighbour_gap)
    {
        TBOX box = bbox.bounding_box();
        // The gutter and internal sides of the box.
        int gutter_x = left ? box.left() : box.right();
        int internal_x = left ? box.right() : box.left();
        // On ragged edges, the gutter side of the box is away from the tabstop.
        int tab_gap = left ? gutter_x - tab_x : tab_x - gutter_x;
        gutter_width = max_gutter;
        // If the box is away from the tabstop, we need to increase
        // the allowed gutter width.
        if (tab_gap > 0)
        {
            gutter_width += tab_gap;
        }
        // Find the nearest blob on the outside of the column.
        BLOBNBOX? gutter_bbox = AdjacentBlob(bbox, left, bbox.flow() == BlobTextFlowType.BTFT_TEXT_ON_IMAGE, 0.0,
                                             gutter_width, box.top(), box.bottom());
        if (gutter_bbox != null)
        {
            TBOX gutter_box = gutter_bbox.bounding_box();
            gutter_width = left ? tab_x - gutter_box.right() : gutter_box.left() - tab_x;
        }
        if (gutter_width >= max_gutter)
        {
            // If there is no box because a tab was in the way, get the tab coord.
            TBOX gutter_box = box;
            if (left)
            {
                gutter_box.set_left(tab_x - max_gutter - 1);
                gutter_box.set_right(tab_x - max_gutter);
                int tab_gutter = RightEdgeForBox(gutter_box, true, false);
                if (tab_gutter < tab_x - 1)
                {
                    gutter_width = tab_x - tab_gutter;
                }
            }
            else
            {
                gutter_box.set_left(tab_x + max_gutter);
                gutter_box.set_right(tab_x + max_gutter + 1);
                int tab_gutter = LeftEdgeForBox(gutter_box, true, false);
                if (tab_gutter > tab_x + 1)
                {
                    gutter_width = tab_gutter - tab_x;
                }
            }
        }
        if (gutter_width > max_gutter)
        {
            gutter_width = max_gutter;
        }
        // Now look for a neighbour on the inside.
        BLOBNBOX? neighbour = AdjacentBlob(bbox, !left, bbox.flow() == BlobTextFlowType.BTFT_TEXT_ON_IMAGE, 0.0,
                                           gutter_width, box.top(), box.bottom());
        int neighbour_edge = left ? RightEdgeForBox(box, true, false) : LeftEdgeForBox(box, true, false);
        if (neighbour != null)
        {
            TBOX n_box = neighbour.bounding_box();
            if (left && n_box.left() < neighbour_edge)
            {
                neighbour_edge = n_box.left();
            }
            else if (!left && n_box.right() > neighbour_edge)
            {
                neighbour_edge = n_box.right();
            }
        }
        neighbour_gap = left ? neighbour_edge - internal_x : internal_x - neighbour_edge;
    }

    // tabfind.cpp: TabFind::RightEdgeForBox. Return the x-coord that corresponds to the right edge
    // for the given box. If there is a rule line to the right that vertically overlaps it, then
    // return the x-coord of the rule line, otherwise return the right edge of the page.
    internal int RightEdgeForBox(TBOX box, bool crossing, bool extended)
    {
        TabVector? v = RightTabForBox(box, crossing, extended);
        return v == null ? tright().x() : v.XAtY((box.top() + box.bottom()) / 2);
    }

    // tabfind.cpp: TabFind::LeftEdgeForBox. As RightEdgeForBox, but finds the left Edge instead.
    internal int LeftEdgeForBox(TBOX box, bool crossing, bool extended)
    {
        TabVector? v = LeftTabForBox(box, crossing, extended);
        return v == null ? bleft().x() : v.XAtY((box.top() + box.bottom()) / 2);
    }

    // tabfind.cpp: TabFind::RightTabForBox. Return the TabVector that corresponds to the right edge
    // for the given box. The sort-key margin argument is the same as upstream: vectors are sorted
    // by their perpendicular distance from the mean vertical, so the search runs with a margin.
    internal TabVector? RightTabForBox(TBOX box, bool crossing, bool extended)
    {
        if (v_it_.Empty())
        {
            return null;
        }
        int top_y = box.top();
        int bottom_y = box.bottom();
        int mid_y = (top_y + bottom_y) / 2;
        int right = crossing ? (box.left() + box.right()) / 2 : box.right();
        int min_key;
        int max_key;
        SetupTabSearch(right, mid_y, out min_key, out max_key);
        // Position the iterator at the first TabVector with sort_key >= min_key.
        while (!v_it_.AtFirst() && v_it_.Data().sort_key() >= min_key)
        {
            v_it_.Backward();
        }
        while (!v_it_.AtLast() && v_it_.Data().sort_key() < min_key)
        {
            v_it_.Forward();
        }
        // Find the leftmost tab vector that overlaps and has XAtY(mid_y) >= right.
        TabVector? best_v = null;
        int best_x = -1;
        int key_limit = -1;
        do
        {
            TabVector v = v_it_.Data();
            int x = v.XAtY(mid_y);
            if (x >= right && (v.VOverlap(top_y, bottom_y) > 0 ||
                               (extended && v.ExtendedOverlap(top_y, bottom_y) > 0)))
            {
                if (best_v == null || x < best_x)
                {
                    best_v = v;
                    best_x = x;
                    // We can guarantee that no better vector can be found if the
                    // sort key exceeds that of the best by max_key - min_key.
                    key_limit = v.sort_key() + max_key - min_key;
                }
            }
            // Break when the search is done to avoid wrapping the iterator and
            // thereby potentially slowing the next search.
            if (v_it_.AtLast() || (best_v != null && v.sort_key() > key_limit))
            {
                break; // Prevent restarting list for next call.
            }
            v_it_.Forward();
        }
        while (!v_it_.AtFirst());
        return best_v;
    }

    // tabfind.cpp: TabFind::LeftTabForBox. As RightTabForBox, but finds the left TabVector instead.
    internal TabVector? LeftTabForBox(TBOX box, bool crossing, bool extended)
    {
        if (v_it_.Empty())
        {
            return null;
        }
        int top_y = box.top();
        int bottom_y = box.bottom();
        int mid_y = (top_y + bottom_y) / 2;
        int left = crossing ? (box.left() + box.right()) / 2 : box.left();
        int min_key;
        int max_key;
        SetupTabSearch(left, mid_y, out min_key, out max_key);
        // Position the iterator at the last TabVector with sort_key <= max_key.
        while (!v_it_.AtLast() && v_it_.Data().sort_key() <= max_key)
        {
            v_it_.Forward();
        }
        while (!v_it_.AtFirst() && v_it_.Data().sort_key() > max_key)
        {
            v_it_.Backward();
        }
        // Find the rightmost tab vector that overlaps and has XAtY(mid_y) <= left.
        TabVector? best_v = null;
        int best_x = -1;
        int key_limit = -1;
        do
        {
            TabVector v = v_it_.Data();
            int x = v.XAtY(mid_y);
            if (x <= left && (v.VOverlap(top_y, bottom_y) > 0 ||
                              (extended && v.ExtendedOverlap(top_y, bottom_y) > 0)))
            {
                if (best_v == null || x > best_x)
                {
                    best_v = v;
                    best_x = x;
                    // We can guarantee that no better vector can be found if the
                    // sort key is less than that of the best by max_key - min_key.
                    key_limit = v.sort_key() - (max_key - min_key);
                }
            }
            // Break when the search is done to avoid wrapping the iterator and
            // thereby potentially slowing the next search.
            if (v_it_.AtFirst() || (best_v != null && v.sort_key() < key_limit))
            {
                break; // Prevent restarting list for next call.
            }
            v_it_.Backward();
        }
        while (!v_it_.AtLast());
        return best_v;
    }

    // tabfind.cpp: TabFind::CommonWidth. Return true if the given width is close to one of the
    // common widths in column_widths_.
    internal bool CommonWidth(int width)
    {
        width /= kColumnWidthFactor;
        ICOORDELT_IT it = new ICOORDELT_IT(column_widths_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ICOORDELT w = it.Data();
            if (w.x() - 1 <= width && width <= w.y() + 1)
            {
                return true;
            }
        }
        return false;
    }

    // tabfind.cpp: TabFind::WithinTestRegion. Debug regions are not supported, so this is always false.
    // The new keyword hides AlignedBlob::WithinTestRegion, which has the same result.
    internal new static bool WithinTestRegion(int debug_level, int xcoord, int ycoord)
    {
        return false;
    }

    // tabfind.cpp: TabFind::DifferentSizes. Return true if the sizes are more than a factor of 2
    // different.
    internal static bool DifferentSizes(int size1, int size2)
    {
        return size1 > size2 * 2 || size2 > size1 * 2;
    }

    // tabfind.cpp: TabFind::VeryDifferentSizes. Return true if the sizes are more than a factor of 5
    // different.
    internal static bool VeryDifferentSizes(int size1, int size2)
    {
        return size1 > size2 * 5 || size2 > size1 * 5;
    }

    // tabfind.h: TabFind::WidthCB. Return a callback for testing CommonWidth.
    internal WidthCallback WidthCB()
    {
        return width_cb_;
    }

    // tabfind.h: TabFind::image_origin. Return the coords at which to draw the image backdrop.
    internal ICOORD image_origin()
    {
        return image_origin_;
    }

    // tabfind.h: TabFind::vectors. Accessor for vectors_.
    internal TabVector_LIST vectors()
    {
        return vectors_;
    }

    // tabfind.h: TabFind::dead_vectors. Accessor for dead_vectors_.
    internal TabVector_LIST dead_vectors()
    {
        return dead_vectors_;
    }

    // ////////////// PROTECTED functions (used by ColumnFinder). //////////////

    // tabfind.cpp: TabFind::FindTabVectors. Top-level function to find TabVectors in an input page
    // block. Returns false if the detected skew angle is impossible. Applies the detected skew angle
    // to deskew the tabs, blobs and part_grid.
    internal bool FindTabVectors(TabVector_LIST hlines, BLOBNBOX_LIST image_blobs, TO_BLOCK block,
                                 int min_gutter_width, double tabfind_aligned_gap_fraction,
                                 ColPartitionGrid part_grid, ref FCOORD deskew, ref FCOORD reskew)
    {
        FindInitialTabVectors(image_blobs, min_gutter_width, tabfind_aligned_gap_fraction, block);
        ComputeColumnWidths(part_grid);
        TabVector.MergeSimilarTabVectors(vertical_skew_, vectors_, this);
        SortVectors();
        CleanupTabs();
        if (!Deskew(hlines, image_blobs, block, ref deskew, ref reskew))
        {
            return false; // Skew angle is too large.
        }
        part_grid.Deskew(deskew);
        ApplyTabConstraints();
        return true;
    }

    // tabfind.cpp: TabFind::DontFindTabVectors. Top-level function to not find TabVectors in an
    // input page block, but setup for single column mode.
    internal void DontFindTabVectors(BLOBNBOX_LIST image_blobs, TO_BLOCK block, ref FCOORD deskew,
                                     ref FCOORD reskew)
    {
        InsertBlobsToGrid(false, false, image_blobs, this);
        InsertBlobsToGrid(true, false, block.blobs, this);
        deskew.set_x(1.0f);
        deskew.set_y(0.0f);
        reskew.set_x(1.0f);
        reskew.set_y(0.0f);
    }

    // tabfind.cpp: TabFind::TidyBlobs. Cleans up the lists of blobs in the block ready for use by
    // TabFind. Large blobs that look like text are moved to the main blobs list. Main blobs that are
    // superseded by the image blobs are deleted.
    internal void TidyBlobs(TO_BLOCK block)
    {
        BLOBNBOX_IT large_it = new BLOBNBOX_IT(block.large_blobs);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        for (large_it.MarkCyclePt(); !large_it.CycledList(); large_it.Forward())
        {
            BLOBNBOX large_blob = large_it.Data();
            if (large_blob.owner() != null)
            {
                blob_it.AddToEnd(large_it.Extract()!);
            }
        }
        block.DeleteUnownedNoise();
    }

    // tabfind.cpp: TabFind::SetupTabSearch. Helper function to setup search limits for *TabForBox.
    private void SetupTabSearch(int x, int y, out int min_key, out int max_key)
    {
        int key1 = TabVector.SortKey(vertical_skew_, x, (y + tright().y()) / 2);
        int key2 = TabVector.SortKey(vertical_skew_, x, (y + bleft().y()) / 2);
        min_key = Math.Min(key1, key2);
        max_key = Math.Max(key1, key2);
    }

    // tabfind.cpp: TabFind::FindInitialTabVectors. First part of FindTabVectors, which may be used
    // twice if the text is mostly of vertical alignment.
    internal void FindInitialTabVectors(BLOBNBOX_LIST? image_blobs, int min_gutter_width,
                                        double tabfind_aligned_gap_fraction, TO_BLOCK block)
    {
        // Prepare the grid.
        if (image_blobs != null)
        {
            InsertBlobsToGrid(true, false, image_blobs, this);
        }
        InsertBlobsToGrid(true, false, block.blobs, this);
        FindTabBoxes(min_gutter_width, tabfind_aligned_gap_fraction);
        FindAllTabVectors(min_gutter_width);
        TabVector.MergeSimilarTabVectors(vertical_skew_, vectors_, this);
        SortVectors();
        EvaluateTabs();
        MarkVerticalText();
    }

    // tabfind.cpp: TabFind::RotateBlobList. Apply the given rotation to the given list of blobs.
    internal static void RotateBlobList(FCOORD rotation, BLOBNBOX_LIST blobs)
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().rotate_box(rotation);
        }
    }

    // tabfind.cpp: TabFind::ResetForVerticalText. Flip the vertical and horizontal lines and rotate
    // the grid ready for working on the rotated image. This also makes parameter adjustments for
    // FindInitialTabVectors().
    internal void ResetForVerticalText(FCOORD rotate, TabVector_LIST horizontal_lines,
                                       ref int min_gutter_width)
    {
        // Rotate the horizontal and vertical vectors and swap them over.
        // Only the separators are kept and rotated; other tabs are used
        // to estimate the gutter width then thrown away.
        TabVector_LIST ex_verticals = new TabVector_LIST();
        TabVector_IT ex_v_it = new TabVector_IT(ex_verticals);
        TabVector_LIST vlines = new TabVector_LIST();
        TabVector_IT v_it = new TabVector_IT(vlines);
        while (!v_it_.Empty())
        {
            TabVector v = v_it_.Extract()!;
            if (v.IsSeparator())
            {
                v.Rotate(rotate);
                ex_v_it.AddAfterThenMove(v);
            }
            else
            {
                v_it.AddAfterThenMove(v);
            }
            v_it_.Forward();
        }
        // Adjust the min gutter width for better tabbox selection
        // in 2nd call to FindInitialTabVectors().
        int median_gutter = FindMedianGutterWidth(vlines);
        if (median_gutter > min_gutter_width)
        {
            min_gutter_width = median_gutter;
        }
        TabVector_IT h_it = new TabVector_IT(horizontal_lines);
        for (h_it.MarkCyclePt(); !h_it.CycledList(); h_it.Forward())
        {
            TabVector h = h_it.Data();
            h.Rotate(rotate);
        }
        v_it_.AddListAfter(horizontal_lines);
        v_it_.MoveToFirst();
        h_it.SetToList(horizontal_lines);
        h_it.AddListAfter(ex_verticals);
        // Rebuild the grid to the new size.
        TBOX grid_box = new TBOX(bleft(), tright());
        grid_box.rotate_large(rotate);
        Init(gridsize(), grid_box.botleft(), grid_box.topright());
    }

    // tabfind.cpp: TabFind::Reset. Clear the grid and get rid of the tab vectors, but not separators,
    // ready to start again.
    internal void Reset()
    {
        v_it_.MoveToFirst();
        for (v_it_.MarkCyclePt(); !v_it_.CycledList(); v_it_.Forward())
        {
            if (!v_it_.Data().IsSeparator())
            {
                v_it_.Extract();
            }
        }
        Clear();
    }

    // tabfind.cpp: TabFind::ReflectInYAxis. Reflect the separator tab vectors and the grids in the
    // y-axis. Can only be called after Reset!
    internal void ReflectInYAxis()
    {
        TabVector_LIST temp_list = new TabVector_LIST();
        TabVector_IT temp_it = new TabVector_IT(temp_list);
        v_it_.MoveToFirst();
        // The TabVector list only contains vertical lines, but they need to be
        // reflected and the list needs to be reversed, so they are still in
        // sort_key order.
        while (!v_it_.Empty())
        {
            TabVector v = v_it_.Extract()!;
            v_it_.Forward();
            v.ReflectInYAxis();
            temp_it.AddBeforeThenMove(v);
        }
        v_it_.AddListAfter(temp_list);
        v_it_.MoveToFirst();
        // Reset this grid with reflected bounding boxes.
        TBOX grid_box = new TBOX(bleft(), tright());
        int tmp = grid_box.left();
        grid_box.set_left(-grid_box.right());
        grid_box.set_right(-tmp);
        Init(gridsize(), grid_box.botleft(), grid_box.topright());
    }

    // ////////////// PRIVATE CODE. //////////////

    // tabfind.cpp: TabFind::FindTabBoxes. For each box in the grid, decide whether it is a candidate
    // tab-stop, and if so add it to the left/right tab boxes.
    private void FindTabBoxes(int min_gutter_width, double tabfind_aligned_gap_fraction)
    {
        left_tab_boxes_.Clear();
        right_tab_boxes_.Clear();
        // For every bbox in the grid, determine whether it uses a tab on an edge.
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        gsearch.StartFullSearch();
        BLOBNBOX? bbox;
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            if (TestBoxForTabs(bbox, min_gutter_width, tabfind_aligned_gap_fraction))
            {
                // If it is any kind of tab, insert it into the vectors.
                if (bbox.left_tab_type() != TabType.TT_NONE)
                {
                    left_tab_boxes_.Add(bbox);
                }
                if (bbox.right_tab_type() != TabType.TT_NONE)
                {
                    right_tab_boxes_.Add(bbox);
                }
            }
        }
        // Sort left tabs by left and right by right to see the outermost one first
        // on a ragged tab.
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(left_tab_boxes_),
                           (p1, p2) => BBGridSorts.StdSortByBoxLeft(p1, p2));
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(right_tab_boxes_),
                           (p1, p2) => BBGridSorts.StdSortRightToLeft(p1, p2));
    }

    // tabfind.cpp: TabFind::TestBoxForTabs. Return true if this box looks like a candidate tab stop,
    // and set the appropriate tab type(s) to TT_UNCONFIRMED.
    private bool TestBoxForTabs(BLOBNBOX bbox, int min_gutter_width, double tabfind_aligned_gap_fraction)
    {
        GridSearch<BLOBNBOX> radsearch = new GridSearch<BLOBNBOX>(this);
        TBOX box = bbox.bounding_box();
        // If there are separator lines, get the column edges.
        int left_column_edge = bbox.left_rule();
        int right_column_edge = bbox.right_rule();
        // The edges of the bounding box of the blob being processed.
        int left_x = box.left();
        int right_x = box.right();
        int top_y = box.top();
        int bottom_y = box.bottom();
        int height = box.height();
        // Compute a search radius based on a multiple of the height.
        int radius = (height * kTabRadiusFactor + gridsize() - 1) / gridsize();
        radsearch.StartRadSearch((left_x + right_x) / 2, (top_y + bottom_y) / 2, radius);
        // In Vertical Page mode, once we have an estimate of the vertical line
        // spacing, the minimum amount of gutter space before a possible tab is
        // increased under the assumption that column partition is always larger
        // than line spacing.
        int min_spacing = (int)(height * tabfind_aligned_gap_fraction);
        if (min_gutter_width > min_spacing)
        {
            min_spacing = min_gutter_width;
        }
        int min_ragged_gutter = kRaggedGutterMultiple * gridsize();
        if (min_gutter_width > min_ragged_gutter)
        {
            min_ragged_gutter = min_gutter_width;
        }
        int target_right = left_x - min_spacing;
        int target_left = right_x + min_spacing;
        // We will be evaluating whether the left edge could be a left tab, and
        // whether the right edge could be a right tab.
        // A box can be a tab if its bool is_(left/right)_tab remains true, meaning
        // that no blobs have been found in the gutter during the radial search.
        //
        // A box can also be a tab if there are objects in the gutter only above
        // or only below, and there are aligned objects on the opposite side, but
        // not too many unaligned objects. The maybe_(left/right)_tab_up counts
        // aligned objects above and negatively counts unaligned objects above,
        // and is set to -INT32_MAX if a gutter object is found above.
        // The other 3 maybe ints work similarly for the other sides.
        // These conditions are very strict, to minimize false positives, and really
        // only aligned tabs and outermost ragged tab blobs will qualify, so we
        // also have maybe_ragged_left/right with less stringent rules.
        // A blob that is maybe_ragged_left/right will be further qualified later,
        // using the min_ragged_gutter.
        bool is_left_tab = true;
        bool is_right_tab = true;
        bool maybe_ragged_left = true;
        bool maybe_ragged_right = true;
        int maybe_left_tab_up = 0;
        int maybe_right_tab_up = 0;
        int maybe_left_tab_down = 0;
        int maybe_right_tab_down = 0;
        if (bbox.leader_on_left())
        {
            is_left_tab = false;
            maybe_ragged_left = false;
            maybe_left_tab_up = -int.MaxValue;
            maybe_left_tab_down = -int.MaxValue;
        }
        if (bbox.leader_on_right())
        {
            is_right_tab = false;
            maybe_ragged_right = false;
            maybe_right_tab_up = -int.MaxValue;
            maybe_right_tab_down = -int.MaxValue;
        }
        int alignment_tolerance = (int)(resolution_ * kAlignedFraction);
        BLOBNBOX? neighbour;
        while ((neighbour = radsearch.NextRadSearch()) != null)
        {
            if (neighbour == bbox)
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            int n_left = nbox.left();
            int n_right = nbox.right();
            // If the neighbouring blob is the wrong side of a separator line, then it
            // "doesn't exist" as far as we are concerned.
            if (n_right > right_column_edge || n_left < left_column_edge ||
                left_x < neighbour.left_rule() || right_x > neighbour.right_rule())
            {
                continue; // Separator line in the way.
            }
            int n_mid_x = (n_left + n_right) / 2;
            int n_mid_y = (nbox.top() + nbox.bottom()) / 2;
            if (n_mid_x <= left_x && n_right >= target_right)
            {
                is_left_tab = false;
                if (n_mid_y < top_y)
                {
                    maybe_left_tab_down = -int.MaxValue;
                }
                if (n_mid_y > bottom_y)
                {
                    maybe_left_tab_up = -int.MaxValue;
                }
            }
            else if (NearlyEqual(left_x, n_left, alignment_tolerance))
            {
                if (n_mid_y > top_y && maybe_left_tab_up > -int.MaxValue)
                {
                    ++maybe_left_tab_up;
                }
                if (n_mid_y < bottom_y && maybe_left_tab_down > -int.MaxValue)
                {
                    ++maybe_left_tab_down;
                }
            }
            else if (n_left < left_x && n_right >= left_x)
            {
                // Overlaps but not aligned so negative points on a maybe.
                if (n_mid_y > top_y && maybe_left_tab_up > -int.MaxValue)
                {
                    --maybe_left_tab_up;
                }
                if (n_mid_y < bottom_y && maybe_left_tab_down > -int.MaxValue)
                {
                    --maybe_left_tab_down;
                }
            }
            if (n_left < left_x && nbox.y_overlap(box) && n_right >= target_right)
            {
                maybe_ragged_left = false;
            }
            if (n_mid_x >= right_x && n_left <= target_left)
            {
                is_right_tab = false;
                if (n_mid_y < top_y)
                {
                    maybe_right_tab_down = -int.MaxValue;
                }
                if (n_mid_y > bottom_y)
                {
                    maybe_right_tab_up = -int.MaxValue;
                }
            }
            else if (NearlyEqual(right_x, n_right, alignment_tolerance))
            {
                if (n_mid_y > top_y && maybe_right_tab_up > -int.MaxValue)
                {
                    ++maybe_right_tab_up;
                }
                if (n_mid_y < bottom_y && maybe_right_tab_down > -int.MaxValue)
                {
                    ++maybe_right_tab_down;
                }
            }
            else if (n_right > right_x && n_left <= right_x)
            {
                // Overlaps but not aligned so negative points on a maybe.
                if (n_mid_y > top_y && maybe_right_tab_up > -int.MaxValue)
                {
                    --maybe_right_tab_up;
                }
                if (n_mid_y < bottom_y && maybe_right_tab_down > -int.MaxValue)
                {
                    --maybe_right_tab_down;
                }
            }
            if (n_right > right_x && nbox.y_overlap(box) && n_left <= target_left)
            {
                maybe_ragged_right = false;
            }
            if (maybe_left_tab_down == -int.MaxValue && maybe_left_tab_up == -int.MaxValue &&
                maybe_right_tab_down == -int.MaxValue && maybe_right_tab_up == -int.MaxValue)
            {
                break;
            }
        }
        if (is_left_tab || maybe_left_tab_up > 1 || maybe_left_tab_down > 1)
        {
            bbox.set_left_tab_type(TabType.TT_MAYBE_ALIGNED);
        }
        else if (maybe_ragged_left && ConfirmRaggedLeft(bbox, min_ragged_gutter))
        {
            bbox.set_left_tab_type(TabType.TT_MAYBE_RAGGED);
        }
        else
        {
            bbox.set_left_tab_type(TabType.TT_NONE);
        }
        if (is_right_tab || maybe_right_tab_up > 1 || maybe_right_tab_down > 1)
        {
            bbox.set_right_tab_type(TabType.TT_MAYBE_ALIGNED);
        }
        else if (maybe_ragged_right && ConfirmRaggedRight(bbox, min_ragged_gutter))
        {
            bbox.set_right_tab_type(TabType.TT_MAYBE_RAGGED);
        }
        else
        {
            bbox.set_right_tab_type(TabType.TT_NONE);
        }
        return bbox.left_tab_type() != TabType.TT_NONE || bbox.right_tab_type() != TabType.TT_NONE;
    }

    // tabfind.cpp: TabFind::ConfirmRaggedLeft. Returns true if there is nothing in the rectangle of
    // width min_gutter to the left of bbox.
    private bool ConfirmRaggedLeft(BLOBNBOX bbox, int min_gutter)
    {
        TBOX search_box = bbox.bounding_box();
        search_box.set_right(search_box.left());
        search_box.set_left(search_box.left() - min_gutter);
        return NothingYOverlapsInBox(search_box, bbox.bounding_box());
    }

    // tabfind.cpp: TabFind::ConfirmRaggedRight. Returns true if there is nothing in the rectangle of
    // width min_gutter to the right of bbox.
    private bool ConfirmRaggedRight(BLOBNBOX bbox, int min_gutter)
    {
        TBOX search_box = bbox.bounding_box();
        search_box.set_left(search_box.right());
        search_box.set_right(search_box.right() + min_gutter);
        return NothingYOverlapsInBox(search_box, bbox.bounding_box());
    }

    // tabfind.cpp: TabFind::NothingYOverlapsInBox. Returns true if there is nothing in the given
    // search_box that vertically overlaps target_box other than target_box itself.
    private bool NothingYOverlapsInBox(TBOX search_box, TBOX target_box)
    {
        GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(this);
        rsearch.StartRectSearch(search_box);
        BLOBNBOX? blob;
        while ((blob = rsearch.NextRectSearch()) != null)
        {
            TBOX box = blob.bounding_box();
            if (box.y_overlap(target_box) && !(box == target_box))
            {
                return false;
            }
        }
        return true;
    }

    // tabfind.cpp: TabFind::FindAllTabVectors. Fills the list of TabVector with the tabstops found in
    // the grid, and estimates the logical vertical direction.
    private void FindAllTabVectors(int min_gutter_width)
    {
        // A list of vectors that will be created in estimating the skew.
        TabVector_LIST dummy_vectors = new TabVector_LIST();
        // An estimate of the vertical direction, revised as more lines are added.
        int vertical_x = 0;
        int vertical_y = 1;
        // Find an estimate of the vertical direction by finding some tab vectors.
        // Slowly up the search size until we get some vectors.
        for (int search_size = kMinVerticalSearch; search_size < kMaxVerticalSearch;
             search_size += kMinVerticalSearch)
        {
            int vector_count = FindTabVectors(search_size, TabAlignment.TA_LEFT_ALIGNED, min_gutter_width,
                                              dummy_vectors, ref vertical_x, ref vertical_y);
            vector_count += FindTabVectors(search_size, TabAlignment.TA_RIGHT_ALIGNED, min_gutter_width,
                                           dummy_vectors, ref vertical_x, ref vertical_y);
            if (vector_count > 0)
            {
                break;
            }
        }
        // Get rid of the test vectors and reset the types of the tabs.
        dummy_vectors.ShallowClear();
        foreach (BLOBNBOX bbox in left_tab_boxes_)
        {
            if (bbox.left_tab_type() == TabType.TT_CONFIRMED)
            {
                bbox.set_left_tab_type(TabType.TT_MAYBE_ALIGNED);
            }
        }
        foreach (BLOBNBOX bbox in right_tab_boxes_)
        {
            if (bbox.right_tab_type() == TabType.TT_CONFIRMED)
            {
                bbox.set_right_tab_type(TabType.TT_MAYBE_ALIGNED);
            }
        }
        // Now do the real thing ,but keep the vectors in the dummy_vectors list
        // until they are all done, so we don't get the tab vectors confused with
        // the rule line vectors.
        FindTabVectors(kMaxVerticalSearch, TabAlignment.TA_LEFT_ALIGNED, min_gutter_width, dummy_vectors,
                       ref vertical_x, ref vertical_y);
        FindTabVectors(kMaxVerticalSearch, TabAlignment.TA_RIGHT_ALIGNED, min_gutter_width, dummy_vectors,
                       ref vertical_x, ref vertical_y);
        FindTabVectors(kMaxRaggedSearch, TabAlignment.TA_LEFT_RAGGED, min_gutter_width, dummy_vectors,
                       ref vertical_x, ref vertical_y);
        FindTabVectors(kMaxRaggedSearch, TabAlignment.TA_RIGHT_RAGGED, min_gutter_width, dummy_vectors,
                       ref vertical_x, ref vertical_y);
        // Now add the vectors to the vectors_ list.
        TabVector_IT v_it = new TabVector_IT(vectors_);
        v_it.AddListAfter(dummy_vectors);
        // Now use the summed (mean) vertical vector as the direction for everything.
        SetVerticalSkewAndParallelize(vertical_x, vertical_y);
    }

    // tabfind.cpp: TabFind::FindTabVectors (helper). Finds the vectors of a particular type.
    private int FindTabVectors(int search_size_multiple, TabAlignment alignment, int min_gutter_width,
                               TabVector_LIST vectors, ref int vertical_x, ref int vertical_y)
    {
        TabVector_IT vector_it = new TabVector_IT(vectors);
        int vector_count = 0;
        // Search the right or left tab boxes, looking for tab vectors.
        bool right = alignment == TabAlignment.TA_RIGHT_ALIGNED || alignment == TabAlignment.TA_RIGHT_RAGGED;
        List<BLOBNBOX> boxes = right ? right_tab_boxes_ : left_tab_boxes_;
        foreach (BLOBNBOX bbox in boxes)
        {
            if ((!right && bbox.left_tab_type() == TabType.TT_MAYBE_ALIGNED) ||
                (right && bbox.right_tab_type() == TabType.TT_MAYBE_ALIGNED))
            {
                TabVector? vector = FindTabVector(search_size_multiple, min_gutter_width, alignment, bbox,
                                                  ref vertical_x, ref vertical_y);
                if (vector != null)
                {
                    ++vector_count;
                    vector_it.AddToEnd(vector);
                }
            }
        }
        return vector_count;
    }

    // tabfind.cpp: TabFind::FindTabVector. Finds a vector corresponding to a tabstop running through
    // the given box of the given alignment type. search_size_multiple is a multiple of height used
    // to control the size of the search. vertical_x and y are updated with an estimate of the real
    // vertical direction. (skew finding.) Returns null if no decent tabstop can be found.
    private TabVector? FindTabVector(int search_size_multiple, int min_gutter_width, TabAlignment alignment,
                                     BLOBNBOX bbox, ref int vertical_x, ref int vertical_y)
    {
        int height = Math.Max((int)bbox.bounding_box().height(), gridsize());
        AlignedBlobParams align_params = new AlignedBlobParams(vertical_x, vertical_y, height, search_size_multiple,
                                                               min_gutter_width, resolution_, alignment);
        // FindVerticalAlignment is in the parent (AlignedBlob) class.
        return FindVerticalAlignment(align_params, bbox, ref vertical_x, ref vertical_y);
    }

    // tabfind.cpp: TabFind::SetVerticalSkewAndParallelize. Set the vertical_skew_ member from the
    // given vector and refit all vectors parallel to the skew vector.
    private void SetVerticalSkewAndParallelize(int vertical_x, int vertical_y)
    {
        // Fit the vertical vector into an ICOORD, which is 16 bit.
        vertical_skew_.set_with_shrink(vertical_x, vertical_y);
        v_it_.SetToList(vectors_);
        for (v_it_.MarkCyclePt(); !v_it_.CycledList(); v_it_.Forward())
        {
            TabVector v = v_it_.Data();
            v.Fit(vertical_skew_, true);
        }
        // Now sort the vectors as their direction has potentially changed.
        SortVectors();
    }

    // tabfind.cpp: TabFind::SortVectors. Sort all the current vectors using the vertical_skew_
    // vector.
    private void SortVectors()
    {
        vectors_.Sort(TabVector.SortVectorsByKey);
        v_it_.SetToList(vectors_);
    }

    // tabfind.cpp: TabFind::EvaluateTabs. Evaluate all the current tab vectors.
    private void EvaluateTabs()
    {
        TabVector_IT rule_it = new TabVector_IT(vectors_);
        for (rule_it.MarkCyclePt(); !rule_it.CycledList(); rule_it.Forward())
        {
            TabVector tab = rule_it.Data();
            if (!tab.IsSeparator())
            {
                tab.Evaluate(vertical_skew_, this);
                if (tab.BoxCount() < kMinEvaluatedTabs)
                {
                    rule_it.Extract();
                    v_it_.SetToList(vectors_);
                }
            }
        }
    }

    // tabfind.cpp: TabFind::ComputeColumnWidths. Trace textlines from one side to the other of each
    // tab vector, saving the most frequent column widths found in a list so that a given width can
    // be tested for being a common width with a simple callback function.
    internal void ComputeColumnWidths(ColPartitionGrid part_grid)
    {
        // Accumulate column sections into a STATS
        int col_widths_size = (tright().x() - bleft().x()) / kColumnWidthFactor;
        STATS col_widths = new STATS(0, col_widths_size);
        ApplyPartitionsToColumnWidths(part_grid, col_widths);
        // Now make a list of column widths.
        MakeColumnWidths(col_widths_size, col_widths);
        // Turn the column width into a range.
        ApplyPartitionsToColumnWidths(part_grid, null);
    }

    // tabfind.cpp: TabFind::ApplyPartitionsToColumnWidths. Finds column width and:
    //   if col_widths is not null (pass1):
    //     pair-up tab vectors with existing ColPartitions and accumulate widths.
    //   else (pass2):
    //     find the largest real partition width for each recorded column width,
    //     to be used as the minimum acceptable width.
    private void ApplyPartitionsToColumnWidths(ColPartitionGrid part_grid, STATS? col_widths)
    {
        // For every ColPartition in the part_grid, add partners to the tabvectors
        // and accumulate the column widths.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(part.boxes());
            if (blob_it.Empty())
            {
                continue;
            }
            BLOBNBOX left_blob = blob_it.Data();
            blob_it.MoveToLast();
            BLOBNBOX right_blob = blob_it.Data();
            TabVector? left_vector = LeftTabForBox(left_blob.bounding_box(), true, false);
            if (left_vector == null || left_vector.IsRightTab())
            {
                continue;
            }
            TabVector? right_vector = RightTabForBox(right_blob.bounding_box(), true, false);
            if (right_vector == null || right_vector.IsLeftTab())
            {
                continue;
            }
            int line_left = left_vector.XAtY(left_blob.bounding_box().bottom());
            int line_right = right_vector.XAtY(right_blob.bounding_box().bottom());
            // Add to STATS of measurements if the width is significant.
            int width = line_right - line_left;
            if (col_widths != null)
            {
                AddPartnerVector(left_blob, right_blob, left_vector, right_vector);
                if (width >= kMinColumnWidth)
                {
                    col_widths.add(width / kColumnWidthFactor, 1);
                }
            }
            else
            {
                width /= kColumnWidthFactor;
                ICOORDELT_IT it = new ICOORDELT_IT(column_widths_);
                for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
                {
                    ICOORDELT w = it.Data();
                    if (NearlyEqual(width, w.y(), 1))
                    {
                        int true_width = part.bounding_box().width() / kColumnWidthFactor;
                        if (true_width <= w.y() && true_width > w.x())
                        {
                            w.set_x((short)true_width);
                        }
                        break;
                    }
                }
            }
        }
    }

    // tabfind.cpp: TabFind::MakeColumnWidths. Helper makes the list of common column widths in
    // column_widths_ from the input col_widths. Destroys the content of col_widths by repeatedly
    // finding the mode and erasing the peak.
    private void MakeColumnWidths(int col_widths_size, STATS col_widths)
    {
        ICOORDELT_IT w_it = new ICOORDELT_IT(column_widths_);
        int total_col_count = col_widths.get_total();
        while (col_widths.get_total() > 0)
        {
            int width = col_widths.mode();
            int col_count = col_widths.pile_count(width);
            col_widths.add(width, -col_count);
            // Get the entire peak.
            for (int left = width - 1; left > 0 && col_widths.pile_count(left) > 0; --left)
            {
                int new_count = col_widths.pile_count(left);
                col_count += new_count;
                col_widths.add(left, -new_count);
            }
            for (int right = width + 1; right < col_widths_size && col_widths.pile_count(right) > 0; ++right)
            {
                int new_count = col_widths.pile_count(right);
                col_count += new_count;
                col_widths.add(right, -new_count);
            }
            if (col_count > kMinLinesInColumn && col_count > kMinFractionalLinesInColumn * total_col_count)
            {
                ICOORDELT w = new ICOORDELT((short)0, (short)width);
                w_it.AddAfterThenMove(w);
            }
        }
    }

    // tabfind.cpp: TabFind::MarkVerticalText. Mark blobs as being in a vertical text line where that
    // is the case.
    private void MarkVerticalText()
    {
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        gsearch.StartFullSearch();
        BLOBNBOX? blob;
        while ((blob = gsearch.NextFullSearch()) != null)
        {
            if (blob.region_type() < BlobRegionType.BRT_UNKNOWN)
            {
                continue;
            }
            if (blob.UniquelyVertical())
            {
                blob.set_region_type(BlobRegionType.BRT_VERT_TEXT);
            }
        }
    }

    // tabfind.cpp: TabFind::FindMedianGutterWidth. Returns the median gutter width between pairs of
    // matching tab vectors assuming they are sorted left-to-right. If there are too few data points
    // (< kMinLinesInColumn), then 0 is returned.
    private int FindMedianGutterWidth(TabVector_LIST lines)
    {
        TabVector_IT it = new TabVector_IT(lines);
        int prev_right = -1;
        int max_gap = (int)(kMaxGutterWidthAbsolute * resolution_);
        STATS gaps = new STATS(0, max_gap - 1);
        STATS heights = new STATS(0, max_gap - 1);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            TabVector? partner = v.GetSinglePartner();
            if (!v.IsLeftTab() || v.IsSeparator() || partner == null)
            {
                continue;
            }
            heights.add(partner.startpt().x() - v.startpt().x(), 1);
            if (prev_right > 0 && v.startpt().x() > prev_right)
            {
                gaps.add(v.startpt().x() - prev_right, 1);
            }
            prev_right = partner.startpt().x();
        }
        if (gaps.get_total() < kMinLinesInColumn)
        {
            return 0;
        }
        return (int)gaps.median();
    }

    // tabfind.cpp: TabFind::AdjacentBlob. Find the next adjacent (looking to the left or right) blob
    // on this text line, with the constraint that it must vertically significantly overlap the
    // [top_y, bottom_y] range. If ignore_images is true, then blobs with aligned_text() < 0 are
    // treated as if they do not exist.
    private BLOBNBOX? AdjacentBlob(BLOBNBOX bbox, bool look_left, bool ignore_images,
                                   double min_overlap_fraction, int gap_limit, int top_y, int bottom_y)
    {
        GridSearch<BLOBNBOX> sidesearch = new GridSearch<BLOBNBOX>(this);
        TBOX box = bbox.bounding_box();
        int left = box.left();
        int right = box.right();
        int mid_x = (left + right) / 2;
        sidesearch.StartSideSearch(mid_x, bottom_y, top_y);
        int best_gap = 0;
        BLOBNBOX? result = null;
        BLOBNBOX? neighbour;
        while ((neighbour = sidesearch.NextSideSearch(look_left)) != null)
        {
            if (neighbour == bbox || (ignore_images && neighbour.region_type() < BlobRegionType.BRT_UNKNOWN))
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            int n_top_y = nbox.top();
            int n_bottom_y = nbox.bottom();
            int v_overlap = Math.Min(n_top_y, top_y) - Math.Max(n_bottom_y, bottom_y);
            int height = top_y - bottom_y;
            int n_height = n_top_y - n_bottom_y;
            if (v_overlap > min_overlap_fraction * Math.Min(height, n_height) &&
                (min_overlap_fraction == 0.0 || !DifferentSizes(height, n_height)))
            {
                int n_left = nbox.left();
                int n_right = nbox.right();
                int h_gap = Math.Max(n_left, left) - Math.Min(n_right, right);
                int n_mid_x = (n_left + n_right) / 2;
                if (look_left == (n_mid_x < mid_x) && n_mid_x != mid_x)
                {
                    if (h_gap > gap_limit)
                    {
                        // Hit a big gap before next tab so don't return anything.
                        return result;
                    }
                    if (h_gap > 0 && (look_left ? neighbour.right_tab_type() : neighbour.left_tab_type()) >=
                        TabType.TT_CONFIRMED)
                    {
                        // Hit a tab facing the wrong way. Stop in case we are crossing
                        // the column boundary.
                        return result;
                    }
                    // This is a good fit to the line. Continue with this
                    // neighbour as the bbox if the best gap.
                    if (result == null || h_gap < best_gap)
                    {
                        result = neighbour;
                        best_gap = h_gap;
                    }
                    else
                    {
                        // The new one is worse, so we probably already have the best result.
                        return result;
                    }
                }
            }
        }
        return result; // Hit the edge and found nothing.
    }

    // tabfind.cpp: TabFind::AddPartnerVector. Add a bi-directional partner relationship between the
    // left and the right. If one (or both) of the vectors is a separator, extend a nearby extendable
    // vector or create a new one of the correct type, using the given left or right blob as a guide.
    private void AddPartnerVector(BLOBNBOX left_blob, BLOBNBOX right_blob, TabVector left, TabVector right)
    {
        TBOX left_box = left_blob.bounding_box();
        TBOX right_box = right_blob.bounding_box();
        if (left.IsSeparator())
        {
            // Try to find a nearby left edge to extend.
            TabVector? v = LeftTabForBox(left_box, true, true);
            if (v != null && v != left && v.IsLeftTab() && v.XAtY(left_box.top()) > left.XAtY(left_box.top()))
            {
                left = v; // Found a good replacement.
                left.ExtendToBox(left_blob);
            }
            else
            {
                // Fake a vector.
                left = new TabVector(left, TabAlignment.TA_LEFT_RAGGED, vertical_skew_, left_blob);
                vectors_.AddSorted(TabVector.SortVectorsByKey, false, left);
                v_it_.MoveToFirst();
            }
        }
        if (right.IsSeparator())
        {
            // Try to find a nearby left edge to extend.
            TabVector? v = RightTabForBox(right_box, true, true);
            if (v != null && v != right && v.IsRightTab() && v.XAtY(right_box.top()) < right.XAtY(right_box.top()))
            {
                right = v; // Found a good replacement.
                right.ExtendToBox(right_blob);
            }
            else
            {
                // Fake a vector.
                right = new TabVector(right, TabAlignment.TA_RIGHT_RAGGED, vertical_skew_, right_blob);
                vectors_.AddSorted(TabVector.SortVectorsByKey, false, right);
                v_it_.MoveToFirst();
            }
        }
        left.AddPartner(right);
        right.AddPartner(left);
    }

    // tabfind.cpp: TabFind::CleanupTabs. Remove separators and unused tabs from the main vectors_
    // list to the dead_vectors_ list.
    private void CleanupTabs()
    {
        // TODO(rays) Before getting rid of separators and unused vectors, it
        // would be useful to try moving ragged vectors outwards to see if this
        // allows useful extension. Could be combined with checking ends of partners.
        TabVector_IT it = new TabVector_IT(vectors_);
        TabVector_IT dead_it = new TabVector_IT(dead_vectors_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            if (v.IsSeparator() || v.Partnerless())
            {
                dead_it.AddAfterThenMove(it.Extract()!);
                v_it_.SetToList(vectors_);
            }
            else
            {
                v.FitAndEvaluateIfNeeded(vertical_skew_, this);
            }
        }
    }

    // tabfind.cpp: TabFind::Deskew. Recreate the grid with deskewed BLOBNBOXes. Returns false if the
    // detected skew angle is impossible.
    internal bool Deskew(TabVector_LIST hlines, BLOBNBOX_LIST image_blobs, TO_BLOCK block,
                        ref FCOORD deskew, ref FCOORD reskew)
    {
        ComputeDeskewVectors(ref deskew, ref reskew);
        if (deskew.x() < kCosMaxSkewAngle)
        {
            return false;
        }
        RotateBlobList(deskew, image_blobs);
        RotateBlobList(deskew, block.blobs);
        RotateBlobList(deskew, block.small_blobs);
        RotateBlobList(deskew, block.noise_blobs);
        RotateBlobList(deskew, block.small_word_blobs);
        // Rotate the horizontal vectors. The vertical vectors don't need
        // rotating as they can just be refitted.
        TabVector_IT h_it = new TabVector_IT(hlines);
        for (h_it.MarkCyclePt(); !h_it.CycledList(); h_it.Forward())
        {
            TabVector h = h_it.Data();
            h.Rotate(deskew);
        }
        TabVector_IT d_it = new TabVector_IT(dead_vectors_);
        for (d_it.MarkCyclePt(); !d_it.CycledList(); d_it.Forward())
        {
            TabVector d = d_it.Data();
            d.Rotate(deskew);
        }
        SetVerticalSkewAndParallelize(0, 1);
        // Rebuild the grid to the new size.
        TBOX grid_box = new TBOX(bleft(), tright());
        grid_box.rotate_large(deskew);
        Init(gridsize(), grid_box.botleft(), grid_box.topright());
        InsertBlobsToGrid(false, false, image_blobs, this);
        InsertBlobsToGrid(true, false, block.blobs, this);
        return true;
    }

    // tabfind.cpp: TabFind::ComputeDeskewVectors. Compute the rotation required to deskew, and its
    // inverse rotation.
    internal void ComputeDeskewVectors(ref FCOORD deskew, ref FCOORD reskew)
    {
        double length = vertical_skew_ % vertical_skew_;
        length = Math.Sqrt(length);
        deskew.set_x((float)(vertical_skew_.y() / length));
        deskew.set_y((float)(vertical_skew_.x() / length));
        reskew.set_x(deskew.x());
        reskew.set_y(-deskew.y());
    }

    // tabfind.cpp: TabFind::ApplyTabConstraints. Compute and apply constraints to the end positions
    // of TabVectors so that where possible partners end at the same y coordinate.
    private void ApplyTabConstraints()
    {
        TabVector_IT it = new TabVector_IT(vectors_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            v.SetupConstraints();
        }
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            // With the first and last partner, we want a common bottom and top,
            // respectively, and for each change of partner, we want a common
            // top of first with bottom of next.
            v.SetupPartnerConstraints();
        }
        // TODO(rays) The back-to-back pairs should really be done like the
        // front-to-front pairs, but there is no convenient way of producing the
        // list of partners like there is with the front-to-front.
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            if (!v.IsRightTab())
            {
                continue;
            }
            // For each back-to-back pair of vectors, try for common top and bottom.
            TabVector_IT partner_it = it.Clone();
            for (partner_it.Forward(); !partner_it.AtFirst(); partner_it.Forward())
            {
                TabVector partner = partner_it.Data();
                if (!partner.IsLeftTab() || v.VOverlap(partner) == 0)
                {
                    continue;
                }
                v.SetupPartnerConstraints(partner);
            }
        }
        // Now actually apply the constraints to get common start/end points.
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TabVector v = it.Data();
            if (!v.IsSeparator())
            {
                v.ApplyConstraints();
            }
        }
        // TODO(rays) Where constraint application fails, it would be good to try
        // checking the ends to see if they really should be moved.
    }

    // host.h: NearlyEqual<int>. Returns true if x and y differ by no more than the tolerance.
    private static bool NearlyEqual(int x, int y, int tolerance)
    {
        int diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }
}
