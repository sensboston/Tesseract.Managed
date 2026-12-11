// Port of Tesseract 5.5.5 src/textord/colpartitionset.{h,cpp} (M4.11).
//
// Not ported:
// - DisplayColumnEdges (ScrollView, GRAPHICS_DISABLED build does not compile it upstream).
// - Print (tprintf debug output). The debug branches of AddToColumnSetsIfUnique and
//   CompatibleColumns are dropped with it; their TabFind::WithinTestRegion checks are constant false.
// - GetColumnBoxes was added in M4.13, with ColSegment (TableFind.cs).
// - The destructor: C# uses the garbage collector, so the delete calls upstream are dropped.
//   The rejected candidate is simply not added to the list.

using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using ColSegment_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.ColSegment>.Iterator;
using ColSegment_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.ColSegment>;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using WorkingPartSet_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>.Iterator;
using WorkingPartSet_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.WorkingPartSet>;
using PartSetVector = System.Collections.Generic.List<Tesseract.Textord.ColPartitionSet>;

namespace Tesseract.Textord;

// colpartitionset.cpp: kMinColumnWidth.
internal sealed class ColPartitionSet : IntrusiveForwardList<ColPartitionSet>.Link
{
    // colpartitionset.cpp: kMinColumnWidth. Minimum column width in inches for a noise test.
    private const double kMinColumnWidth = 2.0 / 3;

    private ColPartition_LIST parts_ = new ColPartition_LIST();
    private int good_column_count_;
    private int good_coverage_;
    private int bad_coverage_;
    private TBOX bounding_box_ = new TBOX();

    // colpartitionset.cpp: ColPartitionSet::ColPartitionSet() = default.
    internal ColPartitionSet()
    {
    }

