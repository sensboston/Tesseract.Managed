// Port of Tesseract 5.5.5 src/textord/colfind.h and src/textord/colfind.cpp (M4.12): ColumnFinder,
// a TabFind that finds the columns of a page in the grid of BLOBNBOXes and turns the
// ColPartitions into the output blocks.
//
// Not ported, with reasons:
// - The ScrollView display code and everything under GRAPHICS_DISABLED: DisplayBlocks,
//   DisplayColumnBounds, the input_blobs_win_ and blocks_win_ members, the window handling at the end of
//   FindBlocks (the SVET event loop that could return -1) and the parameters that only steer the
//   windows (textord_tabfind_show_initial_partitions, _show_reject_blobs, _show_partitions,
//   _show_columns, _show_blocks). FindBlocks therefore always returns 0.
// - PrintColumnCandidates and every tprintf, Print and box.print call that only prints debug output.
//   The debug flags that upstream derives from WithinTestRegion are not computed where they only feed
//   a print (AssignColumns, GridSplitPartitions, GridMergePartitions); InsertRemainingNoise keeps the
//   flag because it is passed on to TextlineProjection::DistanceOfBoxFromPartition. The
//   textord_debug_tabfind output is dropped; the parameter is only handed on to ComputeNonTextMask.
//   The "Ooops" report of SmoothPartnerRuns is dropped with the other prints; the ASSERT_HOST after it
//   is kept.
// - The destructor (~ColumnFinder): the garbage collector does the freeing. Its only effects on other
//   objects (DeleteBoxes of the noise_parts_ and good_parts_ lists, deleting the cblobs of the
//   image_bblobs_) do not change anything that is read later.
// - The DebugPixa argument of FindBlocks, which upstream only hands on to FindImagePartitions for
//   debug images.
// - The DENORM chain is kept as built (denorm_ with predecessor_), the destructor that deletes it is not.
//
// Deviations from the C++ code:
// - The constructor has a trailing ParamsVectors argument (the global parameters of the engine), as
//   the LineFinder and TableFinder ports do, because textord_tabfind_find_tables and
//   textord_debug_tabfind are file-scope parameters in C++.
// - GetDeskewVectors has out arguments in place of the FCOORD pointers.
// - SetEquationDetect is declared in colfind.h, but its definition and the calls of the equation
//   detector are compiled only without DISABLED_LEGACY_ENGINE. They are kept here, so that the
//   equation_detect_ null path is the same as upstream's; nothing in this port creates a detector.
// - ColPartitionGridSearch is GridSearch<ColPartition>; BLOBNBOX_CLIST and the other list types are the
//   ones of the port. "delete" of a ColPartition is ColPartition.Destroy (it unlinks the partners); the
//   other deletes are dropped.
// - CompatibleColumns has no debug argument in this port (ColPartitionSet.cs).
// - std::sort in AddSmallWordBlocks is StdAlgorithms.Sort.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using ColPartition_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_CLIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using Image = Tesseract.CCStruct.Image;
using PartSetVector = System.Collections.Generic.List<Tesseract.Textord.ColPartitionSet>;
using TabVector_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.TabVector>.Iterator;
using TabVector_LIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.TabVector>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using WorkingPartSet_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>.Iterator;
using WorkingPartSet_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>;

namespace Tesseract.Textord;

/// <summary>The ColumnFinder class finds columns in the grid (colfind.h: ColumnFinder).</summary>
internal sealed class ColumnFinder : TabFind
{
    // colfind.cpp: kMaxIncompatibleColumnCount. When assigning columns, the max number of misfit grid
    // rows/ColPartitionSets that can be ignored.
    private const int kMaxIncompatibleColumnCount = 2;

    // colfind.cpp: kHorizontalGapMergeFraction. Max fraction of mean_column_gap_ for the gap between two
    // partitions within a column to allow them to merge.
    private const double kHorizontalGapMergeFraction = 0.5;

    // colfind.cpp: kMinGutterWidthGrid. Minimum gutter width as a fraction of gridsize.
    private const double kMinGutterWidthGrid = 0.5;

    // colfind.cpp: kMaxDistToPartSizeRatio. Max multiple of a partition's median size as a distance
    // threshold for adding noise blobs.
    private const double kMaxDistToPartSizeRatio = 1.5;

    // colfind.cpp: static BOOL_VAR(textord_tabfind_find_tables, true, "run table detection").
    private readonly BoolParam textord_tabfind_find_tables;

    // alignedblob.cpp: textord_debug_tabfind. Only handed on to ComputeNonTextMask here.
    private readonly IntParam textord_debug_tabfind;

    // The global parameters of the engine, for the TableFinder.
    private readonly ParamsVectors globalParams_;

    // colfind.h: cjk_script_. If true then the page language is cjk, so it is safe to perform
    // FixBrokenCJK.
    internal bool cjk_script_;

    // colfind.h: min_gutter_width_. The minimum gutter width to apply for finding columns. Modified when
    // vertical text is detected to prevent detection of vertical text lines as columns.
    internal int min_gutter_width_;

    // colfind.h: mean_column_gap_. The mean gap between columns over the page.
    internal int mean_column_gap_;

    // colfind.h: tabfind_aligned_gap_fraction_. Config param saved at construction time. Modifies
    // min_gutter_width_ with vertical text to prevent detection of vertical text as columns.
    internal readonly double tabfind_aligned_gap_fraction_;

    // colfind.h: deskew_. The rotation vector needed to convert original coords to deskewed.
    internal FCOORD deskew_;

    // colfind.h: reskew_. The rotation vector needed to convert deskewed back to original coords.
    internal FCOORD reskew_;

    // colfind.h: rotation_. The rotation vector used to rotate vertically oriented pages.
    internal FCOORD rotation_;

    // colfind.h: rerotate_. The rotation vector needed to convert the rotated back to original coords.
    internal FCOORD rerotate_;

    // colfind.h: text_rotation_. The additional rotation vector needed to rotate text for recognition.
    internal FCOORD text_rotation_;

    // colfind.h: column_sets_. The column_sets_ contain the ordered candidate ColPartitionSets that
    // define the possible divisions of the page into columns.
    internal readonly PartSetVector column_sets_ = new PartSetVector();

    // colfind.h: best_columns_. A simple array of pointers to the best assigned column division at each
    // grid y coordinate.
    internal ColPartitionSet?[]? best_columns_;

    // colfind.h: stroke_width_. The grid used for creating initial partitions with strokewidth.
    internal StrokeWidth? stroke_width_;

    // colfind.h: part_grid_. The grid used to hold ColPartitions after the columns have been determined.
    internal readonly ColPartitionGrid part_grid_;

    // colfind.h: good_parts_. List of ColPartitions that are no longer needed after they have been
    // turned into regions, but are kept around because they are referenced by the part_grid_.
    internal readonly ColPartition_LIST good_parts_ = new ColPartition_LIST();

    // colfind.h: big_parts_. List of ColPartitions that are big and might be dropcap or vertically joined.
    internal readonly ColPartition_LIST big_parts_ = new ColPartition_LIST();

    // colfind.h: noise_parts_. List of ColPartitions that have been declared noise.
    internal readonly ColPartition_LIST noise_parts_ = new ColPartition_LIST();

    // colfind.h: image_bblobs_. The fake blobs that are made from the images.
    internal readonly BLOBNBOX_LIST image_bblobs_ = new BLOBNBOX_LIST();

    // colfind.h: horizontal_lines_. Horizontal line separators.
    internal readonly TabVector_LIST horizontal_lines_ = new TabVector_LIST();

    // colfind.h: nontext_map_. Image map of photo/noise areas on the page.
    internal Image? nontext_map_;

    // colfind.h: projection_. Textline projection map.
    internal readonly TextlineProjection projection_;

    // colfind.h: denorm_. Sequence of DENORMS that indicate how to get back to the original image
    // coordinate space.
    internal DENORM? denorm_;

    // colfind.h: equation_detect_. The equation region detector pointer. Passed in by SetEquationDetect
    // and not owned by this class.
    internal EquationDetectBase? equation_detect_;

