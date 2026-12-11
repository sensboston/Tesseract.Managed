// Port of Tesseract 5.5.5 src/ccmain/paragraphs_internal.h and paragraphs.cpp:
// LineHypothesis, RowScratchRegisters, ParagraphTheory, and the shared model predicates.
// ParagraphModelSmearer and the detector passes are implemented separately.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;

namespace Tesseract.CCMain;

internal enum LineType
{
    LT_START = 'S',
    LT_BODY = 'C',
    LT_UNKNOWN = 'U',
    LT_MULTIPLE = 'M'
}

internal readonly struct LineHypothesis : IEquatable<LineHypothesis>
{
    internal readonly LineType ty;
    internal readonly ParagraphModel? model;

    // paragraphs_internal.h: LineHypothesis::LineHypothesis.
    internal LineHypothesis(LineType line_type, ParagraphModel? paragraph_model)
    {
        ty = line_type;
        model = paragraph_model;
    }

    // paragraphs_internal.h: LineHypothesis::operator==.
    public bool Equals(LineHypothesis other)
    {
        return ty == other.ty && ReferenceEquals(model, other.model);
    }

    // paragraphs_internal.h: LineHypothesis::operator==.
    public override bool Equals(object? obj)
    {
        return obj is LineHypothesis other && Equals(other);
    }

    // paragraphs_internal.h: LineHypothesis::operator==.
    public override int GetHashCode()
    {
        return HashCode.Combine((int)ty, model == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(model));
    }
}

internal sealed class RowScratchRegisters
{
    private readonly List<LineHypothesis> hypotheses_ = new List<LineHypothesis>();

    internal RowInfo ri_ = null!;
    internal int lmargin_;
    internal int lindent_;
    internal int rindent_;
    internal int rmargin_;

    // paragraphs.cpp: RowScratchRegisters::Init.
    internal void Init(RowInfo row)
    {
        ri_ = row;
        lmargin_ = 0;
        lindent_ = row.pix_ldistance;
        rmargin_ = 0;
        rindent_ = row.pix_rdistance;
    }

    // paragraphs.cpp: RowScratchRegisters::GetLineType.
    internal LineType GetLineType()
    {
        if (hypotheses_.Count == 0)
        {
            return LineType.LT_UNKNOWN;
        }
        bool has_start = false;
        bool has_body = false;
        foreach (LineHypothesis hypothesis in hypotheses_)
        {
            if (hypothesis.ty == LineType.LT_START)
            {
                has_start = true;
            }
            else if (hypothesis.ty == LineType.LT_BODY)
            {
                has_body = true;
            }
        }
        if (has_start && has_body)
        {
            return LineType.LT_MULTIPLE;
        }
        return has_start ? LineType.LT_START : LineType.LT_BODY;
    }

    // paragraphs.cpp: RowScratchRegisters::GetLineType(const ParagraphModel*).
    internal LineType GetLineType(ParagraphModel? model)
    {
        if (hypotheses_.Count == 0)
        {
            return LineType.LT_UNKNOWN;
        }
        bool has_start = false;
        bool has_body = false;
        foreach (LineHypothesis hypothesis in hypotheses_)
        {
            if (!ReferenceEquals(hypothesis.model, model))
            {
                continue;
            }
            if (hypothesis.ty == LineType.LT_START)
            {
                has_start = true;
            }
            else if (hypothesis.ty == LineType.LT_BODY)
            {
                has_body = true;
            }
        }
        if (has_start && has_body)
        {
            return LineType.LT_MULTIPLE;
        }
        return has_start ? LineType.LT_START : LineType.LT_BODY;
    }

    // paragraphs.cpp: RowScratchRegisters::SetStartLine.
    internal void SetStartLine()
    {
        LineType current = GetLineType();
        if (current == LineType.LT_UNKNOWN || current == LineType.LT_BODY)
        {
            PushBackNew(new LineHypothesis(LineType.LT_START, null));
        }
    }

