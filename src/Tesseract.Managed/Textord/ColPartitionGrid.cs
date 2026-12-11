// Port of Tesseract 5.5.5 src/textord/colpartitiongrid.h and src/textord/colpartitiongrid.cpp (M4.10).
//
// Not ported, with reasons:
// - ColPartitionGrid::HandleClick: display-only click handling (ScrollView).
// - All tprintf and ScrollView debug output. The debug flags are kept in the signatures for parity
//   with upstream, but nothing is printed. Where upstream derives the flag from
//   AlignedBlob::WithinTestRegion, the managed port passes false, because that function is a
//   constant false in this port.
// - ColPartitionGridSearch (a typedef in colpartition.h) is GridSearch<ColPartition>.
// - "delete part" on a ColPartition is ColPartition.Destroy (the destructor unlinks it from its
//   partners); other delete calls are dropped and the garbage collector releases the objects. Blob cblob removal
//   (BLOBNBOX::remove_cblob) is kept, because it changes the blob.
// - ColPartitionGrid::ComputeTotalOverlap and ColPartitionGrid::GridFindMargins take the
//   upstream pointer-to-pointer arguments as arrays. Element 0 holds the output grid for
//   ComputeTotalOverlap.
// - MakeColPartSets stores null entries for rows with no partitions, as upstream stores nullptr.
//
// Upstream functions that are not in colpartitiongrid.cpp, for reference:
// - MergeFinished, MakeLineSpacingBlocks, ColPartitionGridSearch: not present in upstream
//   colpartitiongrid.cpp at tag 5.5.5.
// - AssertNoDuplicates: defined in upstream bbgrid.h and ported in BBGrid.cs.
// - DeleteUnownedNoise: TO_BLOCK::DeleteUnownedNoise, ported in TO_BLOCK.cs.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using ColPartition_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_CLIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using PartSetVector = System.Collections.Generic.List<Tesseract.Textord.ColPartitionSet>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;

namespace Tesseract.Textord;

// colpartitiongrid.cpp: the MergeCallback box_cb of ColPartitionGrid::Merges. Computes the search
// box for part. Returns false to skip the partition. The box is passed by reference, in place of
// the TBOX* of upstream.
internal delegate bool MergeBoxCallback(ColPartition part, ref TBOX box);

// colpartitiongrid.h: class ColPartitionGrid.
internal sealed class ColPartitionGrid : BBGrid<ColPartition>
{
    // colpartitiongrid.cpp: kMaxPadFactor. Max pad factor used to search the neighbourhood of a
    // partition to smooth partition types.
    private const int kMaxPadFactor = 6;

    // colpartitiongrid.cpp: kMaxNeighbourDistFactor. Max multiple of size (min(height, width)) for
    // the distance of the nearest neighbour for the change of type to be used.
    private const int kMaxNeighbourDistFactor = 4;

    // colpartitiongrid.cpp: kMaxCaptionLines. Maximum number of lines in a credible figure caption.
    private const int kMaxCaptionLines = 7;

    // colpartitiongrid.cpp: kMinCaptionGapRatio. Min ratio between biggest and smallest gap to bound
    // a caption.
    private const double kMinCaptionGapRatio = 2.0;

    // colpartitiongrid.cpp: kMinCaptionGapHeightRatio. Min ratio between biggest gap and mean line
    // height to bound a caption.
    private const double kMinCaptionGapHeightRatio = 0.5;

    // colpartitiongrid.cpp: kMarginOverlapFraction. Min fraction of ColPartition height to be
    // overlapping for margin purposes.
    private const double kMarginOverlapFraction = 0.25;

    // colpartitiongrid.cpp: kBigPartSizeRatio. Size ratio required to consider an unmerged
    // overlapping partition to be big.
    private const double kBigPartSizeRatio = 1.75;

    // colpartitiongrid.cpp: kTinyEnoughTextlineOverlapFraction. Fraction of gridsize to allow
    // arbitrary overlap between partitions.
    private const double kTinyEnoughTextlineOverlapFraction = 0.25;

    // colpartitiongrid.cpp: kMaxPartitionSpacing. Max vertical distance of neighbouring ColPartition
    // as a multiple of partition height for it to be a partner.
    private const double kMaxPartitionSpacing = 1.75;

    // colpartitiongrid.cpp: kSmoothDecisionMargin. Margin by which text has to beat image or vice
    // versa to make a firm decision in GridSmoothNeighbour.
    private const int kSmoothDecisionMargin = 4;

    // tabfind.h: kColumnWidthFactor. Used by FindPartitionMargins.
    private const int kColumnWidthFactor = 20;

    // colpartitiongrid.cpp: NeighbourPartitionType. Local enum used by SmoothInOneDirection and
    // AccumulatePartDistances for the different types of partition neighbour.
    private enum NeighbourPartitionType
    {
        NPT_HTEXT,      // Definite horizontal text.
        NPT_VTEXT,      // Definite vertical text.
        NPT_WEAK_HTEXT, // Weakly horizontal text. Counts as HTEXT for HTEXT, but image for image and VTEXT.
        NPT_WEAK_VTEXT, // Weakly vertical text. Counts as VTEXT for VTEXT, but image for image and HTEXT.
        NPT_IMAGE,      // Definite non-text.
        NPT_COUNT,      // Number of array elements.
    }

