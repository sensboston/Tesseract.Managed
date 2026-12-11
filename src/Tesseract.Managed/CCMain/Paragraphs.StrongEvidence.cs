// Port of Tesseract 5.5.5 src/ccmain/paragraphs.cpp: text and outline evidence for paragraph models.
// Diagnostic printing is omitted; the model selection and row hypotheses are retained.

using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;

namespace Tesseract.CCMain;

internal static partial class Paragraphs
{
    // paragraphs.cpp: TextSupportsBreak.
    private static bool TextSupportsBreak(RowScratchRegisters before, RowScratchRegisters after)
    {
        if (before.ri_.ltr)
        {
            return before.ri_.rword_likely_ends_idea && after.ri_.lword_likely_starts_idea;
        }
        return before.ri_.lword_likely_ends_idea && after.ri_.rword_likely_starts_idea;
    }

    // paragraphs.cpp: LikelyParagraphStart.
    internal static bool LikelyParagraphStart(RowScratchRegisters before, RowScratchRegisters after,
                                             ParagraphJustification justification)
    {
        return before.ri_.num_words == 0 ||
               (FirstWordWouldHaveFit(before, after, justification) && TextSupportsBreak(before, after));
    }

    // paragraphs.cpp: InternalParagraphModelByOutline.
    private static ParagraphModel InternalParagraphModelByOutline(List<RowScratchRegisters> rows, int start, int end,
                                                                   int tolerance, out bool consistent)
    {
        int ltr_line_count = 0;
        for (int i = start; i < end; ++i)
        {
            ltr_line_count += rows[i].ri_.ltr ? 1 : 0;
        }
        bool ltr = ltr_line_count >= (end - start) / 2;
        consistent = true;
        if (!AcceptableRowArgs(rows, start, end, 2))
        {
            return new ParagraphModel();
        }

        int lmargin = rows[start].lmargin_;
        int rmargin = rows[start].rmargin_;
        int lmin = rows[start + 1].lindent_;
        int lmax = lmin;
        int rmin = rows[start + 1].rindent_;
        int rmax = rmin;
        int cmin = 0;
        int cmax = 0;
        for (int i = start + 1; i < end; ++i)
        {
            if (rows[i].lmargin_ != lmargin || rows[i].rmargin_ != rmargin)
            {
                consistent = false;
                return new ParagraphModel();
            }
            Helpers.UpdateRange(rows[i].lindent_, ref lmin, ref lmax);
            Helpers.UpdateRange(rows[i].rindent_, ref rmin, ref rmax);
            Helpers.UpdateRange(rows[i].rindent_ - rows[i].lindent_, ref cmin, ref cmax);
        }
        int ldiff = lmax - lmin;
        int rdiff = rmax - rmin;
        int cdiff = cmax - cmin;
        if (rdiff > tolerance && ldiff > tolerance)
        {
            if (cdiff < tolerance * 2)
            {
                if (end - start < 3)
                {
                    return new ParagraphModel();
                }
                return new ParagraphModel(ParagraphJustification.JUSTIFICATION_CENTER, 0, 0, 0, tolerance);
            }
            consistent = false;
            return new ParagraphModel();
        }
        if (end - start < 3)
        {
            return new ParagraphModel();
        }

        bool body_admits_left_alignment = ldiff < tolerance;
        bool body_admits_right_alignment = rdiff < tolerance;
        var left_model = new ParagraphModel(ParagraphJustification.JUSTIFICATION_LEFT, lmargin,
                                            rows[start].lindent_, (lmin + lmax) / 2, tolerance);
        var right_model = new ParagraphModel(ParagraphJustification.JUSTIFICATION_RIGHT, rmargin,
                                             rows[start].rindent_, (rmin + rmax) / 2, tolerance);
        bool text_admits_left_alignment = ltr || left_model.is_flush();
        bool text_admits_right_alignment = !ltr || right_model.is_flush();
        if (tolerance < rdiff)
        {
            if (body_admits_left_alignment && text_admits_left_alignment)
            {
                return left_model;
            }
            consistent = false;
            return new ParagraphModel();
        }
        if (tolerance < ldiff)
        {
            if (body_admits_right_alignment && text_admits_right_alignment)
            {
                return right_model;
            }
            consistent = false;
            return new ParagraphModel();
        }

        int first_left = rows[start].lindent_;
        int first_right = rows[start].rindent_;
        if (ltr && body_admits_left_alignment && (first_left < lmin || first_left > lmax))
        {
            return left_model;
        }
        if (!ltr && body_admits_right_alignment && (first_right < rmin || first_right > rmax))
        {
            return right_model;
        }
        consistent = false;
        return new ParagraphModel();
    }

    // paragraphs.cpp: ParagraphModelByOutline.
    private static ParagraphModel ParagraphModelByOutline(List<RowScratchRegisters> rows, int start, int end,
                                                          int tolerance)
    {
        return InternalParagraphModelByOutline(rows, start, end, tolerance, out _);
    }

