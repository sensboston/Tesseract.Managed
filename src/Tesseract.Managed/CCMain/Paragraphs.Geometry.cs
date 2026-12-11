// Port of Tesseract 5.5.5 src/ccmain/paragraphs.cpp: indentation clustering and geometry helpers.
// This file omits debug tables and diagnostics; they do not change paragraph classification.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;

namespace Tesseract.CCMain;

internal static partial class Paragraphs
{
    private sealed class Cluster
    {
        internal int center;
        internal int count;

        // paragraphs.cpp: Cluster::Cluster.
        internal Cluster(int cluster_center, int cluster_count)
        {
            center = cluster_center;
            count = cluster_count;
        }
    }

    private sealed class SimpleClusterer
    {
        private readonly int max_cluster_width_;
        private readonly List<int> values_ = new List<int>();

        // paragraphs.cpp: SimpleClusterer::SimpleClusterer.
        internal SimpleClusterer(int max_cluster_width)
        {
            max_cluster_width_ = max_cluster_width;
        }

        // paragraphs.cpp: SimpleClusterer::Add.
        internal void Add(int value)
        {
            values_.Add(value);
        }

        // paragraphs.cpp: SimpleClusterer::GetClusters.
        internal void GetClusters(List<Cluster> clusters)
        {
            clusters.Clear();
            StdAlgorithms.Sort(CollectionsMarshal.AsSpan(values_));
            int i = 0;
            while (i < values_.Count)
            {
                int original_i = i;
                int lo = values_[i];
                int hi = lo;
                ++i;
                while (i < values_.Count && values_[i] <= unchecked(lo + max_cluster_width_))
                {
                    hi = values_[i];
                    ++i;
                }
                clusters.Add(new Cluster(unchecked(hi + lo) / 2, i - original_i));
            }
        }
    }

    // paragraphs.cpp: ClosestCluster.
    private static int ClosestCluster(List<Cluster> clusters, int value)
    {
        int best_index = 0;
        for (int i = 0; i < clusters.Count; ++i)
        {
            if (Math.Abs(unchecked(value - clusters[i].center)) <
                Math.Abs(unchecked(value - clusters[best_index].center)))
            {
                best_index = i;
            }
        }
        return best_index;
    }

    // paragraphs.cpp: CalculateTabStops.
    private static void CalculateTabStops(List<RowScratchRegisters> rows, int row_start, int row_end,
                                          int tolerance, List<Cluster> left_tabs, List<Cluster> right_tabs)
    {
        if (!AcceptableRowArgs(rows, row_start, row_end, 1))
        {
            return;
        }

        var initial_lefts = new SimpleClusterer(tolerance);
        var initial_rights = new SimpleClusterer(tolerance);
        var initial_left_tabs = new List<Cluster>();
        var initial_right_tabs = new List<Cluster>();
        for (int i = row_start; i < row_end; ++i)
        {
            initial_lefts.Add(rows[i].lindent_);
            initial_rights.Add(rows[i].rindent_);
        }
        initial_lefts.GetClusters(initial_left_tabs);
        initial_rights.GetClusters(initial_right_tabs);

        var lefts = new SimpleClusterer(tolerance);
        var rights = new SimpleClusterer(tolerance);
        int infrequent_enough_to_ignore = 0;
        if (row_end - row_start >= 8)
        {
            infrequent_enough_to_ignore = 1;
        }
        if (row_end - row_start >= 20)
        {
            infrequent_enough_to_ignore = 2;
        }
        for (int i = row_start; i < row_end; ++i)
        {
            int left_index = ClosestCluster(initial_left_tabs, rows[i].lindent_);
            int right_index = ClosestCluster(initial_right_tabs, rows[i].rindent_);
            if (initial_left_tabs[left_index].count > infrequent_enough_to_ignore ||
                initial_right_tabs[right_index].count > infrequent_enough_to_ignore)
            {
                lefts.Add(rows[i].lindent_);
                rights.Add(rows[i].rindent_);
            }
        }
        lefts.GetClusters(left_tabs);
        rights.GetClusters(right_tabs);

        if ((left_tabs.Count == 1 && right_tabs.Count >= 4) ||
            (right_tabs.Count == 1 && left_tabs.Count >= 4))
        {
            for (int i = row_start; i < row_end; ++i)
            {
                int left_index = ClosestCluster(initial_left_tabs, rows[i].lindent_);
                int right_index = ClosestCluster(initial_right_tabs, rows[i].rindent_);
                if (!(initial_left_tabs[left_index].count > infrequent_enough_to_ignore ||
                      initial_right_tabs[right_index].count > infrequent_enough_to_ignore))
                {
                    lefts.Add(rows[i].lindent_);
                    rights.Add(rows[i].rindent_);
                }
            }
        }
        lefts.GetClusters(left_tabs);
        rights.GetClusters(right_tabs);

        if (left_tabs.Count == 3 && right_tabs.Count >= 4)
        {
            int to_prune = -1;
            for (int i = left_tabs.Count - 1; i >= 0; --i)
            {
                if (to_prune < 0 || left_tabs[i].count < left_tabs[to_prune].count)
                {
                    to_prune = i;
                }
            }
            if (to_prune >= 0 && left_tabs[to_prune].count <= infrequent_enough_to_ignore)
            {
                left_tabs.RemoveAt(to_prune);
            }
        }
        if (right_tabs.Count == 3 && left_tabs.Count >= 4)
        {
            int to_prune = -1;
            for (int i = right_tabs.Count - 1; i >= 0; --i)
            {
                if (to_prune < 0 || right_tabs[i].count < right_tabs[to_prune].count)
                {
                    to_prune = i;
                }
            }
            if (to_prune >= 0 && right_tabs[to_prune].count <= infrequent_enough_to_ignore)
            {
                right_tabs.RemoveAt(to_prune);
            }
        }
    }

