// Port of Tesseract 5.5.5 src/textord/strokewidth.h and strokewidth.cpp: StrokeWidth, a BlobGrid that
// finds the uniformity of stroke widths, the textline direction of the blobs, leaders, diacritics and
// the initial ColPartitions (M4.6).
//
// Not ported, and why:
// - ScrollView display code (DisplayGoodBlobs, DisplayDiacritics, DrawDiacriticJoiner, the window
//   members and every code block under GRAPHICS_DISABLED, including the window handling of the
//   destructor and of textord_tabfind_show_strokewidths): compiled out upstream for our build.
// - HandleClick and PrintBoxWidths: they only print debug output.
// - Every tprintf and box.print call, and the debug flags that only feed them. WithinTestRegion
//   is a constant false in this port (AlignedBlob.cs), so the debug branches never run. The debug
//   parameters of AcceptableCJKMerge and AccumulateOverlaps are dropped with them. The two calls that
//   hand `debug` to the TextlineProjection (DiacriticBlob, CompletePartition) keep the flag.
// - The destructor: the garbage collector does the rest.
//
// Parameters: strokewidth.cpp defines exactly two, textord_tabfind_show_strokewidths and
// textord_tabfind_only_strokewidths. Both are in the parameter catalog (LstmParamsData.cs) with the
// upstream defaults (0 and false), and both only steer display and debug output, so no ported code
// reads them. textord_debug_tabfind (TestVerticalTextDirection) is the same. The other textord_tabfind_*
// parameters that belong to colfind/tesseractclass (textord_tabfind_vertical_text, _vertical_text_ratio,
// _force_vertical_text) are read by ColumnFinder callers; TestVerticalTextDirection takes the ratio as
// an argument, as upstream does. There are no textord_strokewidth_* parameters in 5.5.5.
//
// Notes on fidelity:
// - C++ pointers to out values are out/ref parameters. BLOBNBOX*[BND_COUNT] is an array indexed by
//   (int)BlobNeighbourDir.
// - The upstream bug in FindHorizontalTextChains (the left walk calls MutualUnusedVNeighbour) is
//   kept as it is.
// - ConfirmEasyMerge uses ASSERT_HOST, which throws TessErrorException here.

using System;
using System.Collections.Generic;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;

namespace Tesseract.Textord;

// strokewidth.h: LeftOrRight. Misc enums to clarify bool arguments for direction-controlling args.
internal enum LeftOrRight
{
    LR_LEFT,
    LR_RIGHT,
}

// strokewidth.h: PartitionFindResult. Return value from FindInitialPartitions indicates detection of
// severe skew or noise.
internal enum PartitionFindResult
{
    PFR_OK,   // Everything is OK.
    PFR_SKEW, // Skew was detected and rotated.
    PFR_NOISE, // Noise was detected and removed.
}

/// <summary>
/// The StrokeWidth class holds all the normal and large blobs. It is used to find good large blobs and
/// move them to the normal blobs by virtue of having a reasonable strokewidth compatible neighbour
/// (strokewidth.h: StrokeWidth).
/// </summary>
internal sealed class StrokeWidth : BlobGrid
{
    // strokewidth.h: kMinSmallWordBlobs. Min number of similar blobs in a row which make a small word
    // next to very large text instead of diacritics of that text.
    internal const int kMinSmallWordBlobs = 3;

    // strokewidth.cpp: kStrokeWidthFractionTolerance. Allowed proportional change in stroke width to be
    // the same font.
    private const double kStrokeWidthFractionTolerance = 0.125;
    // strokewidth.cpp: kStrokeWidthTolerance. Allowed constant change in stroke width to be the same
    // font. Really 1.5 pixels.
    private const double kStrokeWidthTolerance = 1.5;
    // strokewidth.cpp: kStrokeWidthFractionCJK. Same but for CJK we are a bit more generous.
    private const double kStrokeWidthFractionCJK = 0.25;
    // strokewidth.cpp: kStrokeWidthCJK.
    private const double kStrokeWidthCJK = 2.0;
    // strokewidth.cpp: kCJKRadius. Radius in grid cells of search for broken CJK.
    private const int kCJKRadius = 2;
    // strokewidth.cpp: kCJKBrokenDistanceFraction. Max distance fraction of size to join close but
    // broken CJK characters.
    private const double kCJKBrokenDistanceFraction = 0.25;
    // strokewidth.cpp: kCJKMaxComponents. Max number of components in a broken CJK character.
    private const int kCJKMaxComponents = 8;
    // strokewidth.cpp: kCJKAspectRatio. Max aspect ratio of CJK broken characters when put back together.
    private const double kCJKAspectRatio = 1.25;
    // strokewidth.cpp: kCJKAspectRatioIncrease. Max increase in aspect ratio of CJK broken characters
    // when merged.
    private const double kCJKAspectRatioIncrease = 1.0625;
    // strokewidth.cpp: kMaxCJKSizeRatio. Max multiple of the grid size that will be used in computing
    // median CJKsize.
    private const int kMaxCJKSizeRatio = 5;
    // strokewidth.cpp: kBrokenCJKIterationFraction. Min fraction of blobs broken CJK to iterate and run
    // it again.
    private const double kBrokenCJKIterationFraction = 0.125;
    // strokewidth.cpp: kDiacriticXPadRatio. Multiple of gridsize as x-padding for a search box for
    // diacritic base characters.
    private const double kDiacriticXPadRatio = 7.0;
    // strokewidth.cpp: kDiacriticYPadRatio. Multiple of gridsize as y-padding for a search box for
    // diacritic base characters.
    private const double kDiacriticYPadRatio = 1.75;
    // strokewidth.cpp: kMinDiacriticSizeRatio. Min multiple of diacritic height that a neighbour must be
    // to be a convincing base character.
    private const double kMinDiacriticSizeRatio = 1.0625;
    // strokewidth.cpp: kMaxDiacriticDistanceRatio. Max multiple of a textline's median height as a
    // threshold for the sum of a diacritic's farthest x and y distances (gap + size).
    private const double kMaxDiacriticDistanceRatio = 1.25;
    // strokewidth.cpp: kMaxDiacriticGapToBaseCharHeight. Max x-gap between a diacritic and its base char
    // as a fraction of the height of the base char (allowing other blobs to fill the gap.)
    private const double kMaxDiacriticGapToBaseCharHeight = 1.0;
    // strokewidth.cpp: kMinBaseCharToSmallWordRatio. Min ratio of the height of the base character to
    // the height of a diacritic for the diacritic to be tested as the letter of a small word.
    private const double kMinBaseCharToSmallWordRatio = 2.5;
    // strokewidth.cpp: kLineTrapLongest. Ratio between longest side of a line and longest side of a
    // character.
    private const int kLineTrapLongest = 4;
    // strokewidth.cpp: kLineTrapShortest. Ratio between shortest side of a line and shortest side of a
    // character.
    private const int kLineTrapShortest = 2;
    // strokewidth.cpp: kMostlyOneDirRatio. Max aspect ratio of the total box before CountNeighbourGaps
    // decides immediately based on the aspect ratio.
    private const int kMostlyOneDirRatio = 3;
    // strokewidth.cpp: kLineResidueAspectRatio. Aspect ratio for a blob to be considered as line residue.
    private const double kLineResidueAspectRatio = 8.0;
    // strokewidth.cpp: kLineResiduePadRatio. Padding ratio for line residue search box.
    private const int kLineResiduePadRatio = 3;
    // strokewidth.cpp: kLineResidueSizeRatio. Min multiple of neighbour size for a line residue to be
    // genuine.
    private const double kLineResidueSizeRatio = 1.75;
    // strokewidth.cpp: kSizeRatioToReject. Aspect ratio filter for OSD.
    private const float kSizeRatioToReject = 2.0f;
    // strokewidth.cpp: kNeighbourSearchFactor. Expansion factor for search box for good neighbours.
    private const double kNeighbourSearchFactor = 2.5;
    // strokewidth.cpp: kNoiseOverlapGrowthFactor. Factor of increase of overlap when adding diacritics to
    // make an image noisy.
    private const double kNoiseOverlapGrowthFactor = 4.0;
    // strokewidth.cpp: kNoiseOverlapAreaFactor. Fraction of the image size to add overlap when adding
    // diacritics for an image to qualify as noisy.
    private const double kNoiseOverlapAreaFactor = 1.0 / 512;

    // strokewidth.h: nontext_map_. Image map of photo/noise areas on the page. Borrowed.
    private Image? nontext_map_;
    // strokewidth.h: projection_. Textline projection map. Borrowed.
    private TextlineProjection? projection_;
    // strokewidth.h: denorm_. DENORM used by projection_ to get back to image coords. Borrowed.
    private DENORM? denorm_;
    // strokewidth.h: grid_box_. Bounding box of the grid.
    private TBOX grid_box_;
    // strokewidth.h: rerotation_. Rerotation to get back to the original image.
    private FCOORD rerotation_;

    // strokewidth.cpp: StrokeWidth::StrokeWidth.
    internal StrokeWidth(int gridsize, ICOORD bleft, ICOORD tright)
        : base(gridsize, bleft, tright)
    {
        nontext_map_ = null;
        projection_ = null;
        denorm_ = null;
        grid_box_ = new TBOX(bleft, tright);
        rerotation_ = new FCOORD(1.0f, 0.0f);
    }

