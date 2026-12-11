// Port of Tesseract 5.5.5 src/textord/colpartition.cpp, part 2 (M4.9): the spacing smoothing, the
// block construction from partitions (LineSpacingBlocks, MakeBlock, MakeVerticalTextBlock,
// MoveBlobsToBlock), the working-set entry (AddToWorkingSet), the edge runs of a block outline
// (LeftEdgeRun, RightEdgeRun) and the partner refinement (RefinePartners and its helpers).
//
// Not ported: debug output (tprintf, Print, every textord_debug_* branch and the
// TabFind::WithinTestRegion checks that only print), and the ScrollView boxes.
//
// Notes on fidelity:
// - ColPartition_IT is passed by pointer upstream and by reference here: the callee moves the
//   caller's iterator, as in C++. Upstream copies (ColPartition_IT x(y), and the by-value
//   parameter of MedianSpacing) are Clone() calls, and upstream assignments of iterators
//   (sum_it = start_it, start_it = end_it) assign a clone.
// - RefinePartners reaches ColPartitionGrid only through BestMergeCandidate, RemoveBBox and
//   InsertBBox; the grid itself is the M4.10 placeholder, so these paths throw until M4.10.
// - The C++ int16 coordinates are short here; the narrowing is explicit.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using ColPartition_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_CLIST = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using WorkingPartSet_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>.Iterator;
using WorkingPartSet_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>;

namespace Tesseract.Textord;

internal sealed partial class ColPartition
{
    // colpartition.cpp: SpacingNeighbourhood. The partitions around the one being smoothed.
    private const int PN_ABOVE2 = 0;
    private const int PN_ABOVE1 = 1;
    private const int PN_UPPER = 2;
    private const int PN_LOWER = 3;
    private const int PN_BELOW1 = 4;
    private const int PN_BELOW2 = 5;
    private const int PN_COUNT = 6;

