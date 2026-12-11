// Port of Tesseract 5.5.5 src/textord/tablerecog.h and src/textord/tablerecog.cpp (M4.14).
//
// StructuredTable finds the cell structure of a box, from lines (FindLinedStructure) or from the
// whitespace between text partitions (FindWhitespacedStructure). TableRecognizer moves a guess box
// to a table (RecognizeTable, with RecognizeLinedTable and RecognizeWhitespacedTable). Both work
// only through the base search of BBGrid (GridSearch<ColPartition>) and the partitions of the
// grids. ColPartitionGrid itself is not changed here.
//
// Not ported:
// - StructuredTable::Display: debug drawing through ScrollView, compiled out with GRAPHICS_DISABLED.
// - The config_auto.h include: the managed code has no preprocessor configuration.
// Everything else is ported, including IsWeakTableRow. Upstream never calls it (both call sites are
// written as `false && IsWeakTableRow(...)`, so the row check is disabled in the LSTM build), but
// the function is part of the file and the tests call it directly.
//
// Notes on fidelity:
// - ASSERT_HOST is TableRecog.AssertHost, which throws TessErrorException. Upstream aborts.
// - std::sort is StdAlgorithms.Sort on the list span. std::unique followed by erase is UniqueErase.
// - unsigned is uint. row_count() - 1 wraps as in C++ when the table has no rows.
// - TBOX is a struct, so the TBOX in/out parameters of upstream are ref parameters.
// - RecognizeTable returns an ordinary object; upstream's delete of the caller is the garbage collector.
// - The protected members stay protected (the classes are internal and not sealed), so the tests
//   reach them through the subclasses of the test project.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Textord;

// tablerecog.cpp: the constants of the file and IsWeakTableRow.
internal static class TableRecog
{
    // tablerecog.cpp: kHorizontalSpacing. The amount of space required between the ColPartitions in 2
    // columns of a non-lined table as a multiple of the median width.
    internal const double kHorizontalSpacing = 0.30;

    // tablerecog.cpp: kVerticalSpacing. The amount of space required between the ColPartitions in 2
    // rows of a non-lined table as multiples of the median height.
    internal const double kVerticalSpacing = -0.2;

    // tablerecog.cpp: kCellSplitRowThreshold. The number of cells that the grid lines may intersect.
    internal const int kCellSplitRowThreshold = 0;

    // tablerecog.cpp: kCellSplitColumnThreshold.
    internal const int kCellSplitColumnThreshold = 0;

    // tablerecog.cpp: kLinedTableMinVerticalLines. For lined tables, the number of required lines.
    internal const int kLinedTableMinVerticalLines = 3;

    // tablerecog.cpp: kLinedTableMinHorizontalLines.
    internal const int kLinedTableMinHorizontalLines = 3;

    // tablerecog.cpp: kRequiredColumns. Number of columns required, as a fraction of the most columns found.
    internal const double kRequiredColumns = 0.7;

    // tablerecog.cpp: kMarginFactor. The tolerance for comparing margins of potential tables.
    internal const double kMarginFactor = 1.1;

    // tablerecog.cpp: kMaxRowSize. The first and last row should be consistent cell height.
    internal const double kMaxRowSize = 2.5;

    // tablerecog.cpp: kGoodRowNumberOfColumnsSmall. Number of filled columns required to form a strong
    // table row. For small tables, this is an absolute number.
    internal static readonly double[] kGoodRowNumberOfColumnsSmall = { 2, 2, 2, 2, 2, 3, 3 };

    // tablerecog.cpp: kGoodRowNumberOfColumnsLarge. For large tables, it is a relative number.
    internal const double kGoodRowNumberOfColumnsLarge = 0.7;

    // tablerecog.cpp: kMinFilledArea. The amount of area that must be covered in a cell by
    // ColPartitions to be considered "filled".
    internal const double kMinFilledArea = 0.35;

    // ASSERT_HOST of tablerecog.cpp: throws instead of aborting.
    internal static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException(text);
        }
    }

    // tablerecog.cpp: IsWeakTableRow. Indicates that a table row is weak: it has many missing data
    // cells or very large cell heights compared to the rest of the table.
    internal static bool IsWeakTableRow(StructuredTable table, int row)
    {
        if (!table.VerifyRowFilled(row))
        {
            return false;
        }

        double threshold;
        if (table.column_count() < (uint)kGoodRowNumberOfColumnsSmall.Length)
        {
            threshold = kGoodRowNumberOfColumnsSmall[table.column_count()];
        }
        else
        {
            threshold = table.column_count() * kGoodRowNumberOfColumnsLarge;
        }

        return table.CountFilledCellsInRow(row) < threshold;
    }
}

// tablerecog.h: StructuredTable.
internal class StructuredTable
{
    // Input data, used as read only data to make decisions.
    protected ColPartitionGrid? text_grid_; // Text ColPartitions
    protected ColPartitionGrid? line_grid_; // Line ColPartitions

    // Table structure. bounding box is a convenient external representation. cell_x_ and cell_y_
    // indicate the grid lines.
    protected TBOX bounding_box_;               // Bounding box
    protected List<int> cell_x_ = new List<int>(); // Locations of vertical divisions (sorted)
    protected List<int> cell_y_ = new List<int>(); // Locations of horizontal divisions (sorted)
    protected bool is_lined_;                   // Is the table backed up by a line structure

    // Table margins, set via CalculateMargins.
    protected int space_above_;
    protected int space_below_;
    protected int space_left_;
    protected int space_right_;
    protected int median_cell_height_;
    protected int median_cell_width_;

