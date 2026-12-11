// Port of Tesseract 5.5.5 src/ccmain/paragraphs_internal.h and paragraphs.cpp:
// ParagraphModelSmearer and its open-model propagation.

using System.Collections.Generic;
using Tesseract.CCStruct;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;

namespace Tesseract.CCMain;

internal sealed class ParagraphModelSmearer
{
    private readonly ParagraphTheory theory_;
    private readonly List<RowScratchRegisters> rows_;
    private readonly int row_start_;
    private readonly int row_end_;
    private readonly List<List<ParagraphModel?>> open_models_ = new List<List<ParagraphModel?>>();

    // paragraphs.cpp: ParagraphModelSmearer::ParagraphModelSmearer.
    internal ParagraphModelSmearer(List<RowScratchRegisters> rows, int row_start, int row_end,
                                   ParagraphTheory theory)
    {
        theory_ = theory;
        rows_ = rows;
        row_start_ = row_start;
        row_end_ = row_end;
        if (row_start < 0 || row_end > rows.Count || row_start > row_end)
        {
            row_start_ = 0;
            row_end_ = 0;
            return;
        }
        for (int i = 0; i < row_end - row_start + 2; ++i)
        {
            open_models_.Add(new List<ParagraphModel?>());
        }
    }

    // paragraphs.cpp: ParagraphModelSmearer::OpenModels.
    private List<ParagraphModel?> OpenModels(int row)
    {
        return open_models_[row - row_start_ + 1];
    }

    // paragraphs.cpp: ParagraphModelSmearer::CalculateOpenModels.
    private void CalculateOpenModels(int row_start, int row_end)
    {
        if (row_start < row_start_)
        {
            row_start = row_start_;
        }
        if (row_end > row_end_)
        {
            row_end = row_end_;
        }
        int first = row_start > 0 ? row_start - 1 : row_start;
        for (int row = first; row < row_end; ++row)
        {
            if (rows_[row].ri_.num_words == 0)
            {
                OpenModels(row + 1).Clear();
            }
            else
            {
                List<ParagraphModel?> opened = OpenModels(row);
                rows_[row].StartHypotheses(opened);
                var still_open = new List<ParagraphModel?>();
                foreach (ParagraphModel? model in opened)
                {
                    if (Paragraphs.ValidFirstLine(rows_, row, model) ||
                        Paragraphs.ValidBodyLine(rows_, row, model))
                    {
                        AddUnique(still_open, model);
                    }
                }
                OpenModels(row + 1).Clear();
                OpenModels(row + 1).AddRange(still_open);
            }
        }
    }

    // paragraphs.cpp: ParagraphModelSmearer::Smear.
    internal void Smear()
    {
        CalculateOpenModels(row_start_, row_end_);
        for (int i = row_start_; i < row_end_; ++i)
        {
            RowScratchRegisters row = rows_[i];
            if (row.ri_.num_words == 0)
            {
                continue;
            }
            bool left_align_open = false;
            bool right_align_open = false;
            foreach (ParagraphModel? model in OpenModels(i))
            {
                switch (model!.justification())
                {
                    case ParagraphJustification.JUSTIFICATION_LEFT:
                        left_align_open = true;
                        break;
                    case ParagraphJustification.JUSTIFICATION_RIGHT:
                        right_align_open = true;
                        break;
                    default:
                        left_align_open = true;
                        right_align_open = true;
                        break;
                }
            }
            bool likely_start;
            if (i == 0)
            {
                likely_start = true;
            }
            else if ((left_align_open && right_align_open) || (!left_align_open && !right_align_open))
            {
                likely_start = Paragraphs.LikelyParagraphStart(rows_[i - 1], row,
                                      ParagraphJustification.JUSTIFICATION_LEFT) ||
                               Paragraphs.LikelyParagraphStart(rows_[i - 1], row,
                                      ParagraphJustification.JUSTIFICATION_RIGHT);
            }
            else if (left_align_open)
            {
                likely_start = Paragraphs.LikelyParagraphStart(rows_[i - 1], row,
                                      ParagraphJustification.JUSTIFICATION_LEFT);
            }
            else
            {
                likely_start = Paragraphs.LikelyParagraphStart(rows_[i - 1], row,
                                      ParagraphJustification.JUSTIFICATION_RIGHT);
            }

            if (likely_start)
            {
                foreach (ParagraphModel? model in OpenModels(i))
                {
                    if (Paragraphs.ValidFirstLine(rows_, i, model))
                    {
                        row.AddStartLine(model);
                    }
                }
            }
            else
            {
                var last_line_models = new List<ParagraphModel?>();
                if (i > 0)
                {
                    rows_[i - 1].StrongHypotheses(last_line_models);
                }
                else
                {
                    theory_.NonCenteredModels(last_line_models);
                }
                foreach (ParagraphModel? model in last_line_models)
                {
                    if (Paragraphs.ValidBodyLine(rows_, i, model))
                    {
                        row.AddBodyLine(model);
                    }
                }
            }

            LineType line_type = row.GetLineType();
            if (line_type == LineType.LT_UNKNOWN ||
                (line_type == LineType.LT_START && row.UniqueStartHypothesis() == null))
            {
                var all_models = new List<ParagraphModel?>();
                theory_.NonCenteredModels(all_models);
                foreach (ParagraphModel? model in all_models)
                {
                    if (Paragraphs.ValidFirstLine(rows_, i, model))
                    {
                        row.AddStartLine(model);
                    }
                }
            }
            if (row.GetLineType() != LineType.LT_UNKNOWN)
            {
                CalculateOpenModels(i + 1, row_end_);
            }
        }
    }

    // paragraphs.cpp: push_back_new.
    private static void AddUnique(List<ParagraphModel?> models, ParagraphModel? model)
    {
        foreach (ParagraphModel? existing in models)
        {
            if (ReferenceEquals(existing, model))
            {
                return;
            }
        }
        models.Add(model);
    }
}