    // colfind.cpp: ColumnFinder::ColumnFinder.
    // Gridsize is an estimate of the text size in the image. A suitable value is in TO_BLOCK::line_size
    // after find_components has been used to make the blobs.
    // bleft and tright are the bounds of the image (or rectangle) being processed.
    // vlines is a (possibly empty) list of TabVector and vertical_x and y are the sum logical vertical
    // vector produced by LineFinder::FindVerticalLines.
    internal ColumnFinder(int gridsize, ICOORD bleft, ICOORD tright, int resolution, bool cjk_script,
                          double aligned_gap_fraction, TabVector_LIST vlines, TabVector_LIST hlines,
                          int vertical_x, int vertical_y, ParamsVectors globalParams)
        : base(gridsize, bleft, tright, vlines, vertical_x, vertical_y, resolution)
    {
        globalParams_ = globalParams;
        textord_tabfind_find_tables = ParamsLookup.FindBool(globalParams, "textord_tabfind_find_tables");
        textord_debug_tabfind = ParamsLookup.FindInt(globalParams, "textord_debug_tabfind");
        cjk_script_ = cjk_script;
        min_gutter_width_ = (int)(kMinGutterWidthGrid * gridsize);
        mean_column_gap_ = tright.x() - bleft.x();
        tabfind_aligned_gap_fraction_ = aligned_gap_fraction;
        deskew_ = new FCOORD(0.0f, 0.0f);
        reskew_ = new FCOORD(1.0f, 0.0f);
        rotation_ = new FCOORD(1.0f, 0.0f);
        rerotate_ = new FCOORD(1.0f, 0.0f);
        text_rotation_ = new FCOORD(0.0f, 0.0f);
        best_columns_ = null;
        stroke_width_ = null;
        part_grid_ = new ColPartitionGrid(gridsize, bleft, tright);
        nontext_map_ = null;
        projection_ = new TextlineProjection(resolution);
        denorm_ = null;
        equation_detect_ = null;
        TabVector_IT h_it = new TabVector_IT(horizontal_lines_);
        h_it.AddListAfter(hlines);
    }

    // colfind.h: ColumnFinder::denorm. Accessor for testing.
    internal DENORM? denorm()
    {
        return denorm_;
    }

    // colfind.h: ColumnFinder::projection. Accessor for testing.
    internal TextlineProjection projection()
    {
        return projection_;
    }

    // colfind.h: ColumnFinder::set_cjk_script.
    internal void set_cjk_script(bool is_cjk)
    {
        cjk_script_ = is_cjk;
    }

    // colfind.cpp: ColumnFinder::SetupAndFilterNoise.
    // Performs initial processing on the blobs in the input_block:
    // Setup the part_grid_, stroke_width_, nontext_map.
    // Obvious noise blobs are filtered out and used to mark the nontext_map_.
    // Initial stroke-width analysis is used to get local text alignment direction, so the textline
    // projection_ map can be setup.
    // On return, IsVerticallyAlignedText may be called (now optionally) to determine the gross textline
    // alignment of the page.
    internal void SetupAndFilterNoise(PageSegMode pageseg_mode, Image photo_mask_pix, TO_BLOCK input_block)
    {
        part_grid_.Init(gridsize(), bleft(), tright());
        stroke_width_ = new StrokeWidth(gridsize(), bleft(), tright());
        min_gutter_width_ = (int)(kMinGutterWidthGrid * gridsize());
        input_block.ReSetAndReFilterBlobs();
        SetBlockRuleEdges(input_block);
        nontext_map_?.Destroy();
        // Run a preliminary strokewidth neighbour detection on the medium blobs.
        stroke_width_.SetNeighboursOnMediumBlobs(input_block);
        CCNonTextDetect nontext_detect = new CCNonTextDetect(gridsize(), bleft(), tright());
        // Remove obvious noise and make the initial non-text map.
        nontext_map_ = nontext_detect.ComputeNonTextMask(textord_debug_tabfind.Value != 0, photo_mask_pix, input_block);
        stroke_width_.FindTextlineDirectionAndFixBrokenCJK(pageseg_mode, cjk_script_, input_block);
        // Clear the strokewidth grid ready for rotation or leader finding.
        stroke_width_.Clear();
    }

    // colfind.cpp: ColumnFinder::IsVerticallyAlignedText.
    // Tests for vertical alignment of text (returning true if so), and generates a list of blobs of
    // moderate aspect ratio, in the most frequent writing direction (in osd_blobs) for orientation and
    // script detection to test the character orientation.
    // block is the single block for the whole page or rectangle to be OCRed.
    // Note that the vertical alignment may be due to text whose writing direction is vertical, like say
    // Japanese, or due to text whose writing direction is horizontal but whose text appears vertically
    // aligned because the image is not the right way up.
    internal bool IsVerticallyAlignedText(double find_vertical_text_ratio, TO_BLOCK block, BLOBNBOX_CLIST osd_blobs)
    {
        return stroke_width_!.TestVerticalTextDirection(find_vertical_text_ratio, block, osd_blobs);
    }

    // colfind.cpp: ColumnFinder::CorrectOrientation.
    // Rotates the blobs and the TabVectors so that the gross writing direction (text lines) are
    // horizontal and lines are read down the page.
    // Applied rotation stored in rotation_.
    // A second rotation is calculated for application during recognition to make the rotated blobs
    // upright for recognition.
    // Subsequent rotation stored in text_rotation_.
    //
    // Arguments:
    //   vertical_text_lines true if the text lines are vertical.
    //   recognition_rotation [0..3] is the number of anti-clockwise 90 degree rotations from osd
    //   required for the text to be upright and readable.
    internal void CorrectOrientation(TO_BLOCK block, bool vertical_text_lines, int recognition_rotation)
    {
        FCOORD anticlockwise90 = new FCOORD(0.0f, 1.0f);
        FCOORD clockwise90 = new FCOORD(0.0f, -1.0f);
        FCOORD rotation180 = new FCOORD(-1.0f, 0.0f);
        FCOORD norotation = new FCOORD(1.0f, 0.0f);

        text_rotation_ = norotation;
        // Rotate the page to make the text upright, as implied by recognition_rotation.
        rotation_ = norotation;
        if (recognition_rotation == 1)
        {
            rotation_ = anticlockwise90;
        }
        else if (recognition_rotation == 2)
        {
            rotation_ = rotation180;
        }
        else if (recognition_rotation == 3)
        {
            rotation_ = clockwise90;
        }
        // We infer text writing direction to be vertical if there are several vertical text lines
        // detected, and horizontal if not. But if the page orientation was determined to be 90 or 270
        // degrees, the true writing direction is the opposite of what we inferred.
        if ((recognition_rotation & 1) != 0)
        {
            vertical_text_lines = !vertical_text_lines;
        }
        // If we still believe the writing direction is vertical, we use the convention of rotating the
        // page ccw 90 degrees to make the text lines horizontal, and mark the blobs for rotation cw 90
        // degrees for classification so that the text order is correct after recognition.
        if (vertical_text_lines)
        {
            rotation_.rotate(anticlockwise90);
            text_rotation_.rotate(clockwise90);
        }
        // Set rerotate_ to the inverse of rotation_.
        rerotate_ = new FCOORD(rotation_.x(), -rotation_.y());
        if (rotation_.x() != 1.0f || rotation_.y() != 0.0f)
        {
            // Rotate all the blobs and tab vectors.
            RotateBlobList(rotation_, block.large_blobs);
            RotateBlobList(rotation_, block.blobs);
            RotateBlobList(rotation_, block.small_blobs);
            RotateBlobList(rotation_, block.noise_blobs);
            ResetForVerticalText(rotation_, horizontal_lines_, ref min_gutter_width_);
            part_grid_.Init(gridsize(), bleft(), tright());
            // Reset all blobs to initial state and filter by size.
            // Since they have rotated, the list they belong on could have changed.
            block.ReSetAndReFilterBlobs();
            SetBlockRuleEdges(block);
            stroke_width_!.CorrectForRotation(rerotate_, part_grid_);
        }
        // Setup the denormalization.
        AssertHost(denorm_ == null, "denorm_ == nullptr");
        denorm_ = new DENORM();
        denorm_.SetupNormalization(null, rotation_, null, 0.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f);
    }

