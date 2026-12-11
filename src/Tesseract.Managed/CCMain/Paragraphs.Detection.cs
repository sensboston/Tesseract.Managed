// Port of Tesseract 5.5.5 src/ccmain/paragraphs.cpp: detection passes, result grouping, and canonicalization.
// Debug dumps and diagnostic printing are omitted; they do not affect the hypotheses or output.

using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;
using PARA_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.PARA>;

namespace Tesseract.CCMain;

internal static partial class Paragraphs
{
    private readonly struct Interval
    {
        internal readonly int begin;
        internal readonly int end;

        // paragraphs.cpp: Interval::Interval.
        internal Interval(int first, int last)
        {
            begin = first;
            end = last;
        }
    }

    // paragraphs.cpp: SeparateSimpleLeaderLines.
    private static void SeparateSimpleLeaderLines(List<RowScratchRegisters> rows, int row_start, int row_end,
                                                  ParagraphTheory theory)
    {
        for (int i = row_start + 1; i < row_end - 1; ++i)
        {
            if (rows[i - 1].ri_.has_leaders && rows[i].ri_.has_leaders && rows[i + 1].ri_.has_leaders)
            {
                ParagraphModel model = theory.AddModel(new ParagraphModel(
                    ParagraphJustification.JUSTIFICATION_UNKNOWN, 0, 0, 0, 0));
                rows[i].AddStartLine(model);
            }
        }
    }

    // paragraphs.cpp: RowIsStranded.
    private static bool RowIsStranded(List<RowScratchRegisters> rows, int row)
    {
        var row_models = new List<ParagraphModel?>();
        rows[row].StrongHypotheses(row_models);
        foreach (ParagraphModel? row_model in row_models)
        {
            bool all_starts = true;
            int run_length = 1;
            bool continues = true;
            for (int i = row - 1; i >= 0 && continues; --i)
            {
                switch (rows[i].GetLineType(row_model))
                {
                    case LineType.LT_START:
                        ++run_length;
                        break;
                    case LineType.LT_MULTIPLE:
                    case LineType.LT_BODY:
                        ++run_length;
                        all_starts = false;
                        break;
                    default:
                        continues = false;
                        break;
                }
            }
            continues = true;
            for (int i = row + 1; i < rows.Count && continues; ++i)
            {
                switch (rows[i].GetLineType(row_model))
                {
                    case LineType.LT_START:
                        ++run_length;
                        break;
                    case LineType.LT_MULTIPLE:
                    case LineType.LT_BODY:
                        ++run_length;
                        all_starts = false;
                        break;
                    default:
                        continues = false;
                        break;
                }
            }
            if (run_length > 2 || (!all_starts && run_length > 1))
            {
                return false;
            }
        }
        return true;
    }

    // paragraphs.cpp: LeftoverSegments.
    private static void LeftoverSegments(List<RowScratchRegisters> rows, List<Interval> to_fix,
                                         int row_start, int row_end)
    {
        to_fix.Clear();
        for (int i = row_start; i < row_end; ++i)
        {
            bool needs_fixing = false;
            var models = new List<ParagraphModel?>();
            var models_with_crowns = new List<ParagraphModel?>();
            rows[i].StrongHypotheses(models);
            rows[i].NonNullHypotheses(models_with_crowns);
            if (models.Count == 0 && models_with_crowns.Count != 0)
            {
                for (int end = i + 1; end < rows.Count; ++end)
                {
                    var end_models = new List<ParagraphModel?>();
                    var strong_end_models = new List<ParagraphModel?>();
                    rows[end].NonNullHypotheses(end_models);
                    rows[end].StrongHypotheses(strong_end_models);
                    if (end_models.Count == 0)
                    {
                        needs_fixing = true;
                        break;
                    }
                    if (strong_end_models.Count != 0)
                    {
                        needs_fixing = false;
                        break;
                    }
                }
            }
            else if (models.Count == 0 && rows[i].ri_.num_words > 0)
            {
                needs_fixing = true;
            }
            if (!needs_fixing && models.Count != 0)
            {
                needs_fixing = RowIsStranded(rows, i);
            }
            if (needs_fixing)
            {
                if (to_fix.Count != 0 && to_fix[to_fix.Count - 1].end == i - 1)
                {
                    Interval previous = to_fix[to_fix.Count - 1];
                    to_fix[to_fix.Count - 1] = new Interval(previous.begin, i);
                }
                else
                {
                    to_fix.Add(new Interval(i, i));
                }
            }
        }
        for (int i = 0; i < to_fix.Count; ++i)
        {
            Interval interval = to_fix[i];
            to_fix[i] = new Interval(interval.begin, interval.end + 1);
        }
    }