    // Filters, used to prevent awkward partitions from destroying structure.
    protected int max_text_height_;

    // tablerecog.cpp: StructuredTable::StructuredTable.
    internal StructuredTable()
    {
        text_grid_ = null;
        line_grid_ = null;
        is_lined_ = false;
        space_above_ = 0;
        space_below_ = 0;
        space_left_ = 0;
        space_right_ = 0;
        median_cell_height_ = 0;
        median_cell_width_ = 0;
        max_text_height_ = int.MaxValue;
    }

    // tablerecog.cpp: StructuredTable::Init.
    internal void Init()
    {
    }

    // tablerecog.cpp: StructuredTable::set_text_grid.
    internal void set_text_grid(ColPartitionGrid? text_grid)
    {
        text_grid_ = text_grid;
    }

    // tablerecog.cpp: StructuredTable::set_line_grid.
    internal void set_line_grid(ColPartitionGrid? line_grid)
    {
        line_grid_ = line_grid;
    }

    // tablerecog.cpp: StructuredTable::set_max_text_height.
    internal void set_max_text_height(int height)
    {
        max_text_height_ = height;
    }

    // tablerecog.cpp: StructuredTable::is_lined.
    internal bool is_lined()
    {
        return is_lined_;
    }

    // tablerecog.cpp: StructuredTable::row_count.
    internal uint row_count()
    {
        return cell_y_.Count == 0 ? 0u : (uint)(cell_y_.Count - 1);
    }

    // tablerecog.cpp: StructuredTable::column_count.
    internal uint column_count()
    {
        return cell_x_.Count == 0 ? 0u : (uint)(cell_x_.Count - 1);
    }

    // tablerecog.cpp: StructuredTable::cell_count.
    internal uint cell_count()
    {
        return row_count() * column_count();
    }

    // tablerecog.cpp: StructuredTable::set_bounding_box.
    internal void set_bounding_box(TBOX box)
    {
        bounding_box_ = box;
    }

    // tablerecog.cpp: StructuredTable::bounding_box.
    internal TBOX bounding_box()
    {
        return bounding_box_;
    }

    // tablerecog.cpp: StructuredTable::median_cell_height.
    internal int median_cell_height()
    {
        return median_cell_height_;
    }

    // tablerecog.cpp: StructuredTable::median_cell_width.
    internal int median_cell_width()
    {
        return median_cell_width_;
    }

    // tablerecog.cpp: StructuredTable::row_height.
    internal int row_height(uint row)
    {
        TableRecog.AssertHost(row < row_count(), "StructuredTable::row_height: ASSERT_HOST(row < row_count()) failed.");
        return cell_y_[(int)row + 1] - cell_y_[(int)row];
    }

    // tablerecog.cpp: StructuredTable::column_width.
    internal int column_width(uint column)
    {
        TableRecog.AssertHost(column < column_count(), "StructuredTable::column_width: ASSERT_HOST(column < column_count()) failed.");
        return cell_x_[(int)column + 1] - cell_x_[(int)column];
    }

    // tablerecog.cpp: StructuredTable::space_above.
    internal int space_above()
    {
        return space_above_;
    }

    // tablerecog.cpp: StructuredTable::space_below.
    internal int space_below()
    {
        return space_below_;
    }