    // colfind.cpp: ColumnFinder::FindBlocks.
    // Finds blocks of text, image, rule line, table etc, returning them in the blocks and to_blocks
    // (Each TO_BLOCK points to the basic BLOCK and adds more information.)
    // Image blocks are generated by a combination of photo_mask_pix (which may NOT be nullptr) and the
    // rejected text found during preliminary textline finding.
    // The input_block is the result of a call to find_components, and contains the blobs found in the
    // image or rectangle to be OCRed. These blobs will be removed and placed in the output blocks, while
    // unused ones will be deleted.
    // If single_column is true, the input is treated as single column, but it is still divided into
    // blocks of equal line spacing/text size.
    // grey_pix is optional, but if present must match the photo_mask_pix in size, and must be a *real*
    // grey image instead of binary_pix * 255.
    // thresholds_pix is expected to be present iff grey_pix is present and can be an integer factor
    // reduction of the grey_pix. It represents the thresholds that were used to create the binary_pix
    // from the grey_pix.
    // If diacritic_blobs is non-null, then diacritics/noise blobs, that would confuse layout analysis
    // by causing textline overlap, are placed there, with the expectation that they will be reassigned
    // to words later and noise/diacriticness determined via classification.
    // Returns 0 (upstream returns -1 only when the user hits the 'd' key in the blocks window).
    internal int FindBlocks(PageSegMode pageseg_mode, TO_BLOCK input_block, Image photo_mask_pix,
                            Image? thresholds_pix, Image? grey_pix, BLOCK_LIST blocks,
                            BLOBNBOX_LIST? diacritic_blobs, TO_BLOCK_LIST to_blocks)
    {
        Pix.Or(photo_mask_pix.Pix!, photo_mask_pix.Pix!, nontext_map_!.Pix!);
        stroke_width_!.FindLeaderPartitions(input_block, part_grid_);
        stroke_width_.RemoveLineResidue(big_parts_);
        FindInitialTabVectors(null, min_gutter_width_, tabfind_aligned_gap_fraction_, input_block);
        SetBlockRuleEdges(input_block);
        stroke_width_.GradeBlobsIntoPartitions(pageseg_mode, rerotate_, input_block, nontext_map_, denorm_,
                                               cjk_script_, projection_, diacritic_blobs, part_grid_,
                                               big_parts_);
        if (!PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            ImageFind.FindImagePartitions(photo_mask_pix, rotation_, rerotate_, part_grid_, big_parts_);
            ImageFind.TransferImagePartsToImageMask(rerotate_, part_grid_, photo_mask_pix);
            ImageFind.FindImagePartitions(photo_mask_pix, rotation_, rerotate_, part_grid_, big_parts_);
        }
        part_grid_.ReTypeBlobs(image_bblobs_);
        TidyBlobs(input_block);
        Reset();
        // TODO(rays) need to properly handle big_parts_.
        ColPartition_IT p_it = new ColPartition_IT(big_parts_);
        for (p_it.MarkCyclePt(); !p_it.CycledList(); p_it.Forward())
        {
            p_it.Data().DisownBoxesNoAssert();
        }
        big_parts_.Clear();
        stroke_width_ = null;
        // Compute the edge offsets whether or not there is a grey_pix. It is done here as the c_blobs
        // haven't been touched by rotation or anything yet, so no denorm is required, yet the text has
        // been separated from image, so no time is wasted running it on image blobs.
        input_block.ComputeEdgeOffsets(thresholds_pix, grey_pix);

        // A note about handling right-to-left scripts (Hebrew/Arabic):
        // The columns must be reversed and come out in right-to-left instead of the normal left-to-right
        // order. Because the left-to-right ordering is implicit in many data structures, it is simpler
        // to fool the algorithms into thinking they are dealing with left-to-right text.
        // To do this, we reflect the needed data in the y-axis and then reflect the blocks back after
        // they have been created. This is a temporary arrangement that is confined to this function
        // only, so the reflection is completely invisible in the output blocks.
        // The only objects reflected are:
        // The vertical separator lines that have already been found;
        // The bounding boxes of all BLOBNBOXES on all lists on the input_block plus the image_bblobs.
        // The outlines are not touched, since they are not looked at.
        bool input_is_rtl = input_block.block!.right_to_left();
        if (input_is_rtl)
        {
            // Reflect the vertical separator lines (member of TabFind).
            ReflectInYAxis();
            // Reflect the blob boxes.
            ReflectForRtl(input_block, image_bblobs_);
            part_grid_.ReflectInYAxis();
        }

        if (!PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            if (!PageSegModes.PSM_COL_FIND_ENABLED(pageseg_mode))
            {
                // No tab stops needed. Just the grid that FindTabVectors makes.
                DontFindTabVectors(image_bblobs_, input_block, ref deskew_, ref reskew_);
            }
            else
            {
                SetBlockRuleEdges(input_block);
                // Find the tab stops, estimate skew, and deskew the tabs, blobs and part_grid_.
                FindTabVectors(horizontal_lines_, image_bblobs_, input_block, min_gutter_width_,
                               tabfind_aligned_gap_fraction_, part_grid_, ref deskew_, ref reskew_);
                // Add the deskew to the denorm_.
                DENORM new_denorm = new DENORM();
                new_denorm.SetupNormalization(null, deskew_, denorm_, 0.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f);
                denorm_ = new_denorm;
            }
            SetBlockRuleEdges(input_block);
            part_grid_.SetTabStops(this);

            // Make the column_sets_.
            if (!MakeColumns(false))
            {
                TessLog.TPrintf("Empty page!!\n");
                part_grid_.DeleteParts();
                return 0; // This is an empty page.
            }

            // Refill the grid using rectangular spreading, and get the benefit of the completed tab
            // vectors marking the rule edges of each blob.
            Clear();
            InsertBlobsToGrid(false, false, image_bblobs_, this);
            InsertBlobsToGrid(true, true, input_block.blobs, this);

            part_grid_.GridFindMargins(best_columns_);
            // Split and merge the partitions by looking at local neighbours.
            GridSplitPartitions();
            // Resolve unknown partitions by adding to an existing partition, fixing the type, or
            // declaring them noise.
            part_grid_.GridFindMargins(best_columns_);
            GridMergePartitions();
            // Insert any unused noise blobs that are close enough to an appropriate partition.
            InsertRemainingNoise(input_block);
            // Add horizontal line separators as partitions.
            GridInsertHLinePartitions();
            GridInsertVLinePartitions();
            // Recompute margins based on a local neighbourhood search.
            part_grid_.GridFindMargins(best_columns_);
            SetPartitionTypes();
        }
        if (!PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            if (equation_detect_ != null)
            {
                equation_detect_.FindEquationParts(part_grid_, best_columns_);
            }
            if (textord_tabfind_find_tables.Value)
            {
                TableFinder table_finder = new TableFinder(globalParams_);
                table_finder.Init(gridsize(), bleft(), tright());
                table_finder.set_resolution(resolution_);
                table_finder.set_left_to_right_language(!input_block.block!.right_to_left());
                // Copy cleaned partitions from part_grid_ to clean_part_grid_ and insert dot-like noise
                // into period_grid_
                table_finder.InsertCleanPartitions(part_grid_);
                // Get Table Regions
                table_finder.LocateTables(part_grid_, best_columns_!, WidthCB());
            }
            GridRemoveUnderlinePartitions();
            part_grid_.DeleteUnknownParts(input_block);

            // Build the partitions into chains that belong in the same block and refine into one-to-one
            // links, then smooth the types within each chain.
            part_grid_.FindPartitionPartners();
            part_grid_.FindFigureCaptions();
            part_grid_.RefinePartitionPartners(true);
            SmoothPartnerRuns();

            part_grid_.AssertNoDuplicates();
        }
        // Ownership of the ColPartitions moves from part_sets_ to part_grid_ here, and ownership of the
        // BLOBNBOXes moves to the ColPartitions.
        // (They were previously owned by the block or the image_bblobs list.)
        ReleaseBlobsAndCleanupUnused(input_block);
        // Ownership of the ColPartitions moves from part_grid_ to good_parts_ and noise_parts_ here. In
        // text blocks, ownership of the BLOBNBOXes moves from the ColPartitions to the output TO_BLOCK.
        // In non-text, the BLOBNBOXes stay with the ColPartitions and get deleted in the destructor.
        if (PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            part_grid_.ExtractPartitionsAsBlocks(blocks, to_blocks);
        }
        else
        {
            TransformToBlocks(blocks, to_blocks);
            AddSmallWordBlocks(input_block, blocks, to_blocks);
        }
        RotateAndReskewBlocks(input_is_rtl, to_blocks);
        int result = 0;
        return result;
    }

    // colfind.cpp: ColumnFinder::GetDeskewVectors. Get the rotation required to deskew, and its inverse
    // rotation.
    internal void GetDeskewVectors(out FCOORD deskew, out FCOORD reskew)
    {
        reskew = reskew_;
        deskew = reskew_;
        deskew.set_y(-deskew.y());
    }

    // colfind.cpp: ColumnFinder::SetEquationDetect.
    internal void SetEquationDetect(EquationDetectBase? detect)
    {
        equation_detect_ = detect;
    }

    // ////////////// PRIVATE CODE /////////////////////////

    // colfind.cpp: ColumnFinder::MakeColumns.
    // Sets up column_sets_ (the determined column layout at each horizontal slice). Returns false if the
    // page is empty.
    internal bool MakeColumns(bool single_column)
    {
        // The part_sets_ are a temporary structure used during column creation, and is a vector of
        // ColPartitionSets, representing ColPartitions found at horizontal slices through the page.
        PartSetVector part_sets = new PartSetVector();
        if (!single_column)
        {
            if (!part_grid_.MakeColPartSets(part_sets))
            {
                return false; // Empty page.
            }
            AssertHost(part_grid_.gridheight() == gridheight(), "part_grid_.gridheight() == gridheight_");
            // Try using only the good parts first.
            bool good_only = true;
            do
            {
                for (int i = 0; i < gridheight(); ++i)
                {
                    ColPartitionSet? line_set = part_sets[i];
                    if (line_set != null && line_set.LegalColumnCandidate())
                    {
                        ColPartitionSet? column_candidate = line_set.Copy(good_only);
                        if (column_candidate != null)
                        {
                            column_candidate.AddToColumnSetsIfUnique(column_sets_, WidthCB());
                        }
                    }
                }
                good_only = !good_only;
            } while (column_sets_.Count == 0 && !good_only);
            // Improve the column candidates against themselves.
            ImproveColumnCandidates(column_sets_, column_sets_);
            // Improve the column candidates using the part_sets_.
            ImproveColumnCandidates(part_sets, column_sets_);
        }
        ColPartitionSet? single_column_set = part_grid_.MakeSingleColumnSet(WidthCB());
        if (single_column_set != null)
        {
            // Always add the single column set as a backup even if not in single column mode.
            single_column_set.AddToColumnSetsIfUnique(column_sets_, WidthCB());
        }
        bool has_columns = column_sets_.Count != 0;
        if (has_columns)
        {
            // Divide the page into sections of uniform column layout.
            bool any_multi_column = AssignColumns(part_sets);
            ComputeMeanColumnGap(any_multi_column);
        }
        foreach (ColPartitionSet? line_set in part_sets)
        {
            if (line_set != null)
            {
                line_set.RelinquishParts();
            }
        }
        return has_columns;
    }