    // paragraphs.cpp: RecomputeMarginsAndClearHypotheses.
    internal static void RecomputeMarginsAndClearHypotheses(List<RowScratchRegisters> rows, int start,
                                                             int end, int percentile)
    {
        if (!AcceptableRowArgs(rows, start, end, 0))
        {
            return;
        }
        int left_min = rows[start].lmargin_ + rows[start].lindent_;
        int left_max = left_min;
        int right_min = rows[start].rmargin_ + rows[start].rindent_;
        int right_max = right_min;
        for (int i = start; i < end; ++i)
        {
            RowScratchRegisters row = rows[i];
            row.SetUnknown();
            if (row.ri_.num_words == 0)
            {
                continue;
            }
            Helpers.UpdateRange(row.lmargin_ + row.lindent_, ref left_min, ref left_max);
            Helpers.UpdateRange(row.rmargin_ + row.rindent_, ref right_min, ref right_max);
        }
        var lefts = new STATS(left_min, left_max);
        var rights = new STATS(right_min, right_max);
        for (int i = start; i < end; ++i)
        {
            RowScratchRegisters row = rows[i];
            if (row.ri_.num_words == 0)
            {
                continue;
            }
            lefts.add(row.lmargin_ + row.lindent_, 1);
            rights.add(row.rmargin_ + row.rindent_, 1);
        }
        int clipped_percentile = Helpers.ClipToRange(percentile, 0, 100);
        int ignored_left = (int)lefts.ile(clipped_percentile / 100.0);
        int ignored_right = (int)rights.ile(clipped_percentile / 100.0);
        for (int i = start; i < end; ++i)
        {
            RowScratchRegisters row = rows[i];
            int left_delta = ignored_left - row.lmargin_;
            row.lmargin_ += left_delta;
            row.lindent_ -= left_delta;
            int right_delta = ignored_right - row.rmargin_;
            row.rmargin_ += right_delta;
            row.rindent_ -= right_delta;
        }
    }

