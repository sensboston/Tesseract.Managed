// Port of Tesseract 5.5.5 src/textord/bbgrid.h and bbgrid.cpp: GridBase, IntGrid, BBGrid, GridSearch,
// the sort functions and the two TraceOnReducedPix functions. M3.6 ported the template code of
// BBGrid and GridSearch; M4.2 adds IntGrid, CountCellElements and the trace functions.
//
// Not ported:
// - BBGrid::MakeWindow, DisplayBoxes, TabEventHandler and HandleClick: ScrollView drawing and
//   tprintf only, compiled out with GRAPHICS_DISABLED.
//
// Notes on fidelity:
// - BBC_CLIST and BBC_C_IT are ConsList<BBC> (CLIST) and its iterator; BBC is a reference type
//   that implements IBBox (upstream: "must have a member const TBOX& bounding_box() const").
// - The destructor and delete[] are the garbage collector's job.
// - std::unordered_set<BBC*> (the unique-mode set) is a HashSet with reference equality; the
//   search order never depends on the set order.
// - GridSearch::it_ = &list is SetToList, which builds the iterator the same way as the C++
//   converting constructor followed by the copy.
// - Upstream IntGrid::AnyZeroInRect and ThresholdToPix use Leptonica pixRasterop with PIX_SET;
//   the port fills the same rectangle directly, clipped to the Pix like pixRasterop clips.
// - Upstream ASSERT_HOST failures throw TessErrorException.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Leptonica;
using Image = Tesseract.CCStruct.Image;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;

namespace Tesseract.Textord;

/// <summary>What BBGrid needs from its element class: a bounding box.</summary>
internal interface IBBox
{
    // The BBC class must have a member const TBOX& bounding_box() const.
    TBOX bounding_box();
}

/// <summary>The base of BBGrid: geometry and scale of the grid (bbgrid.h: GridBase).</summary>
internal class GridBase
{
    // TODO(rays) Make these private and migrate to the accessors in subclasses.
    internal int gridsize_;  // Pixel size of each grid cell.
    internal int gridwidth_; // Size of the grid in cells.
    internal int gridheight_;
    internal int gridbuckets_; // Total cells in grid.
    internal ICOORD bleft_;    // Pixel coords of bottom-left of grid.
    internal ICOORD tright_;   // Pixel coords of top-right of grid.

    // bbgrid.h: GridBase::GridBase() = default.
    internal GridBase()
    {
    }

    // bbgrid.cpp: GridBase::GridBase(int gridsize, const ICOORD &bleft, const ICOORD &tright).
    internal GridBase(int gridsize, ICOORD bleft, ICOORD tright)
    {
        Init(gridsize, bleft, tright);
    }

    // bbgrid.cpp: GridBase::Init.
    // (Re)Initialize the grid. The gridsize is the size in pixels of each cell,
    // and bleft, tright are the bounding box of everything to go in it.
    internal void Init(int gridsize, ICOORD bleft, ICOORD tright)
    {
        // Clip the cell size to the coordinate range: a cell larger than any box is
        // pointless, and would overflow the rounding up below (as would a negative
        // size), leaving a grid with no cells for ClipGridCoords() to clip to.
        gridsize_ = Helpers.ClipToRange<int>(gridsize, 1, short.MaxValue);
        bleft_ = bleft;
        tright_ = tright;
        gridwidth_ = (tright.x() - bleft.x() + gridsize_ - 1) / gridsize_;
        gridheight_ = (tright.y() - bleft.y() + gridsize_ - 1) / gridsize_;
        // ClipGridCoords() clips to [0, gridwidth_ - 1], so the grid must have at
        // least one cell in each direction, even for an empty or inverted box.
        if (gridwidth_ < 1)
        {
            gridwidth_ = 1;
        }
        if (gridheight_ < 1)
        {
            gridheight_ = 1;
        }
        gridbuckets_ = gridwidth_ * gridheight_;
    }

    // bbgrid.h: GridBase::gridsize.
    internal int gridsize()
    {
        return gridsize_;
    }

    // bbgrid.h: GridBase::gridwidth.
    internal int gridwidth()
    {
        return gridwidth_;
    }

    // bbgrid.h: GridBase::gridheight.
    internal int gridheight()
    {
        return gridheight_;
    }

    // bbgrid.h: GridBase::bleft.
    internal ICOORD bleft()
    {
        return bleft_;
    }

    // bbgrid.h: GridBase::tright.
    internal ICOORD tright()
    {
        return tright_;
    }

    // bbgrid.cpp: GridBase::GridCoords.
    // Compute the given grid coordinates from image coords.
    internal void GridCoords(int x, int y, out int grid_x, out int grid_y)
    {
        grid_x = (x - bleft_.x()) / gridsize_;
        grid_y = (y - bleft_.y()) / gridsize_;
        ClipGridCoords(ref grid_x, ref grid_y);
    }

    // bbgrid.cpp: GridBase::ClipGridCoords.
    // Clip the given grid coordinates to fit within the grid.
    internal void ClipGridCoords(ref int x, ref int y)
    {
        x = Helpers.ClipToRange(x, 0, gridwidth_ - 1);
        y = Helpers.ClipToRange(y, 0, gridheight_ - 1);
    }
}

/// <summary>A grid of ints, one per cell (bbgrid.h: IntGrid).</summary>
internal sealed class IntGrid : GridBase
{
    // bbgrid.h: IntGrid::grid_. 2-d array of ints.
    private int[]? grid_;