    // tablerecog.cpp: StructuredTable::FindLinedStructure.
    // At this point, we know that the lines are contained by the box (by FindLinesBoundingBox). So
    // try to find the cell structure and make sure it works out. The assumption is that all lines
    // span the table. If this assumption fails, the VerifyLinedTable method will abort the lined table.
    internal bool FindLinedStructure()
    {
        ClearStructure();

        // Search for all of the lines in the current box. Update the cellular structure with the
        // exact lines.
        GridSearch<ColPartition> box_search = new GridSearch<ColPartition>(line_grid_!);
        box_search.SetUniqueMode(true);
        box_search.StartRectSearch(bounding_box_);
        ColPartition? line;

        while ((line = box_search.NextRectSearch()) != null)
        {
            if (line.IsHorizontalLine())
            {
                cell_y_.Add(line.MidY());
            }
            if (line.IsVerticalLine())
            {
                cell_x_.Add(line.MidX());
            }
        }

        // HasSignificantLines should guarantee cells. Because that code is a different class, just
        // gracefully return false. This could be an assert.
        if (cell_x_.Count < 3 || cell_y_.Count < 3)
        {
            return false;
        }

        // Sort and remove duplicates that may have occurred due to split lines.
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(cell_x_));
        UniqueErase(cell_x_);
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(cell_y_));
        UniqueErase(cell_y_);

        // The border should be the extents of line boxes, not middle.
        cell_x_[0] = bounding_box_.left();
        cell_x_[cell_x_.Count - 1] = bounding_box_.right();
        cell_y_[0] = bounding_box_.bottom();
        cell_y_[cell_y_.Count - 1] = bounding_box_.top();

        // Remove duplicates that may have occurred due to moving the borders.
        UniqueErase(cell_x_);
        UniqueErase(cell_y_);

        CalculateMargins();
        CalculateStats();
        is_lined_ = VerifyLinedTableCells();
        return is_lined_;
    }

    // tablerecog.cpp: StructuredTable::FindWhitespacedStructure. Finds the cellular structure given a
    // particular box.
    internal bool FindWhitespacedStructure()
    {
        ClearStructure();
        FindWhitespacedColumns();
        FindWhitespacedRows();

        if (!VerifyWhitespacedTable())
        {
            return false;
        }
        else
        {
            bounding_box_.set_left(cell_x_[0]);
            bounding_box_.set_right(cell_x_[cell_x_.Count - 1]);
            bounding_box_.set_bottom(cell_y_[0]);
            bounding_box_.set_top(cell_y_[cell_y_.Count - 1]);
            AbsorbNearbyLines();
            CalculateMargins();
            CalculateStats();
            return true;
        }
    }

    // tablerecog.cpp: StructuredTable::DoesPartitionFit. Tests if a partition fits inside the table
    // structure. Partitions must fully span a grid line in order to intersect it.
    internal bool DoesPartitionFit(ColPartition part)
    {
        TBOX box = part.bounding_box();
        foreach (int i in cell_x_)
        {
            if (box.left() < i && i < box.right())
            {
                return false;
            }
        }
        foreach (int i in cell_y_)
        {
            if (box.bottom() < i && i < box.top())
            {
                return false;
            }
        }
        return true;
    }

    // tablerecog.cpp: StructuredTable::CountFilledCells(void). Checks if a sub-table has multiple data
    // cells filled.
    internal int CountFilledCells()
    {
        return CountFilledCells(0u, row_count() - 1u, 0u, column_count() - 1u);
    }

    // tablerecog.cpp: StructuredTable::CountFilledCellsInRow.
    internal int CountFilledCellsInRow(int row)
    {
        return CountFilledCells((uint)row, (uint)row, 0u, column_count() - 1u);
    }

    // tablerecog.cpp: StructuredTable::CountFilledCellsInColumn.
    internal int CountFilledCellsInColumn(int column)
    {
        return CountFilledCells(0u, row_count() - 1u, (uint)column, (uint)column);
    }

    // tablerecog.cpp: StructuredTable::CountFilledCells(unsigned, unsigned, unsigned, unsigned).
    internal int CountFilledCells(uint row_start, uint row_end, uint column_start, uint column_end)
    {
        TableRecog.AssertHost(row_start <= row_end && row_end < row_count(), "StructuredTable::CountFilledCells: ASSERT_HOST(row_start <= row_end && row_end < row_count()) failed.");
        TableRecog.AssertHost(column_start <= column_end && column_end < column_count(), "StructuredTable::CountFilledCells: ASSERT_HOST(column_start <= column_end && column_end < column_count()) failed.");
        int cell_count = 0;
        TBOX cell_box = default;
        for (uint row = row_start; row <= row_end; ++row)
        {
            cell_box.set_bottom(cell_y_[(int)row]);
            cell_box.set_top(cell_y_[(int)row + 1]);
            for (uint col = column_start; col <= column_end; ++col)
            {
                cell_box.set_left(cell_x_[(int)col]);
                cell_box.set_right(cell_x_[(int)col + 1]);
                if (CountPartitions(cell_box) > 0)
                {
                    ++cell_count;
                }
            }
        }
        return cell_count;
    }

    // tablerecog.cpp: StructuredTable::VerifyRowFilled. Makes sure that at least one cell in a row has
    // substantial area filled. This can filter out large whitespace caused by growing tables too far
    // and page numbers.
    internal bool VerifyRowFilled(int row)
    {
        for (uint i = 0; i < column_count(); ++i)
        {
            double area_filled = CalculateCellFilledPercentage((uint)row, i);
            if (area_filled >= TableRecog.kMinFilledArea)
            {
                return true;
            }
        }
        return false;
    }

    // tablerecog.cpp: StructuredTable::CalculateCellFilledPercentage. Finds the filled area in a cell.
    // Assume ColPartitions do not overlap for simplicity (even though they do).
    internal double CalculateCellFilledPercentage(uint row, uint column)
    {
        TableRecog.AssertHost(row <= row_count(), "StructuredTable::CalculateCellFilledPercentage: ASSERT_HOST(row <= row_count()) failed.");
        TableRecog.AssertHost(column <= column_count(), "StructuredTable::CalculateCellFilledPercentage: ASSERT_HOST(column <= column_count()) failed.");
        TBOX kCellBox = new TBOX(unchecked((short)cell_x_[(int)column]), unchecked((short)cell_y_[(int)row]), unchecked((short)cell_x_[(int)column + 1]), unchecked((short)cell_y_[(int)row + 1]));
        TableRecog.AssertHost(!kCellBox.null_box(), "StructuredTable::CalculateCellFilledPercentage: ASSERT_HOST(!kCellBox.null_box()) failed.");

        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(kCellBox);
        double area_covered = 0;
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (text.IsTextType())
            {
                area_covered += text.bounding_box().intersection(kCellBox).area();
            }
        }
        int current_area = kCellBox.area();
        if (current_area == 0)
        {
            return 1.0;
        }
        return Math.Min(1.0, area_covered / current_area);
    }

    // tablerecog.cpp: StructuredTable::ClearStructure. Clear structure information.
    protected void ClearStructure()
    {
        cell_x_.Clear();
        cell_y_.Clear();
        is_lined_ = false;
        space_above_ = 0;
        space_below_ = 0;
        space_left_ = 0;
        space_right_ = 0;
        median_cell_height_ = 0;
        median_cell_width_ = 0;
    }

    // tablerecog.cpp: StructuredTable::VerifyLinedTableCells. When a table has lines, the lines should
    // not intersect any partitions. The following function makes sure the previous assumption is met.
    protected bool VerifyLinedTableCells()
    {
        // Function only called when lines exist.
        TableRecog.AssertHost(cell_y_.Count >= 2 && cell_x_.Count >= 2, "StructuredTable::VerifyLinedTableCells: ASSERT_HOST(cell_y_.size() >= 2 && cell_x_.size() >= 2) failed.");
        foreach (int i in cell_y_)
        {
            if (CountHorizontalIntersections(i) > 0)
            {
                return false;
            }
        }
        foreach (int i in cell_x_)
        {
            if (CountVerticalIntersections(i) > 0)
            {
                return false;
            }
        }
        return true;
    }

    // tablerecog.cpp: StructuredTable::VerifyWhitespacedTable. The criteria for a table: at least 2x3
    // or 3x2.
    protected bool VerifyWhitespacedTable()
    {
        return row_count() >= 2 && column_count() >= 2 && cell_count() >= 6;
    }

    // tablerecog.cpp: StructuredTable::FindWhitespacedColumns. Finds vertical splits in the
    // ColPartitions of text_grid_ by considering all possible "good" guesses. A good guess is just the
    // left/right sides of the partitions.
    protected void FindWhitespacedColumns()
    {
        // Set of the extents of all partitions on the page.
        List<int> left_sides = new List<int>();
        List<int> right_sides = new List<int>();

        // Look at each text partition. We want to find the partitions that have extremal left/right
        // sides. These will give us a basis for the table columns.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(bounding_box_);
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (!text.IsTextType())
            {
                continue;
            }

            TableRecog.AssertHost(text.bounding_box().left() < text.bounding_box().right(), "StructuredTable::FindWhitespacedColumns: ASSERT_HOST(text->bounding_box().left() < text->bounding_box().right()) failed.");
            int spacing = (int)(text.median_width() * TableRecog.kHorizontalSpacing / 2.0 + 0.5);
            left_sides.Add(text.bounding_box().left() - spacing);
            right_sides.Add(text.bounding_box().right() + spacing);
        }
        // It causes disaster below, so avoid it!
        if (left_sides.Count == 0 || right_sides.Count == 0)
        {
            return;
        }

        // Since data may be inserted in grid order, we sort the left/right sides.
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(left_sides));
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(right_sides));

        // At this point, in the "merged list", we expect to have a left side, followed by either more
        // left sides or a right side. The last number should be a right side. We find places where the
        // splits occur by looking for "valleys".
        FindCellSplitLocations(left_sides, right_sides, TableRecog.kCellSplitColumnThreshold, cell_x_);
    }

    // tablerecog.cpp: StructuredTable::FindWhitespacedRows. Finds horizontal splits in the
    // ColPartitions of text_grid_ by considering all possible "good" guesses. A good guess is just the
    // bottom/top sides of the partitions.
    protected void FindWhitespacedRows()
    {
        // Set of the extents of all partitions on the page.
        List<int> bottom_sides = new List<int>();
        List<int> top_sides = new List<int>();
        // We will be "shrinking" partitions, so keep the min/max around to make sure the bottom/top
        // lines do not intersect text.
        int min_bottom = int.MaxValue;
        int max_top = int.MinValue;

        // Look at each text partition. We want to find the partitions that have extremal bottom/top
        // sides. These will give us a basis for the table rows. Because the textlines can be skewed and
        // close due to warping, the height of the partitions is toned down a little bit.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(bounding_box_);
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (!text.IsTextType())
            {
                continue;
            }

            TableRecog.AssertHost(text.bounding_box().bottom() < text.bounding_box().top(), "StructuredTable::FindWhitespacedRows: ASSERT_HOST(text->bounding_box().bottom() < text->bounding_box().top()) failed.");
            min_bottom = Math.Min(min_bottom, (int)text.bounding_box().bottom());
            max_top = Math.Max(max_top, (int)text.bounding_box().top());

            // Ignore "tall" text partitions, as these are usually false positive vertical text or
            // multiple lines pulled together.
            if (text.bounding_box().height() > max_text_height_)
            {
                continue;
            }

            int spacing = (int)(text.bounding_box().height() * TableRecog.kVerticalSpacing / 2.0 + 0.5);
            int bottom = text.bounding_box().bottom() - spacing;
            int top = text.bounding_box().top() + spacing;
            // For horizontal text, the factor can be negative. This should probably cause a warning or
            // failure. I haven't actually checked if it happens.
            if (bottom >= top)
            {
                continue;
            }

            bottom_sides.Add(bottom);
            top_sides.Add(top);
        }
        // It causes disaster below, so avoid it!
        if (bottom_sides.Count == 0 || top_sides.Count == 0)
        {
            return;
        }

        // Since data may be inserted in grid order, we sort the bottom/top sides.
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(bottom_sides));
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(top_sides));

        // At this point, in the "merged list", we expect to have a bottom side, followed by either more
        // bottom sides or a top side. The last number should be a top side.
        FindCellSplitLocations(bottom_sides, top_sides, TableRecog.kCellSplitRowThreshold, cell_y_);

        // Recover the min/max correctly since it was shifted.
        cell_y_[0] = min_bottom;
        cell_y_[cell_y_.Count - 1] = max_top;
    }

    // tablerecog.cpp: StructuredTable::CalculateMargins. Calculates the whitespace around the table
    // using the table boundary and the supplied grids (set_text_grid and set_line_grid).
    protected void CalculateMargins()
    {
        space_above_ = int.MaxValue;
        space_below_ = int.MaxValue;
        space_right_ = int.MaxValue;
        space_left_ = int.MaxValue;
        UpdateMargins(text_grid_);
        UpdateMargins(line_grid_);
    }

    // tablerecog.cpp: StructuredTable::UpdateMargins. Finds the nearest partition in grid to the table
    // boundaries and updates the margin.
    protected void UpdateMargins(ColPartitionGrid? grid)
    {
        int below = FindVerticalMargin(grid, bounding_box_.bottom(), true);
        space_below_ = Math.Min(space_below_, below);
        int above = FindVerticalMargin(grid, bounding_box_.top(), false);
        space_above_ = Math.Min(space_above_, above);
        int left = FindHorizontalMargin(grid, bounding_box_.left(), true);
        space_left_ = Math.Min(space_left_, left);
        int right = FindHorizontalMargin(grid, bounding_box_.right(), false);
        space_right_ = Math.Min(space_right_, right);
    }

    // tablerecog.cpp: StructuredTable::FindVerticalMargin.
    protected int FindVerticalMargin(ColPartitionGrid? grid, int border, bool decrease)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(grid!);
        gsearch.SetUniqueMode(true);
        gsearch.StartVerticalSearch(bounding_box_.left(), bounding_box_.right(), border);
        ColPartition? part;
        while ((part = gsearch.NextVerticalSearch(decrease)) != null)
        {
            if (!part.IsTextType() && !part.IsHorizontalLine())
            {
                continue;
            }
            int distance = decrease ? border - part.bounding_box().top() : part.bounding_box().bottom() - border;
            if (distance >= 0)
            {
                return distance;
            }
        }
        return int.MaxValue;
    }

    // tablerecog.cpp: StructuredTable::FindHorizontalMargin.
    protected int FindHorizontalMargin(ColPartitionGrid? grid, int border, bool decrease)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(grid!);
        gsearch.SetUniqueMode(true);
        gsearch.StartSideSearch(border, bounding_box_.bottom(), bounding_box_.top());
        ColPartition? part;
        while ((part = gsearch.NextSideSearch(decrease)) != null)
        {
            if (!part.IsTextType() && !part.IsVerticalLine())
            {
                continue;
            }
            int distance = decrease ? border - part.bounding_box().right() : part.bounding_box().left() - border;
            if (distance >= 0)
            {
                return distance;
            }
        }
        return int.MaxValue;
    }

    // tablerecog.cpp: StructuredTable::CalculateStats. Calculates stats on the table, namely the median
    // cell height and width.
    protected void CalculateStats()
    {
        const int kMaxCellHeight = 1000;
        const int kMaxCellWidth = 1000;
        STATS height_stats = new STATS(0, kMaxCellHeight);
        STATS width_stats = new STATS(0, kMaxCellWidth);

        for (uint i = 0; i < row_count(); ++i)
        {
            height_stats.add(row_height(i), (int)column_count());
        }
        for (uint i = 0; i < column_count(); ++i)
        {
            width_stats.add(column_width(i), (int)row_count());
        }

        median_cell_height_ = (int)(height_stats.median() + 0.5);
        median_cell_width_ = (int)(width_stats.median() + 0.5);
    }

    // tablerecog.cpp: StructuredTable::AbsorbNearbyLines. Looks for grid lines near the current bounding
    // box and grows the bounding box to include them if no intersections will occur as a result.
    protected void AbsorbNearbyLines()
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(line_grid_!);
        gsearch.SetUniqueMode(true);

        // Is the closest line above good? Loop multiple times for tables with multi-line (sometimes 2)
        // borders. Limit the number of lines by making sure they stay within a table cell or so.
        ColPartition? line = null;
        gsearch.StartVerticalSearch(bounding_box_.left(), bounding_box_.right(), bounding_box_.top());
        while ((line = gsearch.NextVerticalSearch(false)) != null)
        {
            if (!line.IsHorizontalLine())
            {
                break;
            }
            TBOX text_search = new TBOX(bounding_box_.left(), unchecked((short)(bounding_box_.top() + 1)), bounding_box_.right(), unchecked((short)line.MidY()));
            if (text_search.height() > median_cell_height_ * 2)
            {
                break;
            }
            if (CountPartitions(text_search) > 0)
            {
                break;
            }
            bounding_box_.set_top(line.MidY());
        }
        // As above, is the closest line below good?
        line = null;
        gsearch.StartVerticalSearch(bounding_box_.left(), bounding_box_.right(), bounding_box_.bottom());
        while ((line = gsearch.NextVerticalSearch(true)) != null)
        {
            if (!line.IsHorizontalLine())
            {
                break;
            }
            TBOX text_search = new TBOX(bounding_box_.left(), unchecked((short)line.MidY()), bounding_box_.right(), unchecked((short)(bounding_box_.bottom() - 1)));
            if (text_search.height() > median_cell_height_ * 2)
            {
                break;
            }
            if (CountPartitions(text_search) > 0)
            {
                break;
            }
            bounding_box_.set_bottom(line.MidY());
        }
        // TODO(nbeato): vertical lines
    }

    // tablerecog.cpp: StructuredTable::FindCellSplitLocations. Nice utility function for finding
    // partition gaps. You feed it a sorted list of all of the mins/maxes of the partitions in the table,
    // and it gives you the gaps (middle). This works for both vertical and horizontal gaps.
    //
    // "max_merged" indicates both the minimum number of stacked partitions to cause a cell (add 1 to
    // it), and the maximum number of partitions that a grid line can intersect. For example, if
    // max_merged is 0, then lines are inserted wherever space exists between partitions.
    //
    // This function finds all "0 valleys" (of any length) given two arrays. The arrays are the mins
    // and maxes of partitions (either left and right or bottom and top). The first and last items are
    // extremal values of the list and known. NOTE: This function assumes the lists are sorted!
    protected static void FindCellSplitLocations(List<int> min_list, List<int> max_list, int max_merged, List<int> locations)
    {
        locations.Clear();
        TableRecog.AssertHost(min_list.Count == max_list.Count, "StructuredTable::FindCellSplitLocations: ASSERT_HOST(min_list.size() == max_list.size()) failed.");
        if (min_list.Count == 0)
        {
            return;
        }
        TableRecog.AssertHost(min_list[0] < max_list[0], "StructuredTable::FindCellSplitLocations: ASSERT_HOST(min_list.at(0) < max_list.at(0)) failed.");
        TableRecog.AssertHost(min_list[min_list.Count - 1] < max_list[max_list.Count - 1], "StructuredTable::FindCellSplitLocations: ASSERT_HOST(min_list.at(min_list.size() - 1) < max_list.at(max_list.size() - 1)) failed.");

        locations.Add(min_list[0]);
        int min_index = 0;
        int max_index = 0;
        int stacked_partitions = 0;
        int last_cross_position = int.MaxValue;
        // max_index will expire after min_index. However, we can't "increase" the hill size if
        // min_index expired. So finish processing when min_index expires.
        while (min_index < min_list.Count)
        {
            // Increase the hill count.
            if (min_list[min_index] < max_list[max_index])
            {
                ++stacked_partitions;
                if (last_cross_position != int.MaxValue && stacked_partitions > max_merged)
                {
                    int mid = (last_cross_position + min_list[min_index]) / 2;
                    locations.Add(mid);
                    last_cross_position = int.MaxValue;
                }
                ++min_index;
            }
            else
            {
                // Decrease the hill count.
                --stacked_partitions;
                if (last_cross_position == int.MaxValue && stacked_partitions <= max_merged)
                {
                    last_cross_position = max_list[max_index];
                }
                ++max_index;
            }
        }
        locations.Add(max_list[max_list.Count - 1]);
    }

    // tablerecog.cpp: StructuredTable::CountVerticalIntersections. Counts the number of partitions in
    // the table box that intersect the given x value.
    protected int CountVerticalIntersections(int x)
    {
        int count = 0;
        // Make a small box to keep the search time down.
        int kGridSize = text_grid_!.gridsize();
        TBOX vertical_box = bounding_box_;
        vertical_box.set_left(x - kGridSize);
        vertical_box.set_right(x + kGridSize);

        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(vertical_box);
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (!text.IsTextType())
            {
                continue;
            }
            TBOX box = text.bounding_box();
            if (box.left() < x && x < box.right())
            {
                ++count;
            }
        }
        return count;
    }

    // tablerecog.cpp: StructuredTable::CountHorizontalIntersections. Counts the number of partitions in
    // the table box that intersect the given y value.
    protected int CountHorizontalIntersections(int y)
    {
        int count = 0;
        // Make a small box to keep the search time down.
        int kGridSize = text_grid_!.gridsize();
        TBOX horizontal_box = bounding_box_;
        horizontal_box.set_bottom(y - kGridSize);
        horizontal_box.set_top(y + kGridSize);

        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(horizontal_box);
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (!text.IsTextType())
            {
                continue;
            }

            TBOX box = text.bounding_box();
            if (box.bottom() < y && y < box.top())
            {
                ++count;
            }
        }
        return count;
    }

    // tablerecog.cpp: StructuredTable::CountPartitions. Counts how many text partitions are in this
    // box. This is used to count partitions in cells, as that can indicate how "strong" a potential
    // table row/column (or even full table) actually is.
    protected int CountPartitions(TBOX box)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartRectSearch(box);
        int count = 0;
        ColPartition? text;
        while ((text = gsearch.NextRectSearch()) != null)
        {
            if (text.IsTextType())
            {
                ++count;
            }
        }
        return count;
    }

    // std::unique followed by erase: removes every element equal to the element before it.
    private static void UniqueErase(List<int> items)
    {
        if (items.Count == 0)
        {
            return;
        }
        int write = 1;
        for (int read = 1; read < items.Count; ++read)
        {
            if (items[read] != items[write - 1])
            {
                items[write] = items[read];
                ++write;
            }
        }
        items.RemoveRange(write, items.Count - write);
    }
}