    // paragraphs.cpp: RowScratchRegisters::SetBodyLine.
    internal void SetBodyLine()
    {
        LineType current = GetLineType();
        if (current == LineType.LT_UNKNOWN || current == LineType.LT_START)
        {
            PushBackNew(new LineHypothesis(LineType.LT_BODY, null));
        }
    }

    // paragraphs.cpp: RowScratchRegisters::AddStartLine.
    internal void AddStartLine(ParagraphModel? model)
    {
        PushBackNew(new LineHypothesis(LineType.LT_START, model));
        hypotheses_.Remove(new LineHypothesis(LineType.LT_START, null));
    }

    // paragraphs.cpp: RowScratchRegisters::AddBodyLine.
    internal void AddBodyLine(ParagraphModel? model)
    {
        PushBackNew(new LineHypothesis(LineType.LT_BODY, model));
        hypotheses_.Remove(new LineHypothesis(LineType.LT_BODY, null));
    }

    // paragraphs_internal.h: RowScratchRegisters::SetUnknown.
    internal void SetUnknown()
    {
        hypotheses_.Clear();
    }

    // paragraphs.cpp: RowScratchRegisters::StartHypotheses.
    internal void StartHypotheses(List<ParagraphModel?> models)
    {
        foreach (LineHypothesis hypothesis in hypotheses_)
        {
            if (hypothesis.ty == LineType.LT_START && Paragraphs.StrongModel(hypothesis.model))
            {
                PushBackNew(models, hypothesis.model);
            }
        }
    }

    // paragraphs.cpp: RowScratchRegisters::StrongHypotheses.
    internal void StrongHypotheses(List<ParagraphModel?> models)
    {
        foreach (LineHypothesis hypothesis in hypotheses_)
        {
            if (Paragraphs.StrongModel(hypothesis.model))
            {
                PushBackNew(models, hypothesis.model);
            }
        }
    }

    // paragraphs.cpp: RowScratchRegisters::NonNullHypotheses.
    internal void NonNullHypotheses(List<ParagraphModel?> models)
    {
        foreach (LineHypothesis hypothesis in hypotheses_)
        {
            if (hypothesis.model != null)
            {
                PushBackNew(models, hypothesis.model);
            }
        }
    }

    // paragraphs.cpp: RowScratchRegisters::DiscardNonMatchingHypotheses.
    internal void DiscardNonMatchingHypotheses(List<ParagraphModel?> models)
    {
        if (models.Count == 0)
        {
            return;
        }
        for (int h = hypotheses_.Count - 1; h >= 0; --h)
        {
            bool found = false;
            foreach (ParagraphModel? model in models)
            {
                if (ReferenceEquals(model, hypotheses_[h].model))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                hypotheses_.RemoveAt(h);
            }
        }
    }

    // paragraphs.cpp: RowScratchRegisters::UniqueStartHypothesis.
    internal ParagraphModel? UniqueStartHypothesis()
    {
        if (hypotheses_.Count != 1 || hypotheses_[0].ty != LineType.LT_START)
        {
            return null;
        }
        return hypotheses_[0].model;
    }

    // paragraphs.cpp: RowScratchRegisters::UniqueBodyHypothesis.
    internal ParagraphModel? UniqueBodyHypothesis()
    {
        if (hypotheses_.Count != 1 || hypotheses_[0].ty != LineType.LT_BODY)
        {
            return null;
        }
        return hypotheses_[0].model;
    }

    // paragraphs_internal.h: RowScratchRegisters::OffsideIndent.
    internal int OffsideIndent(ParagraphJustification justification)
    {
        switch (justification)
        {
            case ParagraphJustification.JUSTIFICATION_RIGHT:
                return lindent_;
            case ParagraphJustification.JUSTIFICATION_LEFT:
                return rindent_;
            default:
                return lindent_ > rindent_ ? lindent_ : rindent_;
        }
    }

