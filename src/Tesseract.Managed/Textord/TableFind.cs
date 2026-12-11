// Port of Tesseract 5.5.5 src/textord/tablefind.h and src/textord/tablefind.cpp (M4.13): ColSegment,
// TableFinder, and the file-level constants.
//
// Not ported, with reasons:
// - Debug display code: ColSegment::BoxColor, TableFinder::MakeWindow, DisplayColSegments,
//   DisplayColPartitions (both overloads) and DisplayColPartitionConnections. They draw into a
//   ScrollView, and the reference build is GRAPHICS_DISABLED, where upstream does not compile them.
// - The parameters textord_show_tables, textord_tablefind_show_mark and textord_tablefind_show_stats.
//   Upstream declares them only when GRAPHICS_DISABLED is not defined, so they do not exist in the
//   reference build and are not in the parameter registry. Every branch they guard only draws.
//   textord_tablefind_recognize_tables is ported (it is read from the registry like the other
//   textord parameters).
// - The destructor and DeleteObject: the garbage collector releases the partitions and segments. The
//   deleted partitions all have empty partner lists (they are shallow copies or split pieces), so
//   the partner unlinking of the C++ destructor has no effect here.
// - The deletes in RecognizeTables (table_structure and the rejected found_table): the garbage
//   collector releases them.
//
// Notes on fidelity:
// - The protected members of TableFinder are "protected internal" so that the test subclass of
//   unittest/tablefind_test.cc (TestableTableFinder) and the differential tests can reach them.
// - GridMergeTableRegions holds `const TBOX &box = seg->bounding_box()` upstream, a reference that
//   changes when seg->InsertBox grows the segment inside the neighbour loop. The port reads
//   seg.bounding_box() at each use to keep that behaviour.
// - Arrays indexed by coordinates (table_region, table_xprojection) throw IndexOutOfRangeException
//   where upstream would write outside of the array (undefined behaviour).
// - std::vector<ColPartition*> is List<ColPartition>; ColPartitionSet** is ColPartitionSet?[].
// - ASSERT_HOST failures throw TessErrorException.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>;
using ColSegment_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColSegment>.Iterator;
using ColSegment_CLIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColSegment>;
using ColSegment_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.ColSegment>.Iterator;
using ColSegment_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.ColSegment>;
using ColPartitionGridSearch = Tesseract.Textord.GridSearch<Tesseract.Textord.ColPartition>;
using ColSegmentGridSearch = Tesseract.Textord.GridSearch<Tesseract.Textord.ColSegment>;
using ColSegmentGrid = Tesseract.Textord.BBGrid<Tesseract.Textord.ColSegment>;

namespace Tesseract.Textord;

// tablefind.h: enum ColSegType. Possible types for a column segment.
internal enum ColSegType
{
    COL_UNKNOWN,
    COL_TEXT,
    COL_TABLE,
    COL_MIXED,
    COL_COUNT,
}

// tablefind.h: class ColSegment. ColSegment holds rectangular blocks that represent segmentation of
// a page into regions containing single column text/table. ColSegment_LIST is the ELIST of
// ColSegments (IntrusiveForwardList), ColSegment_CLIST the CLIST (ConsList).
internal sealed class ColSegment : IntrusiveForwardList<ColSegment>.Link, IBBox
{
    private TBOX bounding_box_ = new TBOX(); // bounding box
    private int num_table_cells_;
    private int num_text_cells_;
    private ColSegType type_;

    // tablefind.cpp: ColSegment::ColSegment.
    internal ColSegment()
    {
        num_table_cells_ = 0;
        num_text_cells_ = 0;
        type_ = ColSegType.COL_UNKNOWN;
    }

    // tablefind.h: ColSegment::bounding_box.
    public TBOX bounding_box()
    {
        return bounding_box_;
    }

    // tablefind.h: ColSegment::set_top.
    internal void set_top(int y)
    {
        bounding_box_.set_top(y);
    }

    // tablefind.h: ColSegment::set_bottom.
    internal void set_bottom(int y)
    {
        bounding_box_.set_bottom(y);
    }

    // tablefind.h: ColSegment::set_left.
    internal void set_left(int x)
    {
        bounding_box_.set_left(x);
    }

    // tablefind.h: ColSegment::set_right.
    internal void set_right(int x)
    {
        bounding_box_.set_right(x);
    }

    // tablefind.h: ColSegment::set_bounding_box.
    internal void set_bounding_box(TBOX other)
    {
        bounding_box_ = other;
    }

    // tablefind.h: ColSegment::get_num_table_cells.
    internal int get_num_table_cells()
    {
        return num_table_cells_;
    }

    // tablefind.h: ColSegment::set_num_table_cells.
    // Set the number of table colpartitions covered by the bounding_box_.
    internal void set_num_table_cells(int n)
    {
        num_table_cells_ = n;
    }

    // tablefind.h: ColSegment::get_num_text_cells.
    internal int get_num_text_cells()
    {
        return num_text_cells_;
    }

    // tablefind.h: ColSegment::set_num_text_cells.
    // Set the number of text colpartitions covered by the bounding_box_.
    internal void set_num_text_cells(int n)
    {
        num_text_cells_ = n;
    }

    // tablefind.h: ColSegment::type.
    internal ColSegType type()
    {
        return type_;
    }

    // tablefind.cpp: ColSegment::InsertBox.
    // Insert a box into this column segment.
    internal void InsertBox(TBOX other)
    {
        bounding_box_ = bounding_box_.bounding_union(other);
    }

    // tablefind.cpp: ColSegment::set_type.
    // Set column segment type based on the ratio of text and table partitions in it.
    internal void set_type()
    {
        if (num_table_cells_ > TableFinder.kTableColumnThreshold * num_text_cells_)
        {
            type_ = ColSegType.COL_TABLE;
        }
        else if (num_text_cells_ > num_table_cells_)
        {
            type_ = ColSegType.COL_TEXT;
        }
        else
        {
            type_ = ColSegType.COL_MIXED;
        }
    }
}

// tablefind.h: class TableFinder.
// TableFinder is a utility class to find a set of tables given a set of ColPartitions and Columns.
// The TableFinder will mark candidate ColPartitions based on research in "Table Detection in
// Heterogeneous Documents".
internal class TableFinder
{
    // These numbers are used to calculate the global median stats.
    // They just set an upper bound on the stats objects.
    // Maximum vertical spacing between neighbor partitions.
    private const int kMaxVerticalSpacing = 500;

    // Maximum width of a blob in a partition.
    private const int kMaxBlobWidth = 500;

    // Minimum whitespace size to split a partition (measured as a multiple of a partition's median
    // width).
    private const double kSplitPartitionSize = 2.0;

    // To insert text, the partition must satisfy these size constraints in AllowTextPartition().
    // The idea is to filter noise partitions determined by the size compared to the global medians.
    private const double kAllowTextHeight = 0.5;
    private const double kAllowTextWidth = 0.6;
    private const double kAllowTextArea = 0.8;

    // The same thing applies to blobs (to filter noise).
    private const double kAllowBlobHeight = 0.3;
    private const double kAllowBlobWidth = 0.4;
    private const double kAllowBlobArea = 0.05;

    // Minimum number of components in a text partition. A partition having fewer components than
    // that is more likely a data partition and is a candidate table cell.
    private const int kMinBoxesInTextPartition = 10;

    // Maximum number of components that a data partition can have.
    private const int kMaxBoxesInDataPartition = 20;

    // Maximum allowed gap in a text partitions as a multiple of its median size.
    private const double kMaxGapInTextPartition = 4.0;

    // Minimum value that the maximum gap in a text partition should have as a factor of its median
    // size.
    private const double kMinMaxGapInTextPartition = 0.5;

    // The amount of overlap that is "normal" for adjacent blobs in a text partition. This is used to
    // calculate gap between overlapping blobs.
    private const double kMaxBlobOverlapFactor = 4.0;

    // Maximum x-height a table partition can have as a multiple of global median x-height.
    private const double kMaxTableCellXheight = 2.0;

    // Maximum line spacing between a table column header and column contents for merging the two (as
    // a multiple of the partition's median_height).
    private const int kMaxColumnHeaderDistance = 4;

    // Minimum ratio of num_table_partitions to num_text_partitions in a column block to be called it
    // a table column. Used by ColSegment.set_type.
    internal const double kTableColumnThreshold = 3.0;

    // Minimum overlap that a colpartition must have with a table region to become part of that table.
    private const double kMinOverlapWithTable = 0.6;

    // Maximum side space (distance from column boundary) that a typical text-line in flowing text
    // should have as a multiple of its x-height (Median size).
    private const int kSideSpaceMargin = 10;

    // Fraction of the peak of x-projection of a table region to set the threshold for the
    // x-projection histogram.
    private const double kSmallTableProjectionThreshold = 0.35;
    private const double kLargeTableProjectionThreshold = 0.45;

    // Minimum number of rows required to look for more rows in the projection.
    private const int kLargeTableRowCount = 6;

    // Minimum number of rows in a table.
    private const int kMinRowsInTable = 3;

    // The amount of padding (multiplied by global_median_xheight_ during use) that is vertically
    // added to the search adjacent leader search during ColPartition marking.
    private const int kAdjacentLeaderSearchPadding = 2;

    // Used when filtering false positives. When finding the last line of a paragraph (typically
    // left-aligned), the previous line should have its center to the right of the last line by this
    // scaled amount.
    private const double kParagraphEndingPreviousLineRatio = 1.3;

    // The maximum amount of whitespace allowed left of a paragraph ending. Do not filter a
    // ColPartition with more than this space left of it.
    private const double kMaxParagraphEndingLeftSpaceMultiple = 3.0;