// tablerecog.h: TableRecognizer.
internal class TableRecognizer
{
    // Input data, used as read only data to make decisions.
    protected ColPartitionGrid? text_grid_ = null; // Text ColPartitions
    protected ColPartitionGrid? line_grid_ = null; // Line ColPartitions

    // Table constraints, a "good" table must satisfy these.
    protected int min_height_ = 0;
    protected int min_width_ = 0;

    // Filters, used to prevent awkward partitions from destroying structure.
    protected int max_text_height_ = int.MaxValue; // Horizontal lines may intersect taller text.

    // tablerecog.cpp: TableRecognizer::Init.
    internal void Init()
    {
    }

    // tablerecog.cpp: TableRecognizer::set_text_grid.
    internal void set_text_grid(ColPartitionGrid? text_grid)
    {
        text_grid_ = text_grid;
    }

    // tablerecog.cpp: TableRecognizer::set_line_grid.
    internal void set_line_grid(ColPartitionGrid? line_grid)
    {
        line_grid_ = line_grid;
    }

    // tablerecog.cpp: TableRecognizer::set_min_height.
    internal void set_min_height(int height)
    {
        min_height_ = height;
    }

    // tablerecog.cpp: TableRecognizer::set_min_width.
    internal void set_min_width(int width)
    {
        min_width_ = width;
    }

