// Port of Tesseract 5.5.5 src/ccmain/paragraphs.cpp: shared paragraph-model predicates.
// Debug logging and debug-table formatting are omitted because they do not affect detection.

using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;

namespace Tesseract.CCMain;

internal static partial class Paragraphs
{
    // paragraphs.cpp: kCrownLeft and kCrownRight. Unique model instances are weak hypothesis tags.
    internal static readonly ParagraphModel kCrownLeft = new ParagraphModel();
    internal static readonly ParagraphModel kCrownRight = new ParagraphModel();

    // paragraphs_internal.h: StrongModel.
    internal static bool StrongModel(ParagraphModel? model)
    {
        return model != null && !ReferenceEquals(model, kCrownLeft) && !ReferenceEquals(model, kCrownRight);
    }

    // paragraphs.cpp: Epsilon.
    internal static int Epsilon(int space_pix)
    {
        return space_pix * 4 / 5;
    }

    // paragraphs.cpp: ValidFirstLine.
    internal static bool ValidFirstLine(List<RowScratchRegisters> rows, int row, ParagraphModel? model)
    {
        return StrongModel(model) && model!.ValidFirstLine(rows[row].lmargin_, rows[row].lindent_,
                                                            rows[row].rindent_, rows[row].rmargin_);
    }

    // paragraphs.cpp: ValidBodyLine.
    internal static bool ValidBodyLine(List<RowScratchRegisters> rows, int row, ParagraphModel? model)
    {
        return StrongModel(model) && model!.ValidBodyLine(rows[row].lmargin_, rows[row].lindent_,
                                                          rows[row].rindent_, rows[row].rmargin_);
    }

    // paragraphs.cpp: CrownCompatible.
    internal static bool CrownCompatible(List<RowScratchRegisters> rows, int a, int b, ParagraphModel? model)
    {
        RowScratchRegisters row_a = rows[a];
        RowScratchRegisters row_b = rows[b];
        if (ReferenceEquals(model, kCrownRight))
        {
            return NearlyEqual(row_a.rindent_ + row_a.rmargin_, row_b.rindent_ + row_b.rmargin_,
                               Epsilon(row_a.ri_.average_interword_space));
        }
        if (ReferenceEquals(model, kCrownLeft))
        {
            return NearlyEqual(row_a.lindent_ + row_a.lmargin_, row_b.lindent_ + row_b.lmargin_,
                               Epsilon(row_a.ri_.average_interword_space));
        }
        return false;
    }

    // paragraphs.cpp: RowsFitModel.
    internal static bool RowsFitModel(List<RowScratchRegisters> rows, int start, int end, ParagraphModel model)
    {
        if (start < 0 || end > rows.Count || start >= end || !ValidFirstLine(rows, start, model))
        {
            return false;
        }
        for (int i = start + 1; i < end; ++i)
        {
            if (!ValidBodyLine(rows, i, model))
            {
                return false;
            }
        }
        return true;
    }

    // host.h: NearlyEqual<int>.
    private static bool NearlyEqual(int x, int y, int tolerance)
    {
        int diff = unchecked(x - y);
        return diff <= tolerance && unchecked(-diff) <= tolerance;
    }
}
