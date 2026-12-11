// Helpers to find a registered parameter by name, for classes that hold their parameters as
// fields (upstream: the *_MEMBER macros and the file-scope *_VAR parameters).

using System;

namespace Tesseract.CCUtil;

/// <summary>Finds registered parameters by name.</summary>
internal static class ParamsLookup
{
    // The registry is built from the catalog (LstmParamsData), so a missing name is a
    // programming error.
    internal static IntParam FindInt(ParamsVectors vec, string name)
    {
        ArgumentNullException.ThrowIfNull(vec);
        foreach (IntParam p in vec.IntParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }

        throw new InvalidOperationException("Integer parameter not registered: " + name);
    }

    // Finds an integer parameter of this port that upstream does not have (ParamsVectors.ExtraIntParams); null if the
    // vector has none of that name.
    internal static IntParam? FindExtraInt(ParamsVectors vec, string name)
    {
        ArgumentNullException.ThrowIfNull(vec);
        foreach (IntParam p in vec.ExtraIntParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }

        return null;
    }

    internal static BoolParam FindBool(ParamsVectors vec, string name)
    {
        ArgumentNullException.ThrowIfNull(vec);
        foreach (BoolParam p in vec.BoolParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }

        throw new InvalidOperationException("Boolean parameter not registered: " + name);
    }

    internal static DoubleParam FindDouble(ParamsVectors vec, string name)
    {
        ArgumentNullException.ThrowIfNull(vec);
        foreach (DoubleParam p in vec.DoubleParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }

        throw new InvalidOperationException("Double parameter not registered: " + name);
    }
}
