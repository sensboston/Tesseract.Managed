// Port of Tesseract 5.5.5 src/dict/matchdefs.h.
//
// Not ported: CLASS_ID, NO_CLASS, PROTO_ID, NO_PROTO and FEATURE_ID belong to the legacy
// classifier; the LSTM recognition path only uses MAX_NUM_CLASSES (checked when a dawg is
// read).

namespace Tesseract.Dict;

/// <summary>Constants from dict/matchdefs.h.</summary>
internal static class MatchDefs
{
    // matchdefs.h: MAX_NUM_CLASSES (INT16_MAX). The maximum number of classes defined for
    // any matcher and the maximum class id.
    internal const int MAX_NUM_CLASSES = short.MaxValue;
}