    // paragraphs.cpp: InterwordSpace.
    internal static int InterwordSpace(List<RowScratchRegisters> rows, int row_start, int row_end)
    {
        if (row_end < row_start + 1)
        {
            return 1;
        }
        int word_height = (rows[row_start].ri_.lword_box.height() + rows[row_end - 1].ri_.lword_box.height()) / 2;
        int word_width = (rows[row_start].ri_.lword_box.width() + rows[row_end - 1].ri_.lword_box.width()) / 2;
        var spacing_widths = new STATS(0, 4 + word_width);
        for (int i = row_start; i < row_end; ++i)
        {
            if (rows[i].ri_.num_words > 1)
            {
                spacing_widths.add(rows[i].ri_.average_interword_space, 1);
            }
        }
        int minimum_reasonable_space = word_height / 3;
        if (minimum_reasonable_space < 2)
        {
            minimum_reasonable_space = 2;
        }
        int median = (int)spacing_widths.median();
        return median > minimum_reasonable_space ? median : minimum_reasonable_space;
    }

    // paragraphs.cpp: FirstWordWouldHaveFit(const RowScratchRegisters&, const RowScratchRegisters&,
    // ParagraphJustification).
    internal static bool FirstWordWouldHaveFit(RowScratchRegisters before, RowScratchRegisters after,
                                               ParagraphJustification justification)
    {
        if (before.ri_.num_words == 0 || after.ri_.num_words == 0)
        {
            return true;
        }
        int available_space = justification == ParagraphJustification.JUSTIFICATION_CENTER
            ? before.lindent_ + before.rindent_
            : before.OffsideIndent(justification);
        available_space -= before.ri_.average_interword_space;
        return before.ri_.ltr
            ? after.ri_.lword_box.width() < available_space
            : after.ri_.rword_box.width() < available_space;
    }

    // paragraphs.cpp: FirstWordWouldHaveFit(const RowScratchRegisters&, const RowScratchRegisters&).
    internal static bool FirstWordWouldHaveFit(RowScratchRegisters before, RowScratchRegisters after)
    {
        if (before.ri_.num_words == 0 || after.ri_.num_words == 0)
        {
            return true;
        }
        int available_space = before.lindent_ > before.rindent_ ? before.lindent_ : before.rindent_;
        available_space -= before.ri_.average_interword_space;
        return before.ri_.ltr
            ? after.ri_.lword_box.width() < available_space
            : after.ri_.rword_box.width() < available_space;
    }

    private sealed class GeometricClassifierState
    {
        internal readonly List<RowScratchRegisters> rows;
        internal readonly int row_start;
        internal readonly int row_end;
        internal readonly bool ltr;
        internal readonly int tolerance;
        internal readonly List<Cluster> left_tabs = new List<Cluster>();
        internal readonly List<Cluster> right_tabs = new List<Cluster>();
        internal ParagraphJustification just = ParagraphJustification.JUSTIFICATION_UNKNOWN;
        internal int margin;
        internal int first_indent;
        internal int body_indent;
        internal int eop_threshold;

        // paragraphs.cpp: GeometricClassifierState::GeometricClassifierState.
        internal GeometricClassifierState(List<RowScratchRegisters> source_rows, int start, int end)
        {
            rows = source_rows;
            row_start = start;
            row_end = end;
            tolerance = InterwordSpace(source_rows, start, end);
            CalculateTabStops(source_rows, start, end, tolerance, left_tabs, right_tabs);
            ltr = source_rows[start].ri_.ltr;
        }

        // paragraphs.cpp: GeometricClassifierState::AssumeLeftJustification.
        internal void AssumeLeftJustification()
        {
            just = ParagraphJustification.JUSTIFICATION_LEFT;
            margin = rows[row_start].lmargin_;
        }

        // paragraphs.cpp: GeometricClassifierState::AssumeRightJustification.
        internal void AssumeRightJustification()
        {
            just = ParagraphJustification.JUSTIFICATION_RIGHT;
            margin = rows[row_start].rmargin_;
        }

        // paragraphs.cpp: GeometricClassifierState::AlignTabs.
        internal List<Cluster> AlignTabs()
        {
            return just == ParagraphJustification.JUSTIFICATION_RIGHT ? right_tabs : left_tabs;
        }

        // paragraphs.cpp: GeometricClassifierState::OffsideTabs.
        internal List<Cluster> OffsideTabs()
        {
            return just == ParagraphJustification.JUSTIFICATION_RIGHT ? left_tabs : right_tabs;
        }