    // Used when filtering false positives. The last line of a paragraph should be preceded by a line
    // that is predominantly text. This is the ratio of text to whitespace (to the right of the text)
    // that is required for the previous line to be a text.
    private const double kMinParagraphEndingTextToWhitespaceRatio = 3.0;

    // When counting table columns, this is the required gap between two columns (it is multiplied by
    // global_median_xheight_).
    private const double kMaxXProjectionGapFactor = 2.0;

    // Used for similarity in partitions using stroke width. Values copied from ColFind.cpp in Ray's CL.
    private const double kStrokeWidthFractionalTolerance = 0.25;
    private const double kStrokeWidthConstantTolerance = 2.0;

    // tablefind.cpp: static BOOL_VAR(textord_tablefind_recognize_tables, false, ...).
    private readonly BoolParam textord_tablefind_recognize_tables;

    // Resolution of the connected components in ppi.
    protected internal int resolution_;

    // Estimate of median x-height over the page.
    protected internal int global_median_xheight_;

    // Estimate of the median blob width on the page.
    protected internal int global_median_blob_width_;

    // Estimate of median leading on the page.
    protected internal int global_median_ledding_;

    // Grid to hold cleaned colpartitions after removing all colpartitions that consist of only noise
    // blobs, and removing noise blobs from remaining colpartitions.
    protected internal ColPartitionGrid clean_part_grid_ = new ColPartitionGrid();

    // Grid contains the leaders and ruling lines.
    protected internal ColPartitionGrid leader_and_ruling_grid_ = new ColPartitionGrid();

    // Grid contains the broken down column partitions. It can be thought of as a "word" grid.
    // However, it usually doesn't break apart text lines. It does break apart table data (most of the
    // time).
    protected internal ColPartitionGrid fragmented_text_grid_ = new ColPartitionGrid();

    // Grid of page column blocks.
    protected internal ColSegmentGrid col_seg_grid_ = new ColSegmentGrid();

    // Grid of detected tables.
    protected internal ColSegmentGrid table_grid_ = new ColSegmentGrid();

    // The reading order of text. Defaults to true, for languages such as English.
    private bool left_to_right_language_;

    // tablefind.cpp: TableFinder::TableFinder. Constructor is simple initializations. The parameter
    // registry is the one of the engine that owns the finder.
    internal TableFinder(ParamsVectors globalParams)
    {
        textord_tablefind_recognize_tables = ParamsLookup.FindBool(globalParams, "textord_tablefind_recognize_tables");
        resolution_ = 0;
        global_median_xheight_ = 0;
        global_median_blob_width_ = 0;
        global_median_ledding_ = 0;
        left_to_right_language_ = true;
    }

    // tablefind.cpp: TableFinder::TableFinder with the default parameters.
    internal TableFinder()
        : this(new LstmParams().GlobalParams)
    {
    }

    // tablefind.h: TableFinder::set_resolution.
    // Set the resolution of the connected components in ppi.
    internal void set_resolution(int resolution)
    {
        resolution_ = resolution;
    }

    // tablefind.cpp: TableFinder::set_left_to_right_language.
    // Change the reading order. Initially it is left to right.
    internal void set_left_to_right_language(bool order)
    {
        left_to_right_language_ = order;
    }

    // tablefind.cpp: TableFinder::Init.
    internal void Init(int grid_size, ICOORD bottom_left, ICOORD top_right)
    {
        // Initialize clean partitions list and grid
        clean_part_grid_.Init(grid_size, bottom_left, top_right);
        leader_and_ruling_grid_.Init(grid_size, bottom_left, top_right);
        fragmented_text_grid_.Init(grid_size, bottom_left, top_right);
        col_seg_grid_.Init(grid_size, bottom_left, top_right);
        table_grid_.Init(grid_size, bottom_left, top_right);
    }

    // tablefind.cpp: TableFinder::InsertCleanPartitions.
    // Copy cleaned partitions from part_grid_ to clean_part_grid_ and insert leaders and rulers into
    // the leader_and_ruling_grid_.
    internal void InsertCleanPartitions(ColPartitionGrid grid)
    {
        // Calculate stats. This lets us filter partitions in AllowTextPartition()
        // and filter blobs in AllowBlob().
        SetGlobalSpacings(grid);

        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(grid);
        gsearch.SetUniqueMode(true);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // Reject partitions with nothing useful inside of them.
            if (part.blob_type() == BlobRegionType.BRT_NOISE || part.bounding_box().area() <= 0)
            {
                continue;
            }
            ColPartition clean_part = part.ShallowCopy();
            ColPartition? leader_part = null;
            if (part.IsLineType())
            {
                InsertRulingPartition(clean_part);
                continue;
            }
            // Insert all non-text partitions to clean_parts
            if (!part.IsTextType())
            {
                InsertImagePartition(clean_part);
                continue;
            }
            // Insert text colpartitions after removing noisy components from them
            // The leaders are split into a separate grid.
            BLOBNBOX_CLIST part_boxes = part.boxes();
            BLOBNBOX_C_IT pit = new BLOBNBOX_C_IT(part_boxes);
            for (pit.MarkCyclePt(); !pit.CycledList(); pit.Forward())
            {
                BLOBNBOX pblob = pit.Data();
                // Bad blobs... happens in UNLV set.
                // news.3G1, page 17 (around x=6)
                if (!AllowBlob(pblob))
                {
                    continue;
                }
                if (pblob.flow() == BlobTextFlowType.BTFT_LEADER)
                {
                    if (leader_part == null)
                    {
                        leader_part = part.ShallowCopy();
                        leader_part.set_flow(BlobTextFlowType.BTFT_LEADER);
                    }
                    leader_part.AddBox(pblob);
                }
                else if (pblob.region_type() != BlobRegionType.BRT_NOISE)
                {
                    clean_part.AddBox(pblob);
                }
            }
            clean_part.ComputeLimits();
            ColPartition fragmented = clean_part.CopyButDontOwnBlobs();
            InsertTextPartition(clean_part);
            SplitAndInsertFragmentedTextPartition(fragmented);
            if (leader_part != null)
            {
                // Note that ComputeLimits does not update the column information. So the leader may
                // appear to span more columns than it really does later on when IsInSameColumnAs gets
                // called to test for adjacent leaders.
                leader_part.ComputeLimits();
                InsertLeaderPartition(leader_part);
            }
        }