    // paragraphs.cpp: DiscardUnusedModels.
    private static void DiscardUnusedModels(List<RowScratchRegisters> rows, ParagraphTheory theory)
    {
        var used_models = new List<ParagraphModel?>();
        foreach (RowScratchRegisters row in rows)
        {
            row.StrongHypotheses(used_models);
        }
        theory.DiscardUnusedModels(used_models);
    }

    // paragraphs.cpp: DowngradeWeakestToCrowns.
    private static void DowngradeWeakestToCrowns(ParagraphTheory theory, List<RowScratchRegisters> rows)
    {
        int end = rows.Count;
        while (end > 0)
        {
            ParagraphModel? model = null;
            while (end > 0)
            {
                model = rows[end - 1].UniqueBodyHypothesis();
                if (model != null)
                {
                    break;
                }
                --end;
            }
            if (end == 0)
            {
                break;
            }
            int start = end - 1;
            while (start >= 0 && ReferenceEquals(rows[start].UniqueBodyHypothesis(), model))
            {
                --start;
            }
            if (start >= 0 && ReferenceEquals(rows[start].UniqueStartHypothesis(), model) && StrongModel(model) &&
                NearlyEqual(model!.first_indent(), model.body_indent(), model.tolerance()))
            {
                --start;
            }
            ++start;
            if (StrongModel(model) && model!.justification() == ParagraphJustification.JUSTIFICATION_CENTER)
            {
                end = start;
                continue;
            }
            if (!StrongModel(model))
            {
                while (start > 0 && CrownCompatible(rows, start - 1, start, model))
                {
                    --start;
                }
            }
            if (start == 0 || !StrongModel(model) || !ValidFirstLine(rows, start - 1, model))
            {
                ParagraphModel? crown_model = model;
                if (StrongModel(model))
                {
                    crown_model = model!.justification() == ParagraphJustification.JUSTIFICATION_LEFT
                        ? kCrownLeft
                        : kCrownRight;
                }
                rows[start].SetUnknown();
                rows[start].AddStartLine(crown_model);
                for (int row = start + 1; row < end; ++row)
                {
                    rows[row].SetUnknown();
                    rows[row].AddBodyLine(crown_model);
                }
            }
            end = start;
        }
        DiscardUnusedModels(rows, theory);
    }

    // paragraphs.cpp: ConvertHypothesizedModelRunsToParagraphs.
    private static void ConvertHypothesizedModelRunsToParagraphs(List<RowScratchRegisters> rows,
                                                                 List<PARA?> row_owners,
                                                                 ParagraphTheory theory)
    {
        int end = rows.Count;
        while (end > 0)
        {
            int start = end - 1;
            ParagraphModel? model = null;
            bool single_line_paragraph = false;
            var row_models = new List<ParagraphModel?>();
            rows[start].NonNullHypotheses(row_models);
            if (row_models.Count != 0)
            {
                model = row_models[0];
                if (rows[start].GetLineType(model) != LineType.LT_BODY)
                {
                    single_line_paragraph = true;
                }
            }
            if (model != null && !single_line_paragraph)
            {
                while (--start > 0 && rows[start].GetLineType(model) == LineType.LT_BODY)
                {
                }
                if (start < 0 || rows[start].GetLineType(model) != LineType.LT_START)
                {
                    model = null;
                }
            }
            if (model != null)
            {
                var paragraph = new PARA();
                if (ReferenceEquals(model, kCrownLeft) || ReferenceEquals(model, kCrownRight))
                {
                    paragraph.is_very_first_or_continuation = true;
                    for (int row = end; row < rows.Count; ++row)
                    {
                        ParagraphModel? later_model = row_owners[row]?.model;
                        if (row_owners[row] != null && ValidBodyLine(rows, start, later_model) &&
                            (start == 0 || ValidFirstLine(rows, start, later_model)))
                        {
                            model = later_model;
                            break;
                        }
                    }
                    if (ReferenceEquals(model, kCrownLeft))
                    {
                        model = theory.AddModel(new ParagraphModel(ParagraphJustification.JUSTIFICATION_LEFT,
                            rows[start].lmargin_ + rows[start].lindent_, 0, 0,
                            Epsilon(rows[start].ri_.average_interword_space)));
                    }
                    else if (ReferenceEquals(model, kCrownRight))
                    {
                        model = theory.AddModel(new ParagraphModel(ParagraphJustification.JUSTIFICATION_RIGHT,
                            rows[start].rmargin_ + rows[start].rmargin_, 0, 0,
                            Epsilon(rows[start].ri_.average_interword_space)));
                    }
                }
                rows[start].SetUnknown();
                rows[start].AddStartLine(model);
                for (int i = start + 1; i < end; ++i)
                {
                    rows[i].SetUnknown();
                    rows[i].AddBodyLine(model);
                }
                paragraph.model = model;
                paragraph.has_drop_cap = rows[start].ri_.has_drop_cap;
                paragraph.is_list_item = model!.justification() == ParagraphJustification.JUSTIFICATION_RIGHT
                    ? rows[start].ri_.rword_indicates_list_item
                    : rows[start].ri_.lword_indicates_list_item;
                for (int row = start; row < end; ++row)
                {
                    row_owners[row] = null;
                }
                row_owners[start] = paragraph;
                for (int row = start + 1; row < end; ++row)
                {
                    row_owners[row] = paragraph;
                }
            }
            end = start;
        }
    }

