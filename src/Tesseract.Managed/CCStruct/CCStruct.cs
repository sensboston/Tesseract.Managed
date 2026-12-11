// Port of Tesseract 5.5.5 src/ccstruct/ccstruct.h (there is no ccstruct.cpp).
//
// Upstream CCStruct derives from CCUtil and so owns the member parameter registry (params()).
// In this port the registry is LstmParams (CCUtil/Params.cs), which CCStruct keeps and hands out
// through Params; the three layers above CCUtil in the class chain (Classify, Wordrec,
// Tesseract) are flattened into the Tesseract class.
//
// Not ported: nothing; the header has only the constants and the base class.

using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>Constants of the character cell and the base of the engine class (ccstruct.h: CCStruct).</summary>
internal sealed class CCStruct
{
    // ccstruct.h: kDescenderFraction. APPROXIMATIONS of the fractions of the character cell
    // taken by the descenders, ascenders, and x-height.
    internal const double kDescenderFraction = 0.25;

    // ccstruct.h: kXHeightFraction.
    internal const double kXHeightFraction = 0.5;

    // ccstruct.h: kAscenderFraction.
    internal const double kAscenderFraction = 0.25;

    // ccstruct.h: kXHeightCapRatio. Derived value giving the x-height as a fraction of cap-height.
    internal const double kXHeightCapRatio = kXHeightFraction / (kXHeightFraction + kAscenderFraction);

    // ccutil.h: CCUtil::params() and the global parameters, as one registry.
    internal LstmParams Params { get; }

    internal CCStruct(LstmParams parameters)
    {
        Params = parameters;
    }

    // ccutil.h: CCUtil::params().
    internal ParamsVectors params_()
    {
        return Params.MemberParams;
    }
}