    // colfind.cpp: ColumnFinder::ImproveColumnCandidates.
    // Attempt to improve the column_candidates by expanding the columns and adding new partitions from
    // the partition sets in src_sets.
    // Src_sets may be equal to column_candidates, in which case it will use them as a source to improve
    // themselves.
    internal void ImproveColumnCandidates(PartSetVector src_sets, PartSetVector column_sets)
    {
        // TODO: optimize.
        PartSetVector temp_cols = new PartSetVector(column_sets);
        column_sets.Clear();
        if (ReferenceEquals(src_sets, column_sets))
        {
            src_sets = temp_cols;
        }
        int set_size = temp_cols.Count;
        // Try using only the good parts first.
        bool good_only = true;
        do
        {
            for (int i = 0; i < set_size; ++i)
            {
                ColPartitionSet? column_candidate = temp_cols[i];
                AssertHost(column_candidate != null, "column_candidate != nullptr");
                ColPartitionSet? improved = column_candidate!.Copy(good_only);
                if (improved != null)
                {
                    improved.ImproveColumnCandidate(WidthCB(), src_sets);
                    improved.AddToColumnSetsIfUnique(column_sets, WidthCB());
                }
            }
            good_only = !good_only;
        } while (column_sets.Count == 0 && !good_only);
        if (column_sets.Count == 0)
        {
            // TODO: optimize.
            column_sets.Clear();
            column_sets.AddRange(temp_cols);
            temp_cols.Clear();
        }
    }

    // colfind.cpp: ColumnFinder::AssignColumns.
    // Finds the optimal set of columns that cover the entire image with as few changes in column
    // partition as possible.
    // NOTE: this could be thought of as an optimization problem, but a simple greedy algorithm is used
    // instead. The algorithm repeatedly finds the modal compatible column in an unassigned region and
    // uses that with the extra tweak of extending the modal region over small breaks in compatibility.
    // Where modal regions overlap, the boundary is chosen so as to minimize the cost in terms of
    // ColPartitions not fitting an approved column.
    // Returns true if any part of the page is multi-column.
    internal bool AssignColumns(PartSetVector part_sets)
    {
        int set_count = part_sets.Count;
        AssertHost(set_count == gridheight(), "set_count == gridheight()");
        // Allocate and init the best_columns_.
        best_columns_ = new ColPartitionSet?[set_count];
        for (int y = 0; y < set_count; ++y)
        {
            best_columns_[y] = null;
        }
        int column_count = column_sets_.Count;
        // column_set_costs[part_sets_ index][column_sets_ index] is < INT32_MAX if the partition set is
        // compatible with the column set, in which case its value is the cost for that set used in
        // deciding which competing set to assign.
        // any_columns_possible[part_sets_ index] is true if any of
        // possible_column_sets[part_sets_ index][*] is < INT32_MAX.
        // assigned_costs[part_sets_ index] is set to the column_set_costs of the assigned column_sets_
        // index or INT32_MAX if none is set.
        // On return the best_columns_ member is set.
        bool[] any_columns_possible = new bool[set_count];
        int[] assigned_costs = new int[set_count];
        int[][] column_set_costs = new int[set_count][];
        // Set possible column_sets to indicate whether each set is compatible with each column.
        for (int part_i = 0; part_i < set_count; ++part_i)
        {
            ColPartitionSet? line_set = part_sets[part_i];
            column_set_costs[part_i] = new int[column_count];
            any_columns_possible[part_i] = false;
            assigned_costs[part_i] = int.MaxValue;
            for (int col_i = 0; col_i < column_count; ++col_i)
            {
                if (line_set != null && column_sets_[col_i].CompatibleColumns(line_set, WidthCB()))
                {
                    column_set_costs[part_i][col_i] = column_sets_[col_i].UnmatchedWidth(line_set);
                    any_columns_possible[part_i] = true;
                }
                else
                {
                    column_set_costs[part_i][col_i] = int.MaxValue;
                }
            }
        }
        bool any_multi_column = false;
        // Assign a column set to each vertical grid position.
        // While there is an unassigned range, find its mode.
        int start, end;
        while (BiggestUnassignedRange(set_count, any_columns_possible, out start, out end))
        {
            // Find the modal column_set_id in the range.
            int column_set_id = RangeModalColumnSet(column_set_costs, assigned_costs, start, end);
            // Now find the longest run of the column_set_id in the range.
            ShrinkRangeToLongestRun(column_set_costs, assigned_costs, any_columns_possible, column_set_id,
                                    ref start, ref end);
            // Extend the start and end past the longest run, while there are only small gaps in
            // compatibility that can be overcome by larger regions of compatibility beyond.
            ExtendRangePastSmallGaps(column_set_costs, assigned_costs, any_columns_possible, column_set_id,
                                     -1, -1, ref start);
            --end;
            ExtendRangePastSmallGaps(column_set_costs, assigned_costs, any_columns_possible, column_set_id,
                                     1, set_count, ref end);
            ++end;
            // Assign the column to the range, which now may overlap with other ranges.
            AssignColumnToRange(column_set_id, start, end, column_set_costs, assigned_costs);
            if (column_sets_[column_set_id].GoodColumnCount() > 1)
            {
                any_multi_column = true;
            }
        }
        // If anything remains unassigned, the whole lot is unassigned, so arbitrarily assign id 0.
        if (best_columns_[0] == null)
        {
            AssignColumnToRange(0, 0, gridheight(), column_set_costs, assigned_costs);
        }
        return any_multi_column;
    }

    // colfind.cpp: ColumnFinder::BiggestUnassignedRange.
    // Finds the biggest range in part_sets_ that has no assigned column, but column assignment is
    // possible.
    private bool BiggestUnassignedRange(int set_count, bool[] any_columns_possible, out int best_start,
                                        out int best_end)
    {
        int best_range_size = 0;
        best_start = set_count;
        best_end = set_count;
        int end = set_count;
        for (int start = 0; start < gridheight(); start = end)
        {
            // Find the first unassigned index in start.
            while (start < set_count)
            {
                if (best_columns_![start] == null && any_columns_possible[start])
                {
                    break;
                }
                ++start;
            }
            // Find the first past the end and count the good ones in between.
            int range_size = 1; // Number of non-null, but unassigned line sets.
            end = start + 1;
            while (end < set_count)
            {
                if (best_columns_![end] != null)
                {
                    break;
                }
                if (any_columns_possible[end])
                {
                    ++range_size;
                }
                ++end;
            }
            if (start < set_count && range_size > best_range_size)
            {
                best_range_size = range_size;
                best_start = start;
                best_end = end;
            }
        }
        return best_start < best_end;
    }

    // colfind.cpp: ColumnFinder::RangeModalColumnSet.
    // Finds the modal compatible column_set_ index within the given range.
    private int RangeModalColumnSet(int[][] column_set_costs, int[] assigned_costs, int start, int end)
    {
        int column_count = column_sets_.Count;
        STATS column_stats = new STATS(0, column_count - 1);
        for (int part_i = start; part_i < end; ++part_i)
        {
            for (int col_j = 0; col_j < column_count; ++col_j)
            {
                if (column_set_costs[part_i][col_j] < assigned_costs[part_i])
                {
                    column_stats.add(col_j, 1);
                }
            }
        }
        AssertHost(column_stats.get_total() > 0, "column_stats.get_total() > 0");
        return column_stats.mode();
    }