    // tablerecog.cpp: TableRecognizer::set_max_text_height.
    internal void set_max_text_height(int height)
    {
        max_text_height_ = height;
    }

    // tablerecog.cpp: TableRecognizer::RecognizeTable. Given a guess location, tries to find a
    // structured grid in the area. On success, returns a new StructuredTable; otherwise null.
    internal StructuredTable? RecognizeTable(TBOX guess)
    {
        StructuredTable table = new StructuredTable();
        table.Init();
        table.set_text_grid(text_grid_);
        table.set_line_grid(line_grid_);
        table.set_max_text_height(max_text_height_);

        // Try to solve this simple case, a table with *both* vertical and horizontal lines.
        if (RecognizeLinedTable(guess, table))
        {
            return table;
        }

        // Fallback to whitespace if that failed.
        if (RecognizeWhitespacedTable(guess, table))
        {
            return table;
        }

        // No table found...
        return null;
    }

    // tablerecog.cpp: TableRecognizer::RecognizeLinedTable. Returns true if the given box has a lined
    // table within it. The table argument is updated with the table if the table exists.
    protected bool RecognizeLinedTable(TBOX guess_box, StructuredTable table)
    {
        if (!HasSignificantLines(guess_box))
        {
            return false;
        }
        TBOX line_bound = guess_box;
        if (!FindLinesBoundingBox(ref line_bound))
        {
            return false;
        }
        table.set_bounding_box(line_bound);
        return table.FindLinedStructure();
    }