    // bbgrid.cpp: IntGrid::IntGrid().
    internal IntGrid()
    {
        grid_ = null;
    }

    // bbgrid.cpp: IntGrid::IntGrid(int gridsize, const ICOORD &bleft, const ICOORD &tright).
    internal IntGrid(int gridsize, ICOORD bleft, ICOORD tright)
    {
        grid_ = null;
        Init(gridsize, bleft, tright);
    }

    // bbgrid.cpp: IntGrid::Init.
    // (Re)Initialize the grid. The gridsize is the size in pixels of each cell,
    // and bleft, tright are the bounding box of everything to go in it.
    internal new void Init(int gridsize, ICOORD bleft, ICOORD tright)
    {
        base.Init(gridsize, bleft, tright);
        grid_ = new int[gridbuckets_];
        Clear();
    }

    // bbgrid.cpp: IntGrid::Clear.
    // Clear all the ints in the grid to zero.
    internal void Clear()
    {
        for (int i = 0; i < gridbuckets_; ++i)
        {
            grid_![i] = 0;
        }
    }

    // bbgrid.cpp: IntGrid::Rotate.
    // Rotate the grid by rotation, keeping cell contents.
    // rotation must be a multiple of 90 degrees.
    // NOTE: due to partial cells, cell coverage in the rotated grid will be
    // inexact. This is why there is no Rotate for the generic BBGrid.
    internal void Rotate(FCOORD rotation)
    {
        if (!(rotation.x() == 0.0f || rotation.y() == 0.0f))
        {
            throw new TessErrorException("IntGrid.Rotate: ASSERT_HOST(rotation.x() == 0.0f || rotation.y() == 0.0f) failed.");
        }
        ICOORD old_bleft = bleft();
        int old_width = gridwidth();
        int old_height = gridheight();
        TBOX box = new TBOX(bleft(), tright());
        box.rotate(rotation);
        int[] old_grid = grid_!;
        grid_ = null;
        Init(gridsize(), box.botleft(), box.topright());
        // Iterate over the old grid, copying data to the rotated position in the new.
        int oldi = 0;
        FCOORD x_step = rotation;
        x_step *= gridsize();
        for (int oldy = 0; oldy < old_height; ++oldy)
        {
            FCOORD line_pos = new FCOORD((float)old_bleft.x(), (float)(old_bleft.y() + gridsize() * oldy));
            line_pos.rotate(rotation);
            for (int oldx = 0; oldx < old_width; ++oldx)
            {
                int grid_x;
                int grid_y;
                GridCoords((int)(line_pos.x() + 0.5), (int)(line_pos.y() + 0.5), out grid_x, out grid_y);
                grid_![grid_y * gridwidth() + grid_x] = old_grid[oldi];
                line_pos += x_step;
                ++oldi;
            }
        }
    }

    // bbgrid.cpp: IntGrid::NeighbourhoodSum.
    // Returns a new IntGrid containing values equal to the sum of all the
    // neighbouring cells.
    // For ease of implementation, edge cells are double counted, to make them
    // have the same range as the non-edge cells.
    internal IntGrid NeighbourhoodSum()
    {
        IntGrid sumgrid = new IntGrid(gridsize(), bleft(), tright());
        for (int y = 0; y < gridheight(); ++y)
        {
            for (int x = 0; x < gridwidth(); ++x)
            {
                int cell_count = 0;
                for (int yoffset = -1; yoffset <= 1; ++yoffset)
                {
                    for (int xoffset = -1; xoffset <= 1; ++xoffset)
                    {
                        int grid_x = x + xoffset;
                        int grid_y = y + yoffset;
                        ClipGridCoords(ref grid_x, ref grid_y);
                        cell_count += GridCellValue(grid_x, grid_y);
                    }
                }
                if (GridCellValue(x, y) > 1)
                {
                    sumgrid.SetGridCell(x, y, cell_count);
                }
            }
        }
        return sumgrid;
    }

    // bbgrid.h: IntGrid::GridCellValue.
    internal int GridCellValue(int grid_x, int grid_y)
    {
        ClipGridCoords(ref grid_x, ref grid_y);
        return grid_![grid_y * gridwidth_ + grid_x];
    }

    // bbgrid.h: IntGrid::SetGridCell.
    internal void SetGridCell(int grid_x, int grid_y, int value)
    {
        if (!(grid_x >= 0 && grid_x < gridwidth()))
        {
            throw new TessErrorException("IntGrid.SetGridCell: ASSERT_HOST(grid_x >= 0 && grid_x < gridwidth()) failed.");
        }
        if (!(grid_y >= 0 && grid_y < gridheight()))
        {
            throw new TessErrorException("IntGrid.SetGridCell: ASSERT_HOST(grid_y >= 0 && grid_y < gridheight()) failed.");
        }
        grid_![grid_y * gridwidth_ + grid_x] = value;
    }

    // bbgrid.cpp: IntGrid::RectMostlyOverThreshold.
    // Returns true if more than half the area of the rect is covered by grid
    // cells that are over the threshold.
    internal bool RectMostlyOverThreshold(TBOX rect, int threshold)
    {
        int min_x;
        int min_y;
        int max_x;
        int max_y;
        GridCoords(rect.left(), rect.bottom(), out min_x, out min_y);
        GridCoords(rect.right(), rect.top(), out max_x, out max_y);
        int total_area = 0;
        for (int y = min_y; y <= max_y; ++y)
        {
            for (int x = min_x; x <= max_x; ++x)
            {
                int value = GridCellValue(x, y);
                if (value > threshold)
                {
                    TBOX cell_box = new TBOX(
                        unchecked((short)(x * gridsize_)),
                        unchecked((short)(y * gridsize_)),
                        unchecked((short)((x + 1) * gridsize_)),
                        unchecked((short)((y + 1) * gridsize_)));
                    // This is in-place box intersection.
                    cell_box = cell_box.intersection(rect);
                    total_area += cell_box.area();
                }
            }
        }
        return total_area * 2 > rect.area();
    }