    // colfind.cpp: ColumnFinder::ShrinkRangeToLongestRun.
    // Given that there are many column_set_id compatible columns in the range, shrinks the range to the
    // longest contiguous run of compatibility, allowing gaps where no columns are possible, but not
    // where competing columns are possible.
    private void ShrinkRangeToLongestRun(int[][] column_set_costs, int[] assigned_costs,
                                         bool[] any_columns_possible, int column_set_id, ref int best_start,
                                         ref int best_end)
    {
        // orig_start and orig_end are the maximum range we will look at.
        int orig_start = best_start;
        int orig_end = best_end;
        int best_range_size = 0;
        best_start = orig_end;
        best_end = orig_end;
        int end = orig_end;
        for (int start = orig_start; start < orig_end; start = end)
        {
            // Find the first possible
            while (start < orig_end)
            {
                if (column_set_costs[start][column_set_id] < assigned_costs[start] || !any_columns_possible[start])
                {
                    break;
                }
                ++start;
            }
            // Find the first past the end.
            end = start + 1;
            while (end < orig_end)
            {
                if (column_set_costs[end][column_set_id] >= assigned_costs[start] && any_columns_possible[end])
                {
                    break;
                }
                ++end;
            }
            if (start < orig_end && end - start > best_range_size)
            {
                best_range_size = end - start;
                best_start = start;
                best_end = end;
            }
        }
    }

    // colfind.cpp: ColumnFinder::ExtendRangePastSmallGaps.
    // Moves start in the direction of step, up to, but not including end while the only incompatible
    // regions are no more than kMaxIncompatibleColumnCount in size, and the compatible regions beyond
    // are bigger.
    private void ExtendRangePastSmallGaps(int[][] column_set_costs, int[] assigned_costs,
                                          bool[] any_columns_possible, int column_set_id, int step, int end,
                                          ref int start)
    {
        if (start == end)
        {
            return; // Cannot be expanded.
        }

        int barrier_size = 0;
        int good_size = 0;
        do
        {
            // Find the size of the incompatible barrier.
            barrier_size = 0;
            int i;
            for (i = start + step; i != end; i += step)
            {
                if (column_set_costs[i][column_set_id] < assigned_costs[i])
                {
                    break; // We are back on.
                }
                // Locations where none are possible don't count.
                if (any_columns_possible[i])
                {
                    ++barrier_size;
                }
            }
            if (barrier_size > kMaxIncompatibleColumnCount)
            {
                return; // Barrier too big.
            }
            if (i == end)
            {
                // We can't go any further, but the barrier was small, so go to the end.
                start = i - step;
                return;
            }
            // Now find the size of the good region on the other side.
            good_size = 1;
            for (i += step; i != end; i += step)
            {
                if (column_set_costs[i][column_set_id] < assigned_costs[i])
                {
                    ++good_size;
                }
                else if (any_columns_possible[i])
                {
                    break;
                }
            }
            // If we had enough good ones we can extend the start and keep looking.
            if (good_size >= barrier_size)
            {
                start = i - step;
            }
        } while (good_size >= barrier_size);
    }

    // colfind.cpp: ColumnFinder::AssignColumnToRange.
    // Assigns the given column_set_id to the given range.
    private void AssignColumnToRange(int column_set_id, int start, int end, int[][] column_set_costs,
                                     int[] assigned_costs)
    {
        ColPartitionSet column_set = column_sets_[column_set_id];
        for (int i = start; i < end; ++i)
        {
            assigned_costs[i] = column_set_costs[i][column_set_id];
            best_columns_![i] = column_set;
        }
    }

    // colfind.cpp: ColumnFinder::ComputeMeanColumnGap.
    // Computes the mean_column_gap_.
    internal void ComputeMeanColumnGap(bool any_multi_column)
    {
        int total_gap = 0;
        int total_width = 0;
        int gap_samples = 0;
        int width_samples = 0;
        for (int i = 0; i < gridheight(); ++i)
        {
            AssertHost(best_columns_![i] != null, "best_columns_[i] != nullptr");
            best_columns_[i]!.AccumulateColumnWidthsAndGaps(ref total_width, ref width_samples, ref total_gap,
                                                            ref gap_samples);
        }
        mean_column_gap_ = any_multi_column && gap_samples > 0
                               ? total_gap / gap_samples
                               : width_samples > 0 ? total_width / width_samples : 0;
    }

    // ////// Functions that manipulate ColPartitions in the part_grid_ /////
    // ////// to split, merge, find margins, and find types.  //////////////

    // colfind.cpp: ReleaseAllBlobsAndDeleteUnused (static).
    // Helper to delete all the deletable blobs on the list. Owned blobs are extracted from the list, but
    // not deleted, leaving them owned by the owner().
    private static void ReleaseAllBlobsAndDeleteUnused(BLOBNBOX_LIST blobs)
    {
        for (BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs); !blob_it.Empty(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Extract()!;
            if (blob.owner() == null)
            {
                // delete blob: the garbage collector frees it.
            }
        }
    }

    // colfind.cpp: ColumnFinder::ReleaseBlobsAndCleanupUnused.
    // Hoovers up all un-owned blobs and deletes them. The rest get released from the block so the
    // ColPartitions can pass ownership to the output blocks.
    internal void ReleaseBlobsAndCleanupUnused(TO_BLOCK block)
    {
        ReleaseAllBlobsAndDeleteUnused(block.blobs);
        ReleaseAllBlobsAndDeleteUnused(block.small_blobs);
        ReleaseAllBlobsAndDeleteUnused(block.noise_blobs);
        ReleaseAllBlobsAndDeleteUnused(block.large_blobs);
        ReleaseAllBlobsAndDeleteUnused(image_bblobs_);
    }

