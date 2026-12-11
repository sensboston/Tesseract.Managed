// Port of Tesseract 5.5.5 src/classify/classify.h and classify.cpp, as far as the LSTM build
// (DISABLED_LEGACY_ENGINE) compiles them: a shell that holds the Dict and four parameters.
//
// Not ported: everything in classify.h that is under #ifndef DISABLED_LEGACY_ENGINE (the
// adaptive classifier, the templates, the feature extractor, the old matcher and their
// parameters). The LSTM build of upstream has no such members either.
//
// Notes on fidelity:
// - Upstream Tesseract derives from Wordrec, which derives from Classify, CCStruct and CCUtil;
//   the port has one class. This file is the Classify part of
//   the partial class Tesseract. The four member parameters are created by LstmParams (in the
//   native registration order) and found by name, as the Dict constructor does for its own.
// - Classify::dict_ is a Dict made with the parameter registry of the engine. Its language and
//   file name members (upstream: read through getCCUtil()) are set by init_tesseract_lang_data.

using Tesseract.CCUtil;
using DictClass = Tesseract.Dict.Dict;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // classify.cpp: the member parameters of Classify::Classify.
    internal IntParam classify_debug_level = null!;
    internal BoolParam classify_bln_numeric_mode = null!;
    internal DoubleParam classify_max_rating_ratio = null!;
    internal DoubleParam classify_max_certainty_margin = null!;

    // classify.h: Classify::dict_.
    private DictClass dict_ = null!;

    // classify.cpp: Classify::Classify. Finds the parameters and makes the Dict.
    private void InitClassify(ParamsVectors m)
    {
        classify_debug_level = ParamsLookup.FindInt(m, "classify_debug_level");
        classify_bln_numeric_mode = ParamsLookup.FindBool(m, "classify_bln_numeric_mode");
        classify_max_rating_ratio = ParamsLookup.FindDouble(m, "classify_max_rating_ratio");
        classify_max_certainty_margin = ParamsLookup.FindDouble(m, "classify_max_certainty_margin");
        dict_ = new DictClass(unicharset, m, string.Empty);
    }

    // classify.h: Classify::getDict (virtual; Tesseract overrides it, see getDict).
    internal DictClass ClassifyGetDict()
    {
        return dict_;
    }
}