    // colpartitionset.cpp: ColPartitionSet::ColPartitionSet(ColPartition_LIST*).
    internal ColPartitionSet(ColPartition_LIST partitions)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        it.AddListAfter(partitions);
        ComputeCoverage();
    }

    // colpartitionset.cpp: ColPartitionSet::ColPartitionSet(ColPartition*).
    internal ColPartitionSet(ColPartition partition)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        it.AddAfterThenMove(partition);
        ComputeCoverage();
    }

    // colpartitionset.cpp: ColPartitionSet::GetColumnBoxes.
    // Return the bounding boxes of columns at the given y-range.
    internal void GetColumnBoxes(int y_bottom, int y_top, ColSegment_LIST segments)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        ColSegment_IT col_it = new ColSegment_IT(segments);
        col_it.MoveToLast();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            ICOORD bot_left = new ICOORD((short)part.LeftAtY(y_top), (short)y_bottom);
            ICOORD top_right = new ICOORD((short)part.RightAtY(y_bottom), (short)y_top);
            ColSegment col_seg = new ColSegment();
            col_seg.InsertBox(new TBOX(bot_left, top_right));
            col_it.AddAfterThenMove(col_seg);
        }
    }

    // colpartitionset.h: ColPartitionSet::bounding_box.
    internal TBOX bounding_box()
    {
        return bounding_box_;
    }

    // colpartitionset.h: ColPartitionSet::Empty.
    internal bool Empty()
    {
        return parts_.Empty();
    }

    // colpartitionset.h: ColPartitionSet::ColumnCount.
    internal int ColumnCount()
    {
        return parts_.Length();
    }

    // colpartitionset.cpp: ColPartitionSet::GoodColumnCount.
    internal int GoodColumnCount()
    {
        int num_good_cols = 0;
        ColPartition_IT it = new ColPartition_IT(parts_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            if (it.Data().good_width())
            {
                ++num_good_cols;
            }
        }
        return num_good_cols;
    }

    // colpartitionset.cpp: ColPartitionSet::GetColumnByIndex.
    internal ColPartition? GetColumnByIndex(int index)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        it.MarkCyclePt();
        for (int i = 0; i < index && !it.CycledList(); ++i, it.Forward())
        {
        }
        if (it.CycledList())
        {
            return null;
        }
        return it.Data();
    }

    // colpartitionset.cpp: ColPartitionSet::ColumnContaining.
    // NoInlining | AggressiveOptimization: on .NET 10, inlined into the PGO-optimized
    // FindPartitionMargins and GridFindMargins (OSR loops) it intermittently returned a different
    // column (about 1 process in 4 in ColPartitionGridDifferentialTests). Same JIT problem as
    // SpanningType below, where NoInlining alone was not enough on some Linux runners (the method's
    // own Tier1 PGO code was also wrong); see the comment there. Remove only after many separate
    // green runs.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining |
                                                System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal ColPartition? ColumnContaining(int x, int y)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            if (part.ColumnContains(x, y))
            {
                return part;
            }
        }
        return null;
    }

    // colpartitionset.cpp: ColPartitionSet::RelinquishParts.
    internal void RelinquishParts()
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        while (!it.Empty())
        {
            it.Extract();
            it.Forward();
        }
    }

    // colpartitionset.cpp: ColPartitionSet::ImproveColumnCandidate.
    internal void ImproveColumnCandidate(WidthCallback cb, PartSetVector src_sets)
    {
        int set_size = src_sets.Count;
        for (int i = 0; i < set_size; ++i)
        {
            ColPartitionSet? column_set = src_sets[i];
            if (column_set == null)
            {
                continue;
            }
            ColPartition_IT part_it = new ColPartition_IT(parts_);
            AssertHost(!part_it.Empty());
            int prev_right = int.MinValue;
            part_it.MarkCyclePt();
            ColPartition_IT col_it = new ColPartition_IT(column_set.parts_);
            for (col_it.MarkCyclePt(); !col_it.CycledList(); col_it.Forward())
            {
                ColPartition col_part = col_it.Data();
                if (col_part.blob_type() < BlobRegionType.BRT_UNKNOWN)
                {
                    continue;
                }
                int col_left = col_part.left_key();
                int col_right = col_part.right_key();
                ColPartition part = part_it.Data();
                while (!part_it.AtLast() && part.right_key() < col_left)
                {
                    prev_right = part.right_key();
                    part_it.Forward();
                    part = part_it.Data();
                }
                int part_left = part.left_key();
                int part_right = part.right_key();
                if (part_right < col_left || col_right < part_left)
                {
                    AddPartition(col_part.ShallowCopy(), part_it);
                    continue;
                }
                bool part_width_ok = cb(part.KeyWidth(part_left, part_right));
                if (col_left < part_left && col_left > prev_right)
                {
                    int col_box_left = col_part.BoxLeftKey();
                    bool tab_width_ok = cb(part.KeyWidth(col_left, part_right));
                    bool box_width_ok = cb(part.KeyWidth(col_box_left, part_right));
                    if (tab_width_ok || !part_width_ok)
                    {
                        part.CopyLeftTab(col_part, false);
                        part.SetColumnGoodness(cb);
                    }
                    else if (col_box_left < part_left && box_width_ok)
                    {
                        part.CopyLeftTab(col_part, true);
                        part.SetColumnGoodness(cb);
                    }
                    part_left = part.left_key();
                }
                if (col_right > part_right &&
                    (part_it.AtLast() || part_it.DataRelative(1).left_key() > col_right))
                {
                    int col_box_right = col_part.BoxRightKey();
                    bool tab_width_ok = cb(part.KeyWidth(part_left, col_right));
                    bool box_width_ok = cb(part.KeyWidth(part_left, col_box_right));
                    if (tab_width_ok || !part_width_ok)
                    {
                        part.CopyRightTab(col_part, false);
                        part.SetColumnGoodness(cb);
                    }
                    else if (col_box_right > part_right && (box_width_ok || !part_width_ok))
                    {
                        part.CopyRightTab(col_part, true);
                        part.SetColumnGoodness(cb);
                    }
                }
            }
        }
        ComputeCoverage();
    }

    // colpartitionset.cpp: ColPartitionSet::AddToColumnSetsIfUnique.
    // The rejected candidate is dropped (upstream deletes it).
    internal void AddToColumnSetsIfUnique(PartSetVector column_sets, WidthCallback cb)
    {
        if (!LegalColumnCandidate())
        {
            return;
        }
        for (int i = 0; i < column_sets.Count; ++i)
        {
            ColPartitionSet columns = column_sets[i];
            bool better = good_coverage_ > columns.good_coverage_;
            if (good_coverage_ == columns.good_coverage_)
            {
                better = good_column_count_ > columns.good_column_count_;
                if (good_column_count_ == columns.good_column_count_)
                {
                    better = bad_coverage_ > columns.bad_coverage_;
                }
            }
            if (better)
            {
                column_sets.Insert(i, this);
                return;
            }
            if (columns.CompatibleColumns(this, cb))
            {
                return;
            }
        }
        column_sets.Add(this);
    }

    // colpartitionset.cpp: ColPartitionSet::CompatibleColumns. The debug flag is dropped.
    internal bool CompatibleColumns(ColPartitionSet other, WidthCallback cb)
    {
        if (other.parts_.Empty())
        {
            return true;
        }
        ColPartition_IT it = new ColPartition_IT(other.parts_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            if (part.blob_type() < BlobRegionType.BRT_UNKNOWN)
            {
                continue;
            }
            int y = part.MidY();
            int left = part.bounding_box().left();
            int right = part.bounding_box().right();
            ColPartition? left_col = ColumnContaining(left, y);
            ColPartition? right_col = ColumnContaining(right, y);
            if (right_col == null || left_col == null)
            {
                return false;
            }
            if (right_col != left_col && cb(right - left))
            {
                return false;
            }
            ColPartition_IT it2 = it.Clone();
            while (!it2.AtLast())
            {
                it2.Forward();
                ColPartition next_part = it2.Data();
                if (!BLOBNBOX.IsTextType(next_part.blob_type()))
                {
                    continue;
                }
                int next_left = next_part.bounding_box().left();
                if (next_left == right)
                {
                    break;
                }
                ColPartition? next_left_col = ColumnContaining(next_left, y);
                if (right_col == next_left_col)
                {
                    if (part.good_width() && next_part.good_width())
                    {
                        return false;
                    }
                }
                break;
            }
        }
        return true;
    }

    // colpartitionset.cpp: ColPartitionSet::UnmatchedWidth.
    internal int UnmatchedWidth(ColPartitionSet part_set)
    {
        int total_width = 0;
        ColPartition_IT it = new ColPartition_IT(part_set.parts_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            if (!BLOBNBOX.IsTextType(part.blob_type()))
            {
                continue;
            }
            int y = part.MidY();
            BLOBNBOX_C_IT box_it = new BLOBNBOX_C_IT(part.boxes());
            for (box_it.MarkCyclePt(); !box_it.CycledList(); box_it.Forward())
            {
                // Upstream reads the box of the partition iterator here, not of box_it. Kept as it is.
                TBOX box = it.Data().bounding_box();
                int x = (box.left() + box.right()) / 2;
                ColPartition? col = ColumnContaining(x, y);
                if (col == null)
                {
                    total_width += box.width();
                }
            }
        }
        return total_width;
    }

    // colpartitionset.cpp: ColPartitionSet::LegalColumnCandidate.
    internal bool LegalColumnCandidate()
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        if (it.Empty())
        {
            return false;
        }
        bool any_text_parts = false;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            if (BLOBNBOX.IsTextType(part.blob_type()))
            {
                if (!part.IsLegal())
                {
                    return false;
                }
                any_text_parts = true;
            }
            if (!it.AtLast())
            {
                ColPartition next_part = it.DataRelative(1);
                if (next_part.left_key() < part.right_key())
                {
                    return false;
                }
            }
        }
        return any_text_parts;
    }

    // colpartitionset.cpp: ColPartitionSet::Copy.
    internal ColPartitionSet? Copy(bool good_only)
    {
        ColPartition_LIST copy_parts = new ColPartition_LIST();
        ColPartition_IT src_it = new ColPartition_IT(parts_);
        ColPartition_IT dest_it = new ColPartition_IT(copy_parts);
        for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
        {
            ColPartition part = src_it.Data();
            if (BLOBNBOX.IsTextType(part.blob_type()) &&
                (!good_only || part.good_width() || part.good_column()))
            {
                dest_it.AddAfterThenMove(part.ShallowCopy());
            }
        }
        if (dest_it.Empty())
        {
            return null;
        }
        return new ColPartitionSet(copy_parts);
    }

    // colpartitionset.cpp: ColPartitionSet::SpanningType.
    // Compiled fully optimized at once and never inlined, on purpose: on .NET 10 the Tier1 code built
    // with dynamic PGO for this method (standalone, or inlined into a PGO/OSR-compiled caller)
    // sometimes returns a different span type for the same inputs. Seen on some CPUs only (up to 1
    // of 6 processes on some GitHub ubuntu runners, every run with the jit eager settings on
    // Windows); never with TieredPGO=0. NoInlining alone fixed the inlined case only. With both
    // flags: 0 failures in 600 processes. Remove only after re-running that experiment.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining |
                                                System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal ColumnSpanningType SpanningType(int resolution, int left, int right, int height, int y,
                                             int left_margin, int right_margin, out int first_col,
                                             out int last_col, out int first_spanned_col)
    {
        first_col = -1;
        last_col = -1;
        first_spanned_col = -1;
        int margin_columns = 0;
        ColPartition_IT it = new ColPartition_IT(parts_);
        int col_index = 1;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward(), col_index += 2)
        {
            ColPartition part = it.Data();
            if (part.ColumnContains(left, y) || (it.AtFirst() && part.ColumnContains(left + height, y)))
            {
                first_col = col_index;
                if (part.ColumnContains(right, y) || (it.AtLast() && part.ColumnContains(right - height, y)))
                {
                    last_col = col_index;
                    return ColumnSpanningType.CST_FLOWING;
                }
                if (left_margin <= part.LeftAtY(y))
                {
                    first_spanned_col = col_index;
                    margin_columns = 1;
                }
            }
            else if (part.ColumnContains(right, y) || (it.AtLast() && part.ColumnContains(right - height, y)))
            {
                if (first_col < 0)
                {
                    first_col = col_index - 1;
                }
                if (right_margin >= part.RightAtY(y))
                {
                    if (margin_columns == 0)
                    {
                        first_spanned_col = col_index;
                    }
                    ++margin_columns;
                }
                last_col = col_index;
                break;
            }
            else if (left < part.LeftAtY(y) && right > part.RightAtY(y))
            {
                if (first_col < 0)
                {
                    first_col = col_index - 1;
                }
                if (margin_columns == 0)
                {
                    first_spanned_col = col_index;
                }
                last_col = col_index;
            }
            else if (right < part.LeftAtY(y))
            {
                last_col = col_index - 1;
                if (first_col < 0)
                {
                    first_col = col_index - 1;
                }
                break;
            }
        }
        if (first_col < 0)
        {
            first_col = col_index - 1;
        }
        if (last_col < 0)
        {
            last_col = col_index - 1;
        }
        AssertHost(first_col >= 0 && last_col >= 0);
        AssertHost(first_col <= last_col);
        if (first_col == last_col && right - left < kMinColumnWidth * resolution)
        {
            return ColumnSpanningType.CST_NOISE;
        }
        else if (margin_columns <= 1)
        {
            if (margin_columns == 1 && parts_.Singleton())
            {
                return ColumnSpanningType.CST_HEADING;
            }
            return ColumnSpanningType.CST_PULLOUT;
        }
        return ColumnSpanningType.CST_HEADING;
    }

    // colpartitionset.cpp: ColPartitionSet::ChangeWorkColumns.
    internal void ChangeWorkColumns(ICOORD bleft, ICOORD tright, int resolution, ColPartition_LIST used_parts,
                                    WorkingPartSet_LIST working_set_list)
    {
        WorkingPartSet_LIST work_src = new WorkingPartSet_LIST();
        WorkingPartSet_IT src_it = new WorkingPartSet_IT(work_src);
        src_it.AddListAfter(working_set_list);
        src_it.MoveToFirst();
        WorkingPartSet_IT dest_it = new WorkingPartSet_IT(working_set_list);
        BLOCK_LIST completed_blocks = new BLOCK_LIST();
        TO_BLOCK_LIST to_blocks = new TO_BLOCK_LIST();
        WorkingPartSet? first_new_set = null;
        WorkingPartSet? working_set = null;
        ColPartition_IT col_it = new ColPartition_IT(parts_);
        for (col_it.MarkCyclePt(); !col_it.CycledList(); col_it.Forward())
        {
            ColPartition column = col_it.Data();
            while (!src_it.Empty() &&
                   ((working_set = src_it.Data()).column() == null ||
                    working_set.column()!.right_key() <= column.left_key()))
            {
                src_it.Extract();
                working_set.ExtractCompletedBlocks(bleft, tright, resolution, used_parts, completed_blocks,
                                                   to_blocks);
                src_it.Forward();
            }
            working_set = new WorkingPartSet(null);
            dest_it.AddAfterThenMove(working_set);
            if (first_new_set == null)
            {
                first_new_set = working_set;
            }
            working_set = src_it.Empty() ? null : src_it.Data();
            if (working_set != null && working_set.column()!.MatchingColumns(column))
            {
                working_set.set_column(column);
                dest_it.AddAfterThenMove(src_it.Extract()!);
                src_it.Forward();
                first_new_set!.InsertCompletedBlocks(completed_blocks, to_blocks);
                first_new_set = null;
            }
            else
            {
                working_set = new WorkingPartSet(column);
                dest_it.AddAfterThenMove(working_set);
            }
        }
        while (!src_it.Empty())
        {
            working_set = src_it.Extract()!;
            working_set.ExtractCompletedBlocks(bleft, tright, resolution, used_parts, completed_blocks, to_blocks);
            src_it.Forward();
        }
        working_set = new WorkingPartSet(null);
        dest_it.AddAfterThenMove(working_set);
        if (first_new_set == null)
        {
            first_new_set = working_set;
        }
        first_new_set.InsertCompletedBlocks(completed_blocks, to_blocks);
    }

    // colpartitionset.cpp: ColPartitionSet::AccumulateColumnWidthsAndGaps.
    internal void AccumulateColumnWidthsAndGaps(ref int total_width, ref int width_samples, ref int total_gap,
                                                ref int gap_samples)
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            total_width += part.ColumnWidth();
            ++width_samples;
            if (!it.AtLast())
            {
                ColPartition next_part = it.DataRelative(1);
                int part_left = part.right_key();
                int part_right = next_part.left_key();
                int gap = part.KeyWidth(part_left, part_right);
                total_gap += gap;
                ++gap_samples;
            }
        }
    }

    // colpartitionset.cpp: ColPartitionSet::AddPartition.
    private void AddPartition(ColPartition new_part, ColPartition_IT it)
    {
        AddPartitionCoverageAndBox(new_part);
        int new_right = new_part.right_key();
        if (it.Data().left_key() >= new_right)
        {
            it.AddBeforeStayPut(new_part);
        }
        else
        {
            it.AddAfterStayPut(new_part);
        }
    }

    // colpartitionset.cpp: ColPartitionSet::ComputeCoverage.
    private void ComputeCoverage()
    {
        ColPartition_IT it = new ColPartition_IT(parts_);
        good_column_count_ = 0;
        good_coverage_ = 0;
        bad_coverage_ = 0;
        bounding_box_ = new TBOX();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            ColPartition part = it.Data();
            AddPartitionCoverageAndBox(part);
        }
    }

    // colpartitionset.cpp: ColPartitionSet::AddPartitionCoverageAndBox.
    private void AddPartitionCoverageAndBox(ColPartition part)
    {
        bounding_box_ += part.bounding_box();
        int coverage = part.ColumnWidth();
        if (part.good_width())
        {
            good_coverage_ += coverage;
            good_column_count_ += 2;
        }
        else
        {
            if (part.blob_type() < BlobRegionType.BRT_UNKNOWN)
            {
                coverage /= 2;
            }
            if (part.good_column())
            {
                ++good_column_count_;
            }
            bad_coverage_ += coverage;
        }
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("ColPartitionSet: ASSERT_HOST failed.");
        }
    }
}