        // Make the partition partners better for upper and lower neighbors.
        clean_part_grid_.FindPartitionPartners();
        clean_part_grid_.RefinePartitionPartners(false);
    }

    // tablefind.cpp: TableFinder::LocateTables.
    // High level function to perform table detection.
    internal void LocateTables(ColPartitionGrid grid, ColPartitionSet?[] all_columns, WidthCallback width_cb)
    {
        // initialize spacing, neighbors, and columns
        InitializePartitions(all_columns);

        // mark, filter, and smooth candidate table partitions
        MarkTablePartitions();

        // Make single-column blocks from good_columns_ partitions. col_segments are
        // moved to a grid later which takes the ownership
        ColSegment_LIST column_blocks = new ColSegment_LIST();
        GetColumnBlocks(all_columns, column_blocks);
        // Set the ratio of candidate table partitions in each column
        SetColumnsType(column_blocks);

        // Move column segments to col_seg_grid_
        MoveColSegmentsToGrid(column_blocks, col_seg_grid_);

        // Detect split in column layout that might have occurred due to the
        // presence of a table. In such a case, merge the corresponding columns.
        GridMergeColumnBlocks();

        // Group horizontally overlapping table partitions into table columns.
        // table_columns created here get deleted at the end of this method.
        ColSegment_LIST table_columns = new ColSegment_LIST();
        GetTableColumns(table_columns);

        // Within each column, mark the range table regions occupy based on the
        // table columns detected. table_regions are moved to a grid later which
        // takes the ownership
        ColSegment_LIST table_regions = new ColSegment_LIST();
        GetTableRegions(table_columns, table_regions);

        // Merge table regions across columns for tables spanning multiple
        // columns
        MoveColSegmentsToGrid(table_regions, table_grid_);
        GridMergeTableRegions();

        // Adjust table boundaries by including nearby horizontal lines and left
        // out column headers
        AdjustTableBoundaries();
        GridMergeTableRegions();

        if (textord_tablefind_recognize_tables.Value)
        {
            // Remove false alarms consisting of a single column
            DeleteSingleColumnTables();

            // Find table grid structure and reject tables that are malformed.
            RecognizeTables();
            GridMergeTableRegions();
            RecognizeTables();
        }
        else
        {
            // Remove false alarms consisting of a single column
            // Right now it isn't a NOP after structured table rejection. If the recognize function
            // is doing what it is supposed to do, this function is obsolete.
            DeleteSingleColumnTables();
        }

        // Merge all colpartitions in table regions to make them a single
        // colpartition and revert types of isolated table cells not
        // assigned to any table to their original types.
        MakeTableBlocks(grid, all_columns, width_cb);
    }

    // tablefind.cpp: TableFinder::gridsize.
    // All grids have the same dimensions. The clean_part_grid_ sizes are set from the part_grid_ that
    // is passed to InsertCleanPartitions, which was the same as the grid that is the base of
    // ColumnFinder. Just return the clean_part_grid_ dimensions instead of duplicated memory.
    protected internal int gridsize()
    {
        return clean_part_grid_.gridsize();
    }

    // tablefind.cpp: TableFinder::gridwidth.
    protected internal int gridwidth()
    {
        return clean_part_grid_.gridwidth();
    }

    // tablefind.cpp: TableFinder::gridheight.
    protected internal int gridheight()
    {
        return clean_part_grid_.gridheight();
    }

    // tablefind.cpp: TableFinder::bleft.
    protected internal ICOORD bleft()
    {
        return clean_part_grid_.bleft();
    }

    // tablefind.cpp: TableFinder::tright.
    protected internal ICOORD tright()
    {
        return clean_part_grid_.tright();
    }

    // tablefind.cpp: TableFinder::InsertTextPartition.
    protected internal void InsertTextPartition(ColPartition part)
    {
        ArgumentNullException.ThrowIfNull(part); // ASSERT_HOST(part != nullptr)
        if (AllowTextPartition(part))
        {
            clean_part_grid_.InsertBBox(true, true, part);
        }
    }

    // tablefind.cpp: TableFinder::InsertFragmentedTextPartition.
    protected internal void InsertFragmentedTextPartition(ColPartition part)
    {
        ArgumentNullException.ThrowIfNull(part); // ASSERT_HOST(part != nullptr)
        if (AllowTextPartition(part))
        {
            fragmented_text_grid_.InsertBBox(true, true, part);
        }
    }

    // tablefind.cpp: TableFinder::InsertLeaderPartition.
    protected internal void InsertLeaderPartition(ColPartition part)
    {
        ArgumentNullException.ThrowIfNull(part); // ASSERT_HOST(part != nullptr)
        if (!part.IsEmpty() && part.bounding_box().area() > 0)
        {
            leader_and_ruling_grid_.InsertBBox(true, true, part);
        }
    }

    // tablefind.cpp: TableFinder::InsertRulingPartition.
    protected internal void InsertRulingPartition(ColPartition part)
    {
        leader_and_ruling_grid_.InsertBBox(true, true, part);
    }

    // tablefind.cpp: TableFinder::InsertImagePartition.
    protected internal void InsertImagePartition(ColPartition part)
    {
        // NOTE: If images are placed into a different grid in the future,
        // the function SetPartitionSpacings needs to be updated. It should
        // be the only thing that cares about image partitions.
        clean_part_grid_.InsertBBox(true, true, part);
    }

    // tablefind.cpp: TableFinder::SplitAndInsertFragmentedTextPartition.
    // Splits a partition into its "words". The splits happen at locations with wide inter-blob
    // spacing. This is useful because it allows the table recognize to "cut through" the text lines
    // on the page. The assumption is that a table will have several lines with similar overlapping
    // whitespace whereas text will not have this type of property.
    // Note: The code assumes that blobs are sorted by the left side x! This will not work (as well)
    // if the blobs are sorted by center/right.
    protected internal void SplitAndInsertFragmentedTextPartition(ColPartition part)
    {
        ArgumentNullException.ThrowIfNull(part); // ASSERT_HOST(part != nullptr)
        // Bye bye empty partitions!
        if (part.boxes().Empty())
        {
            return;
        }

        // The AllowBlob function prevents this.
        AssertHost(part.median_width() > 0);
        double kThreshold = part.median_width() * kSplitPartitionSize;

        ColPartition right_part = part;
        bool found_split = true;
        while (found_split)
        {
            found_split = false;
            BLOBNBOX_C_IT box_it = new BLOBNBOX_C_IT(right_part.boxes());
            // Blobs are sorted left side first. If blobs overlap, the previous blob may have a
            // "more right" right side. Account for this by always keeping the largest "right" so far.
            int previous_right = int.MinValue;

            // Look for the next split in the partition.
            for (box_it.MarkCyclePt(); !box_it.CycledList(); box_it.Forward())
            {
                TBOX box = box_it.Data().bounding_box();
                if (previous_right != int.MinValue && box.left() - previous_right > kThreshold)
                {
                    // We have a split position. Split the partition in two pieces.
                    // Insert the left piece in the grid and keep processing the right.
                    int mid_x = (box.left() + previous_right) / 2;
                    ColPartition left_part = right_part;
                    right_part = left_part.SplitAt(mid_x)!;

                    InsertFragmentedTextPartition(left_part);
                    found_split = true;
                    break;
                }

                // The right side of the previous blobs.
                previous_right = Math.Max(previous_right, (int)box.right());
            }
        }
        // When a split is not found, the right part is minimized
        // as much as possible, so process it.
        InsertFragmentedTextPartition(right_part);
    }

    // tablefind.cpp: TableFinder::AllowTextPartition.
    // Some simple criteria to filter out now. We want to make sure the average blob size in the
    // partition is consistent with the global page stats. The area metric will almost always pass for
    // multi-blob partitions. It is useful when filtering out noise caused by an isolated blob.
    protected internal bool AllowTextPartition(ColPartition part)
    {
        double kHeightRequired = global_median_xheight_ * kAllowTextHeight;
        double kWidthRequired = global_median_blob_width_ * kAllowTextWidth;
        int median_area = global_median_xheight_ * global_median_blob_width_;
        double kAreaPerBlobRequired = median_area * kAllowTextArea;
        // Keep comparisons strictly greater to disallow 0!
        return part.median_height() > kHeightRequired &&
               part.median_width() > kWidthRequired &&
               part.bounding_box().area() > kAreaPerBlobRequired * part.boxes_count();
    }

    // tablefind.cpp: TableFinder::AllowBlob.
    // Same as above, applied to blobs. Keep in mind that leaders, commas, and periods are important
    // in tables.
    protected internal bool AllowBlob(BLOBNBOX blob)
    {
        TBOX box = blob.bounding_box();
        double kHeightRequired = global_median_xheight_ * kAllowBlobHeight;
        double kWidthRequired = global_median_blob_width_ * kAllowBlobWidth;
        int median_area = global_median_xheight_ * global_median_blob_width_;
        double kAreaRequired = median_area * kAllowBlobArea;
        // Keep comparisons strictly greater to disallow 0!
        return box.height() > kHeightRequired && box.width() > kWidthRequired &&
               box.area() > kAreaRequired;
    }

    // tablefind.cpp: TableFinder::GetColumnBlocks.
    // Make single-column blocks from good_columns_ partitions.
    protected internal void GetColumnBlocks(ColPartitionSet?[] all_columns, ColSegment_LIST column_blocks)
    {
        for (int i = 0; i < gridheight(); ++i)
        {
            ColPartitionSet? columns = all_columns[i];
            if (columns != null)
            {
                ColSegment_LIST new_blocks = new ColSegment_LIST();
                // Get boxes from the current vertical position on the grid
                columns.GetColumnBoxes(i * gridsize(), (i + 1) * gridsize(), new_blocks);
                // Merge the new_blocks boxes into column_blocks if they are well-aligned
                GroupColumnBlocks(new_blocks, column_blocks);
            }
        }
    }

    // tablefind.cpp: TableFinder::GroupColumnBlocks.
    // Merge column segments into the current list if they are well aligned.
    protected internal void GroupColumnBlocks(ColSegment_LIST new_blocks, ColSegment_LIST column_blocks)
    {
        ColSegment_IT src_it = new ColSegment_IT(new_blocks);
        ColSegment_IT dest_it = new ColSegment_IT(column_blocks);
        // iterate through the source list
        for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
        {
            ColSegment src_seg = src_it.Data();
            TBOX src_box = src_seg.bounding_box();
            bool match_found = false;
            // iterate through the destination list to find a matching column block
            for (dest_it.MarkCyclePt(); !dest_it.CycledList(); dest_it.Forward())
            {
                ColSegment dest_seg = dest_it.Data();
                TBOX dest_box = dest_seg.bounding_box();
                if (ConsecutiveBoxes(src_box, dest_box))
                {
                    // If matching block is found, insert the current block into it
                    // and delete the source block.
                    dest_seg.InsertBox(src_box);
                    match_found = true;
                    src_it.Extract();
                    break;
                }
            }
            // If no match is found, just append the source block to column_blocks
            if (!match_found)
            {
                dest_it.AddAfterThenMove(src_it.Extract()!);
            }
        }
    }

    // tablefind.cpp: TableFinder::ConsecutiveBoxes.
    // Are the two boxes immediate neighbors along the vertical direction.
    protected internal bool ConsecutiveBoxes(TBOX b1, TBOX b2)
    {
        int x_margin = 20;
        int y_margin = 5;
        return (Math.Abs(b1.left() - b2.left()) < x_margin) &&
               (Math.Abs(b1.right() - b2.right()) < x_margin) &&
               (Math.Abs(b1.top() - b2.bottom()) < y_margin ||
                Math.Abs(b2.top() - b1.bottom()) < y_margin);
    }

    // tablefind.cpp: TableFinder::InitializePartitions.
    // Set up info for clean_part_grid_ partitions to be valid during detection code.
    protected internal void InitializePartitions(ColPartitionSet?[] all_columns)
    {
        FindNeighbors();
        SetPartitionSpacings(clean_part_grid_, all_columns);
        SetGlobalSpacings(clean_part_grid_);
    }

    // tablefind.cpp: TableFinder::SetPartitionSpacings.
    // Set left, right and top, bottom spacings of each colpartition.
    protected internal static void SetPartitionSpacings(ColPartitionGrid grid, ColPartitionSet?[] all_columns)
    {
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(grid);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            ColPartitionSet columns = all_columns[gsearch.GridY()]!;
            TBOX box = part.bounding_box();
            int y = part.MidY();
            ColPartition? left_column = columns.ColumnContaining(box.left(), y);
            ColPartition? right_column = columns.ColumnContaining(box.right(), y);
            // set distance from left column as space to the left
            if (left_column != null)
            {
                int left_space = Math.Max(0, box.left() - left_column.LeftAtY(y));
                part.set_space_to_left(left_space);
            }
            // set distance from right column as space to the right
            if (right_column != null)
            {
                int right_space = Math.Max(0, right_column.RightAtY(y) - box.right());
                part.set_space_to_right(right_space);
            }

            // Look for images that may be closer.
            // NOTE: used to be part_grid_, might cause issues now
            ColPartitionGridSearch hsearch = new ColPartitionGridSearch(grid);
            hsearch.StartSideSearch(box.left(), box.bottom(), box.top());
            ColPartition? neighbor = null;
            while ((neighbor = hsearch.NextSideSearch(true)) != null)
            {
                if (neighbor.type() == PolyBlockType.PT_PULLOUT_IMAGE ||
                    neighbor.type() == PolyBlockType.PT_FLOWING_IMAGE ||
                    neighbor.type() == PolyBlockType.PT_HEADING_IMAGE)
                {
                    int right = neighbor.bounding_box().right();
                    if (right < box.left())
                    {
                        int space = Math.Min(box.left() - right, part.space_to_left());
                        part.set_space_to_left(space);
                    }
                }
            }
            hsearch.StartSideSearch(box.left(), box.bottom(), box.top());
            neighbor = null;
            while ((neighbor = hsearch.NextSideSearch(false)) != null)
            {
                if (neighbor.type() == PolyBlockType.PT_PULLOUT_IMAGE ||
                    neighbor.type() == PolyBlockType.PT_FLOWING_IMAGE ||
                    neighbor.type() == PolyBlockType.PT_HEADING_IMAGE)
                {
                    int left = neighbor.bounding_box().left();
                    if (left > box.right())
                    {
                        int space = Math.Min(left - box.right(), part.space_to_right());
                        part.set_space_to_right(space);
                    }
                }
            }

            ColPartition? upper_part = part.SingletonPartner(true);
            if (upper_part != null)
            {
                int space = Math.Max(0, (int)(upper_part.bounding_box().bottom() - part.bounding_box().bottom()));
                part.set_space_above(space);
            }
            else
            {
                // 0 is the default value when not set, explicitly noting it needs to
                // be something else.
                part.set_space_above(int.MaxValue);
            }

            ColPartition? lower_part = part.SingletonPartner(false);
            if (lower_part != null)
            {
                int space = Math.Max(0, (int)(part.bounding_box().bottom() - lower_part.bounding_box().bottom()));
                part.set_space_below(space);
            }
            else
            {
                // 0 is the default value when not set, explicitly noting it needs to
                // be something else.
                part.set_space_below(int.MaxValue);
            }
        }
    }

    // tablefind.cpp: TableFinder::SetVerticalSpacing.
    // Set spacing and closest neighbors above and below a given colpartition.
    protected internal void SetVerticalSpacing(ColPartition part)
    {
        TBOX box = part.bounding_box();
        int top_range = Math.Min(box.top() + kMaxVerticalSpacing, (int)tright().y());
        int bottom_range = Math.Max(box.bottom() - kMaxVerticalSpacing, (int)bleft().y());
        box.set_top(top_range);
        box.set_bottom(bottom_range);

        TBOX part_box = part.bounding_box();
        // Start a rect search
        ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(clean_part_grid_);
        rectsearch.StartRectSearch(box);
        ColPartition? neighbor;
        int min_space_above = kMaxVerticalSpacing;
        int min_space_below = kMaxVerticalSpacing;
        ColPartition? above_neighbor = null;
        ColPartition? below_neighbor = null;
        while ((neighbor = rectsearch.NextRectSearch()) != null)
        {
            if (neighbor == part)
            {
                continue;
            }
            TBOX neighbor_box = neighbor.bounding_box();
            if (neighbor_box.major_x_overlap(part_box))
            {
                int gap = Math.Abs(part.median_bottom() - neighbor.median_bottom());
                // If neighbor is below current partition
                if (neighbor_box.top() < part_box.bottom() && gap < min_space_below)
                {
                    min_space_below = gap;
                    below_neighbor = neighbor;
                } // If neighbor is above current partition
                else if (part_box.top() < neighbor_box.bottom() &&
                         gap < min_space_above)
                {
                    min_space_above = gap;
                    above_neighbor = neighbor;
                }
            }
        }
        part.set_space_above(min_space_above);
        part.set_space_below(min_space_below);
        part.set_nearest_neighbor_above(above_neighbor);
        part.set_nearest_neighbor_below(below_neighbor);
    }

    // tablefind.cpp: TableFinder::SetGlobalSpacings.
    // Set global spacing and x-height estimates.
    protected internal void SetGlobalSpacings(ColPartitionGrid grid)
    {
        STATS xheight_stats = new STATS(0, kMaxVerticalSpacing);
        STATS width_stats = new STATS(0, kMaxBlobWidth);
        STATS ledding_stats = new STATS(0, kMaxVerticalSpacing);
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(grid);
        gsearch.SetUniqueMode(true);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // medians are equal to partition length when ComputeLimits has not been called
            // outside of TableFinder, so the blobs are used (see upstream comments).
            if (part.IsTextType())
            {
                BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(part.boxes());
                for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
                {
                    xheight_stats.add(it.Data().bounding_box().height(), 1);
                    width_stats.add(it.Data().bounding_box().width(), 1);
                }

                ledding_stats.add(part.space_above(), 1);
                ledding_stats.add(part.space_below(), 1);
            }
        }
        // Set estimates based on median of statistics obtained
        set_global_median_xheight((int)(xheight_stats.median() + 0.5));
        set_global_median_blob_width((int)(width_stats.median() + 0.5));
        set_global_median_ledding((int)(ledding_stats.median() + 0.5));
    }

    // tablefind.cpp: TableFinder::set_global_median_xheight.
    protected internal void set_global_median_xheight(int xheight)
    {
        global_median_xheight_ = xheight;
    }

    // tablefind.cpp: TableFinder::set_global_median_blob_width.
    protected internal void set_global_median_blob_width(int width)
    {
        global_median_blob_width_ = width;
    }

    // tablefind.cpp: TableFinder::set_global_median_ledding.
    protected internal void set_global_median_ledding(int ledding)
    {
        global_median_ledding_ = ledding;
    }

    // tablefind.cpp: TableFinder::FindNeighbors.
    protected internal void FindNeighbors()
    {
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // SetVerticalSpacing(part) is not called (it is commented out upstream).
            ColPartition? upper = part.SingletonPartner(true);
            if (upper != null)
            {
                part.set_nearest_neighbor_above(upper);
            }

            ColPartition? lower = part.SingletonPartner(false);
            if (lower != null)
            {
                part.set_nearest_neighbor_below(lower);
            }
        }
    }

    // tablefind.cpp: TableFinder::MarkTablePartitions.
    // High level interface. Input is an unmarked ColPartitionGrid (namely, clean_part_grid_).
    // Partitions are identified using local information and filter/smoothed. The function exit
    // should contain a good sampling of the table partitions.
    protected internal void MarkTablePartitions()
    {
        MarkPartitionsUsingLocalInformation();
        FilterFalseAlarms();
        SmoothTablePartitionRuns();
        FilterFalseAlarms();
    }

    // tablefind.cpp: TableFinder::MarkPartitionsUsingLocalInformation.
    // These types of partitions are marked as table partitions:
    //  1- Partitions that have at lease one large gap between words
    //  2- Partitions that consist of only one word (no significant gap between components)
    //  3- Partitions that vertically overlap with other partitions within the same column.
    //  4- Partitions with leaders before/after them.
    protected internal void MarkPartitionsUsingLocalInformation()
    {
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (!part.IsTextType())
            {
                // Only consider text partitions
                continue;
            }
            // Only consider partitions in dominant font size or smaller
            if (part.median_height() > kMaxTableCellXheight * global_median_xheight_)
            {
                continue;
            }
            // Mark partitions with a large gap, or no significant gap as table partitions.
            // Comments: It produces several false alarms at:
            //  - last line of a paragraph (fixed)
            //  - single word section headings
            //  - page headers and footers
            //  - numbered equations
            //  - line drawing regions
            if (HasWideOrNoInterWordGap(part) || HasLeaderAdjacent(part))
            {
                part.set_table_type();
            }
        }
    }

    // tablefind.cpp: TableFinder::HasWideOrNoInterWordGap.
    // Check if the partition has at least one large gap between words or no significant gap at all.
    protected internal bool HasWideOrNoInterWordGap(ColPartition part)
    {
        // Should only get text partitions.
        AssertHost(part.IsTextType());
        // Blob access
        BLOBNBOX_CLIST part_boxes = part.boxes();
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(part_boxes);
        // Check if this is a relatively small partition (such as a single word)
        if (part.bounding_box().width() < kMinBoxesInTextPartition * part.median_height() &&
            part_boxes.Length() < kMinBoxesInTextPartition)
        {
            return true;
        }

        // Variables used to compute inter-blob spacing.
        int previous_x1 = -1;
        // Stores the maximum gap detected.
        int largest_partition_gap_found = -1;
        // Text partition gap limits. If this is text (and not a table), there should be at least one
        // gap larger than min_gap and no gap larger than max_gap.
        double max_gap = kMaxGapInTextPartition * part.median_height();
        double min_gap = kMinMaxGapInTextPartition * part.median_height();

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            int current_x0 = blob.bounding_box().left();
            int current_x1 = blob.bounding_box().right();
            if (previous_x1 != -1)
            {
                int gap = current_x0 - previous_x1;

                // Boxes may overlap. Iterating over blobs in a partition, so we are looking for
                // spacing between the words.
                if (gap < 0)
                {
                    // More likely case, the blobs slightly overlap. This can happen with diacritics
                    // (accents) or broken alphabet symbols (characters). Merge boxes together by
                    // taking max of right sides.
                    if (-gap < part.median_height() * kMaxBlobOverlapFactor)
                    {
                        previous_x1 = Math.Max(previous_x1, current_x1);
                        continue;
                    }
                    // Extreme case, blobs overlap significantly in the same partition...
                    // This should not happen often (if at all), but it does.
                    else
                    {
                        // The behavior before was to completely ignore this case.
                    }
                }

                // If a large enough gap is found, mark it as a table cell (return true)
                if (gap > max_gap)
                {
                    return true;
                }
                if (gap > largest_partition_gap_found)
                {
                    largest_partition_gap_found = gap;
                }
            }
            previous_x1 = current_x1;
        }
        // Since no large gap was found, return false if the partition is too long to be a data cell
        if (part.bounding_box().width() > kMaxBoxesInDataPartition * part.median_height() ||
            part_boxes.Length() > kMaxBoxesInDataPartition)
        {
            return false;
        }

        // A partition may be a single blob. In this case, it's an isolated symbol or non-text (such
        // as a ruling or image). The behavior before was to ignore this, making max_partition_gap < 0
        // and implicitly return true. Just making it explicit.
        if (largest_partition_gap_found == -1)
        {
            return true;
        }

        // return true if the maximum gap found is smaller than the minimum allowed max_gap in a text
        // partition. This indicates that there is no significant space in the partition, hence it is
        // likely a single word.
        return largest_partition_gap_found < min_gap;
    }

    // tablefind.cpp: TableFinder::HasLeaderAdjacent.
    // A criteria for possible tables is that a table may have leaders between data cells. An
    // aggressive solution to find such tables is to explicitly mark partitions that have adjacent
    // leaders. Note that this includes overlapping leaders. However, it does not include leaders in
    // different columns on the page. Possible false-positive will include lists, such as a table of
    // contents.
    protected internal bool HasLeaderAdjacent(ColPartition part)
    {
        if (part.flow() == BlobTextFlowType.BTFT_LEADER)
        {
            return true;
        }
        // Search range is left and right bounded by an offset of the median xheight. This offset is
        // to allow some tolerance to the the leaders on the page in the event that the alignment is
        // still a bit off.
        TBOX box = part.bounding_box();
        int search_size = kAdjacentLeaderSearchPadding * global_median_xheight_;
        int top = box.top() + search_size;
        int bottom = box.bottom() - search_size;
        ColPartitionGridSearch hsearch = new ColPartitionGridSearch(leader_and_ruling_grid_);
        for (int direction = 0; direction < 2; ++direction)
        {
            bool right_to_left = (direction == 0);
            int x = right_to_left ? box.right() : box.left();
            hsearch.StartSideSearch(x, bottom, top);
            ColPartition? leader = null;
            while ((leader = hsearch.NextSideSearch(right_to_left)) != null)
            {
                // The leader could be a horizontal ruling in the grid.
                // Make sure it is actually a leader.
                if (leader.flow() != BlobTextFlowType.BTFT_LEADER)
                {
                    continue;
                }
                // This should not happen, they are in different grids.
                AssertHost(part != leader);
                // Make sure the leader shares a page column with the partition,
                // otherwise we are spreading across columns.
                if (!part.IsInSameColumnAs(leader))
                {
                    break;
                }
                // There should be a significant vertical overlap
                if (!leader.VSignificantCoreOverlap(part))
                {
                    continue;
                }
                // Leader passed all tests, so it is adjacent.
                return true;
            }
        }
        // No leaders are adjacent to the given partition.
        return false;
    }

    // tablefind.cpp: TableFinder::FilterFalseAlarms.
    // Filter individual text partitions marked as table partitions consisting of paragraph endings,
    // small section headings, and headers and footers.
    protected internal void FilterFalseAlarms()
    {
        FilterParagraphEndings();
        FilterHeaderAndFooter();
    }

    // tablefind.cpp: TableFinder::FilterParagraphEndings.
    protected internal void FilterParagraphEndings()
    {
        // Detect last line of paragraph
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.type() != PolyBlockType.PT_TABLE)
            {
                continue; // Consider only table partitions
            }

            // Paragraph ending should have flowing text above it.
            ColPartition? upper_part = part.nearest_neighbor_above();
            if (upper_part == null)
            {
                continue;
            }
            if (upper_part.type() != PolyBlockType.PT_FLOWING_TEXT)
            {
                continue;
            }
            if (upper_part.bounding_box().width() < 2 * part.bounding_box().width())
            {
                continue;
            }
            // Check if its the last line of a paragraph.
            // In most cases, a paragraph ending should be left-aligned to text line above it.
            // Sometimes, it could be a 2 line paragraph, in which case the line above it is
            // indented. To account for that, check if the partition center is to the left of the one
            // above it.
            int mid = (part.bounding_box().left() + part.bounding_box().right()) / 2;
            int upper_mid = (upper_part.bounding_box().left() +
                             upper_part.bounding_box().right()) /
                            2;
            int current_spacing = 0; // spacing of the current line to margin
            int upper_spacing = 0;   // spacing of the previous line to the margin
            if (left_to_right_language_)
            {
                // Left to right languages, use mid - left to figure out the distance the middle is
                // from the left margin.
                int left = Math.Min(part.bounding_box().left(), upper_part.bounding_box().left());
                current_spacing = mid - left;
                upper_spacing = upper_mid - left;
            }
            else
            {
                // Right to left languages, use right - mid to figure out the distance the middle is
                // from the right margin.
                int right = Math.Max(part.bounding_box().right(), upper_part.bounding_box().right());
                current_spacing = right - mid;
                upper_spacing = right - upper_mid;
            }
            if (current_spacing * kParagraphEndingPreviousLineRatio > upper_spacing)
            {
                continue;
            }

            // Paragraphs should have similar fonts.
            if (!part.MatchingSizes(upper_part) ||
                !part.MatchingStrokeWidth(upper_part, kStrokeWidthFractionalTolerance,
                                          kStrokeWidthConstantTolerance))
            {
                continue;
            }

            // The last line of a paragraph should be left aligned.
            if (part.space_to_left() >
                kMaxParagraphEndingLeftSpaceMultiple * part.median_height())
            {
                continue;
            }
            // The line above it should be right aligned (assuming justified format). Since we can't
            // assume justified text, we compare whitespace to text. The above line should have
            // majority spanning text (or the current line could have fit on the previous line). So
            // compare whitespace to text.
            if (upper_part.bounding_box().width() <
                kMinParagraphEndingTextToWhitespaceRatio *
                    upper_part.space_to_right())
            {
                continue;
            }

            // Ledding above the line should be less than ledding below
            if (part.space_above() >= part.space_below() ||
                part.space_above() > 2 * global_median_ledding_)
            {
                continue;
            }

            // If all checks failed, it is probably text.
            part.clear_table_type();
        }
    }

    // tablefind.cpp: TableFinder::FilterHeaderAndFooter.
    protected internal void FilterHeaderAndFooter()
    {
        // Consider top-most text colpartition as header and bottom most as footer
        ColPartition? header = null;
        ColPartition? footer = null;
        int max_top = int.MinValue;
        int min_bottom = int.MaxValue;
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (!part.IsTextType())
            {
                continue; // Consider only text partitions
            }
            int top = part.bounding_box().top();
            int bottom = part.bounding_box().bottom();
            if (top > max_top)
            {
                max_top = top;
                header = part;
            }
            if (bottom < min_bottom)
            {
                min_bottom = bottom;
                footer = part;
            }
        }
        if (header != null)
        {
            header.clear_table_type();
        }
        if (footer != null)
        {
            footer.clear_table_type();
        }
    }

    // tablefind.cpp: TableFinder::SmoothTablePartitionRuns.
    // Mark all ColPartitions as table cells that have a table cell above and below them.
    protected internal void SmoothTablePartitionRuns()
    {
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.type() >= PolyBlockType.PT_TABLE || part.type() == PolyBlockType.PT_UNKNOWN)
            {
                continue; // Consider only text partitions
            }
            ColPartition? upper_part = part.nearest_neighbor_above();
            ColPartition? lower_part = part.nearest_neighbor_below();
            if (upper_part == null || lower_part == null)
            {
                continue;
            }
            if (upper_part.type() == PolyBlockType.PT_TABLE && lower_part.type() == PolyBlockType.PT_TABLE)
            {
                part.set_table_type();
            }
        }

        // Pass 2, do the opposite. If both the upper and lower neighbors
        // exist and are not tables, this probably shouldn't be a table.
        gsearch.StartFullSearch();
        part = null;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.type() != PolyBlockType.PT_TABLE)
            {
                continue; // Consider only text partitions
            }
            ColPartition? upper_part = part.nearest_neighbor_above();
            ColPartition? lower_part = part.nearest_neighbor_below();

            // table can't be by itself
            if ((upper_part != null && upper_part.type() != PolyBlockType.PT_TABLE) &&
                (lower_part != null && lower_part.type() != PolyBlockType.PT_TABLE))
            {
                part.clear_table_type();
            }
        }
    }

    // tablefind.cpp: TableFinder::SetColumnsType.
    // Set the type of a column segment based on the ratio of table to text cells.
    protected internal void SetColumnsType(ColSegment_LIST column_blocks)
    {
        ColSegment_IT it = new ColSegment_IT(column_blocks);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColSegment seg = it.Data();
            TBOX box = seg.bounding_box();
            int num_table_cells = 0;
            int num_text_cells = 0;
            ColPartitionGridSearch rsearch = new ColPartitionGridSearch(clean_part_grid_);
            rsearch.SetUniqueMode(true);
            rsearch.StartRectSearch(box);
            ColPartition? part = null;
            while ((part = rsearch.NextRectSearch()) != null)
            {
                if (part.type() == PolyBlockType.PT_TABLE)
                {
                    num_table_cells++;
                }
                else if (part.type() == PolyBlockType.PT_FLOWING_TEXT)
                {
                    num_text_cells++;
                }
            }
            // If a column block has no text or table partition in it, it is not needed
            // for table detection.
            if (num_table_cells == 0 && num_text_cells == 0)
            {
                it.Extract();
            }
            else
            {
                seg.set_num_table_cells(num_table_cells);
                seg.set_num_text_cells(num_text_cells);
                // set column type based on the ratio of table to text cells
                seg.set_type();
            }
        }
    }

    // tablefind.cpp: TableFinder::MoveColSegmentsToGrid.
    // Move column blocks to grid.
    protected internal void MoveColSegmentsToGrid(ColSegment_LIST segments, ColSegmentGrid col_seg_grid)
    {
        ColSegment_IT it = new ColSegment_IT(segments);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColSegment seg = it.Extract()!;
            col_seg_grid.InsertBBox(true, true, seg);
        }
    }

    // tablefind.cpp: TableFinder::GridMergeColumnBlocks.
    // Merge column blocks if a split is detected due to the presence of a table. A text block is
    // considered split if it has multiple neighboring blocks above/below it, and at least one of the
    // neighboring blocks is of table type (has a high density of table partitions). In this case
    // neighboring blocks in the direction (above/below) of the table block are merged with the text
    // block.
    // Comment: This method does not handle split due to a full page table since table columns in this
    // case do not have a text column on which split decision can be based.
    protected internal void GridMergeColumnBlocks()
    {
        int margin = gridsize();

        // Iterate the Column Blocks in the grid.
        ColSegmentGridSearch gsearch = new ColSegmentGridSearch(col_seg_grid_);
        gsearch.StartFullSearch();
        ColSegment? seg;
        while ((seg = gsearch.NextFullSearch()) != null)
        {
            if (seg.type() != ColSegType.COL_TEXT)
            {
                continue; // only consider text blocks for split detection
            }
            bool neighbor_found = false;
            bool modified = false; // Modified at least once
            // keep expanding current box as long as neighboring table columns
            // are found above or below it.
            do
            {
                TBOX box = seg.bounding_box();
                // slightly expand the search region vertically
                int top_range = Math.Min(box.top() + margin, (int)tright().y());
                int bottom_range = Math.Max(box.bottom() - margin, (int)bleft().y());
                box.set_top(top_range);
                box.set_bottom(bottom_range);
                neighbor_found = false;
                ColSegmentGridSearch rectsearch = new ColSegmentGridSearch(col_seg_grid_);
                rectsearch.StartRectSearch(box);
                ColSegment? neighbor = null;
                while ((neighbor = rectsearch.NextRectSearch()) != null)
                {
                    if (neighbor == seg)
                    {
                        continue;
                    }
                    TBOX neighbor_box = neighbor.bounding_box();
                    // If the neighbor box significantly overlaps with the current
                    // box (due to the expansion of the current box in the
                    // previous iteration of this loop), remove the neighbor box
                    // and expand the current box to include it.
                    if (neighbor_box.overlap_fraction(box) >= 0.9)
                    {
                        seg.InsertBox(neighbor_box);
                        modified = true;
                        rectsearch.RemoveBBox();
                        gsearch.RepositionIterator();
                        continue;
                    }
                    // Only expand if the neighbor box is of table type
                    if (neighbor.type() != ColSegType.COL_TABLE)
                    {
                        continue;
                    }
                    // Insert the neighbor box into the current column block
                    if (neighbor_box.major_x_overlap(box) && !box.contains(neighbor_box))
                    {
                        seg.InsertBox(neighbor_box);
                        neighbor_found = true;
                        modified = true;
                        rectsearch.RemoveBBox();
                        gsearch.RepositionIterator();
                    }
                }
            }
            while (neighbor_found);
            if (modified)
            {
                // Because the box has changed, it has to be removed first.
                gsearch.RemoveBBox();
                col_seg_grid_.InsertBBox(true, true, seg);
                gsearch.RepositionIterator();
            }
        }
    }

    // tablefind.cpp: TableFinder::GetTableColumns.
    // Group horizontally overlapping table partitions into table columns.
    protected internal void GetTableColumns(ColSegment_LIST table_columns)
    {
        ColSegment_IT it = new ColSegment_IT(table_columns);
        // Iterate the ColPartitions in the grid.
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(clean_part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.inside_table_column() || part.type() != PolyBlockType.PT_TABLE)
            {
                continue; // prevent a partition to be assigned to multiple columns
            }
            TBOX box = part.bounding_box();
            ColSegment col = new ColSegment();
            col.InsertBox(box);
            part.set_inside_table_column(true);
            // Start a search below the current cell to find bottom neighbours
            // Note: a full search will always process things above it first, so
            // this should be starting at the highest cell and working its way down.
            ColPartitionGridSearch vsearch = new ColPartitionGridSearch(clean_part_grid_);
            vsearch.StartVerticalSearch(box.left(), box.right(), box.bottom());
            ColPartition? neighbor = null;
            bool found_neighbours = false;
            while ((neighbor = vsearch.NextVerticalSearch(true)) != null)
            {
                // only consider neighbors not assigned to any column yet
                if (neighbor.inside_table_column())
                {
                    continue;
                }
                // Horizontal lines should not break the flow
                if (neighbor.IsHorizontalLine())
                {
                    continue;
                }
                // presence of a non-table neighbor marks the end of current
                // table column
                if (neighbor.type() != PolyBlockType.PT_TABLE)
                {
                    break;
                }
                // add the neighbor partition to the table column
                TBOX neighbor_box = neighbor.bounding_box();
                col.InsertBox(neighbor_box);
                neighbor.set_inside_table_column(true);
                found_neighbours = true;
            }
            if (found_neighbours)
            {
                it.AddAfterThenMove(col);
            }
            else
            {
                part.set_inside_table_column(false);
            }
        }
    }

    // tablefind.cpp: TableFinder::GetTableRegions.
    // Mark regions in a column that are x-bounded by the column boundaries and y-bounded by the
    // table columns' projection on the y-axis as table regions.
    protected internal void GetTableRegions(ColSegment_LIST table_columns, ColSegment_LIST table_regions)
    {
        ColSegment_IT cit = new ColSegment_IT(table_columns);
        ColSegment_IT rit = new ColSegment_IT(table_regions);
        // Iterate through column blocks
        ColSegmentGridSearch gsearch = new ColSegmentGridSearch(col_seg_grid_);
        gsearch.StartFullSearch();
        ColSegment? part;
        int page_height = tright().y() - bleft().y();
        AssertHost(page_height > 0);
        // create a bool array to hold projection on y-axis
        bool[] table_region = new bool[page_height];
        while ((part = gsearch.NextFullSearch()) != null)
        {
            TBOX part_box = part.bounding_box();
            // reset the projection array
            for (int i = 0; i < page_height; i++)
            {
                table_region[i] = false;
            }
            // iterate through all table columns to find regions in the current
            // page column block
            cit.MoveToFirst();
            for (cit.MarkCyclePt(); !cit.CycledList(); cit.Forward())
            {
                TBOX col_box = cit.Data().bounding_box();
                // find intersection region of table column and page column
                TBOX intersection_box = col_box.intersection(part_box);
                // project table column on the y-axis
                for (int i = intersection_box.bottom(); i < intersection_box.top(); i++)
                {
                    table_region[i - bleft().y()] = true;
                }
            }
            // set x-limits of table regions to page column width
            TBOX current_table_box = new TBOX();
            current_table_box.set_left(part_box.left());
            current_table_box.set_right(part_box.right());
            // go through the y-axis projection to find runs of table
            // regions. Each run makes one table region.
            for (int i = 1; i < page_height; i++)
            {
                // detect start of a table region
                if (!table_region[i - 1] && table_region[i])
                {
                    current_table_box.set_bottom(i + bleft().y());
                }
                // detect end of a table region
                if (table_region[i - 1] && !table_region[i])
                {
                    current_table_box.set_top(i + bleft().y());
                    if (!current_table_box.null_box())
                    {
                        ColSegment seg = new ColSegment();
                        seg.InsertBox(current_table_box);
                        rit.AddAfterThenMove(seg);
                    }
                }
            }
        }
    }

    // tablefind.cpp: TableFinder::GridMergeTableRegions.
    // Merge table regions corresponding to tables spanning multiple columns if there is a
    // colpartition (horizontal ruling line or normal text) that touches both regions.
    protected internal void GridMergeTableRegions()
    {
        // Iterate the table regions in the grid.
        ColSegmentGridSearch gsearch = new ColSegmentGridSearch(table_grid_);
        gsearch.StartFullSearch();
        ColSegment? seg = null;
        while ((seg = gsearch.NextFullSearch()) != null)
        {
            bool neighbor_found = false;
            bool modified = false; // Modified at least once
            do
            {
                // Start a rectangle search x-bounded by the image and y by the table.
                // Upstream keeps "const TBOX &box = seg->bounding_box()", a reference to the box of
                // seg that grows with seg->InsertBox, so the port reads seg.bounding_box() at each
                // use of box below.
                TBOX search_region = seg.bounding_box();
                search_region.set_left(bleft().x());
                search_region.set_right(tright().x());
                neighbor_found = false;
                ColSegmentGridSearch rectsearch = new ColSegmentGridSearch(table_grid_);
                rectsearch.StartRectSearch(search_region);
                ColSegment? neighbor = null;
                while ((neighbor = rectsearch.NextRectSearch()) != null)
                {
                    if (neighbor == seg)
                    {
                        continue;
                    }
                    TBOX neighbor_box = neighbor.bounding_box();
                    // Check if a neighbor box has a large overlap with the table
                    // region.  This may happen as a result of merging two table
                    // regions in the previous iteration.
                    if (neighbor_box.overlap_fraction(seg.bounding_box()) >= 0.9)
                    {
                        seg.InsertBox(neighbor_box);
                        rectsearch.RemoveBBox();
                        gsearch.RepositionIterator();
                        modified = true;
                        continue;
                    }
                    // Check if two table regions belong together based on a common
                    // horizontal ruling line
                    if (BelongToOneTable(seg.bounding_box(), neighbor_box))
                    {
                        seg.InsertBox(neighbor_box);
                        neighbor_found = true;
                        modified = true;
                        rectsearch.RemoveBBox();
                        gsearch.RepositionIterator();
                    }
                }
            }
            while (neighbor_found);
            if (modified)
            {
                // Because the box has changed, it has to be removed first.
                gsearch.RemoveBBox();
                table_grid_.InsertBBox(true, true, seg);
                gsearch.RepositionIterator();
            }
        }
    }

    // tablefind.cpp: TableFinder::BelongToOneTable.
    // Decide if two table regions belong to one table based on a common horizontal ruling line or
    // another colpartition.
    protected internal bool BelongToOneTable(TBOX box1, TBOX box2)
    {
        // Check the obvious case. Most likely not true because overlapping boxes
        // should already be merged, but seems like a good thing to do in case things
        // change.
        if (box1.overlap(box2))
        {
            return true;
        }
        // Check for ColPartitions spanning both table regions
        TBOX bbox = box1.bounding_union(box2);
        // Start a rect search on bbox
        ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(clean_part_grid_);
        rectsearch.StartRectSearch(bbox);
        ColPartition? part = null;
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            TBOX part_box = part.bounding_box();
            // return true if a colpartition spanning both table regions is found
            if (part_box.overlap(box1) && part_box.overlap(box2) &&
                !part.IsImageType())
            {
                return true;
            }
        }
        return false;
    }

    // tablefind.cpp: TableFinder::AdjustTableBoundaries.
    // Adjust table boundaries by:
    //  - building a tight bounding box around all ColPartitions contained in it.
    //  - expanding table boundaries to include all colpartitions that overlap the table by more than
    //    half of their area
    //  - expanding table boundaries to include nearby horizontal rule lines
    //  - expanding table vertically to include left out column headers
    protected internal void AdjustTableBoundaries()
    {
        // Iterate the table regions in the grid
        ColSegment_CLIST adjusted_tables = new ColSegment_CLIST();
        ColSegment_C_IT it = new ColSegment_C_IT(adjusted_tables);
        ColSegmentGridSearch gsearch = new ColSegmentGridSearch(table_grid_);
        gsearch.StartFullSearch();
        ColSegment? table = null;
        while ((table = gsearch.NextFullSearch()) != null)
        {
            TBOX table_box = table.bounding_box();
            TBOX grown_box = table_box;
            GrowTableBox(table_box, ref grown_box);
            // To prevent a table from expanding again, do not insert the
            // modified box back to the grid. Instead move it to a list and
            // and remove it from the grid. The list is moved later back to the grid.
            if (!grown_box.null_box())
            {
                ColSegment col = new ColSegment();
                col.InsertBox(grown_box);
                it.AddAfterThenMove(col);
            }
            gsearch.RemoveBBox();
        }
        // clear table grid to move final tables in it
        // table_grid_ should already be empty. The above loop removed everything.
        table_grid_.Clear();
        it.MoveToFirst();
        // move back final tables to table_grid_
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColSegment seg = it.Extract()!;
            table_grid_.InsertBBox(true, true, seg);
        }
    }

    // tablefind.cpp: TableFinder::GrowTableBox.
    protected internal void GrowTableBox(TBOX table_box, ref TBOX result_box)
    {
        // The growing code is a bit excessive right now. By removing these lines, the partitions
        // considered need to have some overlap or be special cases. These lines could be added again
        // once a check is put in place to make sure that growing tables don't stomp on a lot of
        // non-table partitions.
        TBOX search_box = table_box;

        GrowTableToIncludePartials(table_box, search_box, ref result_box);
        GrowTableToIncludeLines(table_box, search_box, ref result_box);
        IncludeLeftOutColumnHeaders(ref result_box);
    }

    // tablefind.cpp: TableFinder::GrowTableToIncludePartials.
    // Grow a table by increasing the size of the box to include partitions with significant overlap
    // with the table.
    protected internal void GrowTableToIncludePartials(TBOX table_box, TBOX search_range, ref TBOX result_box)
    {
        // Rulings are in a different grid, so search 2 grids for rulings, text,
        // and table partitions that are not entirely within the new box.
        for (int i = 0; i < 2; ++i)
        {
            ColPartitionGrid grid = (i == 0) ? fragmented_text_grid_ : leader_and_ruling_grid_;
            ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(grid);
            rectsearch.StartRectSearch(search_range);
            ColPartition? part = null;
            while ((part = rectsearch.NextRectSearch()) != null)
            {
                // Only include text and table types.
                if (part.IsImageType())
                {
                    continue;
                }
                TBOX part_box = part.bounding_box();
                // Include partition in the table if more than half of it
                // is covered by the table
                if (part_box.overlap_fraction(table_box) > kMinOverlapWithTable)
                {
                    result_box = result_box.bounding_union(part_box);
                    continue;
                }
            }
        }
    }

    // tablefind.cpp: TableFinder::GrowTableToIncludeLines.
    // Grow a table by expanding to the extents of significantly overlapping lines.
    protected internal void GrowTableToIncludeLines(TBOX table_box, TBOX search_range, ref TBOX result_box)
    {
        ColPartitionGridSearch rsearch = new ColPartitionGridSearch(leader_and_ruling_grid_);
        rsearch.SetUniqueMode(true);
        rsearch.StartRectSearch(search_range);
        ColPartition? part = null;
        while ((part = rsearch.NextRectSearch()) != null)
        {
            // This should also do vertical, but column boundaries are breaking things. This function
            // needs to be updated to allow vertical lines as well.
            if (!part.IsLineType())
            {
                continue;
            }
            // Avoid the following function call if the result of the function is irrelevant.
            TBOX part_box = part.bounding_box();
            if (result_box.contains(part_box))
            {
                continue;
            }
            // Include a partially overlapping horizontal line only if the extra ColPartitions that
            // will be included due to expansion have large side spacing w.r.t. columns containing
            // them.
            if (HLineBelongsToTable(part, table_box))
            {
                result_box = result_box.bounding_union(part_box);
            }
        }
    }

    // tablefind.cpp: TableFinder::HLineBelongsToTable.
    // Checks whether the horizontal line belong to the table by looking at the side spacing of extra
    // ColPartitions that will be included in the table due to expansion.
    protected internal bool HLineBelongsToTable(ColPartition part, TBOX table_box)
    {
        if (!part.IsHorizontalLine())
        {
            return false;
        }
        TBOX part_box = part.bounding_box();
        if (!part_box.major_x_overlap(table_box))
        {
            return false;
        }
        // Do not consider top-most horizontal line since it usually originates from noise.
        // (The check is commented out upstream, the ruling grid doesn't have neighbors solved.)
        TBOX bbox = part_box.bounding_union(table_box);
        // In the "unioned table" box (the table extents expanded by the line), keep track of how many
        // partitions have significant padding to the left and right. If more than half of the
        // partitions covered by the new table have significant spacing, the line belongs to the table
        // and the table grows to include all of the partitions.
        int num_extra_partitions = 0;
        int extra_space_to_right = 0;
        int extra_space_to_left = 0;
        // Rulings are in a different grid, so search 2 grids for rulings, text,
        // and table partitions that are introduced by the new box.
        for (int i = 0; i < 2; ++i)
        {
            ColPartitionGrid grid = (i == 0) ? clean_part_grid_ : leader_and_ruling_grid_;
            // Start a rect search on bbox
            ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(grid);
            rectsearch.SetUniqueMode(true);
            rectsearch.StartRectSearch(bbox);
            ColPartition? extra_part = null;
            while ((extra_part = rectsearch.NextRectSearch()) != null)
            {
                // ColPartition already in table
                TBOX extra_part_box = extra_part.bounding_box();
                if (extra_part_box.overlap_fraction(table_box) > kMinOverlapWithTable)
                {
                    continue;
                }
                // Non-text ColPartitions do not contribute
                if (extra_part.IsImageType())
                {
                    continue;
                }
                // Consider this partition.
                num_extra_partitions++;
                // presence of a table cell is a strong hint, so just increment the scores
                // without looking at the spacing.
                if (extra_part.type() == PolyBlockType.PT_TABLE || extra_part.IsLineType())
                {
                    extra_space_to_right++;
                    extra_space_to_left++;
                    continue;
                }
                int space_threshold = kSideSpaceMargin * part.median_height();
                if (extra_part.space_to_right() > space_threshold)
                {
                    extra_space_to_right++;
                }
                if (extra_part.space_to_left() > space_threshold)
                {
                    extra_space_to_left++;
                }
            }
        }
        return (extra_space_to_right > num_extra_partitions / 2) ||
               (extra_space_to_left > num_extra_partitions / 2);
    }

    // tablefind.cpp: TableFinder::IncludeLeftOutColumnHeaders.
    // Look for isolated column headers above the given table box and include them in the table.
    protected internal void IncludeLeftOutColumnHeaders(ref TBOX table_box)
    {
        // Start a search above the current table to look for column headers
        ColPartitionGridSearch vsearch = new ColPartitionGridSearch(clean_part_grid_);
        vsearch.StartVerticalSearch(table_box.left(), table_box.right(), table_box.top());
        ColPartition? neighbor = null;
        ColPartition? previous_neighbor = null;
        while ((neighbor = vsearch.NextVerticalSearch(false)) != null)
        {
            // Max distance to find a table heading.
            int max_distance = kMaxColumnHeaderDistance * neighbor.median_height();
            int table_top = table_box.top();
            TBOX box = neighbor.bounding_box();
            // Do not continue if the next box is way above
            if (box.bottom() - table_top > max_distance)
            {
                break;
            }
            // Unconditionally include partitions of type TABLE or LINE
            if (neighbor.type() == PolyBlockType.PT_TABLE || neighbor.IsLineType())
            {
                table_box.set_top(box.top());
                previous_neighbor = null;
                continue;
            }
            // If there are two text partitions, one above the other, without a table
            // cell on their left or right side, consider them a barrier and quit
            if (previous_neighbor == null)
            {
                previous_neighbor = neighbor;
            }
            else
            {
                TBOX previous_box = previous_neighbor.bounding_box();
                if (!box.major_y_overlap(previous_box))
                {
                    break;
                }
            }
        }
    }

    // tablefind.cpp: TableFinder::DeleteSingleColumnTables.
    // Remove false alarms consisting of a single column based on their projection on the x-axis.
    // Projection of a real table on the x-axis should have at least one zero-valley larger than the
    // global median x-height of the page.
    protected internal void DeleteSingleColumnTables()
    {
        int page_width = tright().x() - bleft().x();
        AssertHost(page_width > 0);
        // create an integer array to hold projection on x-axis
        int[] table_xprojection = new int[page_width];
        // Iterate through all tables in the table grid
        ColSegmentGridSearch table_search = new ColSegmentGridSearch(table_grid_);
        table_search.StartFullSearch();
        ColSegment? table;
        while ((table = table_search.NextFullSearch()) != null)
        {
            TBOX table_box = table.bounding_box();
            // reset the projection array
            for (int i = 0; i < page_width; i++)
            {
                table_xprojection[i] = 0;
            }
            // Start a rect search on table_box
            ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(clean_part_grid_);
            rectsearch.SetUniqueMode(true);
            rectsearch.StartRectSearch(table_box);
            ColPartition? part;
            while ((part = rectsearch.NextRectSearch()) != null)
            {
                if (!part.IsTextType())
                {
                    continue; // Do not consider non-text partitions
                }
                if (part.flow() == BlobTextFlowType.BTFT_LEADER)
                {
                    continue; // Assume leaders are in tables
                }
                TBOX part_box = part.bounding_box();
                // Do not consider partitions partially covered by the table
                if (part_box.overlap_fraction(table_box) < kMinOverlapWithTable)
                {
                    continue;
                }
                BLOBNBOX_CLIST part_boxes = part.boxes();
                BLOBNBOX_C_IT pit = new BLOBNBOX_C_IT(part_boxes);

                // Make sure overlapping blobs don't artificially inflate the number
                // of rows in the table. This happens frequently with things such as
                // decimals and split characters. Do this by assuming the column
                // partition is sorted mostly left to right and just clip
                // bounding boxes by the previous box's extent.
                int next_position_to_write = 0;

                for (pit.MarkCyclePt(); !pit.CycledList(); pit.Forward())
                {
                    BLOBNBOX pblob = pit.Data();
                    // ignore blob height for the purpose of projection since we
                    // are only interested in finding valleys
                    int xstart = pblob.bounding_box().left();
                    int xend = pblob.bounding_box().right();

                    xstart = Math.Max(xstart, next_position_to_write);
                    for (int i = xstart; i < xend; i++)
                    {
                        table_xprojection[i - bleft().x()]++;
                    }
                    next_position_to_write = xend;
                }
            }
            // Find largest valley between two reasonable peaks in the table
            if (!GapInXProjection(table_xprojection, page_width))
            {
                table_search.RemoveBBox();
            }
        }
    }

    // tablefind.cpp: TableFinder::GapInXProjection.
    // Return true if at least one gap larger than the global x-height exists in the horizontal
    // projection.
    protected internal bool GapInXProjection(int[] xprojection, int length)
    {
        // Find peak value of the histogram
        int peak_value = 0;
        for (int i = 0; i < length; i++)
        {
            if (xprojection[i] > peak_value)
            {
                peak_value = xprojection[i];
            }
        }
        // Peak value represents the maximum number of horizontally
        // overlapping colpartitions, so this can be considered as the
        // number of rows in the table
        if (peak_value < kMinRowsInTable)
        {
            return false;
        }
        double projection_threshold = kSmallTableProjectionThreshold * peak_value;
        if (peak_value >= kLargeTableRowCount)
        {
            projection_threshold = kLargeTableProjectionThreshold * peak_value;
        }
        // Threshold the histogram
        for (int i = 0; i < length; i++)
        {
            xprojection[i] = (xprojection[i] >= projection_threshold) ? 1 : 0;
        }
        // Find the largest run of zeros between two ones
        int largest_gap = 0;
        int run_start = -1;
        for (int i = 1; i < length; i++)
        {
            // detect start of a run of zeros
            if (xprojection[i - 1] != 0 && xprojection[i] == 0)
            {
                run_start = i;
            }
            // detect end of a run of zeros and update the value of largest gap
            if (run_start != -1 && xprojection[i - 1] == 0 && xprojection[i] != 0)
            {
                int gap = i - run_start;
                if (gap > largest_gap)
                {
                    largest_gap = gap;
                }
                run_start = -1;
            }
        }
        return largest_gap > kMaxXProjectionGapFactor * global_median_xheight_;
    }

    // tablefind.cpp: TableFinder::RecognizeTables.
    // Given the location of a table "guess", try to overlay a cellular grid in the location,
    // adjusting the boundaries.
    protected internal void RecognizeTables()
    {
        TableRecognizer recognizer = new TableRecognizer();
        recognizer.Init();
        recognizer.set_line_grid(leader_and_ruling_grid_);
        recognizer.set_text_grid(fragmented_text_grid_);
        recognizer.set_max_text_height((int)(global_median_xheight_ * 2.0));
        recognizer.set_min_height((int)(1.5 * gridheight()));
        // Loop over all of the tables and try to fit them.
        // Store the good tables here.
        ColSegment_CLIST good_tables = new ColSegment_CLIST();
        ColSegment_C_IT good_it = new ColSegment_C_IT(good_tables);

        ColSegmentGridSearch gsearch = new ColSegmentGridSearch(table_grid_);
        gsearch.StartFullSearch();
        ColSegment? found_table = null;
        while ((found_table = gsearch.NextFullSearch()) != null)
        {
            gsearch.RemoveBBox();

            // The goal is to make the tables persistent in a list.
            // When that happens, this will move into the search loop.
            TBOX found_box = found_table.bounding_box();
            StructuredTable? table_structure = recognizer.RecognizeTable(found_box);

            // Process a table. Good tables are inserted into the grid again later on
            // We can't change boxes in the grid while it is running a search.
            if (table_structure != null)
            {
                found_table.set_bounding_box(table_structure.bounding_box());
                good_it.AddAfterThenMove(found_table);
            }
        }

        // At this point, the grid is empty. We can safely insert the good tables
        // back into grid.
        for (good_it.MarkCyclePt(); !good_it.CycledList(); good_it.Forward())
        {
            table_grid_.InsertBBox(true, true, good_it.Extract()!);
        }
    }

    // tablefind.cpp: TableFinder::MakeTableBlocks.
    // Merge all colpartitions in table regions to make them a single colpartition and revert types of
    // isolated table cells not assigned to any table to their original types.
    protected internal void MakeTableBlocks(ColPartitionGrid grid, ColPartitionSet?[] all_columns, WidthCallback width_cb)
    {
        // Since we have table blocks already, remove table tags from all
        // colpartitions
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(grid);
        gsearch.StartFullSearch();
        ColPartition? part = null;

        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.type() == PolyBlockType.PT_TABLE)
            {
                part.clear_table_type();
            }
        }
        // Now make a single colpartition out of each table block and remove
        // all colpartitions contained within a table
        ColSegmentGridSearch table_search = new ColSegmentGridSearch(table_grid_);
        table_search.StartFullSearch();
        ColSegment? table;
        while ((table = table_search.NextFullSearch()) != null)
        {
            TBOX table_box = table.bounding_box();
            // Start a rect search on table_box
            ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(grid);
            rectsearch.StartRectSearch(table_box);
            ColPartition? rect_part;
            List<ColPartition> table_parts = new List<ColPartition>();
            while ((rect_part = rectsearch.NextRectSearch()) != null)
            {
                // Do not consider image partitions
                if (!rect_part.IsTextType())
                {
                    continue;
                }
                TBOX part_box = rect_part.bounding_box();
                // Include partition in the table if more than half of it
                // is covered by the table
                if (part_box.overlap_fraction(table_box) > kMinOverlapWithTable)
                {
                    rectsearch.RemoveBBox();
                    table_parts.Add(rect_part);
                }
            }
            // Merge the partitions of the table in pairs until a single one is left.
            // Absorb sorts all blobs of the merged partition and computes its limits
            // again, so the time for adding the partitions one by one to a growing
            // partition is quadratic in the size of the table. Each pass over the list
            // halves it and handles each blob only once. The order of the partitions is kept.
            while (table_parts.Count > 1)
            {
                int num_merged = 0;
                for (int i = 0; i < table_parts.Count; i += 2)
                {
                    if (i + 1 < table_parts.Count)
                    {
                        table_parts[i].Absorb(table_parts[i + 1], width_cb);
                    }
                    table_parts[num_merged++] = table_parts[i];
                }
                table_parts.RemoveRange(num_merged, table_parts.Count - num_merged);
            }
            ColPartition? table_partition = table_parts.Count == 0 ? null : table_parts[0];
            // Insert table colpartition back to part_grid_
            if (table_partition != null)
            {
                // To match the columns used when transforming to blocks, the new table
                // partition must have its first and last column set at the grid y that
                // corresponds to its bottom.
                TBOX partition_box = table_partition.bounding_box();
                int grid_x;
                int grid_y;
                grid.GridCoords(partition_box.left(), partition_box.bottom(), out grid_x, out grid_y);
                table_partition.SetPartitionType(resolution_, all_columns[grid_y]!);
                table_partition.set_table_type();
                table_partition.set_blob_type(BlobRegionType.BRT_TEXT);
                table_partition.set_flow(BlobTextFlowType.BTFT_CHAIN);
                table_partition.SetBlobTypes();
                grid.InsertBBox(true, true, table_partition);
            }
        }
    }

    // ASSERT_HOST. Throws the same kind of error as the upstream assert.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("TableFinder: ASSERT_HOST failed.");
        }
    }
}