    // paragraphs_internal.h: RowScratchRegisters::AlignsideIndent.
    internal int AlignsideIndent(ParagraphJustification justification)
    {
        switch (justification)
        {
            case ParagraphJustification.JUSTIFICATION_RIGHT:
                return rindent_;
            case ParagraphJustification.JUSTIFICATION_LEFT:
                return lindent_;
            default:
                return lindent_ > rindent_ ? lindent_ : rindent_;
        }
    }

    // paragraphs.cpp: push_back_new.
    private void PushBackNew(LineHypothesis hypothesis)
    {
        if (!hypotheses_.Contains(hypothesis))
        {
            hypotheses_.Add(hypothesis);
        }
    }

    // paragraphs.cpp: push_back_new.
    private static void PushBackNew(List<ParagraphModel?> models, ParagraphModel? model)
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

internal sealed class ParagraphTheory
{
    private readonly List<ParagraphModel> models_;
    private readonly List<ParagraphModel> models_we_added_ = new List<ParagraphModel>();

    // paragraphs_internal.h: ParagraphTheory::ParagraphTheory.
    internal ParagraphTheory(List<ParagraphModel> models)
    {
        models_ = models;
    }

    // paragraphs_internal.h: ParagraphTheory::models.
    internal List<ParagraphModel> models()
    {
        return models_;
    }

    // paragraphs.cpp: ParagraphTheory::AddModel.
    internal ParagraphModel AddModel(ParagraphModel model)
    {
        foreach (ParagraphModel existing in models_)
        {
            if (existing.Comparable(model))
            {
                return existing;
            }
        }
        var copy = new ParagraphModel(model.justification(), model.margin(), model.first_indent(),
                                      model.body_indent(), model.tolerance());
        models_.Add(copy);
        models_we_added_.Add(copy);
        return copy;
    }

    // paragraphs.cpp: ParagraphTheory::DiscardUnusedModels.
    internal void DiscardUnusedModels(List<ParagraphModel?> used_models)
    {
        int write = 0;
        for (int read = 0; read < models_.Count; ++read)
        {
            ParagraphModel model = models_[read];
            bool used = ContainsReference(used_models, model);
            bool added = ContainsReference(models_we_added_, model);
            if (used || !added)
            {
                if (read > write)
                {
                    models_[write] = model;
                }
                ++write;
            }
        }
        if (write < models_.Count)
        {
            models_.RemoveRange(write, models_.Count - write);
        }
    }

    // paragraphs.cpp: ParagraphTheory::NonCenteredModels.
    internal void NonCenteredModels(List<ParagraphModel?> models)
    {
        foreach (ParagraphModel model in models_)
        {
            if (model.justification() != ParagraphJustification.JUSTIFICATION_CENTER)
            {
                AddUniqueReference(models, model);
            }
        }
    }

    // paragraphs.cpp: ParagraphTheory::IndexOf.
    internal int IndexOf(ParagraphModel? model)
    {
        for (int i = 0; i < models_.Count; ++i)
        {
            if (ReferenceEquals(models_[i], model))
            {
                return i;
            }
        }
        return -1;
    }

    // paragraphs.cpp: ParagraphTheory::Fits.
    internal ParagraphModel? Fits(List<RowScratchRegisters> rows, int start, int end)
    {
        foreach (ParagraphModel model in models_)
        {
            if (model.justification() != ParagraphJustification.JUSTIFICATION_CENTER &&
                Paragraphs.RowsFitModel(rows, start, end, model))
            {
                return model;
            }
        }
        return null;
    }

    // paragraphs.cpp: push_back_new.
    private static void AddUniqueReference(List<ParagraphModel?> models, ParagraphModel model)
    {
        if (!ContainsReference(models, model))
        {
            models.Add(model);
        }
    }

    // paragraphs.cpp: contains.
    private static bool ContainsReference<T>(List<T> items, T item) where T : class?
    {
        foreach (T existing in items)
        {
            if (ReferenceEquals(existing, item))
            {
                return true;
            }
        }
        return false;
    }
}