    // bbgrid.cpp: IntGrid::AnyZeroInRect.
    // Returns true if any cell value in the given rectangle is zero.
    internal bool AnyZeroInRect(TBOX rect)
    {
        int min_x;
        int min_y;
        int max_x;
        int max_y;
        GridCoords(rect.left(), rect.bottom(), out min_x, out min_y);
        GridCoords(rect.right(), rect.top(), out max_x, out max_y);
        for (int y = min_y; y <= max_y; ++y)
        {
            for (int x = min_x; x <= max_x; ++x)
            {
                if (GridCellValue(x, y) == 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    // bbgrid.cpp: IntGrid::ThresholdToPix.
    // Returns a full-resolution binary pix in which each cell over the given
    // threshold is filled as a black square.
    // Edge cells, which have a zero 4-neighbour, are not marked.
    internal Image ThresholdToPix(int threshold)
    {
        Pix pix = Pix.Create(tright().x() - bleft().x(), tright().y() - bleft().y(), 1);
        int cellsize = gridsize();
        for (int y = 0; y < gridheight(); ++y)
        {
            for (int x = 0; x < gridwidth(); ++x)
            {
                if (GridCellValue(x, y) > threshold && GridCellValue(x - 1, y) > 0 &&
                    GridCellValue(x + 1, y) > 0 && GridCellValue(x, y - 1) > 0 &&
                    GridCellValue(x, y + 1) > 0)
                {
                    // pixRasterop(pix, x * cellsize, tright().y() - ((y + 1) * cellsize), cellsize,
                    //             cellsize, PIX_SET, nullptr, 0, 0).
                    BBGridTrace.FillRectangle(pix, x * cellsize, tright().y() - ((y + 1) * cellsize), cellsize, cellsize);
                }
            }
        }
        return new Image(pix);
    }
}

/// <summary>
/// The BBGrid class holds C_LISTs of template classes BBC (bounding box class) in a grid for fast
/// neighbour access (bbgrid.h: BBGrid).
/// Use of C_LISTs enables BBCs to exist in multiple cells simultaneously. As a consequence,
/// ownership of BBCs is assumed to be elsewhere and persistent for at least the life of the
/// BBGrid, or at least until Clear is called which removes all references to inserted objects
/// without actually deleting them.
/// </summary>
internal class BBGrid<BBC> : GridBase
    where BBC : class, IBBox
{
    // bbgrid.h: BBGrid::grid_. 2-d array of CLISTS of BBC elements.
    internal ConsList<BBC>[]? grid_;

    // bbgrid.h: BBGrid::BBGrid().
    internal BBGrid()
    {
        grid_ = null;
    }

    // bbgrid.h: BBGrid::BBGrid(int gridsize, const ICOORD &bleft, const ICOORD &tright).
    internal BBGrid(int gridsize, ICOORD bleft, ICOORD tright)
    {
        grid_ = null;
        Init(gridsize, bleft, tright);
    }

    // bbgrid.h: BBGrid::Init.
    // (Re)Initialize the grid. The gridsize is the size in pixels of each cell,
    // and bleft, tright are the bounding box of everything to go in it.
    internal new void Init(int gridsize, ICOORD bleft, ICOORD tright)
    {
        base.Init(gridsize, bleft, tright);
        grid_ = new ConsList<BBC>[gridbuckets_];
        for (int i = 0; i < gridbuckets_; ++i)
        {
            grid_[i] = new ConsList<BBC>();
        }
    }

    // bbgrid.h: BBGrid::Clear.
    // Clear all lists, but leave the array of lists present.
    internal void Clear()
    {
        for (int i = 0; i < gridbuckets_; ++i)
        {
            grid_![i].ShallowClear();
        }
    }

    // bbgrid.h: BBGrid::ClearGridData.
    // Deallocate the data in the lists but otherwise leave the lists and the grid intact.
    internal void ClearGridData(Action<BBC> free_method)
    {
        if (grid_ == null)
        {
            return;
        }
        GridSearch<BBC> search = new GridSearch<BBC>(this);
        search.StartFullSearch();
        BBC? bb;
        ConsList<BBC> bb_list = new ConsList<BBC>();
        ConsList<BBC>.Iterator it = new ConsList<BBC>.Iterator(bb_list);
        while ((bb = search.NextFullSearch()) != null)
        {
            it.AddAfterThenMove(bb);
        }
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            free_method(it.Data());
        }
    }

    // bbgrid.h: BBGrid::InsertBBox.
    // Insert a bbox into the appropriate place in the grid.
    // If h_spread, then all cells covered horizontally by the box are
    // used, otherwise, just the bottom-left. Similarly for v_spread.
    // WARNING: InsertBBox may invalidate an active GridSearch. Call
    // RepositionIterator() on any GridSearches that are active on this grid.
    internal void InsertBBox(bool h_spread, bool v_spread, BBC bbox)
    {
        TBOX box = bbox.bounding_box();
        int start_x, start_y, end_x, end_y;
        GridCoords(box.left(), box.bottom(), out start_x, out start_y);
        GridCoords(box.right(), box.top(), out end_x, out end_y);
        if (!h_spread)
        {
            end_x = start_x;
        }
        if (!v_spread)
        {
            end_y = start_y;
        }
        int grid_index = start_y * gridwidth_;
        for (int y = start_y; y <= end_y; ++y, grid_index += gridwidth_)
        {
            for (int x = start_x; x <= end_x; ++x)
            {
                grid_![grid_index + x].AddSorted(BBGridSorts.SortByBoxLeft, true, bbox);
            }
        }
    }

    // bbgrid.h: BBGrid::InsertPixPtBBox.
    // Using a pix from TraceOutlineOnReducedPix or TraceBlockOnReducedPix, in
    // which each pixel corresponds to a grid cell, insert a bbox into every
    // place in the grid where the corresponding pixel is 1. The Pix is handled
    // upside-down to match the Tesseract coordinate system. (As created by
    // TraceOutlineOnReducedPix or TraceBlockOnReducedPix.)
    // (0, 0) in the pix corresponds to (left, bottom) in the
    // grid (in grid coords), and the pix works up the grid from there.
    // WARNING: InsertPixPtBBox may invalidate an active GridSearch. Call
    // RepositionIterator() on any GridSearches that are active on this grid.
    internal void InsertPixPtBBox(int left, int bottom, Image pix, BBC bbox)
    {
        Pix p = pix.Pix!;
        int width = p.Width;
        int height = p.Height;
        for (int y = 0; y < height; ++y)
        {
            ReadOnlySpan<uint> data = p.Data.AsSpan(y * p.Wpl, p.Wpl);
            for (int x = 0; x < width; ++x)
            {
                if (ArrayAccess.GetDataBit(data, x) != 0)
                {
                    grid_![(bottom + y) * gridwidth_ + x + left].AddSorted(BBGridSorts.SortByBoxLeft, true, bbox);
                }
            }
        }
    }

    // bbgrid.h: BBGrid::RemoveBBox.
    // Remove the bbox from the grid.
    // WARNING: Any GridSearch operating on this grid could be invalidated!
    // If a GridSearch is operating, call GridSearch::RemoveBBox() instead.
    internal void RemoveBBox(BBC bbox)
    {
        TBOX box = bbox.bounding_box();
        int start_x, start_y, end_x, end_y;
        GridCoords(box.left(), box.bottom(), out start_x, out start_y);
        GridCoords(box.right(), box.top(), out end_x, out end_y);
        int grid_index = start_y * gridwidth_;
        for (int y = start_y; y <= end_y; ++y, grid_index += gridwidth_)
        {
            for (int x = start_x; x <= end_x; ++x)
            {
                ConsList<BBC>.Iterator it = new ConsList<BBC>.Iterator(grid_![grid_index + x]);
                for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
                {
                    if (ReferenceEquals(it.Data(), bbox))
                    {
                        it.Extract();
                    }
                }
            }
        }
    }

    // bbgrid.h: BBGrid::RectangleEmpty.
    // Returns true if the given rectangle has no overlapping elements.
    internal bool RectangleEmpty(TBOX rect)
    {
        GridSearch<BBC> rsearch = new GridSearch<BBC>(this);
        rsearch.StartRectSearch(rect);
        return rsearch.NextRectSearch() == null;
    }

    // bbgrid.h: BBGrid::CountCellElements.
    // Returns a new IntGrid whose cells hold the number of elements of each cell.
    internal IntGrid CountCellElements()
    {
        IntGrid intgrid = new IntGrid(gridsize(), bleft(), tright());
        for (int y = 0; y < gridheight(); ++y)
        {
            for (int x = 0; x < gridwidth(); ++x)
            {
                int cell_count = grid_![y * gridwidth() + x].Length();
                intgrid.SetGridCell(x, y, cell_count);
            }
        }
        return intgrid;
    }

    // bbgrid.h: BBGrid::AssertNoDuplicates.
    // ASSERT_HOST that every cell contains no more than one copy of each entry.
    internal void AssertNoDuplicates()
    {
        // Process all grid cells.
        for (int i = gridwidth_ * gridheight_ - 1; i >= 0; --i)
        {
            // Iterate over all elements excent the last.
            for (ConsList<BBC>.Iterator it = new ConsList<BBC>.Iterator(grid_![i]); !it.AtLast(); it.Forward())
            {
                BBC ptr = it.Data();
                ConsList<BBC>.Iterator it2 = new ConsList<BBC>.Iterator(it);
                // None of the rest of the elements in the list should equal ptr.
                for (it2.Forward(); !it2.AtFirst(); it2.Forward())
                {
                    if (ReferenceEquals(it2.Data(), ptr))
                    {
                        throw new TessErrorException("BBGrid.AssertNoDuplicates: ASSERT_HOST(it2.data() != ptr) failed.");
                    }
                }
            }
        }
    }
}

/// <summary>The GridSearch class enables neighbourhood searching on a BBGrid (bbgrid.h: GridSearch).</summary>
internal sealed class GridSearch<BBC>
    where BBC : class, IBBox
{
    // The grid we are searching.
    private BBGrid<BBC>? grid_;

    // For executing a search. The different search algorithms use these in
    // different ways, but most use x_origin_ and y_origin_ as the start position.
    private int x_origin_;
    private int y_origin_;
    private int max_radius_;
    private int radius_;
    private int rad_index_;
    private int rad_dir_;
    private TBOX rect_;
    private int x_; // The current location in grid coords, of the current search.
    private int y_;
    private bool unique_mode_;
    private BBC? previous_return_; // Previous return from Next*.
    private BBC? next_return_;     // Current value of it_.data() used for repositioning.

    // An iterator over the list at (x_, y_) in the grid_.
    private ConsList<BBC>.Iterator it_ = new ConsList<BBC>.Iterator();

    // Set of unique returned elements used when unique_mode_ is true.
    private HashSet<BBC>? returns_; // Created by SetUniqueMode(true); nothing else uses it.

    // bbgrid.h: GridSearch::GridSearch(BBGrid *grid).
    internal GridSearch(BBGrid<BBC> grid)
    {
        grid_ = grid;
    }

    // bbgrid.h: GridSearch::GridX.
    // Get the grid x, y coords of the most recently returned BBC.
    internal int GridX()
    {
        return x_;
    }

    // bbgrid.h: GridSearch::GridY.
    internal int GridY()
    {
        return y_;
    }

    // bbgrid.h: GridSearch::SetUniqueMode.
    // Sets the search mode to return a box only once.
    // Efficiency warning: Implementation currently uses a squared-order
    // search in the number of returned elements. Use only where a small
    // number of elements are spread over a wide area, eg ColPartitions.
    internal void SetUniqueMode(bool mode)
    {
        unique_mode_ = mode;
        if (mode && returns_ == null)
        {
            returns_ = new HashSet<BBC>(ReferenceEqualityComparer.Instance);
        }
    }

    // bbgrid.h: GridSearch::ReturnedSeedElement.
    // It only works if the search includes the bottom-left corner.
    // Apart from full search, all other searches return a box several
    // times if the box is inserted with h_spread or v_spread.
    // This method will return true for only one occurrence of each box
    // that was inserted with both h_spread and v_spread as true.
    // It will usually return false for boxes that were not inserted with
    // both h_spread=true and v_spread=true
    internal bool ReturnedSeedElement()
    {
        TBOX box = previous_return_!.bounding_box();
        int x_center = (box.left() + box.right()) / 2;
        int y_center = (box.top() + box.bottom()) / 2;
        int grid_x, grid_y;
        grid_!.GridCoords(x_center, y_center, out grid_x, out grid_y);
        return (x_ == grid_x) && (y_ == grid_y);
    }

    // bbgrid.h: GridSearch::StartFullSearch.
    // Start a new full search. Will iterate all stored blobs, from the top.
    internal void StartFullSearch()
    {
        // Full search uses x_ and y_ as the current grid
        // cell being searched.
        CommonStart(grid_!.bleft_.x(), grid_.tright_.y());
    }

    // bbgrid.h: GridSearch::NextFullSearch.
    // Return the next bbox in the search or nullptr if done.
    // The other searches will return a box that overlaps the grid cell
    // thereby duplicating boxes, but NextFullSearch only returns each box once.
    internal BBC? NextFullSearch()
    {
        int x;
        int y;
        do
        {
            while (it_.CycledList())
            {
                ++x_;
                if (x_ >= grid_!.gridwidth_)
                {
                    --y_;
                    if (y_ < 0)
                    {
                        return CommonEnd();
                    }
                    x_ = 0;
                }
                SetIterator();
            }
            CommonNext();
            TBOX box = previous_return_!.bounding_box();
            grid_!.GridCoords(box.left(), box.bottom(), out x, out y);
        } while (x != x_ || y != y_);
        return previous_return_;
    }

    // bbgrid.h: GridSearch::StartRadSearch.
    // Start a new radius search. Will search in a spiral up to a
    // given maximum radius in grid cells from the given center in pixels.
    internal void StartRadSearch(int x, int y, int max_radius)
    {
        // Rad search uses x_origin_ and y_origin_ as the center of the circle.
        // The radius_ is the radius of the (diamond-shaped) circle and
        // rad_index/rad_dir_ combine to determine the position around it.
        max_radius_ = max_radius;
        radius_ = 0;
        rad_index_ = 0;
        rad_dir_ = 3;
        CommonStart(x, y);
    }

    // bbgrid.h: GridSearch::NextRadSearch.
    // Return the next bbox in the radius search or nullptr if the
    // maximum radius has been reached.
    internal BBC? NextRadSearch()
    {
        for (; ; )
        {
            while (it_.CycledList())
            {
                ++rad_index_;
                if (rad_index_ >= radius_)
                {
                    ++rad_dir_;
                    rad_index_ = 0;
                    if (rad_dir_ >= 4)
                    {
                        ++radius_;
                        if (radius_ > max_radius_)
                        {
                            return CommonEnd();
                        }
                        rad_dir_ = 0;
                    }
                }
                ICOORD offset = C_OUTLINE.chain_step(rad_dir_);
                offset = offset * (short)(radius_ - rad_index_);
                offset += C_OUTLINE.chain_step(rad_dir_ + 1) * (short)rad_index_;
                x_ = x_origin_ + offset.x();
                y_ = y_origin_ + offset.y();
                if (x_ >= 0 && x_ < grid_!.gridwidth_ && y_ >= 0 && y_ < grid_.gridheight_)
                {
                    SetIterator();
                }
            }
            CommonNext();
            if (!unique_mode_)
            {
                break;
            }
            if (returns_!.Add(previous_return_!))
            {
                break;
            }
        }
        return previous_return_;
    }

    // bbgrid.h: GridSearch::StartSideSearch.
    // Start a new left or right-looking search. Will search to the side
    // for a box that vertically overlaps the given vertical line segment.
    // CAVEAT: This search returns all blobs from the cells to the side
    // of the start, and somewhat below, since there is no guarantee
    // that there may not be a taller object in a lower cell. The
    // blobs returned will include all those that vertically overlap and
    // are no more than twice as high, but may also include some that do
    // not overlap and some that are more than twice as high.
    internal void StartSideSearch(int x, int ymin, int ymax)
    {
        // Right search records the x in x_origin_, the ymax in y_origin_
        // and the size of the vertical strip to search in radius_.
        // To guarantee finding overlapping objects of up to twice the
        // given size, double the height.
        radius_ = ((ymax - ymin) * 2 + grid_!.gridsize_ - 1) / grid_.gridsize_;
        rad_index_ = 0;
        CommonStart(x, ymax);
    }

    // bbgrid.h: GridSearch::NextSideSearch.
    // Return the next bbox in the side search or nullptr if the
    // edge has been reached. Searches left to right or right to left
    // according to the flag.
    internal BBC? NextSideSearch(bool right_to_left)
    {
        for (; ; )
        {
            while (it_.CycledList())
            {
                ++rad_index_;
                if (rad_index_ > radius_)
                {
                    if (right_to_left)
                    {
                        --x_;
                    }
                    else
                    {
                        ++x_;
                    }
                    rad_index_ = 0;
                    if (x_ < 0 || x_ >= grid_!.gridwidth_)
                    {
                        return CommonEnd();
                    }
                }
                y_ = y_origin_ - rad_index_;
                if (y_ >= 0 && y_ < grid_!.gridheight_)
                {
                    SetIterator();
                }
            }
            CommonNext();
            if (!unique_mode_)
            {
                break;
            }
            if (returns_!.Add(previous_return_!))
            {
                break;
            }
        }
        return previous_return_;
    }

    // bbgrid.h: GridSearch::StartVerticalSearch.
    // Start a vertical-looking search. Will search up or down
    // for a box that horizontally overlaps the given line segment.
    internal void StartVerticalSearch(int xmin, int xmax, int y)
    {
        // Right search records the xmin in x_origin_, the y in y_origin_
        // and the size of the horizontal strip to search in radius_.
        radius_ = (xmax - xmin + grid_!.gridsize_ - 1) / grid_.gridsize_;
        rad_index_ = 0;
        CommonStart(xmin, y);
    }

    // bbgrid.h: GridSearch::NextVerticalSearch.
    // Return the next bbox in the vertical search or nullptr if the
    // edge has been reached. Searches top to bottom or bottom to top
    // according to the flag.
    internal BBC? NextVerticalSearch(bool top_to_bottom)
    {
        for (; ; )
        {
            while (it_.CycledList())
            {
                ++rad_index_;
                if (rad_index_ > radius_)
                {
                    if (top_to_bottom)
                    {
                        --y_;
                    }
                    else
                    {
                        ++y_;
                    }
                    rad_index_ = 0;
                    if (y_ < 0 || y_ >= grid_!.gridheight_)
                    {
                        return CommonEnd();
                    }
                }
                x_ = x_origin_ + rad_index_;
                if (x_ >= 0 && x_ < grid_!.gridwidth_)
                {
                    SetIterator();
                }
            }
            CommonNext();
            if (!unique_mode_)
            {
                break;
            }
            if (returns_!.Add(previous_return_!))
            {
                break;
            }
        }
        return previous_return_;
    }

    // bbgrid.h: GridSearch::StartRectSearch.
    // Start a rectangular search. Will search for a box that overlaps the
    // given rectangle.
    internal void StartRectSearch(TBOX rect)
    {
        // Rect search records the xmin in x_origin_, the ymin in y_origin_
        // and the xmax in max_radius_.
        // The search proceeds left to right, top to bottom.
        rect_ = rect;
        CommonStart(rect.left(), rect.top());
        grid_!.GridCoords(rect.right(), rect.bottom(), // - rect.height(),
                          out max_radius_, out y_origin_);
    }

    // bbgrid.h: GridSearch::NextRectSearch.
    // Return the next bbox in the rectangular search or nullptr if complete.
    internal BBC? NextRectSearch()
    {
        for (; ; )
        {
            while (it_.CycledList())
            {
                ++x_;
                if (x_ > max_radius_)
                {
                    --y_;
                    x_ = x_origin_;
                    if (y_ < y_origin_)
                    {
                        return CommonEnd();
                    }
                }
                SetIterator();
            }
            CommonNext();
            if (!rect_.overlap(previous_return_!.bounding_box()))
            {
                continue;
            }
            if (!unique_mode_)
            {
                break;
            }
            if (returns_!.Add(previous_return_))
            {
                break;
            }
        }
        return previous_return_;
    }

    // bbgrid.h: GridSearch::RemoveBBox.
    // Remove the last returned BBC. Will not invalidate this. May invalidate
    // any other concurrent GridSearch on the same grid. If any others are
    // in use, call RepositionIterator on those, to continue without harm.
    internal void RemoveBBox()
    {
        if (previous_return_ != null)
        {
            // Remove all instances of previous_return_ from the list, so the iterator
            // remains valid after removal from the rest of the grid cells.
            // if previous_return_ is not on the list, then it has been removed already.
            BBC? prev_data = null;
            BBC? new_previous_return = null;
            it_.MoveToFirst();
            for (it_.MarkCyclePt(); !it_.CycledList();)
            {
                if (ReferenceEquals(it_.Data(), previous_return_))
                {
                    new_previous_return = prev_data;
                    it_.Extract();
                    it_.Forward();
                    next_return_ = it_.CycledList() ? null : it_.Data();
                }
                else
                {
                    prev_data = it_.Data();
                    it_.Forward();
                }
            }
            grid_!.RemoveBBox(previous_return_);
            previous_return_ = new_previous_return;
            RepositionIterator();
        }
    }

    // bbgrid.h: GridSearch::RepositionIterator.
    internal void RepositionIterator()
    {
        // Something was deleted, so we have little choice but to clear the
        // returns list.
        returns_?.Clear();
        // Reset the iterator back to one past the previous return.
        // If the previous_return_ is no longer in the list, then
        // next_return_ serves as a backup.
        it_.MoveToFirst();
        // Special case, the first element was removed and reposition
        // iterator was called. In this case, the data is fine, but the
        // cycle point is not. Detect it and return.
        if (!it_.Empty() && ReferenceEquals(it_.Data(), next_return_))
        {
            it_.MarkCyclePt();
            return;
        }
        for (it_.MarkCyclePt(); !it_.CycledList(); it_.Forward())
        {
            if (ReferenceEquals(it_.Data(), previous_return_) || ReferenceEquals(it_.DataRelative(1), next_return_))
            {
                CommonNext();
                return;
            }
        }
        // We ran off the end of the list. Move to a new cell next time.
        previous_return_ = null;
        next_return_ = null;
    }

    // bbgrid.h: GridSearch::CommonStart.
    // Factored out helper to start a search.
    private void CommonStart(int x, int y)
    {
        grid_!.GridCoords(x, y, out x_origin_, out y_origin_);
        x_ = x_origin_;
        y_ = y_origin_;
        SetIterator();
        previous_return_ = null;
        next_return_ = it_.Empty() ? null : it_.Data();
        returns_?.Clear();
    }

    // bbgrid.h: GridSearch::CommonNext.
    // Factored out helper to complete a next search.
    private BBC? CommonNext()
    {
        previous_return_ = it_.Data();
        it_.Forward();
        next_return_ = it_.CycledList() ? null : it_.Data();
        return previous_return_;
    }

    // bbgrid.h: GridSearch::CommonEnd.
    // Factored out final return when search is exhausted.
    private BBC? CommonEnd()
    {
        previous_return_ = null;
        next_return_ = null;
        return null;
    }

    // bbgrid.h: GridSearch::SetIterator.
    // Factored out function to set the iterator to the current x_, y_
    // grid coords and mark the cycle pt.
    private void SetIterator()
    {
        it_.SetToList(grid_!.grid_![y_ * grid_.gridwidth_ + x_]);
        it_.MarkCyclePt();
    }
}

/// <summary>The sort functions of bbgrid.h.</summary>
internal static class BBGridSorts
{
    // bbgrid.h: SortByBoxLeft.
    // Sort function to sort a BBC by bounding_box().left().
    internal static int SortByBoxLeft<BBC>(BBC p1, BBC p2)
        where BBC : IBBox
    {
        int result = p1.bounding_box().left() - p2.bounding_box().left();
        if (result != 0)
        {
            return result;
        }
        result = p1.bounding_box().right() - p2.bounding_box().right();
        if (result != 0)
        {
            return result;
        }
        result = p1.bounding_box().bottom() - p2.bounding_box().bottom();
        if (result != 0)
        {
            return result;
        }
        return p1.bounding_box().top() - p2.bounding_box().top();
    }

    // bbgrid.h: StdSortByBoxLeft.
    internal static bool StdSortByBoxLeft<BBC>(BBC p1, BBC p2)
        where BBC : IBBox
    {
        int result = p1.bounding_box().left() - p2.bounding_box().left();
        if (result != 0)
        {
            return result < 0;
        }
        result = p1.bounding_box().right() - p2.bounding_box().right();
        if (result != 0)
        {
            return result < 0;
        }
        result = p1.bounding_box().bottom() - p2.bounding_box().bottom();
        if (result != 0)
        {
            return result < 0;
        }
        return p1.bounding_box().top() < p2.bounding_box().top();
    }

    // bbgrid.h: SortRightToLeft.
    // Sort function to sort a BBC by bounding_box().right() in right-to-left order.
    internal static int SortRightToLeft<BBC>(BBC p1, BBC p2)
        where BBC : IBBox
    {
        int result = p2.bounding_box().right() - p1.bounding_box().right();
        if (result != 0)
        {
            return result;
        }
        result = p2.bounding_box().left() - p1.bounding_box().left();
        if (result != 0)
        {
            return result;
        }
        result = p1.bounding_box().bottom() - p2.bounding_box().bottom();
        if (result != 0)
        {
            return result;
        }
        return p1.bounding_box().top() - p2.bounding_box().top();
    }

    // bbgrid.h: StdSortRightToLeft.
    internal static bool StdSortRightToLeft<BBC>(BBC p1, BBC p2)
        where BBC : IBBox
    {
        int result = p2.bounding_box().right() - p1.bounding_box().right();
        if (result != 0)
        {
            return result < 0;
        }
        result = p2.bounding_box().left() - p1.bounding_box().left();
        if (result != 0)
        {
            return result < 0;
        }
        result = p1.bounding_box().bottom() - p2.bounding_box().bottom();
        if (result != 0)
        {
            return result < 0;
        }
        return p1.bounding_box().top() < p2.bounding_box().top();
    }

    // bbgrid.h: SortByBoxBottom.
    // Sort function to sort a BBC by bounding_box().bottom().
    internal static int SortByBoxBottom<BBC>(BBC p1, BBC p2)
        where BBC : IBBox
    {
        int result = p1.bounding_box().bottom() - p2.bounding_box().bottom();
        if (result != 0)
        {
            return result;
        }
        result = p1.bounding_box().top() - p2.bounding_box().top();
        if (result != 0)
        {
            return result;
        }
        result = p1.bounding_box().left() - p2.bounding_box().left();
        if (result != 0)
        {
            return result;
        }
        return p1.bounding_box().right() - p2.bounding_box().right();
    }
}

/// <summary>
/// The functions that trace an outline or a block onto a reduced Pix, one pixel per grid cell
/// (bbgrid.h: TraceOutlineOnReducedPix, TraceBlockOnReducedPix and their helpers).
/// </summary>
internal static class BBGridTrace
{
    // bbgrid.cpp: GridReducedPix.
    // Make a Pix of the correct scaled size for the TraceOutline functions.
    private static Image GridReducedPix(TBOX box, int gridsize, ICOORD bleft, out int left, out int bottom)
    {
        // Compute grid bounds of the outline and pad all round by 1.
        int grid_left = (box.left() - bleft.x()) / gridsize - 1;
        int grid_bottom = (box.bottom() - bleft.y()) / gridsize - 1;
        int grid_right = (box.right() - bleft.x()) / gridsize + 1;
        int grid_top = (box.top() - bleft.y()) / gridsize + 1;
        left = grid_left;
        bottom = grid_bottom;
        return new Image(Pix.Create(grid_right - grid_left + 1, grid_top - grid_bottom + 1, 1));
    }

    // ccstruct/image.h: Image::setDataBit (SET_DATA_BIT) on the word at offset + (n >> 5).
    private static void SetDataBit(uint[] data, int offset, int n)
    {
        data[offset + (n >> 5)] |= 0x80000000u >> (n & 31);
    }

    // pixRasterop(pix, x, y, w, h, PIX_SET, nullptr, 0, 0): sets every pixel of the rectangle that
    // lies inside the pix. As in Leptonica the rectangle is clipped to the pix.
    internal static void FillRectangle(Pix pix, int x, int y, int w, int h)
    {
        int wpl = pix.Wpl;
        int x_begin = Math.Max(x, 0);
        int y_begin = Math.Max(y, 0);
        int x_end = Math.Min(x + w, pix.Width);
        int y_end = Math.Min(y + h, pix.Height);
        for (int yy = y_begin; yy < y_end; ++yy)
        {
            for (int xx = x_begin; xx < x_end; ++xx)
            {
                SetDataBit(pix.Data, yy * wpl, xx);
            }
        }
    }

    // bbgrid.cpp: TraceOutlineOnReducedPix.
    // Helper function to return a scaled Pix with one pixel per grid cell,
    // set (black) where the given outline enters the corresponding grid cell,
    // and clear where the outline does not touch the grid cell.
    // Also returns the grid coords of the bottom-left of the Pix, in *left
    // and *bottom, which corresponds to (0, 0) on the Pix.
    // Note that the Pix is used upside-down, with (0, 0) being the bottom-left.
    internal static Image TraceOutlineOnReducedPix(C_OUTLINE outline, int gridsize, ICOORD bleft, out int left, out int bottom)
    {
        TBOX box = outline.bounding_box();
        Image pix = GridReducedPix(box, gridsize, bleft, out left, out bottom);
        Pix p = pix.Pix!;
        int wpl = p.Wpl;
        uint[] data = p.Data;
        int length = outline.pathlength();
        ICOORD pos = outline.start_pos();
        for (int i = 0; i < length; ++i)
        {
            int grid_x = (pos.x() - bleft.x()) / gridsize - left;
            int grid_y = (pos.y() - bleft.y()) / gridsize - bottom;
            SetDataBit(data, grid_y * wpl, grid_x);
            pos += outline.step(i);
        }
        return pix;
    }

    // bbgrid.cpp: TraceBlockOnReducedPix.
    // As TraceOutlineOnReducedPix above, but on a BLOCK instead of a C_OUTLINE.
    internal static Image TraceBlockOnReducedPix(BLOCK block, int gridsize, ICOORD bleft, out int left, out int bottom)
    {
        TBOX box = block.pdblk.bounding_box();
        Image pix = GridReducedPix(box, gridsize, bleft, out left, out bottom);
        Pix p = pix.Pix!;
        int wpl = p.Wpl;
        uint[] data = p.Data;
        ICOORDELT_IT it = new ICOORDELT_IT(block.pdblk.poly_block()!.points());
        for (it.MarkCyclePt(); !it.CycledList();)
        {
            ICOORD pos = it.Data().coord;
            it.Forward();
            ICOORD next_pos = it.Data().coord;
            ICOORD line_vector = next_pos - pos;
            int major;
            int minor;
            ICOORD major_step;
            ICOORD minor_step;
            line_vector.setup_render(out major_step, out minor_step, out major, out minor);
            int accumulator = major / 2;
            while (pos != next_pos)
            {
                int grid_x = (pos.x() - bleft.x()) / gridsize - left;
                int grid_y = (pos.y() - bleft.y()) / gridsize - bottom;
                SetDataBit(data, grid_y * wpl, grid_x);
                pos += major_step;
                accumulator += minor;
                if (accumulator >= major)
                {
                    accumulator -= major;
                    pos += minor_step;
                }
            }
        }
        return pix;
    }
}