    // strokewidth.cpp: StrokeWidth::SetNeighboursOnMediumBlobs.
    // Sets the neighbours member of the medium-sized blobs in the block. Searches on 4 sides of each blob
    // for similar-sized, similar-strokewidth blobs and sets pointers to the good neighbours.
    internal void SetNeighboursOnMediumBlobs(TO_BLOCK block)
    {
        // Run a preliminary strokewidth neighbour detection on the medium blobs.
        InsertBlobList(block.blobs);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            SetNeighbours(false, false, blob_it.Data());
        }
        Clear();
    }

    // strokewidth.cpp: StrokeWidth::FindTextlineDirectionAndFixBrokenCJK.
    // Sets the neighbour/textline writing direction members of the medium and large blobs with optional
    // repair of broken CJK characters first. Repair of broken CJK is needed here because broken CJK
    // characters can fool the textline direction detection algorithm.
    internal void FindTextlineDirectionAndFixBrokenCJK(PageSegMode pageseg_mode, bool cjk_merge,
                                                       TO_BLOCK input_block)
    {
        // Setup the grid with the remaining (non-noise) blobs.
        InsertBlobs(input_block);
        // Repair broken CJK characters if needed.
        while (cjk_merge && FixBrokenCJK(input_block))
        {
        }
        // Grade blobs by inspection of neighbours.
        FindTextlineFlowDirection(pageseg_mode, false);
        // Clear the grid ready for rotation or leader finding.
        Clear();
    }

    // strokewidth.cpp: CollectHorizVertBlobs.
    // Helper to collect and count horizontal and vertical blobs from a list.
    private static void CollectHorizVertBlobs(BLOBNBOX_LIST input_blobs, ref int num_vertical_blobs,
                                              ref int num_horizontal_blobs, BLOBNBOX_CLIST vertical_blobs,
                                              BLOBNBOX_CLIST horizontal_blobs,
                                              BLOBNBOX_CLIST nondescript_blobs)
    {
        BLOBNBOX_C_IT v_it = new BLOBNBOX_C_IT(vertical_blobs);
        BLOBNBOX_C_IT h_it = new BLOBNBOX_C_IT(horizontal_blobs);
        BLOBNBOX_C_IT n_it = new BLOBNBOX_C_IT(nondescript_blobs);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(input_blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX box = blob.bounding_box();
            float y_x = (float)box.height() / box.width();
            float x_y = 1.0f / y_x;
            // Select a >= 1.0 ratio
            float ratio = x_y > y_x ? x_y : y_x;
            // If the aspect ratio is small and we want them for osd, save the blob.
            bool ok_blob = ratio <= kSizeRatioToReject;
            if (blob.UniquelyVertical())
            {
                ++num_vertical_blobs;
                if (ok_blob)
                {
                    v_it.AddAfterThenMove(blob);
                }
            }
            else if (blob.UniquelyHorizontal())
            {
                ++num_horizontal_blobs;
                if (ok_blob)
                {
                    h_it.AddAfterThenMove(blob);
                }
            }
            else if (ok_blob)
            {
                n_it.AddAfterThenMove(blob);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::TestVerticalTextDirection.
    // Types all the blobs as vertical or horizontal text or unknown and returns true if the majority are
    // vertical. If the blobs are rotated, it is necessary to call CorrectForRotation after rotating
    // everything, otherwise the work done here will be enough. If osd_blobs is not null, a list of blobs
    // from the dominant textline direction are returned for use in orientation and script detection.
    internal bool TestVerticalTextDirection(double find_vertical_text_ratio, TO_BLOCK block,
                                            BLOBNBOX_CLIST? osd_blobs)
    {
        int vertical_boxes = 0;
        int horizontal_boxes = 0;
        // Count vertical normal and large blobs.
        BLOBNBOX_CLIST vertical_blobs = new BLOBNBOX_CLIST();
        BLOBNBOX_CLIST horizontal_blobs = new BLOBNBOX_CLIST();
        BLOBNBOX_CLIST nondescript_blobs = new BLOBNBOX_CLIST();
        CollectHorizVertBlobs(block.blobs, ref vertical_boxes, ref horizontal_boxes, vertical_blobs,
                              horizontal_blobs, nondescript_blobs);
        CollectHorizVertBlobs(block.large_blobs, ref vertical_boxes, ref horizontal_boxes, vertical_blobs,
                              horizontal_blobs, nondescript_blobs);
        if (osd_blobs != null && vertical_boxes == 0 && horizontal_boxes == 0)
        {
            // Only nondescript blobs available, so return those.
            BLOBNBOX_C_IT osd_it = new BLOBNBOX_C_IT(osd_blobs);
            osd_it.AddListAfter(nondescript_blobs);
            return false;
        }
        int min_vert_boxes = (int)((vertical_boxes + horizontal_boxes) * find_vertical_text_ratio);
        if (vertical_boxes >= min_vert_boxes)
        {
            if (osd_blobs != null)
            {
                BLOBNBOX_C_IT osd_it = new BLOBNBOX_C_IT(osd_blobs);
                osd_it.AddListAfter(vertical_blobs);
            }
            return true;
        }
        else
        {
            if (osd_blobs != null)
            {
                BLOBNBOX_C_IT osd_it = new BLOBNBOX_C_IT(osd_blobs);
                osd_it.AddListAfter(horizontal_blobs);
            }
            return false;
        }
    }

    // strokewidth.cpp: StrokeWidth::CorrectForRotation.
    // Corrects the data structures for the given rotation.
    internal void CorrectForRotation(FCOORD rotation, ColPartitionGrid part_grid)
    {
        Init(part_grid.gridsize(), part_grid.bleft(), part_grid.tright());
        grid_box_ = new TBOX(bleft(), tright());
        rerotation_.set_x(rotation.x());
        rerotation_.set_y(-rotation.y());
    }

    // strokewidth.cpp: StrokeWidth::FindLeaderPartitions.
    // Finds leader partitions and inserts them into the given part_grid.
    internal void FindLeaderPartitions(TO_BLOCK block, ColPartitionGrid part_grid)
    {
        Clear();
        // Find and isolate leaders in the noise list.
        ColPartition_LIST leader_parts = new ColPartition_LIST();
        FindLeadersAndMarkNoise(block, leader_parts);
        // Setup the strokewidth grid with the block's remaining (non-noise) blobs.
        InsertBlobList(block.blobs);
        // Mark blobs that have leader neighbours.
        for (ColPartition_IT it = new ColPartition_IT(leader_parts); !it.Empty(); it.Forward())
        {
            ColPartition part = it.Extract()!;
            part.ClaimBoxes();
            MarkLeaderNeighbours(part, LeftOrRight.LR_LEFT);
            MarkLeaderNeighbours(part, LeftOrRight.LR_RIGHT);
            part_grid.InsertBBox(true, true, part);
        }
    }

    // strokewidth.cpp: StrokeWidth::RemoveLineResidue.
    // Finds and marks noise those blobs that look like bits of vertical lines that would otherwise screw
    // up layout analysis.
    internal void RemoveLineResidue(ColPartition_LIST big_part_list)
    {
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        // For every vertical line-like bbox in the grid, search its neighbours to find the tallest, and
        // if the original box is taller by sufficient margin, then call it line residue and delete it.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            TBOX box = bbox.bounding_box();
            if (box.height() < box.width() * kLineResidueAspectRatio)
            {
                continue;
            }
            // Set up a rectangle search around the blob to find the size of its neighbours.
            int padding = box.height() * kLineResiduePadRatio;
            TBOX search_box = box;
            search_box.pad(padding, padding);
            // Find the largest object in the search box not equal to bbox.
            GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(this);
            int max_height = 0;
            BLOBNBOX? n;
            rsearch.StartRectSearch(search_box);
            while ((n = rsearch.NextRectSearch()) != null)
            {
                if (ReferenceEquals(n, bbox))
                {
                    continue;
                }
                TBOX nbox = n.bounding_box();
                if (nbox.height() > max_height)
                {
                    max_height = nbox.height();
                }
            }
            if (max_height * kLineResidueSizeRatio < box.height())
            {
                ColPartition.MakeBigPartition(bbox, big_part_list);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::GradeBlobsIntoPartitions.
    // Types all the blobs as vertical text or horizontal text or unknown and puts them into initial
    // ColPartitions in the supplied part_grid. rerotation determines how to get back to the image
    // coordinates from the blob coordinates (since they may have been rotated for vertical text). block
    // is the single block for the whole page or rectangle to be OCRed. nontext_pix (full-size), is a
    // binary mask used to prevent merges across photo/text boundaries. It is not kept beyond this
    // function. denorm provides a mapping back to the image from the current blob coordinate space.
    // projection provides a measure of textline density over the image and provides functions to assist
    // with diacritic detection. It should be a pointer to a new TextlineProjection, and will be setup
    // here. part_grid is the output grid of textline partitions. Large blobs that cause overlap are put
    // in separate partitions and added to the big_parts list.
    internal void GradeBlobsIntoPartitions(PageSegMode pageseg_mode, FCOORD rerotation, TO_BLOCK block,
                                           Image nontext_pix, DENORM? denorm, bool cjk_script,
                                           TextlineProjection projection, BLOBNBOX_LIST? diacritic_blobs,
                                           ColPartitionGrid part_grid, ColPartition_LIST big_parts)
    {
        nontext_map_ = nontext_pix;
        projection_ = projection;
        denorm_ = denorm;
        // Clear and re Insert to take advantage of the tab stops in the blobs.
        Clear();
        // Setup the strokewidth grid with the remaining non-noise, non-leader blobs.
        InsertBlobs(block);

        // Run FixBrokenCJK() again if the page is CJK.
        if (cjk_script)
        {
            FixBrokenCJK(block);
        }
        FindTextlineFlowDirection(pageseg_mode, false);
        projection_.ConstructProjection(block, rerotation, nontext_map_);
        projection_.MoveNonTextlineBlobs(block.blobs, block.noise_blobs);
        projection_.MoveNonTextlineBlobs(block.small_blobs, block.noise_blobs);
        // Clear and re Insert to take advantage of the removed diacritics.
        Clear();
        InsertBlobs(block);
        FindTextlineFlowDirection(pageseg_mode, true);
        PartitionFindResult r = FindInitialPartitions(pageseg_mode, rerotation, true, block,
                                                      diacritic_blobs, part_grid, big_parts);
        if (r == PartitionFindResult.PFR_NOISE)
        {
            // Noise was found, and removed.
            Clear();
            InsertBlobs(block);
            FindTextlineFlowDirection(pageseg_mode, true);
            r = FindInitialPartitions(pageseg_mode, rerotation, false, block, diacritic_blobs, part_grid,
                                      big_parts);
        }
        nontext_map_ = null;
        projection_ = null;
        denorm_ = null;
    }

    // strokewidth.cpp: StrokeWidth::FindLeadersAndMarkNoise.
    // Detects and marks leader dots/dashes. Leaders are horizontal chains of small or noise blobs that
    // look monospace according to ColPartition::MarkAsLeaderIfMonospaced(). Detected leaders become the
    // only occupants of the block->small_blobs list. Non-leader small blobs get moved to the blobs list.
    // Non-leader noise blobs remain singletons in the noise list. All small and noise blobs in high
    // density regions are marked BTFT_NONTEXT. leader_parts is the output.
    private void FindLeadersAndMarkNoise(TO_BLOCK block, ColPartition_LIST leader_parts)
    {
        InsertBlobList(block.small_blobs);
        InsertBlobList(block.noise_blobs);
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        // For every bbox in the grid, set its neighbours.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SetNeighbours(true, false, bbox);
        }
        ColPartition_IT part_it = new ColPartition_IT(leader_parts);
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            if (bbox.flow() == BlobTextFlowType.BTFT_NONE)
            {
                if (bbox.neighbour(BlobNeighbourDir.BND_RIGHT) == null && bbox.neighbour(BlobNeighbourDir.BND_LEFT) == null)
                {
                    continue;
                }
                // Put all the linked blobs into a ColPartition.
                ColPartition part = new ColPartition(BlobRegionType.BRT_UNKNOWN, new ICOORD(0, 1));
                BLOBNBOX? blob;
                for (blob = bbox; blob != null && blob.flow() == BlobTextFlowType.BTFT_NONE;
                     blob = blob.neighbour(BlobNeighbourDir.BND_RIGHT))
                {
                    part.AddBox(blob);
                }
                for (blob = bbox.neighbour(BlobNeighbourDir.BND_LEFT); blob != null && blob.flow() == BlobTextFlowType.BTFT_NONE;
                     blob = blob.neighbour(BlobNeighbourDir.BND_LEFT))
                {
                    part.AddBox(blob);
                }
                if (part.MarkAsLeaderIfMonospaced())
                {
                    part_it.AddAfterThenMove(part);
                }
            }
        }
        // Move any non-leaders from the small to the blobs list, as they are most likely dashes or
        // broken characters.
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(block.small_blobs);
        for (small_it.MarkCyclePt(); !small_it.CycledList(); small_it.Forward())
        {
            BLOBNBOX blob = small_it.Data();
            if (blob.flow() != BlobTextFlowType.BTFT_LEADER)
            {
                if (blob.flow() == BlobTextFlowType.BTFT_NEIGHBOURS)
                {
                    blob.set_flow(BlobTextFlowType.BTFT_NONE);
                }
                blob.ClearNeighbours();
                blob_it.AddToEnd(small_it.Extract()!);
            }
        }
        // Move leaders from the noise list to the small list, leaving the small list exclusively
        // leaders, so they don't get processed further, and the remaining small blobs all in the noise
        // list.
        BLOBNBOX_IT noise_it = new BLOBNBOX_IT(block.noise_blobs);
        for (noise_it.MarkCyclePt(); !noise_it.CycledList(); noise_it.Forward())
        {
            BLOBNBOX blob = noise_it.Data();
            if (blob.flow() == BlobTextFlowType.BTFT_LEADER || blob.joined_to_prev())
            {
                small_it.AddToEnd(noise_it.Extract()!);
            }
            else if (blob.flow() == BlobTextFlowType.BTFT_NEIGHBOURS)
            {
                blob.set_flow(BlobTextFlowType.BTFT_NONE);
                blob.ClearNeighbours();
            }
        }
        // Clear the grid as we don't want the small stuff hanging around in it.
        Clear();
    }

    // strokewidth.cpp: StrokeWidth::InsertBlobs.
    // Inserts the block blobs (normal and large) into this grid. Blobs remain owned by the block.
    private void InsertBlobs(TO_BLOCK block)
    {
        InsertBlobList(block.blobs);
        InsertBlobList(block.large_blobs);
    }

    // strokewidth.cpp: StrokeWidth::MarkLeaderNeighbours.
    // Checks the left or right side of the given leader partition and sets the (opposite)
    // leader_on_right or leader_on_left flags for blobs that are next to the given side of the given
    // leader partition.
    private void MarkLeaderNeighbours(ColPartition part, LeftOrRight side)
    {
        TBOX part_box = part.bounding_box();
        GridSearch<BLOBNBOX> blobsearch = new GridSearch<BLOBNBOX>(this);
        // Search to the side of the leader for the nearest neighbour.
        BLOBNBOX? best_blob = null;
        int best_gap = 0;
        blobsearch.StartSideSearch(side == LeftOrRight.LR_LEFT ? part_box.left() : part_box.right(),
                                   part_box.bottom(), part_box.top());
        BLOBNBOX? blob;
        while ((blob = blobsearch.NextSideSearch(side == LeftOrRight.LR_LEFT)) != null)
        {
            TBOX blob_box = blob.bounding_box();
            if (!blob_box.y_overlap(part_box))
            {
                continue;
            }
            int x_gap = blob_box.x_gap(part_box);
            if (x_gap > 2 * gridsize())
            {
                break;
            }
            else if (best_blob == null || x_gap < best_gap)
            {
                best_blob = blob;
                best_gap = x_gap;
            }
        }
        if (best_blob != null)
        {
            if (side == LeftOrRight.LR_LEFT)
            {
                best_blob.set_leader_on_right(true);
            }
            else
            {
                best_blob.set_leader_on_left(true);
            }
        }
    }

    // strokewidth.cpp: UpperQuartileCJKSize.
    // Helper to compute the UQ of the square-ish CJK characters.
    private static int UpperQuartileCJKSize(int gridsize, BLOBNBOX_LIST blobs)
    {
        STATS sizes = new STATS(0, gridsize * kMaxCJKSizeRatio - 1);
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            int width = blob.bounding_box().width();
            int height = blob.bounding_box().height();
            if (width <= height * kCJKAspectRatio && height < width * kCJKAspectRatio)
            {
                sizes.add(height, 1);
            }
        }
        return (int)(sizes.ile(0.75f) + 0.5);
    }

    // strokewidth.cpp: StrokeWidth::FixBrokenCJK.
    // Fix broken CJK characters, using the fake joined blobs mechanism. Blobs are really merged, ie the
    // master takes all the outlines and the others are deleted. Returns true if sufficient blobs are
    // merged that it may be worth running again, due to a better estimate of character size.
    private bool FixBrokenCJK(TO_BLOCK block)
    {
        BLOBNBOX_LIST blobs = block.blobs;
        int median_height = UpperQuartileCJKSize(gridsize(), blobs);
        int max_dist = (int)(median_height * kCJKBrokenDistanceFraction);
        int max_height = (int)(median_height * kCJKAspectRatio);
        int num_fixed = 0;
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);

        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.cblob() == null || blob.cblob()!.out_list().Empty())
            {
                continue;
            }
            TBOX bbox = blob.bounding_box();
            // Generate a list of blobs that overlap or are near enough to merge.
            BLOBNBOX_CLIST overlapped_blobs = new BLOBNBOX_CLIST();
            AccumulateOverlaps(blob, max_height, max_dist, ref bbox, overlapped_blobs);
            if (!overlapped_blobs.Empty())
            {
                // There are overlapping blobs, so qualify them as being satisfactory before removing them
                // from the grid and replacing them with the union. The final box must be roughly square.
                if (bbox.width() > bbox.height() * kCJKAspectRatio ||
                    bbox.height() > bbox.width() * kCJKAspectRatio)
                {
                    continue;
                }
                // There can't be too many blobs to merge.
                if (overlapped_blobs.Length() >= kCJKMaxComponents)
                {
                    continue;
                }
                // The strokewidths must match amongst the join candidates.
                BLOBNBOX_C_IT n_it = new BLOBNBOX_C_IT(overlapped_blobs);
                for (n_it.MarkCyclePt(); !n_it.CycledList(); n_it.Forward())
                {
                    BLOBNBOX neighbour = n_it.Data();
                    if (!blob.MatchingStrokeWidth(neighbour, kStrokeWidthFractionCJK, kStrokeWidthCJK))
                    {
                        break;
                    }
                }
                if (!n_it.CycledList())
                {
                    continue; // Not good enough.
                }

                // Merge all the candidates into blob. We must remove blob from the grid and reinsert it
                // after merging to maintain the integrity of the grid.
                RemoveBBox(blob);
                // Everything else will be calculated later.
                for (n_it.MarkCyclePt(); !n_it.CycledList(); n_it.Forward())
                {
                    BLOBNBOX neighbour = n_it.Data();
                    RemoveBBox(neighbour);
                    // Mark empty blob for deletion.
                    neighbour.set_region_type(BlobRegionType.BRT_NOISE);
                    blob.really_merge(neighbour);
                    if (rerotation_.x() != 1.0f || rerotation_.y() != 0.0f)
                    {
                        blob.rotate_box(rerotation_);
                    }
                }
                InsertBBox(true, true, blob);
                ++num_fixed;
            }
        }
        // Count remaining blobs.
        int num_remaining = 0;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.cblob() != null && !blob.cblob()!.out_list().Empty())
            {
                ++num_remaining;
            }
        }
        // Permanently delete all the marked blobs after first removing all references in the neighbour
        // members.
        block.DeleteUnownedNoise();
        return num_fixed > num_remaining * kBrokenCJKIterationFraction;
    }

    // strokewidth.cpp: AcceptableCJKMerge.
    // Helper function to determine whether it is reasonable to merge the bbox and the nbox for repairing
    // broken CJK. The distance apart must not exceed max_dist, the combined size must not exceed
    // max_size, and the aspect ratio must either improve or at least not get worse by much.
    private static bool AcceptableCJKMerge(TBOX bbox, TBOX nbox, int max_size, int max_dist,
                                           out int x_gap, out int y_gap)
    {
        x_gap = bbox.x_gap(nbox);
        y_gap = bbox.y_gap(nbox);
        TBOX merged = nbox;
        merged += bbox;
        if (x_gap <= max_dist && y_gap <= max_dist && merged.width() <= max_size &&
            merged.height() <= max_size)
        {
            // Close enough to call overlapping. Check aspect ratios.
            double old_ratio = (double)bbox.width() / bbox.height();
            if (old_ratio < 1.0)
            {
                old_ratio = 1.0 / old_ratio;
            }
            double new_ratio = (double)merged.width() / merged.height();
            if (new_ratio < 1.0)
            {
                new_ratio = 1.0 / new_ratio;
            }
            if (new_ratio <= old_ratio * kCJKAspectRatioIncrease)
            {
                return true;
            }
        }
        return false;
    }

    // strokewidth.cpp: StrokeWidth::AccumulateOverlaps.
    // Collect blobs that overlap or are within max_dist of the input bbox. Return them in the list of
    // blobs and expand the bbox to be the union of all the boxes. not_this is excluded from the search,
    // as are blobs that cause the merged box to exceed max_size in either dimension.
    private void AccumulateOverlaps(BLOBNBOX not_this, int max_size, int max_dist, ref TBOX bbox,
                                    BLOBNBOX_CLIST blobs)
    {
        // While searching, nearests holds the nearest failed blob in each direction. When we have a
        // nearest in each of the 4 directions, then the search is over, and at this point the final bbox
        // must not overlap any of the nearests.
        BLOBNBOX?[] nearests = new BLOBNBOX?[(int)BlobNeighbourDir.BND_COUNT];
        for (int i = 0; i < nearests.Length; ++i)
        {
            nearests[i] = null;
        }
        int x = (bbox.left() + bbox.right()) / 2;
        int y = (bbox.bottom() + bbox.top()) / 2;
        // Run a radial search for blobs that overlap or are sufficiently close.
        GridSearch<BLOBNBOX> radsearch = new GridSearch<BLOBNBOX>(this);
        radsearch.StartRadSearch(x, y, kCJKRadius);
        BLOBNBOX? neighbour;
        while ((neighbour = radsearch.NextRadSearch()) != null)
        {
            if (ReferenceEquals(neighbour, not_this))
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            int x_gap;
            int y_gap;
            if (AcceptableCJKMerge(bbox, nbox, max_size, max_dist, out x_gap, out y_gap))
            {
                // Close enough to call overlapping. Merge boxes.
                bbox += nbox;
                blobs.AddSorted(BBGridSorts.SortByBoxLeft<BLOBNBOX>, true, neighbour);
                // Since we merged, search the nearests, as some might now me mergeable.
                for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
                {
                    if (nearests[dir] == null)
                    {
                        continue;
                    }
                    nbox = nearests[dir]!.bounding_box();
                    if (AcceptableCJKMerge(bbox, nbox, max_size, max_dist, out x_gap, out y_gap))
                    {
                        // Close enough to call overlapping. Merge boxes.
                        bbox += nbox;
                        blobs.AddSorted(BBGridSorts.SortByBoxLeft<BLOBNBOX>, true, nearests[dir]!);
                        nearests[dir] = null;
                        dir = -1; // Restart the search.
                    }
                }
            }
            else if (x_gap < 0 && x_gap <= y_gap)
            {
                // A vertical neighbour. Record the nearest.
                BlobNeighbourDir dir = nbox.top() > bbox.top() ? BlobNeighbourDir.BND_ABOVE : BlobNeighbourDir.BND_BELOW;
                if (nearests[(int)dir] == null || y_gap < bbox.y_gap(nearests[(int)dir]!.bounding_box()))
                {
                    nearests[(int)dir] = neighbour;
                }
            }
            else if (y_gap < 0 && y_gap <= x_gap)
            {
                // A horizontal neighbour. Record the nearest.
                BlobNeighbourDir dir = nbox.left() > bbox.left() ? BlobNeighbourDir.BND_RIGHT : BlobNeighbourDir.BND_LEFT;
                if (nearests[(int)dir] == null || x_gap < bbox.x_gap(nearests[(int)dir]!.bounding_box()))
                {
                    nearests[(int)dir] = neighbour;
                }
            }
            // If all nearests are non-null, then we have finished.
            if (nearests[(int)BlobNeighbourDir.BND_LEFT] != null && nearests[(int)BlobNeighbourDir.BND_RIGHT] != null &&
                nearests[(int)BlobNeighbourDir.BND_ABOVE] != null && nearests[(int)BlobNeighbourDir.BND_BELOW] != null)
            {
                break;
            }
        }
        // Final overlap with a nearest is not allowed.
        for (int i = 0; i < nearests.Length; ++i)
        {
            BLOBNBOX? nearest = nearests[i];
            if (nearest == null)
            {
                continue;
            }
            TBOX nbox = nearest.bounding_box();
            if (bbox.overlap(nbox))
            {
                blobs.ShallowClear();
                return;
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::FindTextlineFlowDirection.
    // For each blob in this grid, Finds the textline direction to be horizontal or vertical according to
    // distance to neighbours and 1st and 2nd order neighbours. Non-text tends to end up without a
    // definite direction. Result is setting of the neighbours and vert_possible/horz_possible flags in
    // the BLOBNBOXes currently in this grid. This function is called more than once if page orientation
    // is uncertain, so display_if_debugging is true on the final call to display the results.
    private void FindTextlineFlowDirection(PageSegMode pageseg_mode, bool display_if_debugging)
    {
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        // For every bbox in the grid, set its neighbours.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SetNeighbours(false, display_if_debugging, bbox);
        }
        // Where vertical or horizontal wins by a big margin, clarify it.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SimplifyObviousNeighbours(bbox);
        }
        // Now try to make the blobs only vertical or horizontal using neighbours.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            if (FindingVerticalOnly(pageseg_mode))
            {
                bbox.set_vert_possible(true);
                bbox.set_horz_possible(false);
            }
            else if (FindingHorizontalOnly(pageseg_mode))
            {
                bbox.set_vert_possible(false);
                bbox.set_horz_possible(true);
            }
            else
            {
                SetNeighbourFlows(bbox);
            }
        }
        // Improve flow direction with neighbours.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SmoothNeighbourTypes(pageseg_mode, false, bbox);
        }
        // Now allow reset of firm values to fix renegades.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SmoothNeighbourTypes(pageseg_mode, true, bbox);
        }
        // Repeat.
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            SmoothNeighbourTypes(pageseg_mode, true, bbox);
        }
    }

    // strokewidth.cpp: StrokeWidth::SetNeighbours.
    // Sets the neighbours and good_stroke_neighbours members of the blob by searching close on all 4
    // sides. When finding leader dots/dashes, there is a slightly different rule for what makes a good
    // neighbour.
    private void SetNeighbours(bool leaders, bool activate_line_trap, BLOBNBOX blob)
    {
        int line_trap_count = 0;
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            line_trap_count += FindGoodNeighbour(bnd, leaders, blob);
        }
        if (line_trap_count > 0 && activate_line_trap)
        {
            // It looks like a line so isolate it by clearing its neighbours.
            blob.ClearNeighbours();
            TBOX box = blob.bounding_box();
            blob.set_region_type(box.width() > box.height() ? BlobRegionType.BRT_HLINE : BlobRegionType.BRT_VLINE);
        }
    }

    private GridSearch<BLOBNBOX>? good_neighbour_search;

    // strokewidth.cpp: StrokeWidth::FindGoodNeighbour.
    // Sets the good_stroke_neighbours member of the blob if it has a GoodNeighbour on the given side.
    // Also sets the neighbour in the blob, whether or not a good one is found. Returns the number of
    // blobs in the nearby search area that would lead us to believe that this blob is a line separator.
    // Leaders get extra special lenient treatment.
    private int FindGoodNeighbour(BlobNeighbourDir dir, bool leaders, BLOBNBOX blob)
    {
        // Search for neighbours that overlap vertically.
        TBOX blob_box = blob.bounding_box();
        int top = blob_box.top();
        int bottom = blob_box.bottom();
        int left = blob_box.left();
        int right = blob_box.right();
        int width = right - left;
        int height = top - bottom;

        // A trap to detect lines tests for the min dimension of neighbours being larger than a multiple
        // of the min dimension of the line and the larger dimension being smaller than a fraction of the
        // max dimension of the line.
        int line_trap_max = Math.Max(width, height) / kLineTrapLongest;
        int line_trap_min = Math.Min(width, height) * kLineTrapShortest;
        int line_trap_count = 0;

        int min_good_overlap = (dir == BlobNeighbourDir.BND_LEFT || dir == BlobNeighbourDir.BND_RIGHT) ? height / 2 : width / 2;
        int min_decent_overlap = (dir == BlobNeighbourDir.BND_LEFT || dir == BlobNeighbourDir.BND_RIGHT) ? height / 3 : width / 3;
        if (leaders)
        {
            min_good_overlap = min_decent_overlap = 1;
        }

        int search_pad = (int)(Math.Sqrt((double)(width * height)) * kNeighbourSearchFactor);
        if (gridsize() > search_pad)
        {
            search_pad = gridsize();
        }
        TBOX search_box = blob_box;
        // Pad the search in the appropriate direction.
        switch (dir)
        {
            case BlobNeighbourDir.BND_LEFT:
                search_box.set_left(search_box.left() - search_pad);
                break;
            case BlobNeighbourDir.BND_RIGHT:
                search_box.set_right(search_box.right() + search_pad);
                break;
            case BlobNeighbourDir.BND_BELOW:
                search_box.set_bottom(search_box.bottom() - search_pad);
                break;
            case BlobNeighbourDir.BND_ABOVE:
                search_box.set_top(search_box.top() + search_pad);
                break;
            case BlobNeighbourDir.BND_COUNT:
                return 0;
        }

        // One search object per grid: FindGoodNeighbour does not nest, and StartRectSearch resets the search.
        GridSearch<BLOBNBOX> rectsearch = good_neighbour_search ??= new GridSearch<BLOBNBOX>(this);
        rectsearch.StartRectSearch(search_box);
        BLOBNBOX? best_neighbour = null;
        double best_goodness = 0.0;
        bool best_is_good = false;
        BLOBNBOX? neighbour;
        while ((neighbour = rectsearch.NextRectSearch()) != null)
        {
            TBOX nbox = neighbour.bounding_box();
            if (ReferenceEquals(neighbour, blob))
            {
                continue;
            }
            int mid_x = (nbox.left() + nbox.right()) / 2;
            if (mid_x < blob.left_rule() || mid_x > blob.right_rule())
            {
                continue; // In a different column.
            }

            // Last-minute line detector. There is a small upper limit to the line width accepted by the
            // morphological line detector.
            int n_width = nbox.width();
            int n_height = nbox.height();
            if (Math.Min(n_width, n_height) > line_trap_min &&
                Math.Max(n_width, n_height) < line_trap_max)
            {
                ++line_trap_count;
            }
            // Heavily joined text, such as Arabic may have very different sizes when looking at the
            // maxes, but the heights may be almost identical, so check for a difference in height if
            // looking sideways or width vertically.
            if (TabFind.VeryDifferentSizes(Math.Max(n_width, n_height), Math.Max(width, height)) &&
                (((dir == BlobNeighbourDir.BND_LEFT || dir == BlobNeighbourDir.BND_RIGHT) && TabFind.DifferentSizes(n_height, height)) ||
                 ((dir == BlobNeighbourDir.BND_BELOW || dir == BlobNeighbourDir.BND_ABOVE) && TabFind.DifferentSizes(n_width, width))))
            {
                continue; // Could be a different font size or non-text.
            }
            // Amount of vertical overlap between the blobs.
            int overlap;
            // If the overlap is along the short side of the neighbour, and it is fully overlapped, then
            // perp_overlap holds the length of the long side of the neighbour. A measure to include
            // hyphens and dashes as legitimate neighbours.
            int perp_overlap;
            int gap;
            if (dir == BlobNeighbourDir.BND_LEFT || dir == BlobNeighbourDir.BND_RIGHT)
            {
                overlap = Math.Min((int)nbox.top(), top) - Math.Max((int)nbox.bottom(), bottom);
                if (overlap == nbox.height() && nbox.width() > nbox.height())
                {
                    perp_overlap = nbox.width();
                }
                else
                {
                    perp_overlap = overlap;
                }
                gap = dir == BlobNeighbourDir.BND_LEFT ? left - nbox.left() : nbox.right() - right;
                if (gap <= 0)
                {
                    continue; // On the wrong side.
                }
                gap -= n_width;
            }
            else
            {
                overlap = Math.Min((int)nbox.right(), right) - Math.Max((int)nbox.left(), left);
                if (overlap == nbox.width() && nbox.height() > nbox.width())
                {
                    perp_overlap = nbox.height();
                }
                else
                {
                    perp_overlap = overlap;
                }
                gap = dir == BlobNeighbourDir.BND_BELOW ? bottom - nbox.bottom() : nbox.top() - top;
                if (gap <= 0)
                {
                    continue; // On the wrong side.
                }
                gap -= n_height;
            }
            if (-gap > overlap)
            {
                continue; // Overlaps the wrong way.
            }
            if (perp_overlap < min_decent_overlap)
            {
                continue; // Doesn't overlap enough.
            }
            bool bad_sizes = TabFind.DifferentSizes(height, n_height) && TabFind.DifferentSizes(width, n_width);
            bool is_good = overlap >= min_good_overlap && !bad_sizes &&
                           blob.MatchingStrokeWidth(neighbour, kStrokeWidthFractionTolerance, kStrokeWidthTolerance);
            // Best is a fuzzy combination of gap, overlap and is good. Basically if you make one thing
            // twice as good without making anything else twice as bad, then it is better.
            if (gap < 1)
            {
                gap = 1;
            }
            double goodness = (1.0 + (is_good ? 1 : 0)) * overlap / gap;
            if (goodness > best_goodness)
            {
                best_neighbour = neighbour;
                best_goodness = goodness;
                best_is_good = is_good;
            }
        }
        blob.set_neighbour(dir, best_neighbour, best_is_good);
        return line_trap_count;
    }

    // The neighbour list of SetNeighbourFlows and SmoothNeighbourTypes (one engine runs one of them at a time).
    private readonly BLOBNBOX_CLIST neighbours_scratch = new BLOBNBOX_CLIST();

    // BBGridSorts.SortByBoxLeft for BLOBNBOX: the same comparison with direct calls and one box per blob.
    private static readonly Comparison<BLOBNBOX> sort_by_box_left = SortBlobsByBoxLeft;

    private static int SortBlobsByBoxLeft(BLOBNBOX p1, BLOBNBOX p2)
    {
        TBOX box1 = p1.bounding_box();
        TBOX box2 = p2.bounding_box();
        int result = box1.left() - box2.left();
        if (result != 0)
        {
            return result;
        }
        result = box1.right() - box2.right();
        if (result != 0)
        {
            return result;
        }
        result = box1.bottom() - box2.bottom();
        if (result != 0)
        {
            return result;
        }
        return box1.top() - box2.top();
    }

    // strokewidth.cpp: ListNeighbours.
    // Helper to get a list of 1st-order neighbours.
    private static void ListNeighbours(BLOBNBOX blob, BLOBNBOX_CLIST neighbours)
    {
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            BLOBNBOX? neighbour = blob.neighbour(bnd);
            if (neighbour != null)
            {
                neighbours.AddSorted(sort_by_box_left, true, neighbour);
            }
        }
    }

    // strokewidth.cpp: List2ndNeighbours.
    // Helper to get a list of 1st and 2nd order neighbours.
    private static void List2ndNeighbours(BLOBNBOX blob, BLOBNBOX_CLIST neighbours)
    {
        ListNeighbours(blob, neighbours);
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            BLOBNBOX? neighbour = blob.neighbour(bnd);
            if (neighbour != null)
            {
                ListNeighbours(neighbour, neighbours);
            }
        }
    }

    // strokewidth.cpp: List3rdNeighbours.
    // Helper to get a list of 1st, 2nd and 3rd order neighbours.
    private static void List3rdNeighbours(BLOBNBOX blob, BLOBNBOX_CLIST neighbours)
    {
        List2ndNeighbours(blob, neighbours);
        for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
        {
            BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
            BLOBNBOX? neighbour = blob.neighbour(bnd);
            if (neighbour != null)
            {
                List2ndNeighbours(neighbour, neighbours);
            }
        }
    }

    // strokewidth.cpp: CountNeighbourGaps.
    // Helper to count the evidence for verticalness or horizontalness in a list of neighbours.
    private static void CountNeighbourGaps(BLOBNBOX_CLIST neighbours, ref int pure_h_count,
                                           ref int pure_v_count)
    {
        if (neighbours.Length() <= kMostlyOneDirRatio)
        {
            return;
        }
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(neighbours);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            int h_min;
            int h_max;
            int v_min;
            int v_max;
            blob.MinMaxGapsClipped(out h_min, out h_max, out v_min, out v_max);
            if (h_max < v_min || blob.leader_on_left() || blob.leader_on_right())
            {
                // Horizontal gaps are clear winners. Count a pure horizontal.
                ++pure_h_count;
            }
            else if (v_max < h_min)
            {
                // Vertical gaps are clear winners. Clear a pure vertical.
                ++pure_v_count;
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::SetNeighbourFlows.
    // Makes the blob to be only horizontal or vertical where evidence is clear based on gaps of 2nd order
    // neighbours, or definite individual blobs.
    private void SetNeighbourFlows(BLOBNBOX blob)
    {
        if (blob.DefiniteIndividualFlow())
        {
            return;
        }
        // The list lives only in this call: the scratch list is emptied here and its links are reused.
        BLOBNBOX_CLIST neighbours = neighbours_scratch;
        neighbours.RecycleLinks();
        List3rdNeighbours(blob, neighbours);
        // The number of pure horizontal and vertical neighbours.
        int pure_h_count = 0;
        int pure_v_count = 0;
        CountNeighbourGaps(neighbours, ref pure_h_count, ref pure_v_count);
        if (!neighbours.Empty())
        {
            blob.set_vert_possible(true);
            blob.set_horz_possible(true);
            if (pure_h_count > 2 * pure_v_count)
            {
                // Horizontal gaps are clear winners. Clear vertical neighbours.
                blob.set_vert_possible(false);
            }
            else if (pure_v_count > 2 * pure_h_count)
            {
                // Vertical gaps are clear winners. Clear horizontal neighbours.
                blob.set_horz_possible(false);
            }
        }
        else
        {
            // Lonely blob. Can't tell its flow direction.
            blob.set_vert_possible(false);
            blob.set_horz_possible(false);
        }
    }

    // strokewidth.cpp: CountNeighbourTypes.
    // Helper to count the number of horizontal and vertical blobs in a list.
    private static void CountNeighbourTypes(BLOBNBOX_CLIST neighbours, ref int pure_h_count,
                                            ref int pure_v_count)
    {
        BLOBNBOX_C_IT it = new BLOBNBOX_C_IT(neighbours);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            if (blob.UniquelyHorizontal())
            {
                ++pure_h_count;
            }
            if (blob.UniquelyVertical())
            {
                ++pure_v_count;
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::SimplifyObviousNeighbours.
    // Nullify the neighbours in the wrong directions where the direction is clear-cut based on a distance
    // margin. Good for isolating vertical text from neighbouring horizontal text.
    private void SimplifyObviousNeighbours(BLOBNBOX blob)
    {
        // Case 1: We have text that is likely several characters, blurry and joined together.
        if (blob.bounding_box().width() > 3 * blob.area_stroke_width() &&
            blob.bounding_box().height() > 3 * blob.area_stroke_width())
        {
            // The blob is complex (not stick-like).
            if (blob.bounding_box().width() > 4 * blob.bounding_box().height())
            {
                // Horizontal conjoined text.
                blob.set_neighbour(BlobNeighbourDir.BND_ABOVE, null, false);
                blob.set_neighbour(BlobNeighbourDir.BND_BELOW, null, false);
                return;
            }
            if (blob.bounding_box().height() > 4 * blob.bounding_box().width())
            {
                // Vertical conjoined text.
                blob.set_neighbour(BlobNeighbourDir.BND_LEFT, null, false);
                blob.set_neighbour(BlobNeighbourDir.BND_RIGHT, null, false);
                return;
            }
        }

        // Case 2: This blob is likely a single character.
        int margin = gridsize() / 2;
        int h_min;
        int h_max;
        int v_min;
        int v_max;
        blob.MinMaxGapsClipped(out h_min, out h_max, out v_min, out v_max);
        if ((h_max + margin < v_min && h_max < margin / 2) || blob.leader_on_left() ||
            blob.leader_on_right())
        {
            // Horizontal gaps are clear winners. Clear vertical neighbours.
            blob.set_neighbour(BlobNeighbourDir.BND_ABOVE, null, false);
            blob.set_neighbour(BlobNeighbourDir.BND_BELOW, null, false);
        }
        else if (v_max + margin < h_min && v_max < margin / 2)
        {
            // Vertical gaps are clear winners. Clear horizontal neighbours.
            blob.set_neighbour(BlobNeighbourDir.BND_LEFT, null, false);
            blob.set_neighbour(BlobNeighbourDir.BND_RIGHT, null, false);
        }
    }

    // strokewidth.cpp: StrokeWidth::SmoothNeighbourTypes.
    // Smoothes the vertical/horizontal type of the blob based on the 2nd-order neighbours. If reset_all
    // is true, then all blobs are changed. Otherwise, only ambiguous blobs are processed.
    private void SmoothNeighbourTypes(PageSegMode pageseg_mode, bool reset_all, BLOBNBOX blob)
    {
        if ((blob.vert_possible() && blob.horz_possible()) || reset_all)
        {
            // There are both horizontal and vertical so try to fix it.
            // The list lives only in this call: the scratch list is emptied here and its links are reused.
            BLOBNBOX_CLIST neighbours = neighbours_scratch;
            neighbours.RecycleLinks();
            List2ndNeighbours(blob, neighbours);
            // The number of pure horizontal and vertical neighbours.
            int pure_h_count = 0;
            int pure_v_count = 0;
            CountNeighbourTypes(neighbours, ref pure_h_count, ref pure_v_count);
            if (pure_h_count > pure_v_count && !FindingVerticalOnly(pageseg_mode))
            {
                // Horizontal gaps are clear winners. Clear vertical neighbours.
                blob.set_vert_possible(false);
                blob.set_horz_possible(true);
            }
            else if (pure_v_count > pure_h_count && !FindingHorizontalOnly(pageseg_mode))
            {
                // Vertical gaps are clear winners. Clear horizontal neighbours.
                blob.set_horz_possible(false);
                blob.set_vert_possible(true);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::FindInitialPartitions.
    // Partition creation. Accumulates vertical and horizontal text chains, puts the remaining blobs in as
    // unknowns, and then merges/splits to minimize overlap and smoothes the types with neighbours and the
    // color image if provided. rerotation is used to rotate the coordinate space back to the
    // nontext_map_ image. If find_problems is true, detects possible noise pollution by the amount of
    // partition overlap that is created by the diacritics. If excessive, the noise is separated out into
    // diacritic blobs, and PFR_NOISE is returned. If the return is not PFR_OK, the job is incomplete, and
    // FindInitialPartitions must be called again after cleaning up the partly done work.
    private PartitionFindResult FindInitialPartitions(PageSegMode pageseg_mode, FCOORD rerotation,
                                                      bool find_problems, TO_BLOCK block,
                                                      BLOBNBOX_LIST? diacritic_blobs,
                                                      ColPartitionGrid part_grid,
                                                      ColPartition_LIST big_parts)
    {
        if (!FindingHorizontalOnly(pageseg_mode))
        {
            FindVerticalTextChains(part_grid);
        }
        if (!FindingVerticalOnly(pageseg_mode))
        {
            FindHorizontalTextChains(part_grid);
        }
        part_grid.SplitOverlappingPartitions(big_parts);
        EasyMerges(part_grid);
        RemoveLargeUnusedBlobs(block, big_parts);
        TBOX grid_box = new TBOX(bleft(), tright());
        while (part_grid.GridSmoothNeighbours(BlobTextFlowType.BTFT_CHAIN, nontext_map_!, grid_box, rerotation))
        {
        }
        while (part_grid.GridSmoothNeighbours(BlobTextFlowType.BTFT_NEIGHBOURS, nontext_map_!, grid_box, rerotation))
        {
        }
        int pre_overlap = part_grid.ComputeTotalOverlap(null);
        TestDiacritics(part_grid, block);
        MergeDiacritics(block, part_grid);
        if (find_problems && diacritic_blobs != null &&
            DetectAndRemoveNoise(pre_overlap, grid_box, block, part_grid, diacritic_blobs))
        {
            return PartitionFindResult.PFR_NOISE;
        }
        PartitionRemainingBlobs(pageseg_mode, part_grid);
        part_grid.SplitOverlappingPartitions(big_parts);
        EasyMerges(part_grid);
        while (part_grid.GridSmoothNeighbours(BlobTextFlowType.BTFT_CHAIN, nontext_map_!, grid_box, rerotation))
        {
        }
        while (part_grid.GridSmoothNeighbours(BlobTextFlowType.BTFT_NEIGHBOURS, nontext_map_!, grid_box, rerotation))
        {
        }
        // Now eliminate strong stuff in a sea of the opposite.
        while (part_grid.GridSmoothNeighbours(BlobTextFlowType.BTFT_STRONG_CHAIN, nontext_map_!, grid_box, rerotation))
        {
        }
        return PartitionFindResult.PFR_OK;
    }

    // strokewidth.cpp: StrokeWidth::DetectAndRemoveNoise.
    // Detects noise by a significant increase in partition overlap from pre_overlap to now, and removes
    // noise from the union of all the overlapping partitions, placing the blobs in diacritic_blobs.
    // Returns true if any noise was found and removed.
    private bool DetectAndRemoveNoise(int pre_overlap, TBOX grid_box, TO_BLOCK block,
                                      ColPartitionGrid part_grid, BLOBNBOX_LIST diacritic_blobs)
    {
        ColPartitionGrid?[] noise_grid_holder = new ColPartitionGrid?[1];
        int post_overlap = part_grid.ComputeTotalOverlap(noise_grid_holder);
        ColPartitionGrid? noise_grid = noise_grid_holder[0];
        if (pre_overlap == 0)
        {
            pre_overlap = 1;
        }
        BLOBNBOX_IT diacritic_it = new BLOBNBOX_IT(diacritic_blobs);
        if (noise_grid != null)
        {
            if (post_overlap > pre_overlap * kNoiseOverlapGrowthFactor &&
                post_overlap > grid_box.area() * kNoiseOverlapAreaFactor)
            {
                // This is noisy enough to fix.
                part_grid.DeleteNonLeaderParts();
                BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.noise_blobs);
                GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(noise_grid);
                for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
                {
                    BLOBNBOX blob = blob_it.Data();
                    blob.ClearNeighbours();
                    if (!blob.IsDiacritic() || blob.owner() != null)
                    {
                        continue; // Not a noise candidate.
                    }
                    TBOX search_box = blob.bounding_box();
                    search_box.pad(gridsize(), gridsize());
                    rsearch.StartRectSearch(search_box);
                    ColPartition? part = rsearch.NextRectSearch();
                    if (part != null)
                    {
                        // Consider blob as possible noise.
                        blob.set_owns_cblob(true);
                        blob.compute_bounding_box();
                        diacritic_it.AddAfterThenMove(blob_it.Extract()!);
                    }
                }
                noise_grid.DeleteParts();
                return true;
            }
            noise_grid.DeleteParts();
        }
        return false;
    }

    // strokewidth.cpp: MutualUnusedVNeighbour.
    // Helper verifies that blob's neighbour in direction dir is good to add to a vertical text chain by
    // returning the neighbour if it is not null, not owned, and not uniquely horizontal, as well as its
    // neighbour in the opposite direction is blob.
    private static BLOBNBOX? MutualUnusedVNeighbour(BLOBNBOX blob, BlobNeighbourDir dir)
    {
        BLOBNBOX? next_blob = blob.neighbour(dir);
        if (next_blob == null || next_blob.owner() != null || next_blob.UniquelyHorizontal())
        {
            return null;
        }
        if (ReferenceEquals(next_blob.neighbour(BlobBoxFunctions.DirOtherWay(dir)), blob))
        {
            return next_blob;
        }
        return null;
    }

    // strokewidth.cpp: StrokeWidth::FindVerticalTextChains.
    // Finds vertical chains of text-like blobs and puts them in ColPartitions.
    private void FindVerticalTextChains(ColPartitionGrid part_grid)
    {
        // A PageSegMode that forces vertical textlines with the current rotation.
        PageSegMode pageseg_mode = rerotation_.y() == 0.0f ? PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT : PageSegMode.PSM_SINGLE_COLUMN;
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            // Only process boxes that have no horizontal hope and have not yet been included in a chain.
            BLOBNBOX? blob;
            if (bbox.owner() == null && bbox.UniquelyVertical() &&
                (blob = MutualUnusedVNeighbour(bbox, BlobNeighbourDir.BND_ABOVE)) != null)
            {
                // Put all the linked blobs into a ColPartition.
                ColPartition part = new ColPartition(BlobRegionType.BRT_VERT_TEXT, new ICOORD(0, 1));
                part.AddBox(bbox);
                while (blob != null)
                {
                    part.AddBox(blob);
                    blob = MutualUnusedVNeighbour(blob, BlobNeighbourDir.BND_ABOVE);
                }
                blob = MutualUnusedVNeighbour(bbox, BlobNeighbourDir.BND_BELOW);
                while (blob != null)
                {
                    part.AddBox(blob);
                    blob = MutualUnusedVNeighbour(blob, BlobNeighbourDir.BND_BELOW);
                }
                CompletePartition(pageseg_mode, part, part_grid);
            }
        }
    }

    // strokewidth.cpp: MutualUnusedHNeighbour.
    // Helper verifies that blob's neighbour in direction dir is good to add to a horizontal text chain by
    // returning the neighbour if it is not null, not owned, and not uniquely vertical, as well as its
    // neighbour in the opposite direction is blob.
    private static BLOBNBOX? MutualUnusedHNeighbour(BLOBNBOX blob, BlobNeighbourDir dir)
    {
        BLOBNBOX? next_blob = blob.neighbour(dir);
        if (next_blob == null || next_blob.owner() != null || next_blob.UniquelyVertical())
        {
            return null;
        }
        if (ReferenceEquals(next_blob.neighbour(BlobBoxFunctions.DirOtherWay(dir)), blob))
        {
            return next_blob;
        }
        return null;
    }

    // strokewidth.cpp: StrokeWidth::FindHorizontalTextChains.
    // Finds horizontal chains of text-like blobs and puts them in ColPartitions.
    private void FindHorizontalTextChains(ColPartitionGrid part_grid)
    {
        // A PageSegMode that forces horizontal textlines with the current rotation.
        PageSegMode pageseg_mode = rerotation_.y() == 0.0f ? PageSegMode.PSM_SINGLE_COLUMN : PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            BLOBNBOX? blob;
            if (bbox.owner() == null && bbox.UniquelyHorizontal() &&
                (blob = MutualUnusedHNeighbour(bbox, BlobNeighbourDir.BND_RIGHT)) != null)
            {
                // Put all the linked blobs into a ColPartition.
                ColPartition part = new ColPartition(BlobRegionType.BRT_TEXT, new ICOORD(0, 1));
                part.AddBox(bbox);
                while (blob != null)
                {
                    part.AddBox(blob);
                    blob = MutualUnusedHNeighbour(blob, BlobNeighbourDir.BND_RIGHT);
                }
                blob = MutualUnusedHNeighbour(bbox, BlobNeighbourDir.BND_LEFT);
                while (blob != null)
                {
                    part.AddBox(blob);
                    // Upstream calls MutualUnusedVNeighbour here, not the H variant. Kept as it is.
                    blob = MutualUnusedVNeighbour(blob, BlobNeighbourDir.BND_LEFT);
                }
                CompletePartition(pageseg_mode, part, part_grid);
            }
        }
    }

    // strokewidth.cpp: InRowOfSimilarBlobs.
    // Returns true if blob stands in a horizontal row of at least kMinSmallWordBlobs blobs of similar
    // height which are close to each other, like the letters of a word. Real diacritics come alone or in
    // pairs (dieresis, quotes). The grid is const really.
    private static bool InRowOfSimilarBlobs(BlobGrid grid, BLOBNBOX blob)
    {
        int count = 1;
        for (int dir = -1; dir <= 1 && count < kMinSmallWordBlobs; dir += 2)
        {
            TBOX box = blob.bounding_box();
            while (count < kMinSmallWordBlobs)
            {
                // Look for the nearest similar blob on this side of box.
                int max_gap = box.height();
                TBOX search_box = box;
                if (dir > 0)
                {
                    search_box.set_left(box.right());
                    search_box.set_right(box.right() + max_gap);
                }
                else
                {
                    search_box.set_right(box.left());
                    search_box.set_left(box.left() - max_gap);
                }
                GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(grid);
                rsearch.SetUniqueMode(true);
                rsearch.StartRectSearch(search_box);
                BLOBNBOX? best = null;
                int best_gap = 0;
                BLOBNBOX? neighbour;
                while ((neighbour = rsearch.NextRectSearch()) != null)
                {
                    if (ReferenceEquals(neighbour, blob))
                    {
                        continue;
                    }
                    TBOX nbox = neighbour.bounding_box();
                    bool beyond = dir > 0 ? nbox.left() > box.left() && nbox.right() > box.right()
                                          : nbox.right() < box.right() && nbox.left() < box.left();
                    if (!beyond || nbox.height() > 2 * box.height() || box.height() > 2 * nbox.height() ||
                        !(nbox.major_y_overlap(box) || box.major_y_overlap(nbox)))
                    {
                        continue;
                    }
                    int gap = box.x_gap(nbox);
                    if (gap <= max_gap && (best == null || gap < best_gap))
                    {
                        best = neighbour;
                        best_gap = gap;
                    }
                }
                if (best == null)
                {
                    break;
                }
                box = best.bounding_box();
                ++count;
            }
        }
        return count >= kMinSmallWordBlobs;
    }

    // strokewidth.cpp: StrokeWidth::SaveLetterOfSmallWord.
    // Saves a copy of blob in block->small_word_blobs if blob, which has just been accepted as a
    // diacritic, is more likely a letter of a small word next to very large text, like a small "and"
    // between the two lines of a large title: it is at least as high as the normal text of the page, much
    // smaller than its base character, and it stands in a row of similar blobs. The layout is left as it
    // is; ColumnFinder::AddSmallWordBlocks makes a block of its own from the copies.
    private void SaveLetterOfSmallWord(BlobGrid small_grid, BLOBNBOX blob, TO_BLOCK block)
    {
        BLOBNBOX? base_blob = blob.base_char_blob();
        int height = blob.bounding_box().height();
        if (base_blob == null || blob.cblob() == null || height < gridsize() ||
            base_blob.bounding_box().height() < kMinBaseCharToSmallWordRatio * height ||
            !InRowOfSimilarBlobs(small_grid, blob))
        {
            return;
        }
        BLOBNBOX copy = new BLOBNBOX(C_BLOB.deep_copy(blob.cblob()!));
        copy.set_owns_cblob(true);
        // The outlines stay in the coordinates of the image, but the layout analysis rotates, reflects
        // and deskews the boxes of the blobs. The copy needs the box of blob, and all which is done
        // later to that box, for its block to be in the same coordinates as the other blocks.
        copy.set_bounding_box(blob.bounding_box());
        copy.set_region_type(BlobRegionType.BRT_TEXT);
        BLOBNBOX_IT it = new BLOBNBOX_IT(block.small_word_blobs);
        it.AddToEnd(copy);
    }

    // strokewidth.cpp: StrokeWidth::TestDiacritics.
    // Finds diacritics and saves their base character in the blob. The objective is to move all
    // diacritics to the noise_blobs list, so they don't mess up early textline finding/merging, or force
    // splits on textlines that overlap a bit. Blobs that become diacritics must be either part of no
    // ColPartition (nullptr owner) or in a small partition in which ALL the blobs are diacritics, in
    // which case the partition is exploded (deleted) back to its blobs.
    private void TestDiacritics(ColPartitionGrid part_grid, TO_BLOCK block)
    {
        BlobGrid small_grid = new BlobGrid(gridsize(), bleft(), tright());
        small_grid.InsertBlobList(block.noise_blobs);
        small_grid.InsertBlobList(block.blobs);
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(block.noise_blobs);
        for (small_it.MarkCyclePt(); !small_it.CycledList(); small_it.Forward())
        {
            BLOBNBOX blob = small_it.Data();
            if (blob.owner() == null && !blob.IsDiacritic() && DiacriticBlob(small_grid, blob))
            {
                SaveLetterOfSmallWord(small_grid, blob, block);
            }
        }
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (blob.IsDiacritic())
            {
                small_it.AddToEnd(blob_it.Extract()!);
                continue; // Already a diacritic.
            }
            ColPartition? part = blob.owner();
            if (part == null && DiacriticBlob(small_grid, blob))
            {
                SaveLetterOfSmallWord(small_grid, blob, block);
                RemoveBBox(blob);
                small_it.AddToEnd(blob_it.Extract()!);
            }
            else if (part != null && !part.block_owned() && part.boxes_count() < 3)
            {
                // We allow blobs in small partitions to become diacritics if ALL the blobs in the
                // partition qualify as we can then cleanly delete the partition, turn all the blobs in it
                // to diacritics and they can be merged into the base character partition more easily
                // than merging the partitions.
                BLOBNBOX_C_IT box_it = new BLOBNBOX_C_IT(part.boxes());
                for (box_it.MarkCyclePt();
                     !box_it.CycledList() && DiacriticBlob(small_grid, box_it.Data()); box_it.Forward())
                {
                }
                if (box_it.CycledList())
                {
                    // They are all good.
                    while (!box_it.Empty())
                    {
                        // Liberate the blob from its partition so it can be treated as a diacritic and
                        // merged explicitly with the base part. The blob is really owned by the block.
                        // The partition "owner" is nulled to allow the blob to get merged with its base
                        // character partition.
                        BLOBNBOX box = box_it.Extract()!;
                        box.set_owner(null);
                        box_it.Forward();
                        SaveLetterOfSmallWord(small_grid, box, block);
                        // We remove the blob from the grid so it isn't found by subsequent searches
                        // where we might not want to include diacritics.
                        RemoveBBox(box);
                    }
                    // We only move the one blob to the small list here, but the others all get moved by
                    // the test at the top of the loop.
                    small_it.AddToEnd(blob_it.Extract()!);
                    part_grid.RemoveBBox(part);
                }
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::DiacriticBlob.
    // Searches this grid for an appropriately close and sized neighbour of the given [small] blob. If
    // such a blob is found, the diacritic base is saved in the blob and true is returned. The small_grid
    // is a secondary grid that contains the small/noise objects that are not in this grid, but may be
    // useful for determining a connection between blob and its potential base character. (See
    // DiacriticXGapFilled.)
    private bool DiacriticBlob(BlobGrid small_grid, BLOBNBOX blob)
    {
        if (BLOBNBOX.UnMergeableType(blob.region_type()) || blob.region_type() == BlobRegionType.BRT_VERT_TEXT)
        {
            return false;
        }
        TBOX small_box = blob.bounding_box();
        bool debug = AlignedBlob.WithinTestRegion(2, small_box.left(), small_box.bottom());
        int x = (small_box.left() + small_box.right()) / 2;
        int y = (small_box.bottom() + small_box.top()) / 2;
        int grid_x;
        int grid_y;
        GridCoords(x, y, out grid_x, out grid_y);
        int height = small_box.height();
        // Setup a rectangle search to find its nearest base-character neighbour. We keep 2 different best
        // candidates: best_x_overlap is a category of base characters that have an overlap in x (like an
        // acute) in which we look for the least y-gap, computed using the projection to favor base
        // characters in the same textline. best_y_overlap is a category of base characters that have no
        // x overlap, (nominally a y-overlap is preferrecd but not essential) in which we look for the
        // least weighted sum of x-gap and y-gap, with x-gap getting a lower weight to catch quotes at the
        // end of a textline. NOTE that x-gap and y-gap are measured from the nearest side of the base
        // character to the FARTHEST side of the diacritic to allow small diacritics to be a reasonable
        // distance away, but not big diacritics.
        BLOBNBOX? best_x_overlap = null;
        BLOBNBOX? best_y_overlap = null;
        int best_total_dist = 0;
        int best_y_gap = 0;
        TBOX best_xbox = new TBOX();
        TBOX search_box = small_box;
        int x_pad = Helpers.IntCastRounded(gridsize() * kDiacriticXPadRatio);
        int y_pad = Helpers.IntCastRounded(gridsize() * kDiacriticYPadRatio);
        search_box.pad(x_pad, y_pad);
        GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(this);
        rsearch.SetUniqueMode(true);
        int min_height = (int)(height * kMinDiacriticSizeRatio);
        rsearch.StartRectSearch(search_box);
        BLOBNBOX? neighbour;
        while ((neighbour = rsearch.NextRectSearch()) != null)
        {
            if (BLOBNBOX.UnMergeableType(neighbour.region_type()) || ReferenceEquals(neighbour, blob) ||
                ReferenceEquals(neighbour.owner(), blob.owner()))
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            if (neighbour.owner() == null || neighbour.owner()!.IsVerticalType() ||
                (neighbour.flow() != BlobTextFlowType.BTFT_CHAIN && neighbour.flow() != BlobTextFlowType.BTFT_STRONG_CHAIN))
            {
                continue; // Diacritics must be attached to strong text.
            }
            if (nbox.height() < min_height)
            {
                continue; // Too small to be the base character.
            }
            int x_gap = small_box.x_gap(nbox);
            int y_gap = small_box.y_gap(nbox);
            int total_distance = projection_!.DistanceOfBoxFromBox(small_box, nbox, true, denorm_, debug);
            if (total_distance > neighbour.owner()!.median_height() * kMaxDiacriticDistanceRatio)
            {
                continue; // Diacritics must not be too distant.
            }
            if (x_gap <= 0)
            {
                int left = small_box.left() - small_box.width();
                int right = small_box.right() + small_box.width();
                nbox = neighbour.BoundsWithinLimits(left, right);
                y_gap = small_box.y_gap(nbox);
                if (best_x_overlap == null || y_gap < best_y_gap)
                {
                    best_x_overlap = neighbour;
                    best_xbox = nbox;
                    best_y_gap = y_gap;
                }
            }
            else if (blob.ConfirmNoTabViolation(neighbour))
            {
                if (best_y_overlap == null || total_distance < best_total_dist)
                {
                    best_y_overlap = neighbour;
                    best_total_dist = total_distance;
                }
            }
        }
        if (best_x_overlap != null &&
            (best_y_overlap == null || best_xbox.major_y_overlap(best_y_overlap.bounding_box())))
        {
            blob.set_diacritic_box(best_xbox);
            blob.set_base_char_blob(best_x_overlap);
            return true;
        }
        if (best_y_overlap != null &&
            DiacriticXGapFilled(small_grid, small_box, best_y_overlap.bounding_box()) &&
            NoNoiseInBetween(small_box, best_y_overlap.bounding_box()))
        {
            blob.set_diacritic_box(best_y_overlap.bounding_box());
            blob.set_base_char_blob(best_y_overlap);
            return true;
        }
        return false;
    }

    // strokewidth.cpp: StrokeWidth::DiacriticXGapFilled.
    // Returns true if there is no gap between the base char and the diacritic bigger than a fraction of
    // the height of the base char. Eg: line end.....' The quote is a long way from the end of the line,
    // yet it needs to be a diacritic. To determine that the quote is not part of an image, or a different
    // text block, we check for other marks in the gap between the base char and the diacritic. The grid
    // is const really.
    private bool DiacriticXGapFilled(BlobGrid grid, TBOX diacritic_box, TBOX base_box)
    {
        // Since most gaps are small, use an iterative algorithm to search the gap.
        int max_gap = Helpers.IntCastRounded(base_box.height() * kMaxDiacriticGapToBaseCharHeight);
        TBOX occupied_box = base_box;
        int diacritic_gap;
        while ((diacritic_gap = diacritic_box.x_gap(occupied_box)) > max_gap)
        {
            TBOX search_box = occupied_box;
            if (diacritic_box.left() > search_box.right())
            {
                // We are looking right.
                search_box.set_left(search_box.right());
                search_box.set_right(search_box.left() + max_gap);
            }
            else
            {
                // We are looking left.
                search_box.set_right(search_box.left());
                search_box.set_left(search_box.left() - max_gap);
            }
            GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(grid);
            rsearch.StartRectSearch(search_box);
            BLOBNBOX? neighbour;
            while ((neighbour = rsearch.NextRectSearch()) != null)
            {
                TBOX nbox = neighbour.bounding_box();
                if (nbox.x_gap(diacritic_box) < diacritic_gap)
                {
                    if (nbox.left() < occupied_box.left())
                    {
                        occupied_box.set_left(nbox.left());
                    }
                    if (nbox.right() > occupied_box.right())
                    {
                        occupied_box.set_right(nbox.right());
                    }
                    break;
                }
            }
            if (neighbour == null)
            {
                return false; // Found a big gap.
            }
        }
        return true; // The gap was filled.
    }

    // strokewidth.cpp: StrokeWidth::MergeDiacritics.
    // Merges diacritics with the ColPartition of the base character blob.
    private void MergeDiacritics(TO_BLOCK block, ColPartitionGrid part_grid)
    {
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(block.noise_blobs);
        for (small_it.MarkCyclePt(); !small_it.CycledList(); small_it.Forward())
        {
            BLOBNBOX blob = small_it.Data();
            if (blob.base_char_blob() != null)
            {
                ColPartition? part = blob.base_char_blob()!.owner();
                // The base character must be owned by a partition and that partition must not be on the
                // big_parts list (not block owned).
                if (part != null && !part.block_owned() && blob.owner() == null && blob.IsDiacritic())
                {
                    // The partition has to be removed from the grid and reinserted because its bounding
                    // box may change.
                    part_grid.RemoveBBox(part);
                    part.AddBox(blob);
                    blob.set_region_type(part.blob_type());
                    blob.set_flow(part.flow());
                    blob.set_owner(part);
                    part_grid.InsertBBox(true, true, part);
                }
                // Set all base chars to nullptr before any blobs get deleted.
                blob.set_base_char_blob(null);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::RemoveLargeUnusedBlobs.
    // Any blobs on the large_blobs list of block that are still unowned by a ColPartition, are probably
    // drop-cap or vertically touching so the blobs are removed to the big_parts list and treated
    // separately.
    private void RemoveLargeUnusedBlobs(TO_BLOCK block, ColPartition_LIST big_parts)
    {
        BLOBNBOX_IT large_it = new BLOBNBOX_IT(block.large_blobs);
        for (large_it.MarkCyclePt(); !large_it.CycledList(); large_it.Forward())
        {
            BLOBNBOX blob = large_it.Data();
            ColPartition? big_part = blob.owner();
            if (big_part == null)
            {
                // Large blobs should have gone into partitions by now if they are genuine characters, so
                // move any unowned ones out to the big parts list. This will include drop caps and
                // vertically touching characters.
                ColPartition.MakeBigPartition(blob, big_parts);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::PartitionRemainingBlobs.
    // All remaining unused blobs are put in individual ColPartitions.
    private void PartitionRemainingBlobs(PageSegMode pageseg_mode, ColPartitionGrid part_grid)
    {
        GridSearch<BLOBNBOX> gsearch = new GridSearch<BLOBNBOX>(this);
        BLOBNBOX? bbox;
        int prev_grid_x = -1;
        int prev_grid_y = -1;
        BLOBNBOX_CLIST cell_list = new BLOBNBOX_CLIST();
        BLOBNBOX_C_IT cell_it = new BLOBNBOX_C_IT(cell_list);
        bool cell_all_noise = true;
        gsearch.StartFullSearch();
        while ((bbox = gsearch.NextFullSearch()) != null)
        {
            int grid_x = gsearch.GridX();
            int grid_y = gsearch.GridY();
            if (grid_x != prev_grid_x || grid_y != prev_grid_y)
            {
                // New cell. Process old cell.
                MakePartitionsFromCellList(pageseg_mode, cell_all_noise, part_grid, cell_list);
                cell_it.SetToList(cell_list);
                prev_grid_x = grid_x;
                prev_grid_y = grid_y;
                cell_all_noise = true;
            }
            if (bbox.owner() == null)
            {
                cell_it.AddToEnd(bbox);
                if (bbox.flow() != BlobTextFlowType.BTFT_NONTEXT)
                {
                    cell_all_noise = false;
                }
            }
            else
            {
                cell_all_noise = false;
            }
        }
        MakePartitionsFromCellList(pageseg_mode, cell_all_noise, part_grid, cell_list);
    }

    // strokewidth.cpp: StrokeWidth::MakePartitionsFromCellList.
    // If combine, put all blobs in the cell_list into a single partition, otherwise put each one into its
    // own partition.
    private void MakePartitionsFromCellList(PageSegMode pageseg_mode, bool combine,
                                            ColPartitionGrid part_grid, BLOBNBOX_CLIST cell_list)
    {
        if (cell_list.Empty())
        {
            return;
        }
        BLOBNBOX_C_IT cell_it = new BLOBNBOX_C_IT(cell_list);
        if (combine)
        {
            BLOBNBOX bbox = cell_it.Extract()!;
            ColPartition part = new ColPartition(bbox.region_type(), new ICOORD(0, 1));
            part.AddBox(bbox);
            part.set_flow(bbox.flow());
            for (cell_it.Forward(); !cell_it.Empty(); cell_it.Forward())
            {
                part.AddBox(cell_it.Extract()!);
            }
            CompletePartition(pageseg_mode, part, part_grid);
        }
        else
        {
            for (; !cell_it.Empty(); cell_it.Forward())
            {
                BLOBNBOX bbox = cell_it.Extract()!;
                ColPartition part = new ColPartition(bbox.region_type(), new ICOORD(0, 1));
                part.set_flow(bbox.flow());
                part.AddBox(bbox);
                CompletePartition(pageseg_mode, part, part_grid);
            }
        }
    }

    // strokewidth.cpp: StrokeWidth::CompletePartition.
    // Helper function to finish setting up a ColPartition and insert into part_grid.
    private void CompletePartition(PageSegMode pageseg_mode, ColPartition part, ColPartitionGrid part_grid)
    {
        part.ComputeLimits();
        TBOX box = part.bounding_box();
        bool debug = AlignedBlob.WithinTestRegion(2, box.left(), box.bottom());
        int value = projection_!.EvaluateColPartition(part, denorm_, debug);
        // Override value if pageseg_mode disagrees.
        if (value > 0 && FindingVerticalOnly(pageseg_mode))
        {
            value = part.boxes_count() == 1 ? 0 : -2;
        }
        else if (value < 0 && FindingHorizontalOnly(pageseg_mode))
        {
            value = part.boxes_count() == 1 ? 0 : 2;
        }
        part.SetRegionAndFlowTypesFromProjectionValue(value);
        part.ClaimBoxes();
        part_grid.InsertBBox(true, true, part);
    }

    // strokewidth.h: StrokeWidth::FindingVerticalOnly.
    // Helper returns true if we are looking only for vertical textlines, taking into account any
    // rotation that has been done.
    private bool FindingVerticalOnly(PageSegMode pageseg_mode)
    {
        if (rerotation_.y() == 0.0f)
        {
            return pageseg_mode == PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
        }
        return !PageSegModes.PSM_ORIENTATION_ENABLED(pageseg_mode) && pageseg_mode != PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
    }

    // strokewidth.h: StrokeWidth::FindingHorizontalOnly.
    // Helper returns true if we are looking only for horizontal textlines, taking into account any
    // rotation that has been done.
    private bool FindingHorizontalOnly(PageSegMode pageseg_mode)
    {
        if (rerotation_.y() == 0.0f)
        {
            return !PageSegModes.PSM_ORIENTATION_ENABLED(pageseg_mode) && pageseg_mode != PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
        }
        return pageseg_mode == PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT;
    }

    // strokewidth.cpp: StrokeWidth::EasyMerges.
    // Merge partitions where the merge appears harmless.
    private void EasyMerges(ColPartitionGrid part_grid)
    {
        part_grid.Merges(OrientationSearchBox, ConfirmEasyMerge);
    }

    // strokewidth.cpp: StrokeWidth::OrientationSearchBox.
    // Compute a search box based on the orientation of the partition. Returns true if a suitable box can
    // be calculated. Callback for EasyMerges.
    private bool OrientationSearchBox(ColPartition part, ref TBOX box)
    {
        if (part.IsVerticalType())
        {
            box.set_top(box.top() + box.width());
            box.set_bottom(box.bottom() - box.width());
        }
        else
        {
            box.set_left(box.left() - box.height());
            box.set_right(box.right() + box.height());
        }
        return true;
    }

    // strokewidth.cpp: StrokeWidth::ConfirmEasyMerge.
    // Merge confirmation callback for EasyMerges.
    private bool ConfirmEasyMerge(ColPartition p1, ColPartition p2)
    {
        if (p1 == null || p2 == null)
        {
            throw new TessErrorException("StrokeWidth.ConfirmEasyMerge: ASSERT_HOST(p1 != nullptr && p2 != nullptr) failed.");
        }
        if (p1.IsEmpty() || p2.IsEmpty())
        {
            throw new TessErrorException("StrokeWidth.ConfirmEasyMerge: ASSERT_HOST(!p1->IsEmpty() && !p2->IsEmpty()) failed.");
        }
        if ((p1.flow() == BlobTextFlowType.BTFT_NONTEXT && p2.flow() >= BlobTextFlowType.BTFT_CHAIN) ||
            (p1.flow() >= BlobTextFlowType.BTFT_CHAIN && p2.flow() == BlobTextFlowType.BTFT_NONTEXT))
        {
            return false; // Don't merge confirmed image with text.
        }
        if ((p1.IsVerticalType() || p2.IsVerticalType()) && p1.HCoreOverlap(p2) <= 0 &&
            ((!p1.IsSingleton() && !p2.IsSingleton()) ||
             !p1.bounding_box().major_overlap(p2.bounding_box())))
        {
            return false; // Overlap must be in the text line.
        }
        if ((p1.IsHorizontalType() || p2.IsHorizontalType()) && p1.VCoreOverlap(p2) <= 0 &&
            ((!p1.IsSingleton() && !p2.IsSingleton()) ||
             (!p1.bounding_box().major_overlap(p2.bounding_box()) &&
              !p1.OKDiacriticMerge(p2) && !p2.OKDiacriticMerge(p1))))
        {
            return false; // Overlap must be in the text line.
        }
        if (!p1.ConfirmNoTabViolation(p2))
        {
            return false;
        }
        if (p1.flow() <= BlobTextFlowType.BTFT_NONTEXT && p2.flow() <= BlobTextFlowType.BTFT_NONTEXT)
        {
            return true;
        }
        return NoNoiseInBetween(p1.bounding_box(), p2.bounding_box());
    }

    // strokewidth.cpp: StrokeWidth::NoNoiseInBetween.
    // Returns true if there is no significant noise in between the boxes.
    private bool NoNoiseInBetween(TBOX box1, TBOX box2)
    {
        return ImageFind.BlankImageInBetween(box1, box2, grid_box_, rerotation_, nontext_map_!);
    }
}