    // colpartitiongrid.h: ColPartitionGrid::ColPartitionGrid().
    internal ColPartitionGrid()
    {
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ColPartitionGrid(int, const ICOORD&, const ICOORD&).
    internal ColPartitionGrid(int gridsize, ICOORD bleft, ICOORD tright)
        : base(gridsize, bleft, tright)
    {
    }

    // colpartitiongrid.cpp: ColPartitionGrid::Merges.
    // For all partitions in the grid, calls the box_cb to compute the search box, searches the box,
    // and if a candidate is found, calls the confirm_cb to check any more rules. If the confirm_cb
    // returns true, then the partitions are merged.
    internal void Merges(MergeBoxCallback box_cb, Func<ColPartition, ColPartition, bool> confirm_cb)
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (MergePart(box_cb, confirm_cb, part))
            {
                gsearch.RepositionIterator();
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::MergePart.
    // For the given partition, calls the box_cb to compute the search box, searches the box, and if a
    // candidate is found, calls the confirm_cb to check any more rules. If the confirm_cb returns
    // true, then the partitions are merged.
    // Returns true if the partition is consumed by one or more merges.
    internal bool MergePart(MergeBoxCallback box_cb, Func<ColPartition, ColPartition, bool> confirm_cb, ColPartition part)
    {
        if (part.IsUnMergeableType())
        {
            return false;
        }
        bool any_done = false;
        // Repeatedly merge part while we find a best merge candidate that works.
        bool merge_done = false;
        do
        {
            merge_done = false;
            TBOX box = part.bounding_box();
            bool debug = false;
            // Set up a rectangle search bounded by the part.
            if (!box_cb(part, ref box))
            {
                continue;
            }
            // Create a list of merge candidates.
            ColPartition_CLIST merge_candidates = new ColPartition_CLIST();
            FindMergeCandidates(part, box, debug, merge_candidates);
            // Find the best merge candidate based on minimal overlap increase.
            ColPartition? neighbour = BestMergeCandidate(part, merge_candidates, debug, confirm_cb, out int overlap_increase);
            if (neighbour != null && overlap_increase <= 0)
            {
                // Looks like a good candidate so merge it.
                RemoveBBox(neighbour);
                // We will modify the box of part, so remove it from the grid, merge it and then
                // re-insert it into the grid.
                RemoveBBox(part);
                part.Absorb(neighbour, null);
                InsertBBox(true, true, part);
                merge_done = true;
                any_done = true;
            }
        }
        while (merge_done);
        return any_done;
    }

    // colpartitiongrid.cpp: OKMergeCandidate.
    // Returns true if the given part and merge candidate might believably be part of a single text
    // line according to the default rules. In general we only want to merge partitions that look
    // like they are on the same text line, ie their median limits overlap, but we have to make
    // exceptions for diacritics and stray punctuation.
    private static bool OKMergeCandidate(ColPartition part, ColPartition candidate, bool debug)
    {
        TBOX part_box = part.bounding_box();
        if (ReferenceEquals(candidate, part))
        {
            return false; // Ignore itself.
        }
        if (!part.TypesMatch(candidate) || candidate.IsUnMergeableType())
        {
            return false; // Don't mix inappropriate types.
        }
        TBOX c_box = candidate.bounding_box();
        // Candidates must be within a reasonable distance.
        if (candidate.IsVerticalType() || part.IsVerticalType())
        {
            int h_dist = -part.HCoreOverlap(candidate);
            if (h_dist >= Math.Max(part_box.width(), c_box.width()) / 2)
            {
                return false;
            }
        }
        else
        {
            // Coarse filter by vertical distance between partitions.
            int v_dist = -part.VCoreOverlap(candidate);
            if (v_dist >= Math.Max(part_box.height(), c_box.height()) / 2)
            {
                return false;
            }
            // Candidates must either overlap in median y, or part or candidate must be an acceptable
            // diacritic.
            if (!part.VSignificantCoreOverlap(candidate) && !part.OKDiacriticMerge(candidate) && !candidate.OKDiacriticMerge(part))
            {
                return false;
            }
        }
        return true;
    }

    // colpartitiongrid.cpp: IncreaseInOverlap.
    // Helper function to compute the increase in overlap of the parts list of Colpartitions with the
    // combination of merge1 and merge2, compared to the overlap with them uncombined.
    // An overlap is not counted if passes the OKMergeOverlap test with ok_overlap as the pixel
    // overlap limit. merge1 and merge2 must both be non-nullptr.
    private static int IncreaseInOverlap(ColPartition merge1, ColPartition merge2, int ok_overlap, ColPartition_CLIST parts)
    {
        AssertHost(merge1 != null && merge2 != null);
        int total_area = 0;
        ColPartition_C_IT it = new ColPartition_C_IT(parts);
        TBOX merged_box = merge1!.bounding_box();
        merged_box = merged_box + merge2!.bounding_box();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            if (ReferenceEquals(part, merge1) || ReferenceEquals(part, merge2))
            {
                continue;
            }
            TBOX part_box = part.bounding_box();
            // Compute the overlap of the merged box with part.
            int overlap_area = part_box.intersection(merged_box).area();
            if (overlap_area > 0 && !part.OKMergeOverlap(merge1, merge2, ok_overlap))
            {
                total_area += overlap_area;
                // Subtract the overlap of merge1 and merge2 individually.
                overlap_area = part_box.intersection(merge1.bounding_box()).area();
                if (overlap_area > 0)
                {
                    total_area -= overlap_area;
                }
                TBOX intersection_box = part_box.intersection(merge2.bounding_box());
                overlap_area = intersection_box.area();
                if (overlap_area > 0)
                {
                    total_area -= overlap_area;
                    // Add back the 3-way area.
                    intersection_box = intersection_box & merge1.bounding_box(); // In-place intersection.
                    overlap_area = intersection_box.area();
                    if (overlap_area > 0)
                    {
                        total_area += overlap_area;
                    }
                }
            }
        }
        return total_area;
    }

    // colpartitiongrid.cpp: TestCompatibleCandidates.
    // Helper function to test that each partition in candidates is either a good diacritic merge with
    // part or an OK merge candidate with all others in the candidates list.
    // ASCII Art Scenario:
    // We sometimes get text such as "join-this" where the - is actually a long dash culled from a
    // standard set of extra characters that don't match the font of the text. This makes its
    // strokewidth not match and forms a broken set of 3 partitions for "join", "-" and "this" and the
    // dash may slightly overlap BOTH words.
    // -------  -------
    // |     ====     |
    // -------  -------
    // The standard merge rule: "you can merge 2 partitions as long as there is no increase in overlap
    // elsewhere" fails miserably here. Merge any pair of partitions and the combined box overlaps more
    // with the third than before. To allow the merge, we need to consider whether it is safe to merge
    // everything, without merging separate text lines. For that we need everything to be an
    // OKMergeCandidate (which is supposed to prevent separate text lines merging), but this is hard
    // for diacritics to satisfy, so an alternative to being OKMergeCandidate with everything is to be
    // an OKDiacriticMerge with part as the base character.
    private static bool TestCompatibleCandidates(ColPartition part, bool debug, ColPartition_CLIST candidates)
    {
        ColPartition_C_IT it = new ColPartition_C_IT(candidates);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition candidate = it.Data();
            if (!candidate.OKDiacriticMerge(part))
            {
                ColPartition_C_IT it2 = new ColPartition_C_IT(it);
                for (it2.MarkCyclePt(); !it2.CycledList(); it2.Forward())
                {
                    ColPartition candidate2 = it2.Data();
                    if (!ReferenceEquals(candidate2, candidate) && !OKMergeCandidate(candidate, candidate2, false))
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ComputeTotalOverlap.
    // Computes and returns the total overlap of all partitions in the grid.
    // If overlap_grid is non-null, it is filled with a grid that holds empty partitions representing
    // the union of all overlapped partitions. overlap_grid[0] is the upstream ColPartitionGrid**.
    internal int ComputeTotalOverlap(ColPartitionGrid?[]? overlap_grid)
    {
        int total_overlap = 0;
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            ColPartition_CLIST neighbors = new ColPartition_CLIST();
            TBOX part_box = part.bounding_box();
            FindOverlappingPartitions(part_box, part, neighbors);
            ColPartition_C_IT n_it = new ColPartition_C_IT(neighbors);
            bool any_part_overlap = false;
            for (n_it.MarkCyclePt(); !n_it.CycledList(); n_it.Forward())
            {
                TBOX n_box = n_it.Data().bounding_box();
                int overlap = n_box.intersection(part_box).area();
                if (overlap > 0 && overlap_grid != null)
                {
                    if (overlap_grid[0] == null)
                    {
                        overlap_grid[0] = new ColPartitionGrid(gridsize(), bleft(), tright());
                    }
                    overlap_grid[0]!.InsertBBox(true, true, n_it.Data().ShallowCopy());
                    if (!any_part_overlap)
                    {
                        overlap_grid[0]!.InsertBBox(true, true, part.ShallowCopy());
                    }
                }
                any_part_overlap = true;
                total_overlap += overlap;
            }
        }
        return total_overlap;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindOverlappingPartitions.
    // Finds all the ColPartitions in the grid that overlap with the given box and returns them
    // SortByBoxLeft(ed) and uniqued in the given list. Any partition equal to not_this (may be null)
    // is excluded.
    internal void FindOverlappingPartitions(TBOX box, ColPartition? not_this, ColPartition_CLIST parts)
    {
        GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(this);
        rsearch.StartRectSearch(box);
        ColPartition? part;
        while ((part = rsearch.NextRectSearch()) != null)
        {
            if (!ReferenceEquals(part, not_this))
            {
                parts.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, part);
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::BestMergeCandidate.
    // Finds and returns the best candidate ColPartition to merge with part, selected from the
    // candidates list, based on the minimum increase in pairwise overlap among all the partitions
    // overlapped by the combined box. If overlap_increase is not nullptr then it returns the increase
    // in overlap that would result from the merge. confirm_cb is a permanent callback that (if
    // non-null) will be used to confirm the validity of a proposed merge candidate before selecting it.
    //
    // ======HOW MERGING WORKS======
    // The problem:
    // We want to merge all the parts of a textline together, but avoid merging separate textlines.
    // Diacritics, i dots, punctuation, and broken characters are examples of small bits that need
    // merging with the main textline. Drop-caps and descenders in one line that touch ascenders in the
    // one below are examples of cases where we don't want to merge.
    //
    // The solution:
    // Merges that increase overlap among other partitions are generally bad. Those that don't increase
    // overlap (much) and minimize the total area seem to be good.
    //
    // Ascii art example:
    // The text:
    // groggy descenders
    // minimum ascenders
    // The boxes: The === represents a small box near or overlapping the lower box.
    // -----------------
    // |               |
    // -----------------
    // -===-------------
    // |               |
    // -----------------
    // In considering what to do with the small === box, we find the 2 larger boxes as neighbours and
    // possible merge candidates, but merging with the upper box increases overlap with the lower box,
    // whereas merging with the lower box does not increase overlap.
    // If the small === box didn't overlap either to start with, total area would be minimized by
    // merging with the nearer (lower) box.
    //
    // This is a simple example. In reality, we have to allow some increase in overlap, or tightly
    // spaced text would end up in bits.
    internal ColPartition? BestMergeCandidate(ColPartition part, ColPartition_CLIST candidates, bool debug,
                                              Func<ColPartition, ColPartition, bool>? confirm_cb, out int overlap_increase)
    {
        overlap_increase = 0;
        if (candidates.Empty())
        {
            return null;
        }
        int ok_overlap = (int)(kTinyEnoughTextlineOverlapFraction * gridsize() + 0.5);
        // The best neighbour to merge with is the one that causes least total pairwise overlap among
        // all the neighbours. If more than one offers the same total overlap, choose the one with the
        // least total area.
        TBOX part_box = part.bounding_box();
        ColPartition_C_IT it = new ColPartition_C_IT(candidates);
        ColPartition? best_candidate = null;
        // Find the total combined box of all candidates and the original.
        TBOX full_box = part_box;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition candidate = it.Data();
            full_box = full_box + candidate.bounding_box();
        }
        // Keep valid neighbours in a list.
        ColPartition_CLIST neighbours = new ColPartition_CLIST();
        // Now run a rect search of the merged box for overlapping neighbours, as we need anything that
        // might be overlapped by the merged box.
        FindOverlappingPartitions(full_box, part, neighbours);
        // If the best increase in overlap is positive, then we also check the worst non-candidate
        // overlap. This catches the case of multiple good candidates that overlap each other when
        // merged. If the worst non-candidate overlap is better than the best overlap, then return the
        // worst non-candidate overlap instead.
        ColPartition_CLIST non_candidate_neighbours = new ColPartition_CLIST();
        non_candidate_neighbours.SetSubtract(BBGridSorts.SortByBoxLeft<ColPartition>, true, neighbours, candidates);
        int worst_nc_increase = 0;
        int best_increase = int.MaxValue;
        int best_area = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition candidate = it.Data();
            if (confirm_cb != null && !confirm_cb(part, candidate))
            {
                continue;
            }
            int increase = IncreaseInOverlap(part, candidate, ok_overlap, neighbours);
            TBOX cand_box = candidate.bounding_box();
            if (best_candidate == null || increase < best_increase)
            {
                best_candidate = candidate;
                best_increase = increase;
                best_area = cand_box.bounding_union(part_box).area() - cand_box.area();
            }
            else if (increase == best_increase)
            {
                int area = cand_box.bounding_union(part_box).area() - cand_box.area();
                if (area < best_area)
                {
                    best_area = area;
                    best_candidate = candidate;
                }
            }
            increase = IncreaseInOverlap(part, candidate, ok_overlap, non_candidate_neighbours);
            if (increase > worst_nc_increase)
            {
                worst_nc_increase = increase;
            }
        }
        if (best_increase > 0)
        {
            // If the worst non-candidate increase is less than the best increase including the
            // candidates, then all the candidates can merge together and the increase in outside
            // overlap would be less, so use that result, but only if each candidate is either a good
            // diacritic merge with part, or an ok merge candidate with all the others.
            // See TestCompatibleCandidates for more explanation and a picture.
            if (worst_nc_increase < best_increase && TestCompatibleCandidates(part, debug, candidates))
            {
                best_increase = worst_nc_increase;
            }
        }
        overlap_increase = best_increase;
        return best_candidate;
    }

    // colpartitiongrid.cpp: RemoveBadBox.
    // Helper to remove the given box from the given partition, put it in its own partition, and add
    // to the partition list.
    private static void RemoveBadBox(BLOBNBOX box, ColPartition part, ColPartition_LIST part_list)
    {
        part.RemoveBox(box);
        ColPartition.MakeBigPartition(box, part_list);
    }

    // colpartitiongrid.cpp: ColPartitionGrid::SplitOverlappingPartitions.
    // Split partitions where it reduces overlap between their bounding boxes.
    // ColPartitions are after all supposed to be a partitioning of the blobs AND of the space on the
    // page! Blobs that cause overlaps get removed, put in individual partitions and added to the
    // big_parts list. They are most likely characters on 2 textlines that touch, or something big like
    // a dropcap.
    internal void SplitOverlappingPartitions(ColPartition_LIST big_parts)
    {
        int ok_overlap = (int)(kTinyEnoughTextlineOverlapFraction * gridsize() + 0.5);
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // Set up a rectangle search bounded by the part.
            TBOX box = part.bounding_box();
            GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(this);
            rsearch.SetUniqueMode(true);
            rsearch.StartRectSearch(box);
            int unresolved_overlaps = 0;
            ColPartition? neighbour;
            while ((neighbour = rsearch.NextRectSearch()) != null)
            {
                if (ReferenceEquals(neighbour, part))
                {
                    continue;
                }
                TBOX neighbour_box = neighbour.bounding_box();
                if (neighbour.OKMergeOverlap(part, part, ok_overlap) && part.OKMergeOverlap(neighbour, neighbour, ok_overlap))
                {
                    continue; // The overlap is OK both ways.
                }
                // If removal of the biggest box from either partition eliminates the overlap, and it is
                // much bigger than the box left behind, then it is either a drop-cap, an inter-line
                // join, or some junk that we don't want anyway, so put it in the big_parts list.
                if (!part.IsSingleton())
                {
                    BLOBNBOX excluded = part.BiggestBox()!;
                    TBOX shrunken = part.BoundsWithoutBox(excluded);
                    if (!shrunken.overlap(neighbour_box) && excluded.bounding_box().height() > kBigPartSizeRatio * shrunken.height())
                    {
                        // Removing the biggest box fixes the overlap, so do it!
                        gsearch.RemoveBBox();
                        RemoveBadBox(excluded, part, big_parts);
                        InsertBBox(true, true, part);
                        gsearch.RepositionIterator();
                        break;
                    }
                }
                else if (box.contains(neighbour_box))
                {
                    ++unresolved_overlaps;
                    continue; // No amount of splitting will fix it.
                }
                if (!neighbour.IsSingleton())
                {
                    BLOBNBOX excluded = neighbour.BiggestBox()!;
                    TBOX shrunken = neighbour.BoundsWithoutBox(excluded);
                    if (!shrunken.overlap(box) && excluded.bounding_box().height() > kBigPartSizeRatio * shrunken.height())
                    {
                        // Removing the biggest box fixes the overlap, so do it!
                        rsearch.RemoveBBox();
                        RemoveBadBox(excluded, neighbour, big_parts);
                        InsertBBox(true, true, neighbour);
                        gsearch.RepositionIterator();
                        break;
                    }
                }
                int part_overlap_count = part.CountOverlappingBoxes(neighbour_box);
                int neighbour_overlap_count = neighbour.CountOverlappingBoxes(box);
                ColPartition? right_part = null;
                if (neighbour_overlap_count <= part_overlap_count || part.IsSingleton())
                {
                    // Try to split the neighbour to reduce overlap.
                    BLOBNBOX? split_blob = neighbour.OverlapSplitBlob(box);
                    if (split_blob != null)
                    {
                        rsearch.RemoveBBox();
                        right_part = neighbour.SplitAtBlob(split_blob);
                        InsertBBox(true, true, neighbour);
                        AssertHost(right_part != null);
                    }
                }
                else
                {
                    // Try to split part to reduce overlap.
                    BLOBNBOX? split_blob = part.OverlapSplitBlob(neighbour_box);
                    if (split_blob != null)
                    {
                        gsearch.RemoveBBox();
                        right_part = part.SplitAtBlob(split_blob);
                        InsertBBox(true, true, part);
                        AssertHost(right_part != null);
                    }
                }
                if (right_part != null)
                {
                    InsertBBox(true, true, right_part);
                    gsearch.RepositionIterator();
                    rsearch.RepositionIterator();
                    break;
                }
            }
            if (unresolved_overlaps > 2 && part.IsSingleton())
            {
                // This part is no good so just add to big_parts.
                RemoveBBox(part);
                ColPartition_IT big_it = new ColPartition_IT(big_parts);
                part.set_block_owned(true);
                big_it.AddToEnd(part);
                gsearch.RepositionIterator();
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::GridSmoothNeighbours.
    // Filters partitions of source_type by looking at local neighbours. Where a majority of neighbours
    // have a text type, the partitions are changed to text, where the neighbours have image type, they
    // are changed to image, and partitions that have no definite neighbourhood type are left unchanged.
    // im_box and rerotation are used to map blob coordinates onto the nontext_map, which is used to
    // prevent the spread of text neighbourhoods into images.
    // Returns true if anything was changed.
    internal bool GridSmoothNeighbours(BlobTextFlowType source_type, Image nontext_map, TBOX im_box, FCOORD rotation)
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        bool any_changed = false;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.flow() != source_type || BLOBNBOX.IsLineType(part.blob_type()))
            {
                continue;
            }
            bool debug = false;
            if (SmoothRegionType(nontext_map, im_box, rotation, debug, part))
            {
                any_changed = true;
            }
        }
        return any_changed;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ReflectInYAxis.
    // Reflects the grid and its colpartitions in the y-axis, assuming that all blob boxes have already
    // been done.
    internal void ReflectInYAxis()
    {
        ColPartition_LIST parts = new ColPartition_LIST();
        ColPartition_IT part_it = new ColPartition_IT(parts);
        // Iterate the ColPartitions in the grid to extract them.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part_it.AddAfterThenMove(part);
        }
        ICOORD bot_left = new ICOORD((short)(-tright().x()), bleft().y());
        ICOORD top_right = new ICOORD((short)(-bleft().x()), tright().y());
        // Reinitializing the grid with reflected coords also clears all the pointers, so parts will now
        // own the ColPartitions. (Briefly).
        Init(gridsize(), bot_left, top_right);
        for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
        {
            ColPartition extracted = part_it.Extract()!;
            extracted.ReflectInYAxis();
            InsertBBox(true, true, extracted);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ExtractPartitionsAsBlocks.
    // Transforms the grid of partitions to the output blocks, putting each partition into a separate
    // block. We don't really care about the order, as we just want to get as much text as possible
    // without trying to organize it into proper blocks or columns.
    // Upstream TODO(rays): some kind of sort function would be useful and probably better than the
    // default here, which is to sort by order of the grid search.
    internal void ExtractPartitionsAsBlocks(BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks)
    {
        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
        BLOCK_IT block_it = new BLOCK_IT(blocks);
        // All partitions will be put on this list and deleted on return.
        ColPartition_LIST parts = new ColPartition_LIST();
        ColPartition_IT part_it = new ColPartition_IT(parts);
        // Iterate the ColPartitions in the grid to extract them.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part_it.AddAfterThenMove(part);
            // The partition has to be at least vaguely like text.
            BlobRegionType blob_type = part.blob_type();
            if (BLOBNBOX.IsTextType(blob_type) || (blob_type == BlobRegionType.BRT_UNKNOWN && part.boxes_count() > 1))
            {
                PolyBlockType type = blob_type == BlobRegionType.BRT_VERT_TEXT ? PolyBlockType.PT_VERTICAL_TEXT : PolyBlockType.PT_FLOWING_TEXT;
                // Get metrics from the row that will be used for the block.
                TBOX box = part.bounding_box();
                int median_width = part.median_width();
                int median_height = part.median_height();
                // Turn the partition into a TO_ROW.
                TO_ROW? row = part.MakeToRow();
                if (row == null)
                {
                    // This partition is dead.
                    part.DeleteBoxes();
                    continue;
                }
                BLOCK block = new BLOCK("", true, 0, 0, box.left(), box.bottom(), box.right(), box.top());
                block.pdblk.set_poly_block(new POLY_BLOCK(box, type));
                TO_BLOCK to_block = new TO_BLOCK(block);
                TO_ROW_IT row_it = new TO_ROW_IT(to_block.get_rows());
                row_it.AddAfterThenMove(row);
                // We haven't differentially rotated vertical and horizontal text at this point, so use
                // width or height as appropriate.
                if (blob_type == BlobRegionType.BRT_VERT_TEXT)
                {
                    to_block.line_size = (float)median_width;
                    to_block.line_spacing = (float)box.width();
                    to_block.max_blob_size = (float)(box.width() + 1);
                }
                else
                {
                    to_block.line_size = (float)median_height;
                    to_block.line_spacing = (float)box.height();
                    to_block.max_blob_size = (float)(box.height() + 1);
                }
                if (to_block.line_size == 0)
                {
                    to_block.line_size = 1;
                }
                block_it.AddToEnd(block);
                to_block_it.AddToEnd(to_block);
            }
            else
            {
                // This partition is dead.
                part.DeleteBoxes();
            }
        }
        Clear();
        // Now it is safe to release the ColPartitions as parts goes out of scope.
    }

    // colpartitiongrid.cpp: ColPartitionGrid::Deskew.
    // Rotates the grid and its colpartitions by the given angle, assuming that all blob boxes have
    // already been done.
    internal void Deskew(FCOORD deskew)
    {
        ColPartition_LIST parts = new ColPartition_LIST();
        ColPartition_IT part_it = new ColPartition_IT(parts);
        // Iterate the ColPartitions in the grid to extract them.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part_it.AddAfterThenMove(part);
        }
        // Rebuild the grid to the new size.
        TBOX grid_box = new TBOX(bleft_, tright_);
        grid_box.rotate_large(deskew);
        Init(gridsize(), grid_box.botleft(), grid_box.topright());
        // Reinitializing the grid with rotated coords also clears all the pointers, so parts will now
        // own the ColPartitions. (Briefly).
        for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
        {
            ColPartition extracted = part_it.Extract()!;
            extracted.ComputeLimits();
            InsertBBox(true, true, extracted);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::SetTabStops(TabFind*).
    // Sets the left and right tabs of the partitions in the grid.
    internal void SetTabStops(TabFind tabgrid)
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            TBOX part_box = part.bounding_box();
            TabVector? left_line = tabgrid.LeftTabForBox(part_box, true, false);
            // If the overlapping line is not a left tab, try for non-overlapping.
            if (left_line != null && !left_line.IsLeftTab())
            {
                left_line = tabgrid.LeftTabForBox(part_box, false, false);
            }
            if (left_line != null && left_line.IsLeftTab())
            {
                part.SetLeftTab(left_line);
            }
            TabVector? right_line = tabgrid.RightTabForBox(part_box, true, false);
            if (right_line != null && !right_line.IsRightTab())
            {
                right_line = tabgrid.RightTabForBox(part_box, false, false);
            }
            if (right_line != null && right_line.IsRightTab())
            {
                part.SetRightTab(right_line);
            }
            part.SetColumnGoodness(tabgrid.WidthCB());
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::MakeColPartSets.
    // Makes the ColPartSets and puts them in the PartSetVector ready for finding column bounds.
    // Returns false if no partitions were found. Each ColPartition in the grid is placed in a single
    // ColPartSet based on the bottom-left of its bounding box.
    internal bool MakeColPartSets(PartSetVector part_sets)
    {
        ColPartition_LIST[] part_lists = new ColPartition_LIST[gridheight()];
        for (int i = 0; i < part_lists.Length; ++i)
        {
            part_lists[i] = new ColPartition_LIST();
        }
        if (part_sets.Capacity < gridheight())
        {
            part_sets.Capacity = gridheight();
        }
        // Iterate the ColPartitions in the grid to get parts onto lists for the y bottom of each.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        bool any_parts_found = false;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            BlobRegionType blob_type = part.blob_type();
            if (blob_type != BlobRegionType.BRT_NOISE && (blob_type != BlobRegionType.BRT_UNKNOWN || !part.boxes().Singleton()))
            {
                int grid_x;
                int grid_y;
                TBOX part_box = part.bounding_box();
                GridCoords(part_box.left(), part_box.bottom(), out grid_x, out grid_y);
                ColPartition_IT part_it = new ColPartition_IT(part_lists[grid_y]);
                part_it.AddToEnd(part);
                any_parts_found = true;
            }
        }
        if (any_parts_found)
        {
            for (int grid_y = 0; grid_y < gridheight(); ++grid_y)
            {
                ColPartitionSet? line_set = null;
                if (!part_lists[grid_y].Empty())
                {
                    line_set = new ColPartitionSet(part_lists[grid_y]);
                }
                // Upstream pushes nullptr for rows with no partitions; callers test for null.
                part_sets.Add(line_set!);
            }
        }
        return any_parts_found;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::MakeSingleColumnSet.
    // Makes a single ColPartitionSet consisting of a single ColPartition that represents the total
    // horizontal extent of the significant content on the page. Used for the single column setting in
    // place of automatic detection. Returns null if the page is empty of significant content.
    internal ColPartitionSet? MakeSingleColumnSet(WidthCallback cb)
    {
        ColPartition? single_column_part = null;
        // Iterate the ColPartitions in the grid to get parts onto lists for the y bottom of each.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            BlobRegionType blob_type = part.blob_type();
            if (blob_type != BlobRegionType.BRT_NOISE && (blob_type != BlobRegionType.BRT_UNKNOWN || !part.boxes().Singleton()))
            {
                // Consider for single column.
                BlobTextFlowType flow = part.flow();
                if ((blob_type == BlobRegionType.BRT_TEXT && (flow == BlobTextFlowType.BTFT_STRONG_CHAIN || flow == BlobTextFlowType.BTFT_CHAIN || flow == BlobTextFlowType.BTFT_LEADER || flow == BlobTextFlowType.BTFT_TEXT_ON_IMAGE))
                    || blob_type == BlobRegionType.BRT_RECTIMAGE || blob_type == BlobRegionType.BRT_POLYIMAGE)
                {
                    if (single_column_part == null)
                    {
                        single_column_part = part.ShallowCopy();
                        single_column_part.set_blob_type(BlobRegionType.BRT_TEXT);
                        // Copy the tabs from itself to properly setup the margins.
                        single_column_part.CopyLeftTab(single_column_part, false);
                        single_column_part.CopyRightTab(single_column_part, false);
                    }
                    else
                    {
                        if (part.left_key() < single_column_part.left_key())
                        {
                            single_column_part.CopyLeftTab(part, false);
                        }
                        if (part.right_key() > single_column_part.right_key())
                        {
                            single_column_part.CopyRightTab(part, false);
                        }
                    }
                }
            }
        }
        if (single_column_part != null)
        {
            // Make a ColPartitionSet out of the single_column_part as a candidate for the single column
            // case.
            single_column_part.SetColumnGoodness(cb);
            return new ColPartitionSet(single_column_part);
        }
        return null;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ClaimBoxes.
    // Mark the BLOBNBOXes in each partition as being owned by that partition.
    internal void ClaimBoxes()
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part.ClaimBoxes();
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ReTypeBlobs.
    // Retypes all the blobs referenced by the partitions in the grid. Image blobs are found and
    // returned in the im_blobs list, as they are not owned by the block.
    internal void ReTypeBlobs(BLOBNBOX_LIST im_blobs)
    {
        BLOBNBOX_IT im_blob_it = new BLOBNBOX_IT(im_blobs);
        ColPartition_LIST dead_parts = new ColPartition_LIST();
        ColPartition_IT dead_part_it = new ColPartition_IT(dead_parts);
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            BlobRegionType blob_type = part.blob_type();
            BlobTextFlowType flow = part.flow();
            bool any_blobs_moved = false;
            if (blob_type == BlobRegionType.BRT_POLYIMAGE || blob_type == BlobRegionType.BRT_RECTIMAGE)
            {
                BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(part.boxes());
                for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
                {
                    BLOBNBOX blob = blob_it.Data();
                    im_blob_it.AddAfterThenMove(blob);
                }
            }
            else if (blob_type != BlobRegionType.BRT_NOISE)
            {
                // Make sure the blobs are marked with the correct type and flow.
                BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(part.boxes());
                for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
                {
                    BLOBNBOX blob = blob_it.Data();
                    if (blob.region_type() == BlobRegionType.BRT_NOISE)
                    {
                        // TODO(rays) Deprecated. Change this section to an assert to verify and then delete.
                        AssertHost(blob.cblob()!.area() != 0);
                        blob.set_owner(null);
                        blob_it.Extract();
                        any_blobs_moved = true;
                    }
                    else
                    {
                        blob.set_region_type(blob_type);
                        if (blob.flow() != BlobTextFlowType.BTFT_LEADER)
                        {
                            blob.set_flow(flow);
                        }
                    }
                }
            }
            if (blob_type == BlobRegionType.BRT_NOISE || part.boxes().Empty())
            {
                BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(part.boxes());
                part.DisownBoxes();
                dead_part_it.AddToEnd(part);
                gsearch.RemoveBBox();
                for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
                {
                    BLOBNBOX blob = blob_it.Data();
                    if (blob.cblob()!.area() == 0)
                    {
                        // Any blob with zero area is a fake image blob and should be deleted. Remove it
                        // from the list first to avoid a double delete.
                        blob.remove_cblob();
                        blob_it.Extract();
                    }
                }
            }
            else if (any_blobs_moved)
            {
                gsearch.RemoveBBox();
                part.ComputeLimits();
                InsertBBox(true, true, part);
                gsearch.RepositionIterator();
            }
        }
        // dead_parts goes out of scope here, so upstream deletes every partition on it.
        ColPartition_IT delete_it = new ColPartition_IT(dead_parts);
        for (delete_it.MarkCyclePt(); !delete_it.CycledList(); delete_it.Forward())
        {
            delete_it.Data().Destroy();
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::RecomputeBounds.
    // The boxes within the partitions have changed (by deskew) so recompute the bounds of all the
    // partitions and reinsert them into the grid.
    internal void RecomputeBounds(int gridsize, ICOORD bleft, ICOORD tright, ICOORD vertical)
    {
        ColPartition_LIST saved_parts = new ColPartition_LIST();
        ColPartition_IT part_it = new ColPartition_IT(saved_parts);
        // Iterate the ColPartitions in the grid to get parts onto a list.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part_it.AddToEnd(part);
        }
        // Reinitialize grid to the new size.
        Init(gridsize, bleft, tright);
        // Recompute the bounds of the parts and put them back in the new grid.
        for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
        {
            ColPartition extracted = part_it.Extract()!;
            extracted.set_vertical(vertical);
            extracted.ComputeLimits();
            InsertBBox(true, true, extracted);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::GridFindMargins.
    // Improves the margins of the ColPartitions in the grid by calling FindPartitionMargins on each.
    // best_columns, which may be null, is an array of pointers indicating the column set at each
    // y-coordinate in the grid. best_columns is usually the best_columns_ member of ColumnFinder.
    internal void GridFindMargins(ColPartitionSet?[]? best_columns)
    {
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // Set up a rectangle search x-bounded by the column and y by the part.
            ColPartitionSet? columns = best_columns != null ? best_columns[gsearch.GridY()] : null;
            FindPartitionMargins(columns, part);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::ListFindMargins.
    // Improves the margins of the ColPartitions in the list by calling FindPartitionMargins on each.
    // best_columns, which may be null, is an array of pointers indicating the column set at each
    // y-coordinate in the grid. best_columns is usually the best_columns_ member of ColumnFinder.
    internal void ListFindMargins(ColPartitionSet?[]? best_columns, ColPartition_LIST parts)
    {
        ColPartition_IT part_it = new ColPartition_IT(parts);
        for (part_it.MarkCyclePt(); !part_it.CycledList(); part_it.Forward())
        {
            ColPartition part = part_it.Data();
            ColPartitionSet? columns = null;
            if (best_columns != null)
            {
                TBOX part_box = part.bounding_box();
                // Get the columns from the y grid coord.
                int grid_x;
                int grid_y;
                GridCoords(part_box.left(), part_box.bottom(), out grid_x, out grid_y);
                columns = best_columns[grid_y];
            }
            FindPartitionMargins(columns, part);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::DeleteParts.
    // Deletes all the partitions in the grid after disowning all the blobs.
    internal void DeleteParts()
    {
        ColPartition_LIST dead_parts = new ColPartition_LIST();
        ColPartition_IT dead_it = new ColPartition_IT(dead_parts);
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            part.DisownBoxes();
            dead_it.AddToEnd(part); // Parts will be released on return.
        }
        Clear();
    }

    // colpartitiongrid.cpp: ColPartitionGrid::DeleteUnknownParts.
    // Deletes all the partitions in the grid that are of type BRT_UNKNOWN and all the blobs in them.
    internal void DeleteUnknownParts(TO_BLOCK block)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.blob_type() == BlobRegionType.BRT_UNKNOWN)
            {
                gsearch.RemoveBBox();
                // Once marked, the blobs will be swept up by DeleteUnownedNoise.
                part.set_flow(BlobTextFlowType.BTFT_NONTEXT);
                part.set_blob_type(BlobRegionType.BRT_NOISE);
                part.SetBlobTypes();
                part.DisownBoxes();
                part.Destroy();
            }
        }
        block.DeleteUnownedNoise();
    }

    // colpartitiongrid.cpp: ColPartitionGrid::DeleteNonLeaderParts.
    // Deletes all the partitions in the grid that are NOT of flow type BTFT_LEADER.
    internal void DeleteNonLeaderParts()
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.flow() != BlobTextFlowType.BTFT_LEADER)
            {
                gsearch.RemoveBBox();
                if (part.ReleaseNonLeaderBoxes())
                {
                    InsertBBox(true, true, part);
                    gsearch.RepositionIterator();
                }
                else
                {
                    part.Destroy();
                }
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindFigureCaptions.
    // Finds and marks text partitions that represent figure captions.
    internal void FindFigureCaptions()
    {
        // For each image region find its best candidate text caption region, if any and mark it as
        // such.
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.IsImageType())
            {
                TBOX part_box = part.bounding_box();
                ColPartition? best_caption = null;
                int best_dist = 0; // Distance to best_caption.
                bool best_upper = false; // Direction of best_caption.
                // Handle both lower and upper directions.
                for (int upper = 0; upper < 2; ++upper)
                {
                    ColPartition_C_IT partner_it = new ColPartition_C_IT(upper != 0 ? part.upper_partners() : part.lower_partners());
                    // If there are no image partners, then this direction is ok.
                    for (partner_it.MarkCyclePt(); !partner_it.CycledList(); partner_it.Forward())
                    {
                        ColPartition partner = partner_it.Data();
                        if (partner.IsImageType())
                        {
                            break;
                        }
                    }
                    if (!partner_it.CycledList())
                    {
                        continue;
                    }
                    // Find the nearest totally overlapping text partner.
                    for (partner_it.MarkCyclePt(); !partner_it.CycledList(); partner_it.Forward())
                    {
                        ColPartition partner = partner_it.Data();
                        if (!partner.IsTextType() || partner.type() == PolyBlockType.PT_TABLE)
                        {
                            continue;
                        }
                        TBOX partner_box = partner.bounding_box();
                        if (partner_box.left() >= part_box.left() && partner_box.right() <= part_box.right())
                        {
                            int dist = partner_box.y_gap(part_box);
                            if (best_caption == null || dist < best_dist)
                            {
                                best_dist = dist;
                                best_caption = partner;
                                best_upper = upper != 0;
                            }
                        }
                    }
                }
                if (best_caption != null)
                {
                    // We have a candidate caption. Qualify it as being separable from any body text. We
                    // are looking for either a small number of lines or a big gap that indicates a
                    // separation from the body text.
                    int line_count = 0;
                    int biggest_gap = 0;
                    int smallest_gap = short.MaxValue;
                    int total_height = 0;
                    int mean_height = 0;
                    ColPartition? end_partner = null;
                    ColPartition? next_partner = null;
                    for (ColPartition? partner = best_caption; partner != null && line_count <= kMaxCaptionLines; partner = next_partner)
                    {
                        if (!partner.IsTextType())
                        {
                            end_partner = partner;
                            break;
                        }
                        ++line_count;
                        total_height += partner.bounding_box().height();
                        next_partner = partner.SingletonPartner(best_upper);
                        if (next_partner != null)
                        {
                            int gap = partner.bounding_box().y_gap(next_partner.bounding_box());
                            if (gap > biggest_gap)
                            {
                                biggest_gap = gap;
                                end_partner = next_partner;
                                mean_height = total_height / line_count;
                            }
                            else if (gap < smallest_gap)
                            {
                                smallest_gap = gap;
                            }
                            // If the gap looks big compared to the text size and the smallest gap seen
                            // so far, then we can stop.
                            if (biggest_gap > mean_height * kMinCaptionGapHeightRatio && biggest_gap > smallest_gap * kMinCaptionGapRatio)
                            {
                                break;
                            }
                        }
                    }
                    if (next_partner == null && line_count <= kMaxCaptionLines)
                    {
                        end_partner = null; // No gap, but line count is small.
                    }
                    if (line_count <= kMaxCaptionLines)
                    {
                        // This is a qualified caption. Mark the text as caption.
                        for (ColPartition? partner = best_caption; partner != null && !ReferenceEquals(partner, end_partner); partner = next_partner)
                        {
                            partner.set_type(PolyBlockType.PT_CAPTION_TEXT);
                            partner.SetBlobTypes();
                            next_partner = partner.SingletonPartner(best_upper);
                        }
                    }
                }
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindPartitionPartners().
    // For every ColPartition in the grid, finds its upper and lower neighbours.
    internal void FindPartitionPartners()
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            if (part.IsVerticalType())
            {
                FindVPartitionPartners(true, part);
                FindVPartitionPartners(false, part);
            }
            else
            {
                FindPartitionPartners(true, part);
                FindPartitionPartners(false, part);
            }
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindPartitionPartners(bool, ColPartition*).
    // Finds the best partner in the given direction for the given partition. Stores the result with
    // AddPartner.
    internal void FindPartitionPartners(bool upper, ColPartition part)
    {
        if (part.type() == PolyBlockType.PT_NOISE)
        {
            return; // Noise is not allowed to partner anything.
        }
        TBOX box = part.bounding_box();
        int top = part.median_top();
        int bottom = part.median_bottom();
        int height = top - bottom;
        int mid_y = (bottom + top) / 2;
        GridSearch<ColPartition> vsearch = new GridSearch<ColPartition>(this);
        // Search down for neighbour below
        vsearch.StartVerticalSearch(box.left(), box.right(), part.MidY());
        ColPartition? neighbour;
        ColPartition? best_neighbour = null;
        int best_dist = int.MaxValue;
        while ((neighbour = vsearch.NextVerticalSearch(!upper)) != null)
        {
            if (ReferenceEquals(neighbour, part) || neighbour.type() == PolyBlockType.PT_NOISE)
            {
                continue; // Noise is not allowed to partner anything.
            }
            int neighbour_bottom = neighbour.median_bottom();
            int neighbour_top = neighbour.median_top();
            int neighbour_y = (neighbour_bottom + neighbour_top) / 2;
            if (upper != (neighbour_y > mid_y))
            {
                continue;
            }
            if (!part.HOverlaps(neighbour) && !part.WithinSameMargins(neighbour))
            {
                continue;
            }
            if (!part.TypesMatch(neighbour))
            {
                if (best_neighbour == null)
                {
                    best_neighbour = neighbour;
                }
                continue;
            }
            int dist = upper ? neighbour_bottom - top : bottom - neighbour_top;
            if (dist <= kMaxPartitionSpacing * height)
            {
                if (dist < best_dist)
                {
                    best_dist = dist;
                    best_neighbour = neighbour;
                }
            }
            else
            {
                break;
            }
        }
        if (best_neighbour != null)
        {
            part.AddPartner(upper, best_neighbour);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindVPartitionPartners.
    // Finds the best partner in the given direction for the given partition. Stores the result with
    // AddPartner.
    internal void FindVPartitionPartners(bool to_the_left, ColPartition part)
    {
        if (part.type() == PolyBlockType.PT_NOISE)
        {
            return; // Noise is not allowed to partner anything.
        }
        TBOX box = part.bounding_box();
        int left = part.median_left();
        int right = part.median_right();
        int width = right >= left ? right - left : -1;
        int mid_x = (left + right) / 2;
        GridSearch<ColPartition> hsearch = new GridSearch<ColPartition>(this);
        // Search left for neighbour to_the_left
        hsearch.StartSideSearch(mid_x, box.bottom(), box.top());
        ColPartition? neighbour;
        ColPartition? best_neighbour = null;
        int best_dist = int.MaxValue;
        while ((neighbour = hsearch.NextSideSearch(to_the_left)) != null)
        {
            if (ReferenceEquals(neighbour, part) || neighbour.type() == PolyBlockType.PT_NOISE)
            {
                continue; // Noise is not allowed to partner anything.
            }
            int neighbour_left = neighbour.median_left();
            int neighbour_right = neighbour.median_right();
            int neighbour_x = (neighbour_left + neighbour_right) / 2;
            if (to_the_left != (neighbour_x < mid_x))
            {
                continue;
            }
            if (!part.VOverlaps(neighbour))
            {
                continue;
            }
            if (!part.TypesMatch(neighbour))
            {
                continue; // Only match to other vertical text.
            }
            int dist = to_the_left ? left - neighbour_right : neighbour_left - right;
            if (dist <= kMaxPartitionSpacing * width)
            {
                if (dist < best_dist || best_neighbour == null)
                {
                    best_dist = dist;
                    best_neighbour = neighbour;
                }
            }
            else
            {
                break;
            }
        }
        // For vertical partitions, the upper partner is to the left, and lower is to the right.
        if (best_neighbour != null)
        {
            part.AddPartner(to_the_left, best_neighbour);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::RefinePartitionPartners.
    // For every ColPartition with multiple partners in the grid, reduces the number of partners to 0
    // or 1. If get_desperate is true, goes to more desperate merge methods to merge flowing text before
    // breaking partnerships.
    internal void RefinePartitionPartners(bool get_desperate)
    {
        GridSearch<ColPartition> gsearch = new GridSearch<ColPartition>(this);
        // Refine in type order so that chasing multiple partners can be done before eliminating type
        // mis-matching partners.
        for (int type = (int)PolyBlockType.PT_UNKNOWN + 1; type <= (int)PolyBlockType.PT_COUNT; type++)
        {
            // Iterate the ColPartitions in the grid.
            gsearch.StartFullSearch();
            ColPartition? part;
            while ((part = gsearch.NextFullSearch()) != null)
            {
                part.RefinePartners((PolyBlockType)type, get_desperate, this);
                // Iterator may have been messed up by a merge.
                gsearch.RepositionIterator();
            }
        }
    }

    // ========================== PRIVATE CODE ========================

    // colpartitiongrid.cpp: ColPartitionGrid::FindMergeCandidates.
    // Finds and returns a list of candidate ColPartitions to merge with part. The candidates must
    // overlap search_box, and when merged must not overlap any other partitions that are not
    // overlapped by each individually.
    private void FindMergeCandidates(ColPartition part, TBOX search_box, bool debug, ColPartition_CLIST candidates)
    {
        int ok_overlap = (int)(kTinyEnoughTextlineOverlapFraction * gridsize() + 0.5);
        TBOX part_box = part.bounding_box();
        // Now run the rect search.
        GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(this);
        rsearch.SetUniqueMode(true);
        rsearch.StartRectSearch(search_box);
        ColPartition? candidate;
        while ((candidate = rsearch.NextRectSearch()) != null)
        {
            if (!OKMergeCandidate(part, candidate, debug))
            {
                continue;
            }
            TBOX c_box = candidate.bounding_box();
            // Candidate seems to be a potential merge with part. If one contains the other, then the
            // merge is a no-brainer. Otherwise, search the combined box to see if anything else is
            // inappropriately overlapped.
            if (!part_box.contains(c_box) && !c_box.contains(part_box))
            {
                // Search the combined rectangle to see if anything new is overlapped. This is a
                // preliminary test designed to quickly weed-out poor merge candidates that would create
                // a big list of overlapped objects for the squared-order overlap analysis. Eg. vertical
                // and horizontal line-like objects that overlap real text when merged:
                // || ==========================
                // ||
                // ||  r e a l  t e x t
                // ||
                // ||
                TBOX merged_box = part_box + c_box;
                GridSearch<ColPartition> msearch = new GridSearch<ColPartition>(this);
                msearch.SetUniqueMode(true);
                msearch.StartRectSearch(merged_box);
                ColPartition? neighbour;
                while ((neighbour = msearch.NextRectSearch()) != null)
                {
                    if (ReferenceEquals(neighbour, part) || ReferenceEquals(neighbour, candidate))
                    {
                        continue; // Ignore itself.
                    }
                    if (neighbour.OKMergeOverlap(part, candidate, ok_overlap))
                    {
                        continue; // This kind of merge overlap is OK.
                    }
                    TBOX n_box = neighbour.bounding_box();
                    // The overlap is OK if:
                    // * the n_box already overlapped the part or the candidate OR
                    // * the n_box is a suitable merge with either part or candidate
                    if (!n_box.overlap(part_box) && !n_box.overlap(c_box) && !OKMergeCandidate(part, neighbour, false) && !OKMergeCandidate(candidate, neighbour, false))
                    {
                        break;
                    }
                }
                if (neighbour != null)
                {
                    continue;
                }
            }
            // Unique elements as they arrive.
            candidates.AddSorted(BBGridSorts.SortByBoxLeft<ColPartition>, true, candidate);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::SmoothRegionType.
    // Smoothes the region type/flow type of the given part by looking at local neighbours and the
    // given image mask. Searches a padded rectangle with the padding truncated on one size of the
    // part's box in turn for each side, using the result (if any) that has the least distance to all
    // neighbours that contribute to the decision. This biases in favor of rectangular regions without
    // completely enforcing them.
    // If a good decision cannot be reached, the part is left unchanged.
    // im_box and rerotation are used to map blob coordinates onto the nontext_map, which is used to
    // prevent the spread of text neighbourhoods into images.
    // Returns true if the partition was changed.
    private bool SmoothRegionType(Image nontext_map, TBOX im_box, FCOORD rerotation, bool debug, ColPartition part)
    {
        TBOX part_box = part.bounding_box();
        BlobRegionType best_type = BlobRegionType.BRT_UNKNOWN;
        int best_dist = int.MaxValue;
        int max_dist = Math.Min(part_box.width(), part_box.height());
        max_dist = Math.Max(max_dist * kMaxNeighbourDistFactor, gridsize() * 2);
        // Search with the pad truncated on each side of the box in turn.
        bool any_image = false;
        bool all_image = true;
        for (int d = 0; d < (int)BlobNeighbourDir.BND_COUNT; ++d)
        {
            int dist;
            BlobNeighbourDir dir = (BlobNeighbourDir)d;
            BlobRegionType type = SmoothInOneDirection(dir, nontext_map, im_box, rerotation, debug, part, out dist);
            if (type != BlobRegionType.BRT_UNKNOWN && dist < best_dist)
            {
                best_dist = dist;
                best_type = type;
            }
            if (type == BlobRegionType.BRT_POLYIMAGE)
            {
                any_image = true;
            }
            else
            {
                all_image = false;
            }
        }
        if (best_dist > max_dist)
        {
            return false; // Too far away to set the type with it.
        }
        if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN && !all_image)
        {
            return false; // We are not modifying it.
        }
        BlobRegionType new_type = part.blob_type();
        BlobTextFlowType new_flow = part.flow();
        if (best_type == BlobRegionType.BRT_TEXT && !any_image)
        {
            new_flow = BlobTextFlowType.BTFT_STRONG_CHAIN;
            new_type = BlobRegionType.BRT_TEXT;
        }
        else if (best_type == BlobRegionType.BRT_VERT_TEXT && !any_image)
        {
            new_flow = BlobTextFlowType.BTFT_STRONG_CHAIN;
            new_type = BlobRegionType.BRT_VERT_TEXT;
        }
        else if (best_type == BlobRegionType.BRT_POLYIMAGE)
        {
            new_flow = BlobTextFlowType.BTFT_NONTEXT;
            new_type = BlobRegionType.BRT_UNKNOWN;
        }
        if (new_type != part.blob_type() || new_flow != part.flow())
        {
            part.set_flow(new_flow);
            part.set_blob_type(new_type);
            part.SetBlobTypes();
            return true;
        }
        else
        {
            return false;
        }
    }

    // colpartitiongrid.cpp: ComputeSearchBoxAndScaling.
    // Sets up a search box based on the part_box, padded in all directions except direction. Also
    // setup dist_scaling to weight x,y distances according to the given direction.
    private static void ComputeSearchBoxAndScaling(BlobNeighbourDir direction, TBOX part_box, int min_padding, out TBOX search_box, out ICOORD dist_scaling)
    {
        search_box = part_box;
        // Generate a pad value based on the min dimension of part_box, but at least min_padding and
        // then scaled by kMaxPadFactor.
        int padding = Math.Min(part_box.height(), part_box.width());
        padding = Math.Max(padding, min_padding);
        padding *= kMaxPadFactor;
        search_box.pad(padding, padding);
        // Truncate the box in the appropriate direction and make the distance metric slightly biased
        // in the truncated direction.
        switch (direction)
        {
            case BlobNeighbourDir.BND_LEFT:
                search_box.set_left(part_box.left());
                dist_scaling = new ICOORD(2, 1);
                break;
            case BlobNeighbourDir.BND_BELOW:
                search_box.set_bottom(part_box.bottom());
                dist_scaling = new ICOORD(1, 2);
                break;
            case BlobNeighbourDir.BND_RIGHT:
                search_box.set_right(part_box.right());
                dist_scaling = new ICOORD(2, 1);
                break;
            case BlobNeighbourDir.BND_ABOVE:
                search_box.set_top(part_box.top());
                dist_scaling = new ICOORD(1, 2);
                break;
            default:
                throw new TessErrorException("ColPartitionGrid: ASSERT_HOST failed.");
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::SmoothInOneDirection.
    // Executes the search for SmoothRegionType in a single direction. Creates a bounding box that is
    // padded in all directions except direction, and searches it for other partitions. Finds the
    // nearest collection of partitions that makes a decisive result (if any) and returns the type and
    // the distance of the collection. If there are any pixels in the nontext_map, then the decision is
    // biased towards image.
    private BlobRegionType SmoothInOneDirection(BlobNeighbourDir direction, Image nontext_map, TBOX im_box, FCOORD rerotation, bool debug, ColPartition part, out int best_distance)
    {
        // Every path below that returns sets best_distance first, as the upstream loop does.
        best_distance = 0;
        // Set up a rectangle search bounded by the part.
        TBOX part_box = part.bounding_box();
        TBOX search_box;
        ICOORD dist_scaling;
        ComputeSearchBoxAndScaling(direction, part_box, gridsize(), out search_box, out dist_scaling);
        bool image_region = ImageFind.CountPixelsInRotatedBox(search_box, im_box, rerotation, nontext_map) > 0;
        List<int>[] dists = new List<int>[(int)NeighbourPartitionType.NPT_COUNT];
        for (int i = 0; i < dists.Length; ++i)
        {
            dists[i] = new List<int>();
        }
        AccumulatePartDistances(part, dist_scaling, search_box, nontext_map, im_box, rerotation, debug, dists);
        // By iteratively including the next smallest distance across the vectors, (as in a merge sort)
        // we can use the vector indices as counts of each type and find the nearest set of objects that
        // give us a definite decision.
        uint[] counts = new uint[(int)NeighbourPartitionType.NPT_COUNT];
        // If there is image in the search box, tip the balance in image's favor.
        int image_bias = image_region ? kSmoothDecisionMargin / 2 : 0;
        BlobRegionType text_dir = part.blob_type();
        BlobTextFlowType flow_type = part.flow();
        int min_dist = 0;
        do
        {
            // Find the minimum new entry across the vectors
            min_dist = int.MaxValue;
            for (int i = 0; i < (int)NeighbourPartitionType.NPT_COUNT; ++i)
            {
                if (counts[i] < dists[i].Count && dists[i][(int)counts[i]] < min_dist)
                {
                    min_dist = dists[i][(int)counts[i]];
                }
            }
            // Step all the indices/counts forward to include min_dist.
            for (int i = 0; i < (int)NeighbourPartitionType.NPT_COUNT; ++i)
            {
                while (counts[i] < dists[i].Count && dists[i][(int)counts[i]] <= min_dist)
                {
                    ++counts[i];
                }
            }
            best_distance = min_dist;
            // See if we have a decision yet.
            uint image_count = counts[(int)NeighbourPartitionType.NPT_IMAGE];
            int htext_score = (int)(counts[(int)NeighbourPartitionType.NPT_HTEXT] + counts[(int)NeighbourPartitionType.NPT_WEAK_HTEXT] - (image_count + counts[(int)NeighbourPartitionType.NPT_WEAK_VTEXT]));
            int vtext_score = (int)(counts[(int)NeighbourPartitionType.NPT_VTEXT] + counts[(int)NeighbourPartitionType.NPT_WEAK_VTEXT] - (image_count + counts[(int)NeighbourPartitionType.NPT_WEAK_HTEXT]));
            if (image_count > 0 && image_bias - htext_score >= kSmoothDecisionMargin && image_bias - vtext_score >= kSmoothDecisionMargin)
            {
                best_distance = dists[(int)NeighbourPartitionType.NPT_IMAGE][0];
                if (dists[(int)NeighbourPartitionType.NPT_WEAK_VTEXT].Count > 0 && best_distance > dists[(int)NeighbourPartitionType.NPT_WEAK_VTEXT][0])
                {
                    best_distance = dists[(int)NeighbourPartitionType.NPT_WEAK_VTEXT][0];
                }
                if (dists[(int)NeighbourPartitionType.NPT_WEAK_HTEXT].Count > 0 && best_distance > dists[(int)NeighbourPartitionType.NPT_WEAK_HTEXT][0])
                {
                    best_distance = dists[(int)NeighbourPartitionType.NPT_WEAK_HTEXT][0];
                }
                return BlobRegionType.BRT_POLYIMAGE;
            }
            if ((text_dir != BlobRegionType.BRT_VERT_TEXT || flow_type != BlobTextFlowType.BTFT_CHAIN) && counts[(int)NeighbourPartitionType.NPT_HTEXT] > 0 && htext_score >= kSmoothDecisionMargin)
            {
                best_distance = dists[(int)NeighbourPartitionType.NPT_HTEXT][0];
                return BlobRegionType.BRT_TEXT;
            }
            else if ((text_dir != BlobRegionType.BRT_TEXT || flow_type != BlobTextFlowType.BTFT_CHAIN) && counts[(int)NeighbourPartitionType.NPT_VTEXT] > 0 && vtext_score >= kSmoothDecisionMargin)
            {
                best_distance = dists[(int)NeighbourPartitionType.NPT_VTEXT][0];
                return BlobRegionType.BRT_VERT_TEXT;
            }
        }
        while (min_dist < int.MaxValue);
        return BlobRegionType.BRT_UNKNOWN;
    }

    // colpartitiongrid.cpp: ColPartitionGrid::AccumulatePartDistances.
    // Counts the partitions in the given search_box by appending the gap distance (scaled by
    // dist_scaling) of the part from the base_part to the vector of the appropriate type for the
    // partition. Prior to return, the vectors in the dists array are sorted in increasing order.
    // The nontext_map (+im_box, rerotation) is used to make text invisible if there is non-text in
    // between. dists must be an array of vectors of size NPT_COUNT.
    private void AccumulatePartDistances(ColPartition base_part, ICOORD dist_scaling, TBOX search_box, Image nontext_map, TBOX im_box, FCOORD rerotation, bool debug, List<int>[] dists)
    {
        TBOX part_box = base_part.bounding_box();
        GridSearch<ColPartition> rsearch = new GridSearch<ColPartition>(this);
        rsearch.SetUniqueMode(true);
        rsearch.StartRectSearch(search_box);
        ColPartition? neighbour;
        // Search for compatible neighbours with a similar strokewidth, but not on the other side of a
        // tab vector.
        while ((neighbour = rsearch.NextRectSearch()) != null)
        {
            if (neighbour.IsUnMergeableType() || !base_part.ConfirmNoTabViolation(neighbour) || ReferenceEquals(neighbour, base_part))
            {
                continue;
            }
            TBOX nbox = neighbour.bounding_box();
            BlobRegionType n_type = neighbour.blob_type();
            if ((n_type == BlobRegionType.BRT_TEXT || n_type == BlobRegionType.BRT_VERT_TEXT) && !ImageFind.BlankImageInBetween(part_box, nbox, im_box, rerotation, nontext_map))
            {
                continue; // Text not visible the other side of image.
            }
            if (BLOBNBOX.IsLineType(n_type) || neighbour.flow() == BlobTextFlowType.BTFT_LEADER)
            {
                // Don't use horizontal lines as neighbours, and no leaders, which are dotted or dashed
                // lines.
                continue;
            }
            int x_gap = Math.Max(part_box.x_gap(nbox), 0);
            int y_gap = Math.Max(part_box.y_gap(nbox), 0);
            int n_dist = x_gap * dist_scaling.x() + y_gap * dist_scaling.y();
            // Truncate the number of boxes, so text doesn't get too much advantage.
            int n_boxes = Math.Min(neighbour.boxes_count(), kSmoothDecisionMargin);
            BlobTextFlowType n_flow = neighbour.flow();
            List<int> count_vector;
            if (n_flow == BlobTextFlowType.BTFT_STRONG_CHAIN)
            {
                if (n_type == BlobRegionType.BRT_TEXT)
                {
                    count_vector = dists[(int)NeighbourPartitionType.NPT_HTEXT];
                }
                else
                {
                    count_vector = dists[(int)NeighbourPartitionType.NPT_VTEXT];
                }
            }
            else if ((n_type == BlobRegionType.BRT_TEXT || n_type == BlobRegionType.BRT_VERT_TEXT) && (n_flow == BlobTextFlowType.BTFT_CHAIN || n_flow == BlobTextFlowType.BTFT_NEIGHBOURS))
            {
                // Medium text counts as weak, and all else counts as image.
                if (n_type == BlobRegionType.BRT_TEXT)
                {
                    count_vector = dists[(int)NeighbourPartitionType.NPT_WEAK_HTEXT];
                }
                else
                {
                    count_vector = dists[(int)NeighbourPartitionType.NPT_WEAK_VTEXT];
                }
            }
            else
            {
                count_vector = dists[(int)NeighbourPartitionType.NPT_IMAGE];
            }
            for (int i = 0; i < n_boxes; ++i)
            {
                count_vector.Add(n_dist);
            }
        }
        for (int i = 0; i < (int)NeighbourPartitionType.NPT_COUNT; ++i)
        {
            StdAlgorithms.Sort<int>(CollectionsMarshal.AsSpan(dists[i]), (a, b) => a < b);
        }
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindPartitionMargins.
    // Improves the margins of the part ColPartition by searching for neighbours that vertically overlap
    // significantly. columns may be null, and indicates the assigned column structure this is
    // applicable to part.
    private void FindPartitionMargins(ColPartitionSet? columns, ColPartition part)
    {
        // Set up a rectangle search x-bounded by the column and y by the part.
        TBOX box = part.bounding_box();
        int y = part.MidY();
        // Initial left margin is based on the column, if there is one.
        int left_margin = bleft().x();
        int right_margin = tright().x();
        if (columns != null)
        {
            ColPartition? column = columns.ColumnContaining(box.left(), y);
            if (column != null)
            {
                left_margin = column.LeftAtY(y);
            }
            column = columns.ColumnContaining(box.right(), y);
            if (column != null)
            {
                right_margin = column.RightAtY(y);
            }
        }
        left_margin -= kColumnWidthFactor;
        right_margin += kColumnWidthFactor;
        // Search for ColPartitions that reduce the margin.
        left_margin = FindMargin(box.left() + box.height(), true, left_margin, box.bottom(), box.top(), part);
        part.set_left_margin(left_margin);
        // Search for ColPartitions that reduce the margin.
        right_margin = FindMargin(box.right() - box.height(), false, right_margin, box.bottom(), box.top(), part);
        part.set_right_margin(right_margin);
    }

    // colpartitiongrid.cpp: ColPartitionGrid::FindMargin.
    // Starting at x, and going in the specified direction, up to x_limit, finds the margin for the
    // given y range by searching sideways, and ignoring not_this.
    private int FindMargin(int x, bool right_to_left, int x_limit, int y_bottom, int y_top, ColPartition? not_this)
    {
        int height = y_top - y_bottom;
        // Iterate the ColPartitions in the grid.
        GridSearch<ColPartition> side_search = new GridSearch<ColPartition>(this);
        side_search.SetUniqueMode(true);
        side_search.StartSideSearch(x, y_bottom, y_top);
        ColPartition? part;
        while ((part = side_search.NextSideSearch(right_to_left)) != null)
        {
            // Ignore itself.
            if (ReferenceEquals(part, not_this))
            {
                continue;
            }
            // Must overlap by enough, based on the min of the heights, so large partitions can't smash
            // through small ones.
            TBOX box = part.bounding_box();
            int min_overlap = Math.Min(height, box.height());
            min_overlap = (int)(min_overlap * kMarginOverlapFraction + 0.5);
            int y_overlap = Math.Min(y_top, box.top()) - Math.Max(y_bottom, box.bottom());
            if (y_overlap < min_overlap)
            {
                continue;
            }
            // Must be going the right way.
            int x_edge = right_to_left ? box.right() : box.left();
            if ((x_edge < x) != right_to_left)
            {
                continue;
            }
            // If we have gone past x_limit, then x_limit will do.
            if ((x_edge < x_limit) == right_to_left)
            {
                break;
            }
            // It reduces x limit, so save the new one.
            x_limit = x_edge;
        }
        return x_limit;
    }

    // ASSERT_HOST. Throws the same kind of error as the upstream assert.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("ColPartitionGrid: ASSERT_HOST failed.");
        }
    }
}