    // paragraphs.cpp: MarkStrongEvidence.
    private static void MarkStrongEvidence(List<RowScratchRegisters> rows, int row_start, int row_end)
    {
        for (int i = row_start + 1; i < row_end; ++i)
        {
            RowScratchRegisters prev = rows[i - 1];
            RowScratchRegisters curr = rows[i];
            ParagraphJustification typical_justification = prev.ri_.ltr
                ? ParagraphJustification.JUSTIFICATION_LEFT
                : ParagraphJustification.JUSTIFICATION_RIGHT;
            if (!curr.ri_.rword_likely_starts_idea && !curr.ri_.lword_likely_starts_idea &&
                !FirstWordWouldHaveFit(prev, curr, typical_justification))
            {
                curr.SetBodyLine();
            }
        }
        {
            RowScratchRegisters curr = rows[row_start];
            RowScratchRegisters next = rows[row_start + 1];
            ParagraphJustification justification = curr.ri_.ltr
                ? ParagraphJustification.JUSTIFICATION_LEFT
                : ParagraphJustification.JUSTIFICATION_RIGHT;
            if (curr.GetLineType() == LineType.LT_UNKNOWN &&
                !FirstWordWouldHaveFit(curr, next, justification) &&
                (curr.ri_.lword_likely_starts_idea || curr.ri_.rword_likely_starts_idea))
            {
                curr.SetStartLine();
            }
        }
        for (int i = row_start + 1; i < row_end - 1; ++i)
        {
            RowScratchRegisters prev = rows[i - 1];
            RowScratchRegisters curr = rows[i];
            RowScratchRegisters next = rows[i + 1];
            ParagraphJustification justification = curr.ri_.ltr
                ? ParagraphJustification.JUSTIFICATION_LEFT
                : ParagraphJustification.JUSTIFICATION_RIGHT;
            if (curr.GetLineType() == LineType.LT_UNKNOWN &&
                !FirstWordWouldHaveFit(curr, next, justification) &&
                LikelyParagraphStart(prev, curr, justification))
            {
                curr.SetStartLine();
            }
        }
        {
            RowScratchRegisters prev = rows[row_end - 2];
            RowScratchRegisters curr = rows[row_end - 1];
            ParagraphJustification justification = curr.ri_.ltr
                ? ParagraphJustification.JUSTIFICATION_LEFT
                : ParagraphJustification.JUSTIFICATION_RIGHT;
            if (curr.GetLineType() == LineType.LT_UNKNOWN &&
                !FirstWordWouldHaveFit(curr, curr, justification) &&
                LikelyParagraphStart(prev, curr, justification))
            {
                curr.SetStartLine();
            }
        }
    }

    // paragraphs.cpp: ModelStrongEvidence.
    private static void ModelStrongEvidence(List<RowScratchRegisters> rows, int row_start, int row_end,
                                            bool allow_flush_models, ParagraphTheory theory)
    {
        if (!AcceptableRowArgs(rows, row_start, row_end, 2))
        {
            return;
        }
        int start = row_start;
        while (start < row_end)
        {
            while (start < row_end && rows[start].GetLineType() != LineType.LT_START)
            {
                ++start;
            }
            if (start >= row_end - 1)
            {
                break;
            }
            int tolerance = Epsilon(rows[start + 1].ri_.average_interword_space);
            int end = start;
            var last_model = new ParagraphModel();
            bool next_consistent;
            do
            {
                ++end;
                if (end < row_end - 1)
                {
                    RowScratchRegisters next = rows[end];
                    LineType type = next.GetLineType();
                    next_consistent = type == LineType.LT_BODY ||
                                      (type == LineType.LT_UNKNOWN &&
                                       !FirstWordWouldHaveFit(rows[end - 1], rows[end]));
                }
                else
                {
                    next_consistent = false;
                }
                if (next_consistent)
                {
                    var next_model = InternalParagraphModelByOutline(rows, start, end + 1, tolerance,
                                                                     out next_consistent);
                    if ((rows[start].ri_.ltr &&
                         last_model.justification() == ParagraphJustification.JUSTIFICATION_LEFT &&
                         next_model.justification() != ParagraphJustification.JUSTIFICATION_LEFT) ||
                        (!rows[start].ri_.ltr &&
                         last_model.justification() == ParagraphJustification.JUSTIFICATION_RIGHT &&
                         next_model.justification() != ParagraphJustification.JUSTIFICATION_RIGHT))
                    {
                        next_consistent = false;
                    }
                    last_model = next_model;
                }
                else
                {
                    next_consistent = false;
                }
            } while (next_consistent && end < row_end);

            if (end > start + 1)
            {
                ParagraphModel new_model = ParagraphModelByOutline(rows, start, end,
                    Epsilon(InterwordSpace(rows, start, end)));
                ParagraphModel? model = null;
                if (new_model.justification() != ParagraphJustification.JUSTIFICATION_UNKNOWN)
                {
                    if (new_model.is_flush())
                    {
                        if (end == start + 2)
                        {
                            end = start + 1;
                        }
                        else if (start == row_start)
                        {
                            model = new_model.justification() == ParagraphJustification.JUSTIFICATION_LEFT
                                ? kCrownLeft
                                : kCrownRight;
                        }
                        else if (allow_flush_models)
                        {
                            model = theory.AddModel(new_model);
                        }
                    }
                    else
                    {
                        model = theory.AddModel(new_model);
                    }
                }
                if (model != null)
                {
                    rows[start].AddStartLine(model);
                    for (int i = start + 1; i < end; ++i)
                    {
                        rows[i].AddBodyLine(model);
                    }
                }
            }
            start = end;
        }
    }

    // paragraphs.cpp: StrongEvidenceClassify.
    internal static void StrongEvidenceClassify(List<RowScratchRegisters> rows, int row_start, int row_end,
                                                ParagraphTheory theory)
    {
        if (!AcceptableRowArgs(rows, row_start, row_end, 2))
        {
            return;
        }
        RecomputeMarginsAndClearHypotheses(rows, row_start, row_end, 10);
        MarkStrongEvidence(rows, row_start, row_end);
        ModelStrongEvidence(rows, row_start, row_end, false, theory);
        var smearer = new ParagraphModelSmearer(rows, row_start, row_end, theory);
        smearer.Smear();
    }
}
