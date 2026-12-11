// Port of Tesseract 5.5.5 src/ccstruct/ocrpara.h and ocrpara.cpp: the paragraph record (PARA) and
// the geometric paragraph model (ParagraphModel).
//
// Not ported:
// - ParagraphModel::ToString and the static helper ParagraphJustificationToString: their only
//   caller is the debug dump of ccmain/paragraphs.cpp ("Active Paragraph Models").
// Everything else is ported.
//
// Notes on fidelity:
// - PARA_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here.
// - PARA::model is a reference to a model owned by someone else (paragraphs.cpp), as upstream.
// - NearlyEqual is the template from ccutil/host.h; it is private here because no other ported
//   file uses it yet.

using System;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>A paragraph of a block (ocrpara.h: PARA).</summary>
internal sealed class PARA : IntrusiveForwardList<PARA>.Link
{
    // We do not own the model, we just reference it.
    // model may be null if there is not a good model for this paragraph.
    internal ParagraphModel? model;

    internal bool is_list_item;

    // The first paragraph on a page often lacks a first line indent, but should still be modeled
    // by the same model as other body text paragraphs on the page.
    internal bool is_very_first_or_continuation;

    // Does this paragraph begin with a drop cap?
    internal bool has_drop_cap;

    // ocrpara.h: PARA::PARA().
    internal PARA()
    {
        model = null;
        is_list_item = false;
        is_very_first_or_continuation = false;
        has_drop_cap = false;
    }
}

/// <summary>A geometric model of paragraph indentation and alignment, in pixels.</summary>
internal sealed class ParagraphModel
{
    private readonly ParagraphJustification justification_;
    private readonly int margin_;
    private readonly int first_indent_;
    private readonly int body_indent_;
    private readonly int tolerance_;

    // ocrpara.h: ParagraphModel::ParagraphModel(justification, margin, first_indent, body_indent, tolerance).
    internal ParagraphModel(ParagraphJustification justification, int margin, int first_indent,
                            int body_indent, int tolerance)
    {
        justification_ = justification;
        margin_ = margin;
        first_indent_ = first_indent;
        body_indent_ = body_indent;
        tolerance_ = tolerance;
        // Make one of {first_indent, body_indent} is 0.
        int added_margin = first_indent;
        if (body_indent < added_margin)
        {
            added_margin = body_indent;
        }
        margin_ += added_margin;
        first_indent_ -= added_margin;
        body_indent_ -= added_margin;
    }

    // ocrpara.h: ParagraphModel::ParagraphModel().
    internal ParagraphModel()
    {
        justification_ = ParagraphJustification.JUSTIFICATION_UNKNOWN;
        margin_ = 0;
        first_indent_ = 0;
        body_indent_ = 0;
        tolerance_ = 0;
    }

    // ocrpara.cpp: ParagraphModel::ValidFirstLine.
    // Return whether a given text line could be a first paragraph line according to this paragraph
    // model.
    internal bool ValidFirstLine(int lmargin, int lindent, int rindent, int rmargin)
    {
        switch (justification_)
        {
            case ParagraphJustification.JUSTIFICATION_LEFT:
                return NearlyEqual(lmargin + lindent, margin_ + first_indent_, tolerance_);
            case ParagraphJustification.JUSTIFICATION_RIGHT:
                return NearlyEqual(rmargin + rindent, margin_ + first_indent_, tolerance_);
            case ParagraphJustification.JUSTIFICATION_CENTER:
                return NearlyEqual(lindent, rindent, tolerance_ * 2);
            default:
                // shouldn't happen
                return false;
        }
    }

    // ocrpara.cpp: ParagraphModel::ValidBodyLine.
    // Return whether a given text line could be a body paragraph line according to this paragraph
    // model.
    internal bool ValidBodyLine(int lmargin, int lindent, int rindent, int rmargin)
    {
        switch (justification_)
        {
            case ParagraphJustification.JUSTIFICATION_LEFT:
                return NearlyEqual(lmargin + lindent, margin_ + body_indent_, tolerance_);
            case ParagraphJustification.JUSTIFICATION_RIGHT:
                return NearlyEqual(rmargin + rindent, margin_ + body_indent_, tolerance_);
            case ParagraphJustification.JUSTIFICATION_CENTER:
                return NearlyEqual(lindent, rindent, tolerance_ * 2);
            default:
                // shouldn't happen
                return false;
        }
    }

    // ocrpara.h: ParagraphModel::justification.
    internal ParagraphJustification justification()
    {
        return justification_;
    }

    // ocrpara.h: ParagraphModel::margin.
    internal int margin()
    {
        return margin_;
    }

    // ocrpara.h: ParagraphModel::first_indent.
    internal int first_indent()
    {
        return first_indent_;
    }

    // ocrpara.h: ParagraphModel::body_indent.
    internal int body_indent()
    {
        return body_indent_;
    }

    // ocrpara.h: ParagraphModel::tolerance.
    internal int tolerance()
    {
        return tolerance_;
    }

    // ocrpara.h: ParagraphModel::is_flush.
    internal bool is_flush()
    {
        return (justification_ == ParagraphJustification.JUSTIFICATION_LEFT ||
                justification_ == ParagraphJustification.JUSTIFICATION_RIGHT) &&
               Math.Abs(first_indent_ - body_indent_) <= tolerance_;
    }

    // ocrpara.cpp: ParagraphModel::Comparable.
    // Return whether this model is likely to agree with the other model on most paragraphs they are
    // marked.
    internal bool Comparable(ParagraphModel other)
    {
        if (justification_ != other.justification_)
        {
            return false;
        }
        if (justification_ == ParagraphJustification.JUSTIFICATION_CENTER ||
            justification_ == ParagraphJustification.JUSTIFICATION_UNKNOWN)
        {
            return true;
        }
        int tolerance = (tolerance_ + other.tolerance_) / 4;
        return NearlyEqual(margin_ + first_indent_, other.margin_ + other.first_indent_, tolerance) &&
               NearlyEqual(margin_ + body_indent_, other.margin_ + other.body_indent_, tolerance);
    }

    // host.h: NearlyEqual<int>.
    private static bool NearlyEqual(int x, int y, int tolerance)
    {
        int diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }
}