    // tablerecog.cpp: TableRecognizer::HasSignificantLines. Quick implementation: counts the number of
    // lines in the box.
    protected bool HasSignificantLines(TBOX guess)
    {
        GridSearch<ColPartition> box_search = new GridSearch<ColPartition>(line_grid_!);
        box_search.SetUniqueMode(true);
        box_search.StartRectSearch(guess);
        ColPartition? line;
        int vertical_count = 0;
        int horizontal_count = 0;

        while ((line = box_search.NextRectSearch()) != null)
        {
            if (line.IsHorizontalLine())
            {
                ++horizontal_count;
            }
            if (line.IsVerticalLine())
            {
                ++vertical_count;
            }
        }

        return vertical_count >= TableRecog.kLinedTableMinVerticalLines && horizontal_count >= TableRecog.kLinedTableMinHorizontalLines;
    }

    // tablerecog.cpp: TableRecognizer::FindLinesBoundingBox. Given a bounding box with a bunch of
    // horizontal / vertical lines, finds the extents of all of these lines iteratively. The box will be
    // at least as large as guess.
    protected bool FindLinesBoundingBox(ref TBOX bounding_box)
    {
        // The first iteration will tell us if there are lines present and shrink the box to a minimal
        // iterative size.
        if (!FindLinesBoundingBoxIteration(ref bounding_box))
        {
            return false;
        }

        // Keep growing until the area of the table stabilizes. The box can only get bigger, increasing
        // area.
        bool changed = true;
        while (changed)
        {
            changed = false;
            int old_area = bounding_box.area();
            bool check = FindLinesBoundingBoxIteration(ref bounding_box);
            // At this point, the function will return true.
            TableRecog.AssertHost(check, "TableRecognizer::FindLinesBoundingBox: ASSERT_HOST(check) failed.");
            TableRecog.AssertHost(bounding_box.area() >= old_area, "TableRecognizer::FindLinesBoundingBox: ASSERT_HOST(bounding_box->area() >= old_area) failed.");
            changed = bounding_box.area() > old_area;
        }

        return true;
    }