    // colfind.cpp: ColumnFinder::GridSplitPartitions.
    // Splits partitions that cross columns where they have nothing in the gap.
    internal void GridSplitPartitions()
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid_);
        gsearch.StartFullSearch();
        ColPartition? dont_repeat = null;
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.blob_type() < BlobRegionType.BRT_UNKNOWN || part == dont_repeat)
            {
                continue; // Only applies to text partitions.
            }
            ColPartitionSet column_set = best_columns_![gsearch.GridY()]!;
            int first_col = -1;
            int last_col = -1;
            // Find which columns the partition spans.
            part.ColumnRange(resolution_, column_set, out first_col, out last_col);
            if (first_col > 0)
            {
                --first_col;
            }
            // Convert output column indices to physical column indices.
            first_col /= 2;
            last_col /= 2;
            // We will only consider cases where a partition spans two columns, since a heading that
            // spans more columns than that is most likely genuine.
            if (last_col != first_col + 1)
            {
                continue;
            }
            // Set up a rectangle search x-bounded by the column gap and y by the part.
            int y = part.MidY();
            TBOX margin_box = part.bounding_box();
            ColPartition? column = column_set.GetColumnByIndex(first_col);
            if (column == null)
            {
                continue;
            }
            margin_box.set_left((short)(column.RightAtY(y) + 2));
            column = column_set.GetColumnByIndex(last_col);
            if (column == null)
            {
                continue;
            }
            margin_box.set_right((short)(column.LeftAtY(y) - 2));
            // TODO(rays) Decide whether to keep rectangular filling or not in the main grid and
            // therefore whether we need a fancier search here.
            // Now run the rect search on the main blob grid.
            GridSearch<BLOBNBOX> rectsearch = new GridSearch<BLOBNBOX>(this);
            rectsearch.StartRectSearch(margin_box);
            BLOBNBOX? bbox;
            while ((bbox = rectsearch.NextRectSearch()) != null)
            {
                if (bbox.bounding_box().overlap(margin_box))
                {
                    break;
                }
            }
            if (bbox == null)
            {
                // There seems to be nothing in the hole, so split the partition.
                gsearch.RemoveBBox();
                int x_middle = (margin_box.left() + margin_box.right()) / 2;
                ColPartition? split_part = part.SplitAt(x_middle);
                if (split_part != null)
                {
                    part_grid_.InsertBBox(true, true, split_part);
                }
                else
                {
                    // Split had no effect
                    dont_repeat = part;
                }
                part_grid_.InsertBBox(true, true, part);
                gsearch.RepositionIterator();
            }
        }
    }

    // colfind.cpp: ColumnFinder::GridMergePartitions.
    // Merges partitions where there is vertical overlap, within a single column, and the horizontal gap
    // is small enough.
    internal void GridMergePartitions()
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.IsUnMergeableType())
            {
                continue;
            }
            // Set up a rectangle search x-bounded by the column and y by the part.
            ColPartitionSet columns = best_columns_![gsearch.GridY()]!;
            TBOX box = part.bounding_box();
            int y = part.MidY();
            ColPartition? left_column = columns.ColumnContaining(box.left(), y);
            ColPartition? right_column = columns.ColumnContaining(box.right(), y);
            if (left_column == null || right_column != left_column)
            {
                continue;
            }
            box.set_left((short)left_column.LeftAtY(y));
            box.set_right((short)right_column.RightAtY(y));
            // Now run the rect search.
            bool modified_box = false;
            GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(part_grid_);
            rsearch.SetUniqueMode(true);
            rsearch.StartRectSearch(box);
            ColPartition? neighbour;

            while ((neighbour = rsearch.NextRectSearch()) != null)
            {
                if (neighbour == part || neighbour.IsUnMergeableType())
                {
                    continue;
                }
                TBOX neighbour_box = neighbour.bounding_box();
                if (neighbour_box.right() < box.left() || neighbour_box.left() > box.right())
                {
                    continue; // Not within the same column.
                }
                if (part.VSignificantCoreOverlap(neighbour) && part.TypesMatch(neighbour))
                {
                    // There is vertical overlap and the gross types match, but only merge if the
                    // horizontal gap is small enough, as one of the partitions may be a figure caption
                    // within a column.
                    // If there is only one column, then the mean_column_gap_ is large enough to allow
                    // almost any merge, by being the mean column width.
                    TBOX part_box = part.bounding_box();
                    // Don't merge if there is something else in the way. Use the margin to decide, and
                    // check both to allow a bit of overlap.
                    if (neighbour_box.left() > part.right_margin() && part_box.right() < neighbour.left_margin())
                    {
                        continue; // Neighbour is too far to the right.
                    }
                    if (neighbour_box.right() < part.left_margin() && part_box.left() > neighbour.right_margin())
                    {
                        continue; // Neighbour is too far to the left.
                    }
                    int h_gap = Math.Max((int)part_box.left(), (int)neighbour_box.left()) -
                                Math.Min((int)part_box.right(), (int)neighbour_box.right());
                    if (h_gap < mean_column_gap_ * kHorizontalGapMergeFraction ||
                        part_box.width() < mean_column_gap_ || neighbour_box.width() < mean_column_gap_)
                    {
                        rsearch.RemoveBBox();
                        if (!modified_box)
                        {
                            // We are going to modify part, so remove it and re-insert it after.
                            gsearch.RemoveBBox();
                            rsearch.RepositionIterator();
                            modified_box = true;
                        }
                        part.Absorb(neighbour, WidthCB());
                    }
                }
            }
            if (modified_box)
            {
                // We modified the box of part, so re-insert it into the grid.
                // This does no harm in the current cell, as it already exists there, but it needs to
                // exist in all the cells covered by its bounding box, or it will never be found by a
                // full search.
                // Because the box has changed, it has to be removed first, otherwise add_sorted may fail
                // to keep a single copy of the pointer.
                part_grid_.InsertBBox(true, true, part);
                gsearch.RepositionIterator();
            }
        }
    }

    // colfind.cpp: ColumnFinder::InsertRemainingNoise.
    // Inserts remaining noise blobs into the most applicable partition if any. If there is no applicable
    // partition, then the blobs are deleted.
    internal void InsertRemainingNoise(TO_BLOCK block)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.noise_blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.owner() != null)
            {
                continue;
            }
            TBOX search_box = blob.bounding_box();
            bool debug = WithinTestRegion(2, search_box.left(), search_box.bottom());
            search_box.pad(gridsize(), gridsize());
            // Setup a rectangle search to find the best partition to merge with.
            GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(part_grid_);
            rsearch.SetUniqueMode(true);
            rsearch.StartRectSearch(search_box);
            ColPartition? part;
            ColPartition? best_part = null;
            int best_distance = 0;
            while ((part = rsearch.NextRectSearch()) != null)
            {
                if (part.IsUnMergeableType())
                {
                    continue;
                }
                int distance = projection_.DistanceOfBoxFromPartition(blob.bounding_box(), part, denorm_, debug);
                if (best_part == null || distance < best_distance)
                {
                    best_part = part;
                    best_distance = distance;
                }
            }
            if (best_part != null && best_distance < kMaxDistToPartSizeRatio * best_part.median_height())
            {
                // Close enough to merge.
                part_grid_.RemoveBBox(best_part);
                best_part.AddBox(blob);
                part_grid_.InsertBBox(true, true, best_part);
                blob.set_owner(best_part);
                blob.set_flow(best_part.flow());
                blob.set_region_type(best_part.blob_type());
            }
            else
            {
                // Mark the blob for deletion.
                blob.set_region_type(BlobRegionType.BRT_NOISE);
            }
        }
        // Delete the marked blobs, clearing neighbour references.
        block.DeleteUnownedNoise();
    }

    // colfind.cpp: BoxFromHLine (static).
    // Helper makes a box from a horizontal line.
    private static TBOX BoxFromHLine(TabVector hline)
    {
        int top = Math.Max((int)hline.startpt().y(), (int)hline.endpt().y());
        int bottom = Math.Min((int)hline.startpt().y(), (int)hline.endpt().y());
        top += hline.mean_width();
        if (top == bottom)
        {
            if (bottom > 0)
            {
                --bottom;
            }
            else
            {
                ++top;
            }
        }
        return new TBOX(hline.startpt().x(), (short)bottom, hline.endpt().x(), (short)top);
    }

    // colfind.cpp: ColumnFinder::GridRemoveUnderlinePartitions.
    // Remove partitions that come from horizontal lines that look like underlines, but are not part of a
    // table.
    internal void GridRemoveUnderlinePartitions()
    {
        TabVector_IT hline_it = new TabVector_IT(horizontal_lines_);
        for (hline_it.MarkCyclePt(); !hline_it.CycledList(); hline_it.Forward())
        {
            TabVector hline = hline_it.Data();
            if (hline.intersects_other_lines())
            {
                continue;
            }
            TBOX line_box = BoxFromHLine(hline);
            TBOX search_box = line_box;
            search_box.pad(0, line_box.height());
            GridSearch<ColPartition> part_search = new GridSearch<ColPartition>(part_grid_);
            part_search.SetUniqueMode(true);
            part_search.StartRectSearch(search_box);
            ColPartition? covered;
            bool touched_table = false;
            bool touched_text = false;
            ColPartition? line_part = null;
            while ((covered = part_search.NextRectSearch()) != null)
            {
                if (covered.type() == PolyBlockType.PT_TABLE)
                {
                    touched_table = true;
                    break;
                }
                else if (covered.IsTextType())
                {
                    // TODO(rays) Add a list of underline sections to ColPartition.
                    int text_bottom = covered.median_bottom();
                    if (line_box.bottom() <= text_bottom && text_bottom <= search_box.top())
                    {
                        touched_text = true;
                    }
                }
                else if (covered.blob_type() == BlobRegionType.BRT_HLINE && line_box.contains(covered.bounding_box()) &&
                         // not if same instance (identical to hline)
                         !covered.bounding_box().contains(line_box))
                {
                    line_part = covered;
                }
            }
            if (line_part != null && !touched_table && touched_text)
            {
                part_grid_.RemoveBBox(line_part);
                line_part.Destroy();
            }
        }
    }

    // colfind.cpp: ColumnFinder::GridInsertHLinePartitions.
    // Add horizontal line separators as partitions.
    internal void GridInsertHLinePartitions()
    {
        TabVector_IT hline_it = new TabVector_IT(horizontal_lines_);
        for (hline_it.MarkCyclePt(); !hline_it.CycledList(); hline_it.Forward())
        {
            TabVector hline = hline_it.Data();
            TBOX line_box = BoxFromHLine(hline);
            ColPartition part = ColPartition.MakeLinePartition(BlobRegionType.BRT_HLINE, vertical_skew_,
                                                               line_box.left(), line_box.bottom(),
                                                               line_box.right(), line_box.top());
            part.set_type(PolyBlockType.PT_HORZ_LINE);
            bool any_image = false;
            GridSearch<ColPartition> part_search = new GridSearch<ColPartition>(part_grid_);
            part_search.SetUniqueMode(true);
            part_search.StartRectSearch(line_box);
            ColPartition? covered;
            while ((covered = part_search.NextRectSearch()) != null)
            {
                if (covered.IsImageType())
                {
                    any_image = true;
                    break;
                }
            }
            if (!any_image)
            {
                part_grid_.InsertBBox(true, true, part);
            }
            else
            {
                part.Destroy();
            }
        }
    }

    // colfind.cpp: ColumnFinder::GridInsertVLinePartitions.
    // Add horizontal line separators as partitions.
    internal void GridInsertVLinePartitions()
    {
        TabVector_IT vline_it = new TabVector_IT(dead_vectors());
        for (vline_it.MarkCyclePt(); !vline_it.CycledList(); vline_it.Forward())
        {
            TabVector vline = vline_it.Data();
            if (!vline.IsSeparator())
            {
                continue;
            }
            int left = Math.Min((int)vline.startpt().x(), (int)vline.endpt().x());
            int right = Math.Max((int)vline.startpt().x(), (int)vline.endpt().x());
            right += vline.mean_width();
            if (left == right)
            {
                if (left > 0)
                {
                    --left;
                }
                else
                {
                    ++right;
                }
            }
            ColPartition part = ColPartition.MakeLinePartition(BlobRegionType.BRT_VLINE, vertical_skew_, left,
                                                               vline.startpt().y(), right, vline.endpt().y());
            part.set_type(PolyBlockType.PT_VERT_LINE);
            bool any_image = false;
            GridSearch<ColPartition> part_search = new GridSearch<ColPartition>(part_grid_);
            part_search.SetUniqueMode(true);
            part_search.StartRectSearch(part.bounding_box());
            ColPartition? covered;
            while ((covered = part_search.NextRectSearch()) != null)
            {
                if (covered.IsImageType())
                {
                    any_image = true;
                    break;
                }
            }
            if (!any_image)
            {
                part_grid_.InsertBBox(true, true, part);
            }
            else
            {
                part.Destroy();
            }
        }
    }

    // colfind.cpp: ColumnFinder::SetPartitionTypes.
    // For every ColPartition in the grid, sets its type based on position in the columns.
    internal void SetPartitionTypes()
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part.SetPartitionType(resolution_, best_columns_![gsearch.GridY()]!);
        }
    }

    // colfind.cpp: ColumnFinder::SmoothPartnerRuns.
    // Only images remain with multiple types in a run of partners. Sets the type of all in the group to
    // the maximum of the group.
    internal void SmoothPartnerRuns()
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid_);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            ColPartition? partner = part.SingletonPartner(true);
            if (partner != null)
            {
                AssertHost(partner.SingletonPartner(false) == part, "partner->SingletonPartner(false) == part");
            }
            else if (part.SingletonPartner(false) != null)
            {
                ColPartitionSet column_set = best_columns_![gsearch.GridY()]!;
                int column_count = column_set.ColumnCount();
                part.SmoothPartnerRun(column_count * 2 + 1);
            }
        }
    }

    // ////// Functions that make the final output blocks             ///////

    // colfind.cpp: ColumnFinder::AddToTempPartList.
    // Helper functions for TransformToBlocks.
    // Add the part to the temp list in the correct order.
    internal void AddToTempPartList(ColPartition part, ColPartition_CLIST temp_list)
    {
        int mid_y = part.MidY();
        ColPartition_C_IT it = new ColPartition_C_IT(temp_list);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition test_part = it.Data();
            if (part.type() == PolyBlockType.PT_NOISE || test_part.type() == PolyBlockType.PT_NOISE)
            {
                continue; // Noise stays in sequence.
            }
            if (test_part == part.SingletonPartner(false))
            {
                break; // Insert before its lower partner.
            }
            int neighbour_bottom = test_part.median_bottom();
            int neighbour_top = test_part.median_top();
            int neighbour_y = (neighbour_bottom + neighbour_top) / 2;
            if (neighbour_y < mid_y)
            {
                break; // part is above test_part so insert it.
            }
            if (!part.HOverlaps(test_part) && !part.WithinSameMargins(test_part))
            {
                continue; // Incompatibles stay in order
            }
        }
        if (it.CycledList())
        {
            it.AddToEnd(part);
        }
        else
        {
            it.AddBeforeStayPut(part);
        }
    }

    // colfind.cpp: ColumnFinder::EmptyTempPartList.
    // Add everything from the temp list to the work_set assuming correct order.
    internal void EmptyTempPartList(ColPartition_CLIST temp_list, WorkingPartSet_LIST work_set)
    {
        ColPartition_C_IT it = new ColPartition_C_IT(temp_list);
        while (!it.Empty())
        {
            it.Extract()!.AddToWorkingSet(bleft(), tright(), resolution_, good_parts_, work_set);
            it.Forward();
        }
    }

    // colfind.cpp: ColumnFinder::TransformToBlocks.
    // Transform the grid of partitions to the output blocks.
    internal void TransformToBlocks(BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks)
    {
        WorkingPartSet_LIST work_set = new WorkingPartSet_LIST();
        ColPartitionSet? column_set = null;
        ColPartition_IT noise_it = new ColPartition_IT(noise_parts_);
        // The temp_part_list holds a list of parts at the same grid y coord so they can be added in the
        // correct order. This prevents thin objects like horizontal lines going before the text lines
        // above them.
        ColPartition_CLIST temp_part_list = new ColPartition_CLIST();
        // Iterate the ColPartitions in the grid. It starts at the top
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(part_grid_);
        gsearch.StartFullSearch();
        int prev_grid_y = -1;
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            int grid_y = gsearch.GridY();
            if (grid_y != prev_grid_y)
            {
                EmptyTempPartList(temp_part_list, work_set);
                prev_grid_y = grid_y;
            }
            if (best_columns_![grid_y] != column_set)
            {
                column_set = best_columns_[grid_y];
                // Every line should have a non-null best column.
                AssertHost(column_set != null, "column_set != nullptr");
                column_set!.ChangeWorkColumns(bleft(), tright(), resolution_, good_parts_, work_set);
            }
            if (part.type() == PolyBlockType.PT_NOISE)
            {
                noise_it.AddToEnd(part);
            }
            else
            {
                AddToTempPartList(part, temp_part_list);
            }
        }
        EmptyTempPartList(temp_part_list, work_set);
        // Now finish all working sets and transfer ColPartitionSets to block_sets.
        WorkingPartSet_IT work_it = new WorkingPartSet_IT(work_set);
        while (!work_it.Empty())
        {
            WorkingPartSet working_set = work_it.Extract()!;
            working_set.ExtractCompletedBlocks(bleft(), tright(), resolution_, good_parts_, blocks, to_blocks);
            work_it.Forward();
        }
    }

    // colfind.cpp: ReflectBlobList (static).
    // Helper reflects a list of blobs in the y-axis.
    // Only reflects the BLOBNBOX bounding box. Not the blobs or outlines below.
    private static void ReflectBlobList(BLOBNBOX_LIST bblobs)
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(bblobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().reflect_box_in_y_axis();
        }
    }

    // colfind.cpp: ColumnFinder::ReflectForRtl.
    // Reflect the blob boxes (but not the outlines) in the y-axis so that the blocks get created in the
    // correct RTL order. Reflects the blobs in the input_block and the bblobs list.
    // The reflection is undone in RotateAndReskewBlocks by reflecting the blocks themselves, and then
    // recomputing the blob bounding boxes.
    internal void ReflectForRtl(TO_BLOCK input_block, BLOBNBOX_LIST bblobs)
    {
        ReflectBlobList(bblobs);
        ReflectBlobList(input_block.blobs);
        ReflectBlobList(input_block.small_blobs);
        ReflectBlobList(input_block.noise_blobs);
        ReflectBlobList(input_block.large_blobs);
        ReflectBlobList(input_block.small_word_blobs);
        // Update the denorm with the reflection.
        DENORM new_denorm = new DENORM();
        new_denorm.SetupNormalization(null, null, denorm_, 0.0f, 0.0f, -1.0f, 1.0f, 0.0f, 0.0f);
        denorm_ = new_denorm;
    }

    // colfind.cpp: RotateAndExplodeBlobList (static).
    // Helper fixes up blobs and cblobs to match the desired rotation, exploding multi-outline blobs back
    // to single blobs and accumulating the bounding box widths and heights.
    private static void RotateAndExplodeBlobList(FCOORD blob_rotation, BLOBNBOX_LIST bblobs, STATS widths,
                                                 STATS heights)
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(bblobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            C_BLOB cblob = blob.cblob()!;
            C_OUTLINE_LIST outlines = cblob.out_list();
            C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outlines);
            if (!outlines.Singleton())
            {
                // This blob has multiple outlines from CJK repair.
                // Explode the blob back into individual outlines.
                for (; !ol_it.Empty(); ol_it.Forward())
                {
                    C_OUTLINE outline = ol_it.Extract()!;
                    BLOBNBOX new_blob = BLOBNBOX.RealBlob(outline);
                    // This blob will be revisited later since we add_after_stay_put here.
                    // This means it will get rotated and have its width/height added to the stats below.
                    it.AddAfterStayPut(new_blob);
                }
                it.Extract();
            }
            else
            {
                if (blob_rotation.x() != 1.0f || blob_rotation.y() != 0.0f)
                {
                    cblob.rotate(blob_rotation);
                }
                blob.compute_bounding_box();
                widths.add(blob.bounding_box().width(), 1);
                heights.add(blob.bounding_box().height(), 1);
            }
        }
    }

    // colfind.cpp: ColumnFinder::AddSmallWordBlocks.
    // Makes a text block of its own from each row of the letters which StrokeWidth::SaveLetterOfSmallWord
    // has saved in block->small_word_blobs, and puts it after the block of the large text above it.
    // The letters are the copies of blobs which the layout analysis has added as diacritics to very large
    // text, so the blocks of that text are not changed.
    internal void AddSmallWordBlocks(TO_BLOCK block, BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks)
    {
        // Sort the letters from left to right, without the duplicates which a second pass of the
        // diacritic test can leave.
        List<BLOBNBOX> letters = new List<BLOBNBOX>();
        BLOBNBOX_IT letter_it = new BLOBNBOX_IT(block.small_word_blobs);
        for (letter_it.MarkCyclePt(); !letter_it.Empty(); letter_it.Forward())
        {
            BLOBNBOX letter = letter_it.Extract()!;
            bool duplicate = false;
            foreach (BLOBNBOX other in letters)
            {
                if (other.bounding_box() == letter.bounding_box())
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate)
            {
                // delete letter: the garbage collector frees it.
            }
            else
            {
                letters.Add(letter);
            }
        }
        StdAlgorithms.Sort<BLOBNBOX>(CollectionsMarshal.AsSpan(letters),
                                     (a, b) => a.bounding_box().left() < b.bounding_box().left());
        // Collect the rows: a letter joins the row which it overlaps vertically and which ends near its
        // left side.
        List<List<BLOBNBOX>> rows = new List<List<BLOBNBOX>>();
        List<TBOX> row_boxes = new List<TBOX>();
        foreach (BLOBNBOX letter in letters)
        {
            TBOX box = letter.bounding_box();
            int r = 0;
            for (; r < rows.Count; ++r)
            {
                TBOX last_box = rows[r][rows[r].Count - 1].bounding_box();
                if ((box.major_y_overlap(row_boxes[r]) || row_boxes[r].major_y_overlap(box)) &&
                    box.x_gap(last_box) <= Math.Max((int)box.height(), (int)last_box.height()))
                {
                    break;
                }
            }
            if (r == rows.Count)
            {
                rows.Add(new List<BLOBNBOX>());
                row_boxes.Add(box);
            }
            else
            {
                row_boxes[r] = row_boxes[r] + box;
            }
            rows[r].Add(letter);
        }
        for (int r = 0; r < rows.Count; ++r)
        {
            if (rows[r].Count < StrokeWidth.kMinSmallWordBlobs)
            {
                continue;
            }
            TBOX box = row_boxes[r];
            BLOCK new_block = new BLOCK("", true, 0, 0, box.left(), box.bottom(), box.right(), box.top());
            new_block.pdblk.set_poly_block(new POLY_BLOCK(box, PolyBlockType.PT_FLOWING_TEXT));
            TO_BLOCK new_to_block = new TO_BLOCK(new_block);
            BLOBNBOX_IT blob_it = new BLOBNBOX_IT(new_to_block.blobs);
            STATS heights = new STATS(0, box.height());
            foreach (BLOBNBOX letter in rows[r])
            {
                heights.add(letter.bounding_box().height(), 1);
                blob_it.AddToEnd(letter);
            }
            new_to_block.line_size = MathF.Max(1.0f, (float)heights.median());
            new_to_block.line_spacing = (float)box.height();
            new_to_block.max_blob_size = (float)(box.height() + 1);
            // Reading order: after the nearest block above the word which shares its columns (the upper
            // line of the large text), else in front of the first block which lies below the word.
            int mid_y = (box.bottom() + box.top()) / 2;
            BLOCK? prev_block = null;
            int prev_mid_y = 0;
            BLOCK? next_block = null;
            BLOCK_IT block_it = new BLOCK_IT(blocks);
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                TBOX other = block_it.Data().pdblk.bounding_box();
                int other_mid_y = (other.bottom() + other.top()) / 2;
                if (other_mid_y > mid_y && other.major_x_overlap(box) &&
                    (prev_block == null || other_mid_y < prev_mid_y))
                {
                    prev_block = block_it.Data();
                    prev_mid_y = other_mid_y;
                }
                if (next_block == null && other.top() < mid_y)
                {
                    next_block = block_it.Data();
                }
            }
            if (prev_block != null)
            {
                // The block which follows prev_block, if there is one.
                next_block = null;
                for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
                {
                    if (block_it.Data() == prev_block)
                    {
                        if (!block_it.AtLast())
                        {
                            next_block = block_it.DataRelative(1);
                        }
                        break;
                    }
                }
            }
            if (next_block == null)
            {
                block_it.AddToEnd(new_block);
            }
            else
            {
                for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
                {
                    if (block_it.Data() == next_block)
                    {
                        block_it.AddBeforeThenMove(new_block);
                        break;
                    }
                }
            }
            TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
            bool added = false;
            for (to_block_it.MarkCyclePt(); next_block != null && !to_block_it.CycledList(); to_block_it.Forward())
            {
                if (to_block_it.Data().block == next_block)
                {
                    to_block_it.AddBeforeThenMove(new_to_block);
                    added = true;
                    break;
                }
            }
            if (!added)
            {
                to_block_it.AddToEnd(new_to_block);
            }
        }
    }

    // colfind.cpp: ColumnFinder::RotateAndReskewBlocks.
    // Undo the deskew that was done in FindTabVectors, as recognition is done without correcting blobs or
    // blob outlines for skew.
    // Reskew the completed blocks to put them back to the original rotated coords that were created by
    // CorrectOrientation.
    // If the input_is_rtl, then reflect the blocks in the y-axis to undo the reflection that was done
    // before FindTabVectors.
    // Blocks that were identified as vertical text (relative to the rotated coordinates) are further
    // rotated so the text lines are horizontal.
    // blob polygonal outlines are rotated to match the position of the blocks that they are in, and their
    // bounding boxes are recalculated to be accurate.
    // Record appropriate inverse transformations and required classifier transformation in the blocks.
    internal void RotateAndReskewBlocks(bool input_is_rtl, TO_BLOCK_LIST blocks)
    {
        if (input_is_rtl)
        {
            // The skew is backwards because of the reflection.
            FCOORD tmp = deskew_;
            deskew_ = reskew_;
            reskew_ = tmp;
        }
        TO_BLOCK_IT it = new TO_BLOCK_IT(blocks);
        int block_index = 1;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TO_BLOCK to_block = it.Data();
            BLOCK block = to_block.block!;
            // Blocks are created on the deskewed blob outlines in TransformToBlocks() so we need to
            // reskew them back to page coordinates.
            if (input_is_rtl)
            {
                block.reflect_polygon_in_y_axis();
            }
            block.rotate(reskew_);
            // Copy the right_to_left flag to the created block.
            block.set_right_to_left(input_is_rtl);
            // Save the skew angle in the block for baseline computations.
            block.set_skew(reskew_);
            block.pdblk.set_index(block_index++);
            FCOORD blob_rotation = ComputeBlockAndClassifyRotation(block);
            // Rotate all the blobs if needed and recompute the bounding boxes.
            // Compute the block median blob width and height as we go.
            STATS widths = new STATS(0, block.pdblk.bounding_box().width() - 1);
            STATS heights = new STATS(0, block.pdblk.bounding_box().height() - 1);
            RotateAndExplodeBlobList(blob_rotation, to_block.blobs, widths, heights);
            TO_ROW_IT row_it = new TO_ROW_IT(to_block.get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                TO_ROW row = row_it.Data();
                RotateAndExplodeBlobList(blob_rotation, row.blob_list(), widths, heights);
            }
            block.set_median_size((int)(widths.median() + 0.5), (int)(heights.median() + 0.5));
        }
    }

    // colfind.cpp: ColumnFinder::ComputeBlockAndClassifyRotation.
    // Computes the rotations for the block (to make textlines horizontal) and for the blobs (for
    // classification) and sets the appropriate members of the given block.
    // Returns the rotation that needs to be applied to the blobs to make them sit in the rotated block.
    internal FCOORD ComputeBlockAndClassifyRotation(BLOCK block)
    {
        // The text_rotation_ tells us the gross page text rotation that needs to be applied for
        // classification
        // TODO(rays) find block-level classify rotation by orientation detection.
        // In the mean time, assume that "up" for text printed in the minority direction
        // (PT_VERTICAL_TEXT) is perpendicular to the line of reading.
        // Accomplish this by zero-ing out the text rotation.  This covers the common cases of image
        // credits in documents written in Latin scripts and page headings for predominantly vertically
        // written CJK books.
        FCOORD classify_rotation = text_rotation_;
        FCOORD block_rotation = new FCOORD(1.0f, 0.0f);
        if (block.pdblk.poly_block()!.isA() == PolyBlockType.PT_VERTICAL_TEXT)
        {
            // Vertical text needs to be 90 degrees rotated relative to the rest.
            // If the rest has a 90 degree rotation already, use the inverse, making the vertical text the
            // original way up. Otherwise use 90 degrees clockwise.
            if (rerotate_.x() == 0.0f)
            {
                block_rotation = rerotate_;
            }
            else
            {
                block_rotation = new FCOORD(0.0f, -1.0f);
            }
            block.rotate(block_rotation);
            classify_rotation = new FCOORD(1.0f, 0.0f);
        }
        block_rotation.rotate(rotation_);
        // block_rotation is now what we have done to the blocks. Now do the same thing to the blobs, but
        // save the inverse rotation in the block, as that is what we need to DENORM back to the image
        // coordinates.
        FCOORD blob_rotation = block_rotation;
        block_rotation.set_y(-block_rotation.y());
        block.set_re_rotation(block_rotation);
        block.set_classify_rotation(classify_rotation);
        return blob_rotation;
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("ColumnFinder: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