    // paragraphs.cpp: CanonicalizeDetectionResults.
    internal static void CanonicalizeDetectionResults(List<PARA?> row_owners, PARA_LIST paragraphs)
    {
        paragraphs.Clear();
        var output = new PARA_LIST.Iterator(paragraphs);
        PARA? formerly_null = null;
        for (int i = 0; i < row_owners.Count; ++i)
        {
            if (row_owners[i] == null)
            {
                if (i == 0 || !ReferenceEquals(row_owners[i - 1], formerly_null))
                {
                    formerly_null = new PARA();
                    row_owners[i] = formerly_null;
                }
                else
                {
                    row_owners[i] = formerly_null;
                    continue;
                }
            }
            else if (i > 0 && ReferenceEquals(row_owners[i - 1], row_owners[i]))
            {
                continue;
            }
            output.AddAfterThenMove(row_owners[i]!);
        }
    }

    // paragraphs.cpp: DetectParagraphs(int, vector<RowInfo>*).
    internal static void DetectParagraphs(int debug_level, List<RowInfo> row_infos, List<PARA?> row_owners,
                                         PARA_LIST paragraphs, List<ParagraphModel> models)
    {
        var theory = new ParagraphTheory(models);
        row_owners.Clear();
        for (int i = 0; i < row_infos.Count; ++i)
        {
            row_owners.Add(null);
        }
        var rows = new List<RowScratchRegisters>();
        foreach (RowInfo row_info in row_infos)
        {
            var row = new RowScratchRegisters();
            row.Init(row_info);
            rows.Add(row);
        }
        SeparateSimpleLeaderLines(rows, 0, rows.Count, theory);
        var leftovers = new List<Interval>();
        LeftoverSegments(rows, leftovers, 0, rows.Count);
        foreach (Interval leftover in leftovers)
        {
            StrongEvidenceClassify(rows, leftover.begin, leftover.end, theory);
            var leftovers2 = new List<Interval>();
            LeftoverSegments(rows, leftovers2, leftover.begin, leftover.end);
            bool pass2a_was_useful = leftovers2.Count > 1 ||
                (leftovers2.Count == 1 && (leftovers2[0].begin != 0 || leftovers2[0].end != rows.Count));
            if (pass2a_was_useful)
            {
                foreach (Interval leftover2 in leftovers2)
                {
                    StrongEvidenceClassify(rows, leftover2.begin, leftover2.end, theory);
                }
            }
        }
        LeftoverSegments(rows, leftovers, 0, rows.Count);
        foreach (Interval leftover in leftovers)
        {
            GeometricClassify(rows, leftover.begin, leftover.end, theory);
        }
        DowngradeWeakestToCrowns(theory, rows);
        LeftoverSegments(rows, leftovers, 0, rows.Count);
        foreach (Interval leftover in leftovers)
        {
            for (int row = leftover.begin; row < leftover.end; ++row)
            {
                rows[row].SetUnknown();
            }
        }
        ConvertHypothesizedModelRunsToParagraphs(rows, row_owners, theory);
        CanonicalizeDetectionResults(row_owners, paragraphs);
    }
}