    // tablerecog.cpp: TableRecognizer::FindLinesBoundingBoxIteration. One iteration of the search in
    // FindLinesBoundingBox.
    protected bool FindLinesBoundingBoxIteration(ref TBOX bounding_box)
    {
        // Search for all of the lines in the current box, keeping track of extents.
        GridSearch<ColPartition> box_search = new GridSearch<ColPartition>(line_grid_!);
        box_search.SetUniqueMode(true);
        box_search.StartRectSearch(bounding_box);
        ColPartition? line;
        bool first_line = true;

        while ((line = box_search.NextRectSearch()) != null)
        {
            if (line.IsLineType())
            {
                if (first_line)
                {
                    // The first iteration can shrink the box.
                    bounding_box = line.bounding_box();
                    first_line = false;
                }
                else
                {
                    bounding_box = bounding_box + line.bounding_box();
                }
            }
        }
        return !first_line;
    }

    // tablerecog.cpp: TableRecognizer::RecognizeWhitespacedTable. Finds a table that maximizes the
    // whitespace around the table while maximizing the cellular structure.
    protected bool RecognizeWhitespacedTable(TBOX guess_box, StructuredTable table)
    {
        TBOX best_box = guess_box; // Best borders known.
        int best_below = 0;        // Margin size above best table.
        int best_above = 0;        // Margin size below best table.
        TBOX adjusted = guess_box; // The search box.

        // We assume that the guess box is somewhat accurate, so we don't allow the adjusted border to
        // pass half of the guessed area. This prevents "negative" tables from forming.
        int kMidGuessY = (guess_box.bottom() + guess_box.top()) / 2;
        // Keeps track of the most columns in an accepted table. The resulting table may be less than the
        // max, but we don't want to stray too far.
        uint best_cols = 0;
        // Make sure we find a good border.
        bool found_good_border = false;

        // Find the bottom of the table by trying a few different locations. For each location, the top,
        // left, and right are fixed. We start the search in a smaller table to favor best_cols getting a
        // good estimate sooner.
        int last_bottom = int.MaxValue;
        int bottom = NextHorizontalSplit(guess_box.left(), guess_box.right(), kMidGuessY - min_height_ / 2, true);
        int top = NextHorizontalSplit(guess_box.left(), guess_box.right(), kMidGuessY + min_height_ / 2, false);
        adjusted.set_top(top);

        // Headers/footers can be spaced far from everything. Make sure that the space below is greater
        // than the space above the lowest row.
        int previous_below = 0;
        const int kMaxChances = 10;
        int chances = kMaxChances;
        while (bottom != last_bottom)
        {
            adjusted.set_bottom(bottom);

            if (adjusted.height() >= min_height_)
            {
                // Try to fit the grid on the current box. We give it a chance if the number of columns
                // didn't significantly drop.
                table.set_bounding_box(adjusted);
                if (table.FindWhitespacedStructure() && table.column_count() >= best_cols * TableRecog.kRequiredColumns)
                {
                    if (false && TableRecog.IsWeakTableRow(table, 0))
                    {
                        // Currently buggy, but was looking promising so disabled.
                        --chances;
                    }
                    else
                    {
                        // We favor 2 things, 1- Adding rows that have partitioned data. 2- Better
                        // margins (to find header/footer). For better tables, we just look for multiple
                        // cells in the bottom row with data in them. For margins, the space below the
                        // last row should be better than a table with the last row removed.
                        chances = kMaxChances;
                        double max_row_height = TableRecog.kMaxRowSize * table.median_cell_height();
                        if ((table.space_below() * TableRecog.kMarginFactor >= best_below && table.space_below() >= previous_below) || (table.CountFilledCellsInRow(0) > 1 && table.row_height(0) < max_row_height))
                        {
                            best_box.set_bottom(bottom);
                            best_below = table.space_below();
                            best_cols = Math.Max(table.column_count(), best_cols);
                            found_good_border = true;
                        }
                    }
                    previous_below = table.space_below();
                }
                else
                {
                    --chances;
                }
            }
            if (chances <= 0)
            {
                break;
            }

            last_bottom = bottom;
            bottom = NextHorizontalSplit(guess_box.left(), guess_box.right(), last_bottom, true);
        }
        if (!found_good_border)
        {
            return false;
        }

        // Same search for the top of the table.
        found_good_border = false;
        int last_top = int.MinValue;
        top = NextHorizontalSplit(guess_box.left(), guess_box.right(), kMidGuessY + min_height_ / 2, false);
        int previous_above = 0;
        chances = kMaxChances;

        adjusted.set_bottom(best_box.bottom());
        while (last_top != top)
        {
            adjusted.set_top(top);
            if (adjusted.height() >= min_height_)
            {
                table.set_bounding_box(adjusted);
                if (table.FindWhitespacedStructure() && table.column_count() >= best_cols * TableRecog.kRequiredColumns)
                {
                    int last_row = (int)(table.row_count() - 1u);
                    if (false && TableRecog.IsWeakTableRow(table, last_row))
                    {
                        // Currently buggy, but was looking promising so disabled.
                        --chances;
                    }
                    else
                    {
                        chances = kMaxChances;
                        double max_row_height = TableRecog.kMaxRowSize * table.median_cell_height();
                        if ((table.space_above() * TableRecog.kMarginFactor >= best_above && table.space_above() >= previous_above) || (table.CountFilledCellsInRow(last_row) > 1 && table.row_height((uint)last_row) < max_row_height))
                        {
                            best_box.set_top(top);
                            best_above = table.space_above();
                            best_cols = Math.Max(table.column_count(), best_cols);
                            found_good_border = true;
                        }
                    }
                    previous_above = table.space_above();
                }
                else
                {
                    --chances;
                }
            }
            if (chances <= 0)
            {
                break;
            }

            last_top = top;
            top = NextHorizontalSplit(guess_box.left(), guess_box.right(), last_top, false);
        }

        if (!found_good_border)
        {
            return false;
        }

        // If we get here, this shouldn't happen. It can be an assert, but I haven't tested it enough to
        // make it crash things.
        if (best_box.null_box())
        {
            return false;
        }

        // Given the best locations, fit the box to those locations.
        table.set_bounding_box(best_box);
        return table.FindWhitespacedStructure();
    }

    // tablerecog.cpp: TableRecognizer::NextHorizontalSplit. Finds the closest value to y that can
    // safely cause a horizontal split in the partitions.
    protected int NextHorizontalSplit(int left, int right, int y, bool top_to_bottom)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(text_grid_!);
        gsearch.SetUniqueMode(true);
        gsearch.StartVerticalSearch(left, right, y);
        ColPartition? text;
        int last_y = y;
        while ((text = gsearch.NextVerticalSearch(top_to_bottom)) != null)
        {
            if (!text.IsTextType() || !text.IsHorizontalType())
            {
                continue;
            }
            if (text.bounding_box().height() > max_text_height_)
            {
                continue;
            }

            TBOX text_box = text.bounding_box();
            if (top_to_bottom && (last_y >= y || last_y <= text_box.top()))
            {
                last_y = Math.Min(last_y, (int)text_box.bottom());
                continue;
            }
            if (!top_to_bottom && (last_y <= y || last_y >= text_box.bottom()))
            {
                last_y = Math.Max(last_y, (int)text_box.top());
                continue;
            }

            return last_y;
        }
        // If none is found, we at least want to preserve the min/max, which defines the overlap of y
        // with the last partition in the grid.
        return last_y;
    }
}