    // colpartition.cpp: ColPartition::LineSpacingBlocks.
    internal static void LineSpacingBlocks(ICOORD bleft, ICOORD tright, int resolution,
                                           ColPartition_LIST block_parts, ColPartition_LIST used_parts,
                                           BLOCK_LIST completed_blocks, TO_BLOCK_LIST to_blocks)
    {
        int page_height = tright.y() - bleft.y();
        ColPartition_IT it = new ColPartition_IT(block_parts);
        int part_count = 0;
        int max_line_height = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            AssertHost(!part.boxes().Empty());
            STATS side_steps = new STATS(0, part.bounding_box().height() - 1);
            if (part.bounding_box().height() > max_line_height)
            {
                max_line_height = part.bounding_box().height();
            }
            BLOBNBOX_C_IT blob_it = new BLOBNBOX_C_IT(part.boxes());
            int prev_bottom = blob_it.Data().bounding_box().bottom();
            for (blob_it.Forward(); !blob_it.AtFirst(); blob_it.Forward())
            {
                BLOBNBOX blob = blob_it.Data();
                int bottom = blob.bounding_box().bottom();
                int step = bottom - prev_bottom;
                if (step < 0)
                {
                    step = -step;
                }
                side_steps.add(step, 1);
                prev_bottom = bottom;
            }
            part.set_side_step((int)(side_steps.median() + 0.5));
            if (!it.AtLast())
            {
                ColPartition next_part = it.DataRelative(1);
                part.set_bottom_spacing(part.median_bottom() - next_part.median_bottom());
                part.set_top_spacing(part.median_top() - next_part.median_top());
            }
            else
            {
                part.set_bottom_spacing(page_height);
                part.set_top_spacing(page_height);
            }
            ++part_count;
        }
        if (part_count == 0)
        {
            return;
        }
        SmoothSpacings(resolution, page_height, block_parts);
        BLOCK_IT block_it = new BLOCK_IT(completed_blocks);
        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
        ColPartition_LIST spacing_parts = new ColPartition_LIST();
        ColPartition_IT sp_block_it = new ColPartition_IT(spacing_parts);
        int same_block_threshold = (int)(max_line_height * kMaxSameBlockLineSpacing);
        for (it.MarkCyclePt(); !it.Empty();)
        {
            ColPartition part = it.Extract()!;
            sp_block_it.AddToEnd(part);
            it.Forward();
            if (it.Empty() || part.bottom_spacing() > same_block_threshold ||
                !part.SpacingsEqual(it.Data(), resolution))
            {
                if (!it.Empty() && part.bottom_spacing() <= same_block_threshold)
                {
                    ColPartition next_part = it.Data();
                    ColPartition? third_part = it.AtLast() ? null : it.DataRelative(1);
                    if (part.SizesSimilar(next_part) &&
                        next_part.median_height() * kMaxSameBlockLineSpacing > part.bottom_spacing() &&
                        part.median_height() * kMaxSameBlockLineSpacing > part.top_spacing())
                    {
                        if (third_part == null || !next_part.SizesSimilar(third_part) ||
                            third_part.median_height() * kMaxSameBlockLineSpacing <= next_part.bottom_spacing() ||
                            next_part.median_height() * kMaxSameBlockLineSpacing <= next_part.top_spacing() ||
                            next_part.bottom_spacing() > part.bottom_spacing())
                        {
                            sp_block_it.AddToEnd(it.Extract()!);
                            it.Forward();
                        }
                    }
                }
                TO_BLOCK? to_block = MakeBlock(bleft, tright, spacing_parts, used_parts);
                if (to_block != null)
                {
                    to_block_it.AddToEnd(to_block);
                    block_it.AddToEnd(to_block.block!);
                }
                sp_block_it.SetToList(spacing_parts);
            }
        }
    }

    // colpartition.cpp: ClipCoord.
    private static void ClipCoord(ICOORD bleft, ICOORD tright, ref ICOORD pos)
    {
        if (pos.x() < bleft.x())
        {
            pos.set_x(bleft.x());
        }
        if (pos.x() > tright.x())
        {
            pos.set_x(tright.x());
        }
        if (pos.y() < bleft.y())
        {
            pos.set_y(bleft.y());
        }
        if (pos.y() > tright.y())
        {
            pos.set_y(tright.y());
        }
    }

    // colpartition.cpp: UpdateRange (ccutil/helpers.h) for an int x and int bounds.
    private static void UpdateRangeInt(int x, ref int lower_bound, ref int upper_bound)
    {
        if (x < lower_bound)
        {
            lower_bound = x;
        }
        if (x > upper_bound)
        {
            upper_bound = x;
        }
    }

    // colpartition.cpp: MoveBlobsToBlock.
    private static TO_BLOCK? MoveBlobsToBlock(bool vertical_text, int line_spacing, BLOCK block,
                                              ColPartition_LIST block_parts, ColPartition_LIST used_parts)
    {
        TBOX block_box = block.pdblk.bounding_box();
        STATS sizes = new STATS(0, Math.Max(block_box.width(), block_box.height()) - 1);
        bool text_type = block.pdblk.poly_block()!.IsText();
        ColPartition_IT it = new ColPartition_IT(block_parts);
        TO_BLOCK to_block = new TO_BLOCK(block);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(to_block.blobs);
        ColPartition_IT used_it = new ColPartition_IT(used_parts);
        for (it.MoveToFirst(); !it.Empty(); it.Forward())
        {
            ColPartition part = it.Extract()!;
            for (BLOBNBOX_C_IT bb_it = new BLOBNBOX_C_IT(part.boxes()); !bb_it.Empty(); bb_it.Forward())
            {
                BLOBNBOX bblob = bb_it.Extract()!;
                AssertHost(bblob.owner() == part);
                AssertHost(!text_type || bblob.region_type() >= BlobRegionType.BRT_UNKNOWN);
                C_OUTLINE_LIST outlines = bblob.cblob()!.out_list();
                C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outlines);
                AssertHost(!text_type || ol_it.Data().pathlength() > 0);
                if (vertical_text)
                {
                    sizes.add(bblob.bounding_box().width(), 1);
                }
                else
                {
                    sizes.add(bblob.bounding_box().height(), 1);
                }
                blob_it.AddAfterThenMove(bblob);
            }
            used_it.AddToEnd(part);
        }
        if (text_type && blob_it.Empty())
        {
            return null;
        }
        to_block.line_size = (float)sizes.median();
        if (vertical_text)
        {
            int block_width = block.pdblk.bounding_box().width();
            if (block_width < line_spacing)
            {
                line_spacing = block_width;
            }
            to_block.line_spacing = line_spacing;
            to_block.max_blob_size = block_width + 1;
        }
        else
        {
            int block_height = block.pdblk.bounding_box().height();
            if (block_height < line_spacing)
            {
                line_spacing = block_height;
            }
            to_block.line_spacing = line_spacing;
            to_block.max_blob_size = block_height + 1;
        }
        return to_block;
    }

    // colpartition.cpp: ColPartition::MakeBlock.
    internal static TO_BLOCK? MakeBlock(ICOORD bleft, ICOORD tright, ColPartition_LIST block_parts,
                                        ColPartition_LIST used_parts)
    {
        if (block_parts.Empty())
        {
            return null;
        }
        block_parts.Sort(SortByBBox);
        ColPartition_IT it = new ColPartition_IT(block_parts);
        ColPartition part = it.Data();
        PolyBlockType type = part.type();
        if (type == PolyBlockType.PT_VERTICAL_TEXT)
        {
            return MakeVerticalTextBlock(block_parts, used_parts);
        }
        int line_spacing = part.bottom_spacing();
        if (line_spacing < part.median_height())
        {
            line_spacing = part.bounding_box().height();
        }
        ICOORDELT_LIST vertices = new ICOORDELT_LIST();
        ICOORDELT_IT vert_it = new ICOORDELT_IT(vertices);
        ICOORD start = new ICOORD(0, 0);
        ICOORD end = new ICOORD(0, 0);
        int min_x = int.MaxValue;
        int max_x = -int.MaxValue;
        int min_y = int.MaxValue;
        int max_y = -int.MaxValue;
        int iteration = 0;
        do
        {
            if (iteration == 0)
            {
                LeftEdgeRun(it, ref start, ref end);
            }
            else
            {
                RightEdgeRun(it, ref start, ref end);
            }
            ClipCoord(bleft, tright, ref start);
            ClipCoord(bleft, tright, ref end);
            vert_it.AddAfterThenMove(new ICOORDELT(start));
            vert_it.AddAfterThenMove(new ICOORDELT(end));
            UpdateRangeInt(start.x(), ref min_x, ref max_x);
            UpdateRangeInt(end.x(), ref min_x, ref max_x);
            UpdateRangeInt(start.y(), ref min_y, ref max_y);
            UpdateRangeInt(end.y(), ref min_y, ref max_y);
            if ((iteration == 0 && it.AtFirst()) || (iteration == 1 && it.AtLast()))
            {
                ++iteration;
                it.MoveToLast();
            }
        }
        while (iteration < 2);
        BLOCK block = new BLOCK("", true, 0, 0, (short)min_x, (short)min_y, (short)max_x, (short)max_y);
        block.pdblk.set_poly_block(new POLY_BLOCK(vertices, type));
        return MoveBlobsToBlock(false, line_spacing, block, block_parts, used_parts);
    }

    // colpartition.cpp: ColPartition::MakeVerticalTextBlock.
    internal static TO_BLOCK? MakeVerticalTextBlock(ColPartition_LIST block_parts, ColPartition_LIST used_parts)
    {
        if (block_parts.Empty())
        {
            return null;
        }
        ColPartition_IT it = new ColPartition_IT(block_parts);
        ColPartition part = it.Data();
        TBOX block_box = part.bounding_box();
        int line_spacing = block_box.width();
        PolyBlockType type = it.Data().type();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            block_box += it.Data().bounding_box();
        }
        BLOCK block = new BLOCK("", true, 0, 0, block_box.left(), block_box.bottom(), block_box.right(),
                                block_box.top());
        block.pdblk.set_poly_block(new POLY_BLOCK(block_box, type));
        return MoveBlobsToBlock(true, line_spacing, block, block_parts, used_parts);
    }

    // colpartition.cpp: ColPartition::AddToWorkingSet.
    internal void AddToWorkingSet(ICOORD bleft, ICOORD tright, int resolution, ColPartition_LIST used_parts,
                                  WorkingPartSet_LIST working_sets)
    {
        if (block_owned_)
        {
            return;
        }
        block_owned_ = true;
        WorkingPartSet_IT it = new WorkingPartSet_IT(working_sets);
        ColPartition? partner = SingletonPartner(true);
        if (partner != null && partner.working_set_ != null)
        {
            working_set_ = partner.working_set_;
            working_set_.AddPartition(this);
            return;
        }
        WorkingPartSet? work_set = null;
        it.MoveToFirst();
        int col_index = 0;
        for (it.MarkCyclePt(); !it.CycledList() && col_index != first_column_; it.Forward(), ++col_index)
        {
        }
        AssertHost(!it.CycledList());
        work_set = it.Data();
        if (!it.CycledList() && last_column_ != first_column_ && !IsPulloutType())
        {
            BLOCK_LIST completed_blocks = new BLOCK_LIST();
            TO_BLOCK_LIST to_blocks = new TO_BLOCK_LIST();
            for (; !it.CycledList() && col_index <= last_column_; it.Forward(), ++col_index)
            {
                WorkingPartSet end_set = it.Data();
                end_set.ExtractCompletedBlocks(bleft, tright, resolution, used_parts, completed_blocks, to_blocks);
            }
            work_set.InsertCompletedBlocks(completed_blocks, to_blocks);
        }
        working_set_ = work_set;
        work_set.AddPartition(this);
    }

    // colpartition.cpp: ColPartition::SmoothSpacings.
    private static void SmoothSpacings(int resolution, int page_height, ColPartition_LIST parts)
    {
        ColPartition?[] neighbourhood = new ColPartition?[PN_COUNT];
        ColPartition_IT it = new ColPartition_IT(parts);
        it.MarkCyclePt();
        int median_space = MedianSpacing(page_height, it.Clone());
        ColPartition_IT start_it = new ColPartition_IT(it);
        ColPartition_IT end_it = new ColPartition_IT(it);
        for (int i = 0; i < PN_COUNT; ++i)
        {
            if (i < PN_UPPER || it.CycledList())
            {
                neighbourhood[i] = null;
            }
            else
            {
                if (i == PN_LOWER)
                {
                    end_it = it.Clone();
                }
                neighbourhood[i] = it.Data();
                it.Forward();
            }
        }
        while (neighbourhood[PN_UPPER] != null)
        {
            if (neighbourhood[PN_LOWER] == null ||
                (!neighbourhood[PN_UPPER]!.SpacingsEqual(neighbourhood[PN_LOWER]!, resolution) &&
                 !OKSpacingBlip(resolution, median_space, neighbourhood, 0) &&
                 (neighbourhood[PN_UPPER - 1] == null || neighbourhood[PN_LOWER - 1] == null ||
                  !OKSpacingBlip(resolution, median_space, neighbourhood, -1) ||
                  !neighbourhood[PN_LOWER]!.SpacingEqual(median_space, resolution)) &&
                 (neighbourhood[PN_UPPER + 1] == null || neighbourhood[PN_LOWER + 1] == null ||
                  !OKSpacingBlip(resolution, median_space, neighbourhood, 1) ||
                  !neighbourhood[PN_UPPER]!.SpacingEqual(median_space, resolution))))
            {
                ColPartition_IT sum_it = new ColPartition_IT(start_it);
                ColPartition last_part = neighbourhood[PN_UPPER]!;
                double total_bottom = 0.0;
                double total_top = 0.0;
                int total_count = 0;
                ColPartition upper = sum_it.Data();
                while (upper != last_part)
                {
                    total_bottom += upper.bottom_spacing();
                    total_top += upper.top_spacing();
                    ++total_count;
                    sum_it.Forward();
                    upper = sum_it.Data();
                }
                if (total_count > 0)
                {
                    int top_spacing = (int)(total_top / total_count + 0.5);
                    int bottom_spacing = (int)(total_bottom / total_count + 0.5);
                    sum_it = start_it.Clone();
                    upper = sum_it.Data();
                    while (upper != last_part)
                    {
                        upper.set_top_spacing(top_spacing);
                        upper.set_bottom_spacing(bottom_spacing);
                        sum_it.Forward();
                        upper = sum_it.Data();
                    }
                }
                start_it = end_it.Clone();
                median_space = MedianSpacing(page_height, end_it.Clone());
            }
            for (int j = 1; j < PN_COUNT; ++j)
            {
                neighbourhood[j - 1] = neighbourhood[j];
            }
            if (it.CycledList())
            {
                neighbourhood[PN_COUNT - 1] = null;
            }
            else
            {
                neighbourhood[PN_COUNT - 1] = it.Data();
                it.Forward();
            }
            end_it.Forward();
        }
    }

    // colpartition.cpp: MedianSpacing. The iterator is taken by value upstream, so the caller passes a clone.
    private static int MedianSpacing(int page_height, ColPartition_IT it)
    {
        STATS stats = new STATS(0, page_height - 1);
        while (!it.CycledList())
        {
            ColPartition part = it.Data();
            it.Forward();
            stats.add(part.bottom_spacing(), 1);
            stats.add(part.top_spacing(), 1);
        }
        return (int)(stats.median() + 0.5);
    }

    // colpartition.cpp: ColPartition::OKSpacingBlip. parts is the neighbourhood, offset shifts it.
    private static bool OKSpacingBlip(int resolution, int median_spacing, ColPartition?[] parts, int offset)
    {
        return parts[PN_UPPER + offset]!.SummedSpacingOK(parts[PN_LOWER + offset]!, median_spacing, resolution) &&
               ((parts[PN_ABOVE1 + offset] != null && parts[PN_ABOVE1 + offset]!.SpacingEqual(median_spacing, resolution)) ||
                (parts[PN_BELOW1 + offset] != null && parts[PN_BELOW1 + offset]!.SpacingEqual(median_spacing, resolution)));
    }

    // colpartition.cpp: ColPartition::SpacingEqual.
    internal bool SpacingEqual(int spacing, int resolution)
    {
        int bottom_error = BottomSpacingMargin(resolution);
        int top_error = TopSpacingMargin(resolution);
        return NearlyEqual(bottom_spacing_, spacing, bottom_error) && NearlyEqual(top_spacing_, spacing, top_error);
    }

    // colpartition.cpp: ColPartition::SpacingsEqual.
    internal bool SpacingsEqual(ColPartition other, int resolution)
    {
        int bottom_error = Math.Max(BottomSpacingMargin(resolution), other.BottomSpacingMargin(resolution));
        int top_error = Math.Max(TopSpacingMargin(resolution), other.TopSpacingMargin(resolution));
        return NearlyEqual(bottom_spacing_, other.bottom_spacing_, bottom_error) &&
               (NearlyEqual(top_spacing_, other.top_spacing_, top_error) ||
                NearlyEqual(top_spacing_ + other.top_spacing_, bottom_spacing_ * 2, bottom_error));
    }

    // colpartition.cpp: ColPartition::SummedSpacingOK.
    internal bool SummedSpacingOK(ColPartition other, int spacing, int resolution)
    {
        int bottom_error = Math.Max(BottomSpacingMargin(resolution), other.BottomSpacingMargin(resolution));
        int top_error = Math.Max(TopSpacingMargin(resolution), other.TopSpacingMargin(resolution));
        int bottom_total = bottom_spacing_ + other.bottom_spacing_;
        int top_total = top_spacing_ + other.top_spacing_;
        return (NearlyEqual(spacing, bottom_total, bottom_error) && NearlyEqual(spacing, top_total, top_error)) ||
               (NearlyEqual(spacing * 2, bottom_total, bottom_error) && NearlyEqual(spacing * 2, top_total, top_error));
    }

    // colpartition.cpp: ColPartition::BottomSpacingMargin.
    internal int BottomSpacingMargin(int resolution)
    {
        return (int)(kMaxSpacingDrift * resolution + 0.5) + side_step_;
    }

    // colpartition.cpp: ColPartition::TopSpacingMargin.
    internal int TopSpacingMargin(int resolution)
    {
        return (int)(kMaxTopSpacingFraction * median_height_ + 0.5) + BottomSpacingMargin(resolution);
    }

    // colpartition.cpp: ColPartition::SizesSimilar.
    internal bool SizesSimilar(ColPartition other)
    {
        return median_height_ <= other.median_height_ * kMaxSizeRatio &&
               other.median_height_ <= median_height_ * kMaxSizeRatio;
    }

    // colpartition.cpp: UpdateLeftMargin.
    private static bool UpdateLeftMargin(ColPartition part, ref int margin_left, ref int margin_right)
    {
        TBOX part_box = part.bounding_box();
        int top = part_box.top();
        int bottom = part_box.bottom();
        int tl_key = part.SortKey(part.left_margin(), top);
        int tr_key = part.SortKey(part_box.left(), top);
        int bl_key = part.SortKey(part.left_margin(), bottom);
        int br_key = part.SortKey(part_box.left(), bottom);
        int left_key = Math.Max(tl_key, bl_key);
        int right_key = Math.Min(tr_key, br_key);
        if (left_key <= margin_right && right_key >= margin_left)
        {
            margin_right = Math.Min(margin_right, right_key);
            margin_left = Math.Max(margin_left, left_key);
            return true;
        }
        return false;
    }

    // colpartition.cpp: ColPartition::LeftEdgeRun.
    internal static void LeftEdgeRun(ColPartition_IT part_it, ref ICOORD start, ref ICOORD end)
    {
        ColPartition part = part_it.Data();
        ColPartition start_part = part;
        int start_y = part.bounding_box_.top();
        if (!part_it.AtFirst())
        {
            int prev_bottom = part_it.DataRelative(-1).bounding_box_.bottom();
            if (prev_bottom < start_y)
            {
                start_y = prev_bottom;
            }
            else if (prev_bottom > start_y)
            {
                start_y = (start_y + prev_bottom) / 2;
            }
        }
        int end_y = part.bounding_box_.bottom();
        int margin_right = int.MaxValue;
        int margin_left = -int.MaxValue;
        UpdateLeftMargin(part, ref margin_left, ref margin_right);
        do
        {
            part_it.Forward();
            part = part_it.Data();
        }
        while (!part_it.AtFirst() && UpdateLeftMargin(part, ref margin_left, ref margin_right));
        int next_margin_right = int.MaxValue;
        int next_margin_left = -int.MaxValue;
        UpdateLeftMargin(part, ref next_margin_left, ref next_margin_right);
        if (next_margin_left > margin_right)
        {
            ColPartition_IT next_it = new ColPartition_IT(part_it);
            do
            {
                next_it.Forward();
                part = next_it.Data();
            }
            while (!next_it.AtFirst() && UpdateLeftMargin(part, ref next_margin_left, ref next_margin_right));
            do
            {
                part_it.Backward();
                part = part_it.Data();
            }
            while (part != start_part && UpdateLeftMargin(part, ref next_margin_left, ref next_margin_right));
            part_it.Forward();
        }
        part = part_it.DataRelative(-1);
        end_y = part.bounding_box_.bottom();
        if (!part_it.AtFirst() && part_it.Data().bounding_box_.top() < end_y)
        {
            end_y = (end_y + part_it.Data().bounding_box_.top()) / 2;
        }
        start.set_y((short)start_y);
        start.set_x((short)part.XAtY(margin_right, start_y));
        end.set_y((short)end_y);
        end.set_x((short)part.XAtY(margin_right, end_y));
    }

    // colpartition.cpp: UpdateRightMargin.
    private static bool UpdateRightMargin(ColPartition part, ref int margin_left, ref int margin_right)
    {
        TBOX part_box = part.bounding_box();
        int top = part_box.top();
        int bottom = part_box.bottom();
        int tl_key = part.SortKey(part_box.right(), top);
        int tr_key = part.SortKey(part.right_margin(), top);
        int bl_key = part.SortKey(part_box.right(), bottom);
        int br_key = part.SortKey(part.right_margin(), bottom);
        int left_key = Math.Max(tl_key, bl_key);
        int right_key = Math.Min(tr_key, br_key);
        if (left_key <= margin_right && right_key >= margin_left)
        {
            margin_right = Math.Min(margin_right, right_key);
            margin_left = Math.Max(margin_left, left_key);
            return true;
        }
        return false;
    }

    // colpartition.cpp: ColPartition::RightEdgeRun.
    internal static void RightEdgeRun(ColPartition_IT part_it, ref ICOORD start, ref ICOORD end)
    {
        ColPartition part = part_it.Data();
        ColPartition start_part = part;
        int start_y = part.bounding_box_.bottom();
        if (!part_it.AtLast())
        {
            int next_y = part_it.DataRelative(1).bounding_box_.top();
            if (next_y > start_y)
            {
                start_y = next_y;
            }
            else if (next_y < start_y)
            {
                start_y = (start_y + next_y) / 2;
            }
        }
        int end_y = part.bounding_box_.top();
        int margin_right = int.MaxValue;
        int margin_left = -int.MaxValue;
        UpdateRightMargin(part, ref margin_left, ref margin_right);
        do
        {
            part_it.Backward();
            part = part_it.Data();
        }
        while (!part_it.AtLast() && UpdateRightMargin(part, ref margin_left, ref margin_right));
        int next_margin_right = int.MaxValue;
        int next_margin_left = -int.MaxValue;
        UpdateRightMargin(part, ref next_margin_left, ref next_margin_right);
        if (next_margin_right < margin_left)
        {
            ColPartition_IT next_it = new ColPartition_IT(part_it);
            do
            {
                next_it.Backward();
                part = next_it.Data();
            }
            while (!next_it.AtLast() && UpdateRightMargin(part, ref next_margin_left, ref next_margin_right));
            do
            {
                part_it.Forward();
                part = part_it.Data();
            }
            while (part != start_part && UpdateRightMargin(part, ref next_margin_left, ref next_margin_right));
            part_it.Backward();
        }
        part = part_it.DataRelative(1);
        end_y = part.bounding_box().top();
        if (!part_it.AtLast() && part_it.Data().bounding_box_.bottom() > end_y)
        {
            end_y = (end_y + part_it.Data().bounding_box_.bottom()) / 2;
        }
        start.set_y((short)start_y);
        start.set_x((short)part.XAtY(margin_left, start_y));
        end.set_y((short)end_y);
        end.set_x((short)part.XAtY(margin_left, end_y));
    }

    // colpartition.cpp: ColPartition::RefinePartners.
    internal void RefinePartners(PolyBlockType type, bool get_desperate, ColPartitionGrid grid)
    {
        if (TypesSimilar(type_, type))
        {
            RefinePartnersInternal(true, get_desperate, grid);
            RefinePartnersInternal(false, get_desperate, grid);
        }
        else if (type == PolyBlockType.PT_COUNT)
        {
            RefinePartnersByType(true, upper_partners_);
            RefinePartnersByType(false, lower_partners_);
            if (!upper_partners_.Empty() && !upper_partners_.Singleton())
            {
                RefinePartnersByOverlap(true, upper_partners_);
            }
            if (!lower_partners_.Empty() && !lower_partners_.Singleton())
            {
                RefinePartnersByOverlap(false, lower_partners_);
            }
        }
    }

    // colpartition.cpp: ColPartition::RefinePartnersInternal.
    private void RefinePartnersInternal(bool upper, bool get_desperate, ColPartitionGrid grid)
    {
        ColPartition_CLIST partners = upper ? upper_partners_ : lower_partners_;
        if (!partners.Empty() && !partners.Singleton())
        {
            RefinePartnersByType(upper, partners);
            if (!partners.Empty() && !partners.Singleton())
            {
                RefinePartnerShortcuts(upper, partners);
                if (!partners.Empty() && !partners.Singleton())
                {
                    if (TypesSimilar(type_, PolyBlockType.PT_FLOWING_TEXT) && get_desperate)
                    {
                        RefineTextPartnersByMerge(upper, false, partners, grid);
                        if (!partners.Empty() && !partners.Singleton())
                        {
                            RefineTextPartnersByMerge(upper, true, partners, grid);
                        }
                    }
                    if (!partners.Empty() && !partners.Singleton())
                    {
                        RefinePartnersByOverlap(upper, partners);
                    }
                }
            }
        }
    }

    // colpartition.cpp: ColPartition::RefinePartnersByType.
    private void RefinePartnersByType(bool upper, ColPartition_CLIST partners)
    {
        ColPartition_C_IT it = new ColPartition_C_IT(partners);
        if (!IsImageType() && !IsLineType() && type() != PolyBlockType.PT_TABLE)
        {
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                ColPartition partner = it.Data();
                if (!TypesSimilar(type_, partner.type_))
                {
                    partner.RemovePartner(!upper, this);
                    it.Extract();
                }
            }
        }
        else
        {
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                ColPartition partner = it.Data();
                if (partner.blob_type() != BlobRegionType.BRT_POLYIMAGE || blob_type() != BlobRegionType.BRT_POLYIMAGE)
                {
                    partner.RemovePartner(!upper, this);
                    it.Extract();
                }
            }
        }
    }

    // colpartition.cpp: ColPartition::RefinePartnerShortcuts.
    private void RefinePartnerShortcuts(bool upper, ColPartition_CLIST partners)
    {
        bool done_any;
        do
        {
            done_any = false;
            ColPartition_C_IT it = new ColPartition_C_IT(partners);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                ColPartition a = it.Data();
                ColPartition_C_IT it1 = new ColPartition_C_IT(upper ? a.upper_partners_ : a.lower_partners_);
                for (it1.MarkCyclePt(); !it1.CycledList(); it1.Forward())
                {
                    ColPartition b1 = it1.Data();
                    if (b1 == this)
                    {
                        done_any = true;
                        it.Extract();
                        a.RemovePartner(!upper, this);
                        break;
                    }
                    ColPartition_C_IT it2 = new ColPartition_C_IT(partners);
                    for (it2.MarkCyclePt(); !it2.CycledList(); it2.Forward())
                    {
                        ColPartition b2 = it2.Data();
                        if (b1 == b2)
                        {
                            it2.Extract();
                            b2.RemovePartner(!upper, this);
                            done_any = true;
                            break;
                        }
                    }
                    if (done_any)
                    {
                        break;
                    }
                }
                if (done_any)
                {
                    break;
                }
            }
        }
        while (done_any && !partners.Empty() && !partners.Singleton());
    }

    // colpartition.cpp: ColPartition::RefineTextPartnersByMerge.
    private void RefineTextPartnersByMerge(bool upper, bool desperate, ColPartition_CLIST partners,
                                           ColPartitionGrid grid)
    {
        while (!partners.Empty() && !partners.Singleton())
        {
            ColPartition_C_IT it = new ColPartition_C_IT(partners);
            ColPartition part = it.Data();
            ColPartition_CLIST candidates = new ColPartition_CLIST();
            ColPartition_C_IT cand_it = new ColPartition_C_IT(candidates);
            for (it.Forward(); !it.AtFirst(); it.Forward())
            {
                ColPartition candidate = it.Data();
                if (part.first_column_ == candidate.last_column_ && part.last_column_ == candidate.first_column_)
                {
                    cand_it.AddAfterThenMove(it.Data());
                }
            }
            ColPartition? candidate_part = grid.BestMergeCandidate(part, candidates, false, null, out int overlap_increase);
            if (candidate_part != null && (overlap_increase <= 0 || desperate))
            {
                grid.RemoveBBox(candidate_part);
                grid.RemoveBBox(part);
                part.Absorb(candidate_part, null);
                grid.InsertBBox(true, true, part);
                if (overlap_increase > 0)
                {
                    part.desperately_merged_ = true;
                }
            }
            else
            {
                break;
            }
        }
    }

    // colpartition.cpp: ColPartition::RefinePartnersByOverlap.
    private void RefinePartnersByOverlap(bool upper, ColPartition_CLIST partners)
    {
        ColPartition_C_IT it = new ColPartition_C_IT(partners);
        ColPartition best_partner = it.Data();
        int best_overlap = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition partner = it.Data();
            int overlap = Math.Min(bounding_box_.right(), partner.bounding_box_.right()) -
                          Math.Max(bounding_box_.left(), partner.bounding_box_.left());
            if (overlap > best_overlap)
            {
                best_overlap = overlap;
                best_partner = partner;
            }
        }
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition partner = it.Data();
            if (partner != best_partner)
            {
                partner.RemovePartner(!upper, this);
                it.Extract();
            }
        }
    }

    // colpartition.cpp: ColPartition::ThisPartitionBetter.
    private bool ThisPartitionBetter(BLOBNBOX bbox, ColPartition other)
    {
        TBOX box = bbox.bounding_box();
        int left = box.left();
        int right = box.right();
        if (left < left_margin_ || right > right_margin_)
        {
            return false;
        }
        if (left < other.left_margin_ || right > other.right_margin_)
        {
            return true;
        }
        int top = box.top();
        int bottom = box.bottom();
        int this_overlap = Math.Min(top, median_top_) - Math.Max(bottom, median_bottom_);
        int other_overlap = Math.Min(top, other.median_top_) - Math.Max(bottom, other.median_bottom_);
        int this_miss = median_top_ - median_bottom_ - this_overlap;
        int other_miss = other.median_top_ - other.median_bottom_ - other_overlap;
        if (this_miss < other_miss)
        {
            return true;
        }
        if (this_miss > other_miss)
        {
            return false;
        }
        if (this_overlap > other_overlap)
        {
            return true;
        }
        if (this_overlap < other_overlap)
        {
            return false;
        }
        return median_top_ >= other.median_top_;
    }
}