        // paragraphs.cpp: GeometricClassifierState::IsFullRow.
        internal bool IsFullRow(int row)
        {
            return ClosestCluster(left_tabs, rows[row].lindent_) == 0 &&
                   ClosestCluster(right_tabs, rows[row].rindent_) == 0;
        }

        // paragraphs.cpp: GeometricClassifierState::AlignsideTabIndex.
        internal int AlignsideTabIndex(int row)
        {
            return ClosestCluster(AlignTabs(), rows[row].AlignsideIndent(just));
        }

        // paragraphs.cpp: GeometricClassifierState::FirstWordWouldHaveFit.
        internal bool FirstWordWouldHaveFit(int before, int after)
        {
            return Paragraphs.FirstWordWouldHaveFit(rows[before], rows[after], just);
        }

        // paragraphs.cpp: GeometricClassifierState::Model.
        internal ParagraphModel Model()
        {
            return new ParagraphModel(just, margin, first_indent, body_indent, tolerance);
        }
    }

    // paragraphs.cpp: MarkRowsWithModel.
    private static void MarkRowsWithModel(List<RowScratchRegisters> rows, int row_start, int row_end,
                                          ParagraphModel model, int eop_threshold)
    {
        if (!AcceptableRowArgs(rows, row_start, row_end, 0))
        {
            return;
        }
        for (int row = row_start; row < row_end; ++row)
        {
            bool valid_first = ValidFirstLine(rows, row, model);
            bool valid_body = ValidBodyLine(rows, row, model);
            if (valid_first && !valid_body)
            {
                rows[row].AddStartLine(model);
            }
            else if (valid_body && !valid_first)
            {
                rows[row].AddBodyLine(model);
            }
            else if (valid_body && valid_first)
            {
                bool after_eop = row == row_start;
                if (row > row_start)
                {
                    if (eop_threshold > 0)
                    {
                        after_eop = model.justification() == ParagraphJustification.JUSTIFICATION_LEFT
                            ? rows[row - 1].rindent_ > eop_threshold
                            : rows[row - 1].lindent_ > eop_threshold;
                    }
                    else
                    {
                        after_eop = FirstWordWouldHaveFit(rows[row - 1], rows[row], model.justification());
                    }
                }
                if (after_eop)
                {
                    rows[row].AddStartLine(model);
                }
                else
                {
                    rows[row].AddBodyLine(model);
                }
            }
        }
    }

    // paragraphs.cpp: GeometricClassifyThreeTabStopTextBlock.
    private static void GeometricClassifyThreeTabStopTextBlock(GeometricClassifierState state,
                                                               ParagraphTheory theory)
    {
        int num_rows = state.row_end - state.row_start;
        int num_full_rows = 0;
        int last_row_full = 0;
        for (int i = state.row_start; i < state.row_end; ++i)
        {
            if (state.IsFullRow(i))
            {
                ++num_full_rows;
                if (i == state.row_end - 1)
                {
                    ++last_row_full;
                }
            }
        }
        if (num_full_rows < 0.7 * num_rows)
        {
            return;
        }
        state.eop_threshold = 0;
        if (state.ltr)
        {
            state.AssumeLeftJustification();
        }
        else
        {
            state.AssumeRightJustification();
        }
        if (state.AlignTabs().Count == 2)
        {
            state.first_indent = state.AlignTabs()[1].center;
            state.body_indent = state.AlignTabs()[0].center;
        }
        else if (num_rows - 1 == num_full_rows - last_row_full)
        {
            ParagraphModel crown = state.ltr ? kCrownLeft : kCrownRight;
            state.rows[state.row_start].AddStartLine(crown);
            for (int i = state.row_start + 1; i < state.row_end; ++i)
            {
                state.rows[i].AddBodyLine(crown);
            }
            return;
        }
        else
        {
            state.first_indent = state.AlignTabs()[0].center;
            state.body_indent = state.AlignTabs()[0].center;
            state.eop_threshold = (state.OffsideTabs()[0].center + state.OffsideTabs()[1].center) / 2;
        }
        ParagraphModel model = theory.AddModel(state.Model());
        MarkRowsWithModel(state.rows, state.row_start, state.row_end, model, state.eop_threshold);
    }

    // paragraphs.cpp: GeometricClassify.
    internal static void GeometricClassify(List<RowScratchRegisters> rows, int row_start, int row_end,
                                           ParagraphTheory theory)
    {
        if (!AcceptableRowArgs(rows, row_start, row_end, 4))
        {
            return;
        }
        RecomputeMarginsAndClearHypotheses(rows, row_start, row_end, 10);
        var state = new GeometricClassifierState(rows, row_start, row_end);
        if (state.left_tabs.Count > 2 && state.right_tabs.Count > 2)
        {
            return;
        }
        if (state.left_tabs.Count <= 1 && state.right_tabs.Count <= 1)
        {
            return;
        }
        if (state.left_tabs.Count + state.right_tabs.Count == 3)
        {
            GeometricClassifyThreeTabStopTextBlock(state, theory);
            return;
        }
        if (state.right_tabs.Count > 2)
        {
            state.AssumeLeftJustification();
        }
        else if (state.left_tabs.Count > 2)
        {
            state.AssumeRightJustification();
        }
        else if (state.ltr)
        {
            state.AssumeLeftJustification();
        }
        else
        {
            state.AssumeRightJustification();
        }

        if (state.AlignTabs().Count == 2)
        {
            int[] firsts = new int[2];
            ++firsts[state.AlignsideTabIndex(state.row_start)];
            bool jam_packed = true;
            for (int i = state.row_start + 1; i < state.row_end; ++i)
            {
                if (state.FirstWordWouldHaveFit(i - 1, i))
                {
                    ++firsts[state.AlignsideTabIndex(i)];
                    jam_packed = false;
                }
            }
            if (jam_packed && state.FirstWordWouldHaveFit(state.row_end - 1, state.row_end - 1))
            {
                ++firsts[1 - state.AlignsideTabIndex(state.row_end - 1)];
            }
            int percent0firsts = 100 * firsts[0] / state.AlignTabs()[0].count;
            int percent1firsts = 100 * firsts[1] / state.AlignTabs()[1].count;
            if ((percent0firsts < 20 && 30 < percent1firsts) || percent0firsts + 30 < percent1firsts)
            {
                state.first_indent = state.AlignTabs()[1].center;
                state.body_indent = state.AlignTabs()[0].center;
            }
            else if ((percent1firsts < 20 && 30 < percent0firsts) || percent1firsts + 30 < percent0firsts)
            {
                state.first_indent = state.AlignTabs()[0].center;
                state.body_indent = state.AlignTabs()[1].center;
            }
            else
            {
                return;
            }
        }
        else
        {
            state.first_indent = state.AlignTabs()[0].center;
            state.body_indent = state.AlignTabs()[0].center;
        }

        ParagraphModel paragraph_model = theory.AddModel(state.Model());
        state.eop_threshold = (state.OffsideTabs()[0].center + state.OffsideTabs()[1].center) / 2;
        if (state.AlignTabs().Count == 2)
        {
            for (int i = state.row_start; i < state.row_end - 1; ++i)
            {
                if (ValidFirstLine(rows, i + 1, paragraph_model) &&
                    !NearlyEqual(state.OffsideTabs()[0].center, rows[i].OffsideIndent(state.just), state.tolerance))
                {
                    state.eop_threshold = 0;
                    break;
                }
            }
        }
        else
        {
            for (int i = state.row_start; i < state.row_end - 1; ++i)
            {
                if (!state.FirstWordWouldHaveFit(i, i + 1) &&
                    !NearlyEqual(state.OffsideTabs()[0].center, rows[i].OffsideIndent(state.just), state.tolerance))
                {
                    state.eop_threshold = 0;
                    break;
                }
            }
        }
        MarkRowsWithModel(rows, row_start, row_end, paragraph_model, state.eop_threshold);
    }

    // paragraphs.cpp: AcceptableRowArgs.
    private static bool AcceptableRowArgs(List<RowScratchRegisters> rows, int row_start, int row_end,
                                          int min_num_rows)
    {
        return row_start >= 0 && row_end <= rows.Count && row_start <= row_end &&
               row_end - row_start >= min_num_rows;
    }
}
