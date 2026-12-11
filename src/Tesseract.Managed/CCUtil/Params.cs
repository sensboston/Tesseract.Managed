// Port of Tesseract 5.5.5 src/ccutil/params.h and src/ccutil/params.cpp, plus
// the per-instance parameter registry and config-loading entry points from
// src/ccmain/tessedit.cpp (read_config_file, init_tesseract_lang_data config
// phase) and src/arch/simddetect.cpp (dotproduct normalization).
//
// Parameters belong to an engine instance,
// not to the process: upstream's GlobalParams() singleton is replaced by an
// explicit ParamsVectors globalParams parameter on ParamUtils (with a per-engine
// LstmParamSet owning both the 155 former file-scope parameters and the 332
// member parameters of the LSTM-only build).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Constraints on what kind of parameters <c>ParamUtils.SetParam</c> may modify.</summary>
internal enum SetParamConstraint
{
    // params.h: SET_PARAM_CONSTRAINT_NONE.
    None = 0,

    // params.h: SET_PARAM_CONSTRAINT_DEBUG_ONLY.
    DebugOnly = 1,

    // params.h: SET_PARAM_CONSTRAINT_NON_DEBUG_ONLY.
    NonDebugOnly = 2,

    // params.h: SET_PARAM_CONSTRAINT_NON_INIT_ONLY.
    NonInitOnly = 3,
}

/// <summary>Typed lists of registered parameters (<c>ParamsVectors</c> in <c>ccutil/params.h</c>).</summary>
internal sealed class ParamsVectors
{
    // params.h: ParamsVectors::int_params.
    internal List<IntParam> IntParams { get; } = new List<IntParam>();

    // Integer parameters of this port that upstream does not have (for example lstm_parallel_lines). They are found by
    // SetParam, GetParam and GetIntVariable like the others, but they are kept apart so that the parameter dumps (print
    // params, tessedit_write_params_to_file) and the counts stay those of upstream.
    internal List<IntParam> ExtraIntParams { get; } = new List<IntParam>();

    // params.h: ParamsVectors::bool_params.
    internal List<BoolParam> BoolParams { get; } = new List<BoolParam>();

    // params.h: ParamsVectors::string_params.
    internal List<StringParam> StringParams { get; } = new List<StringParam>();

    // params.h: ParamsVectors::double_params.
    internal List<DoubleParam> DoubleParams { get; } = new List<DoubleParam>();
}

/// <summary>Base class of Tesseract tunable parameters (<c>Param</c> in <c>ccutil/params.h</c>).</summary>
internal abstract class Param
{
    private readonly string name;
    private readonly string info;
    private readonly bool init;
    private readonly bool debug;

    // params.h: Param::Param.
    protected Param(string name, string comment, bool init)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(comment);
        this.name = name;
        info = comment;
        this.init = init;
        debug = name.Contains("debug", StringComparison.Ordinal) ||
                name.Contains("display", StringComparison.Ordinal);
    }

    // params.h: Param::name_str.
    internal string NameStr()
    {
        return name;
    }

    // params.h: Param::info_str.
    internal string InfoStr()
    {
        return info;
    }

    // params.h: Param::is_init.
    internal bool IsInit()
    {
        return init;
    }

    // params.h: Param::is_debug.
    internal bool IsDebug()
    {
        return debug;
    }

    // params.h: Param::constraint_ok.
    internal bool ConstraintOk(SetParamConstraint constraint)
    {
        return constraint == SetParamConstraint.None ||
               (constraint == SetParamConstraint.DebugOnly && IsDebug()) ||
               (constraint == SetParamConstraint.NonDebugOnly && !IsDebug()) ||
               (constraint == SetParamConstraint.NonInitOnly && !IsInit());
    }
}

/// <summary>32-bit signed integer parameter (<c>IntParam</c> in <c>ccutil/params.h</c>).</summary>
internal sealed class IntParam : Param, IDisposable
{
    private readonly int defaultValue;
    private List<IntParam>? paramsVec;
    private int value;

    // params.h: IntParam::IntParam.
    internal IntParam(int value, string name, string comment, bool init, ParamsVectors vec)
        : base(name, comment, init)
    {
        ArgumentNullException.ThrowIfNull(vec);
        this.value = value;
        defaultValue = value;
        paramsVec = vec.IntParams;
        vec.IntParams.Add(this);
    }

    // Registers a parameter that upstream does not have in ParamsVectors.ExtraIntParams.
    internal IntParam(int value, string name, string comment, ParamsVectors vec)
        : base(name, comment, false)
    {
        ArgumentNullException.ThrowIfNull(vec);
        this.value = value;
        defaultValue = value;
        paramsVec = vec.ExtraIntParams;
        vec.ExtraIntParams.Add(this);
    }

    // params.h: IntParam::operator int32_t.
    internal int Value
    {
        get => value;
        set => this.value = value;
    }

    // params.h: IntParam::operator int32_t.
    public static implicit operator int(IntParam param)
    {
        return param.value;
    }

    // params.h: IntParam::set_value.
    internal void SetValue(int newValue)
    {
        value = newValue;
    }

    // params.h: IntParam::ResetToDefault.
    internal void ResetToDefault()
    {
        value = defaultValue;
    }

    // params.h: IntParam::ResetFrom.
    internal void ResetFrom(ParamsVectors vec)
    {
        ArgumentNullException.ThrowIfNull(vec);
        for (int i = 0; i < vec.IntParams.Count; i++)
        {
            IntParam param = vec.IntParams[i];
            if (string.Equals(param.NameStr(), NameStr(), StringComparison.Ordinal))
            {
                value = param.value;
                break;
            }
        }
    }

    // params.h: IntParam::~IntParam.
    public void Dispose()
    {
        if (paramsVec != null)
        {
            ParamUtils.RemoveParam(this, paramsVec);
            paramsVec = null;
        }
    }
}

/// <summary>Boolean parameter (<c>BoolParam</c> in <c>ccutil/params.h</c>).</summary>
internal sealed class BoolParam : Param, IDisposable
{
    private readonly bool defaultValue;
    private List<BoolParam>? paramsVec;
    private bool value;

    // params.h: BoolParam::BoolParam.
    internal BoolParam(bool value, string name, string comment, bool init, ParamsVectors vec)
        : base(name, comment, init)
    {
        ArgumentNullException.ThrowIfNull(vec);
        this.value = value;
        defaultValue = value;
        paramsVec = vec.BoolParams;
        vec.BoolParams.Add(this);
    }

    // params.h: BoolParam::operator bool.
    internal bool Value
    {
        get => value;
        set => this.value = value;
    }

    // params.h: BoolParam::operator bool.
    public static implicit operator bool(BoolParam param)
    {
        return param.value;
    }

    // params.h: BoolParam::set_value.
    internal void SetValue(bool newValue)
    {
        value = newValue;
    }

    // params.h: BoolParam::ResetToDefault.
    internal void ResetToDefault()
    {
        value = defaultValue;
    }

    // params.h: BoolParam::ResetFrom.
    internal void ResetFrom(ParamsVectors vec)
    {
        ArgumentNullException.ThrowIfNull(vec);
        for (int i = 0; i < vec.BoolParams.Count; i++)
        {
            BoolParam param = vec.BoolParams[i];
            if (string.Equals(param.NameStr(), NameStr(), StringComparison.Ordinal))
            {
                value = param.value;
                break;
            }
        }
    }

    // params.h: BoolParam::~BoolParam.
    public void Dispose()
    {
        if (paramsVec != null)
        {
            ParamUtils.RemoveParam(this, paramsVec);
            paramsVec = null;
        }
    }
}

/// <summary>UTF-8 string parameter (<c>StringParam</c> in <c>ccutil/params.h</c>).</summary>
internal sealed class StringParam : Param, IDisposable
{
    private readonly string defaultValue;
    private List<StringParam>? paramsVec;
    private string value;

    // params.h: StringParam::StringParam.
    internal StringParam(string value, string name, string comment, bool init, ParamsVectors vec)
        : base(name, comment, init)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(vec);
        this.value = value;
        defaultValue = value;
        paramsVec = vec.StringParams;
        vec.StringParams.Add(this);
    }

    // params.h: StringParam::operator std::string&.
    internal string Value
    {
        get => value;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            this.value = value;
        }
    }

    // params.h: StringParam::operator std::string&.
    public static implicit operator string(StringParam param)
    {
        return param.value;
    }

    // params.h: StringParam::c_str.
    internal string CStr()
    {
        return value;
    }

    // params.h: StringParam::contains.
    internal bool Contains(char c)
    {
        return value.IndexOf(c, StringComparison.Ordinal) >= 0;
    }

    // params.h: StringParam::empty.
    internal bool Empty()
    {
        return value.Length == 0;
    }

    // params.h: StringParam::set_value.
    internal void SetValue(string newValue)
    {
        ArgumentNullException.ThrowIfNull(newValue);
        value = newValue;
    }

    // params.h: StringParam::ResetToDefault.
    internal void ResetToDefault()
    {
        value = defaultValue;
    }

    // params.h: StringParam::ResetFrom.
    internal void ResetFrom(ParamsVectors vec)
    {
        ArgumentNullException.ThrowIfNull(vec);
        for (int i = 0; i < vec.StringParams.Count; i++)
        {
            StringParam param = vec.StringParams[i];
            if (string.Equals(param.NameStr(), NameStr(), StringComparison.Ordinal))
            {
                value = param.value;
                break;
            }
        }
    }

    // params.h: StringParam::~StringParam.
    public void Dispose()
    {
        if (paramsVec != null)
        {
            ParamUtils.RemoveParam(this, paramsVec);
            paramsVec = null;
        }
    }
}

/// <summary>Double-precision floating-point parameter (<c>DoubleParam</c> in <c>ccutil/params.h</c>).</summary>
internal sealed class DoubleParam : Param, IDisposable
{
    private readonly double defaultValue;
    private List<DoubleParam>? paramsVec;
    private double value;

    // params.h: DoubleParam::DoubleParam.
    internal DoubleParam(double value, string name, string comment, bool init, ParamsVectors vec)
        : base(name, comment, init)
    {
        ArgumentNullException.ThrowIfNull(vec);
        this.value = value;
        defaultValue = value;
        paramsVec = vec.DoubleParams;
        vec.DoubleParams.Add(this);
    }

    // params.h: DoubleParam::operator double.
    internal double Value
    {
        get => value;
        set => this.value = value;
    }

    // params.h: DoubleParam::operator double.
    public static implicit operator double(DoubleParam param)
    {
        return param.value;
    }

    // params.h: DoubleParam::set_value.
    internal void SetValue(double newValue)
    {
        value = newValue;
    }

    // params.h: DoubleParam::ResetToDefault.
    internal void ResetToDefault()
    {
        value = defaultValue;
    }

    // params.h: DoubleParam::ResetFrom.
    internal void ResetFrom(ParamsVectors vec)
    {
        ArgumentNullException.ThrowIfNull(vec);
        for (int i = 0; i < vec.DoubleParams.Count; i++)
        {
            DoubleParam param = vec.DoubleParams[i];
            if (string.Equals(param.NameStr(), NameStr(), StringComparison.Ordinal))
            {
                value = param.value;
                break;
            }
        }
    }

    // params.h: DoubleParam::~DoubleParam.
    public void Dispose()
    {
        if (paramsVec != null)
        {
            ParamUtils.RemoveParam(this, paramsVec);
            paramsVec = null;
        }
    }
}

/// <summary>Parameter lookup, parsing, formatting, and config-file loading (<c>ParamUtils</c> in <c>ccutil/params.h</c>).</summary>
internal static class ParamUtils
{
    // host.h: MAX_PATH on POSIX (PATH_MAX = 4096) used by ReadParamsFromFp's `char line[MAX_PATH]`.
    internal const int MaxPathBytes = 4096;

    // Powers of 10 cached for exact rational %.6g formatting.
    private static readonly BigInteger Ten = new BigInteger(10);

    // params.cpp: ParamUtils::ReadParamsFile.
    internal static bool ReadParamsFile(
        string file,
        SetParamConstraint constraint,
        ParamsVectors globalParams,
        ParamsVectors memberParams)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(globalParams);
        ArgumentNullException.ThrowIfNull(memberParams);

        var fp = new TFile();
        if (!fp.Open(file))
        {
            TessLog.TPrintf("read_params_file: Can't open " + file + "\n");
            return true;
        }

        return ReadParamsFromFp(constraint, fp, globalParams, memberParams);
    }

    // params.cpp: ParamUtils::ReadParamsFromFp.
    internal static bool ReadParamsFromFp(
        SetParamConstraint constraint,
        TFile fp,
        ParamsVectors globalParams,
        ParamsVectors memberParams)
    {
        ArgumentNullException.ThrowIfNull(fp);
        ArgumentNullException.ThrowIfNull(globalParams);
        ArgumentNullException.ThrowIfNull(memberParams);

        byte[] line = new byte[MaxPathBytes];
        bool anyerr = false;

        while (true)
        {
            int readLen = fp.FGets(line);
            if (readLen == 0)
            {
                break;
            }

            // Upstream uses C string functions (`strlen`, `*valptr`) on `line`, so an
            // embedded NUL byte terminates the visible string early.
            int strLen = 0;
            while (strLen < readLen && line[strLen] != 0)
            {
                strLen++;
            }

            if (strLen == 0)
            {
                // Equivalent to line[0] == '\0': SetParam("", "", ...) -> not found -> warning.
                // Wait: check what upstream does if line[0] == '\0'!
                // line[0] != '\r' && line[0] != '\n' && line[0] != '#' is true for '\0',
                // chomp_string("") leaves "", valptr="" -> SetParam("", "", ...).
            }

            byte first = strLen > 0 ? line[0] : (byte)0;
            if (first != (byte)'\r' && first != (byte)'\n' && first != (byte)'#')
            {
                // helpers.h: chomp_string removes trailing '\n' and '\r' only.
                while (strLen > 0 && (line[strLen - 1] == (byte)'\n' || line[strLen - 1] == (byte)'\r'))
                {
                    strLen--;
                }

                int valIdx = 0;
                while (valIdx < strLen && line[valIdx] != (byte)' ' && line[valIdx] != (byte)'\t')
                {
                    valIdx++;
                }

                int nameLen = valIdx;
                if (valIdx < strLen)
                {
                    do
                    {
                        valIdx++;
                    }
                    while (valIdx < strLen && (line[valIdx] == (byte)' ' || line[valIdx] == (byte)'\t'));
                }

                string name = Encoding.UTF8.GetString(line, 0, nameLen);
                string val = valIdx < strLen ? Encoding.UTF8.GetString(line, valIdx, strLen - valIdx) : string.Empty;

                bool foundit = SetParam(name, val, constraint, globalParams, memberParams);
                if (!foundit)
                {
                    anyerr = true;
                    TessLog.TPrintf("Warning: Parameter not found: " + name + "\n");
                }
            }
        }

        return anyerr;
    }

    // params.cpp: ParamUtils::SetParam.
    internal static bool SetParam(
        string name,
        string value,
        SetParamConstraint constraint,
        ParamsVectors globalParams,
        ParamsVectors memberParams)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(globalParams);
        ArgumentNullException.ThrowIfNull(memberParams);

        StringParam? sp = FindParam(name, globalParams.StringParams, memberParams.StringParams);
        if (sp != null && sp.ConstraintOk(constraint))
        {
            sp.SetValue(value);
        }

        if (value.Length == 0)
        {
            return sp != null;
        }

        IntParam? ip = FindParam(name, globalParams.IntParams, memberParams.IntParams) ??
                       FindParam(name, globalParams.ExtraIntParams, memberParams.ExtraIntParams);
        if (ip != null && ip.ConstraintOk(constraint))
        {
            int intval = ParseClassicStreamInt32(value);
            if (intval != int.MinValue)
            {
                ip.SetValue(intval);
            }
        }

        BoolParam? bp = FindParam(name, globalParams.BoolParams, memberParams.BoolParams);
        if (bp != null && bp.ConstraintOk(constraint))
        {
            char c = value[0];
            if (c == 'T' || c == 't' || c == 'Y' || c == 'y' || c == '1')
            {
                bp.SetValue(true);
            }
            else if (c == 'F' || c == 'f' || c == 'N' || c == 'n' || c == '0')
            {
                bp.SetValue(false);
            }
        }

        DoubleParam? dp = FindParam(name, globalParams.DoubleParams, memberParams.DoubleParams);
        if (dp != null && dp.ConstraintOk(constraint))
        {
            double doubleval = ParseClassicStreamDouble(value);
            if (!double.IsNaN(doubleval))
            {
                dp.SetValue(doubleval);
            }
        }

        return sp != null || ip != null || bp != null || dp != null;
    }

    // params.h: ParamUtils::FindParam<T>.
    internal static T? FindParam<T>(string name, IReadOnlyList<T> globalVec, IReadOnlyList<T> memberVec)
        where T : Param
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(globalVec);
        ArgumentNullException.ThrowIfNull(memberVec);

        for (int i = 0; i < globalVec.Count; i++)
        {
            T param = globalVec[i];
            if (string.Equals(param.NameStr(), name, StringComparison.Ordinal))
            {
                return param;
            }
        }

        for (int i = 0; i < memberVec.Count; i++)
        {
            T param = memberVec[i];
            if (string.Equals(param.NameStr(), name, StringComparison.Ordinal))
            {
                return param;
            }
        }

        return null;
    }

    // params.h: ParamUtils::RemoveParam<T>.
    internal static void RemoveParam<T>(T paramPtr, List<T> vec)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(paramPtr);
        ArgumentNullException.ThrowIfNull(vec);

        for (int i = 0; i < vec.Count; i++)
        {
            if (ReferenceEquals(vec[i], paramPtr))
            {
                vec.RemoveAt(i);
                break;
            }
        }
    }

    // params.cpp: ParamUtils::GetParamAsString.
    internal static bool GetParamAsString(
        string name,
        ParamsVectors globalParams,
        ParamsVectors memberParams,
        out string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(globalParams);
        ArgumentNullException.ThrowIfNull(memberParams);

        StringParam? sp = FindParam(name, globalParams.StringParams, memberParams.StringParams);
        if (sp != null)
        {
            value = sp.CStr();
            return true;
        }

        IntParam? ip = FindParam(name, globalParams.IntParams, memberParams.IntParams) ??
                       FindParam(name, globalParams.ExtraIntParams, memberParams.ExtraIntParams);
        if (ip != null)
        {
            value = ip.Value.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        BoolParam? bp = FindParam(name, globalParams.BoolParams, memberParams.BoolParams);
        if (bp != null)
        {
            value = bp.Value ? "1" : "0";
            return true;
        }

        DoubleParam? dp = FindParam(name, globalParams.DoubleParams, memberParams.DoubleParams);
        if (dp != null)
        {
            value = FormatClassicDouble(dp.Value);
            return true;
        }

        value = string.Empty;
        return false;
    }

    // params.cpp: ParamUtils::PrintParams writing to TextWriter with '\n' line endings.
    internal static void PrintParams(
        TextWriter writer,
        ParamsVectors globalParams,
        ParamsVectors? memberParams)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(globalParams);

        writer.Write(PrintParamsToString(globalParams, memberParams));
    }

    // params.cpp: ParamUtils::PrintParams returning the exact string written to FILE*.
    internal static string PrintParamsToString(
        ParamsVectors globalParams,
        ParamsVectors? memberParams)
    {
        ArgumentNullException.ThrowIfNull(globalParams);

        var sb = new StringBuilder(32768);
        int numIterations = memberParams == null ? 1 : 2;
        for (int v = 0; v < numIterations; v++)
        {
            ParamsVectors vec = v == 0 ? globalParams : memberParams!;
            for (int i = 0; i < vec.IntParams.Count; i++)
            {
                IntParam p = vec.IntParams[i];
                sb.Append(p.NameStr());
                sb.Append('\t');
                sb.Append(p.Value.ToString(CultureInfo.InvariantCulture));
                sb.Append('\t');
                sb.Append(p.InfoStr());
                sb.Append('\n');
            }

            for (int i = 0; i < vec.BoolParams.Count; i++)
            {
                BoolParam p = vec.BoolParams[i];
                sb.Append(p.NameStr());
                sb.Append('\t');
                sb.Append(p.Value ? '1' : '0');
                sb.Append('\t');
                sb.Append(p.InfoStr());
                sb.Append('\n');
            }

            for (int i = 0; i < vec.StringParams.Count; i++)
            {
                StringParam p = vec.StringParams[i];
                sb.Append(p.NameStr());
                sb.Append('\t');
                sb.Append(p.CStr());
                sb.Append('\t');
                sb.Append(p.InfoStr());
                sb.Append('\n');
            }

            for (int i = 0; i < vec.DoubleParams.Count; i++)
            {
                DoubleParam p = vec.DoubleParams[i];
                sb.Append(p.NameStr());
                sb.Append('\t');
                sb.Append(FormatClassicDouble(p.Value));
                sb.Append('\t');
                sb.Append(p.InfoStr());
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    // params.cpp: ParamUtils::ResetToDefaults.
    internal static void ResetToDefaults(ParamsVectors globalParams, ParamsVectors? memberParams)
    {
        ArgumentNullException.ThrowIfNull(globalParams);

        int numIterations = memberParams == null ? 1 : 2;
        for (int v = 0; v < numIterations; v++)
        {
            ParamsVectors vec = v == 0 ? globalParams : memberParams!;
            for (int i = 0; i < vec.IntParams.Count; i++)
            {
                vec.IntParams[i].ResetToDefault();
            }

            for (int i = 0; i < vec.ExtraIntParams.Count; i++)
            {
                vec.ExtraIntParams[i].ResetToDefault();
            }

            for (int i = 0; i < vec.BoolParams.Count; i++)
            {
                vec.BoolParams[i].ResetToDefault();
            }

            for (int i = 0; i < vec.StringParams.Count; i++)
            {
                vec.StringParams[i].ResetToDefault();
            }

            for (int i = 0; i < vec.DoubleParams.Count; i++)
            {
                vec.DoubleParams[i].ResetToDefault();
            }
        }
    }

    // libstdc++ std::stringstream (std::locale::classic()) `stream >> intval` with
    // `int intval = INT_MIN;` from params.cpp:
    // - Skips leading C-locale whitespace.
    // - If EOF after whitespace, leaves `intval = INT_MIN`.
    // - Parses optional +/- and base-10 digits.
    // - If no digits follow, C++11 num_get writes 0 (`intval = 0`).
    // - If > INT_MAX, clamps to INT_MAX; if <= INT_MIN, clamps to INT_MIN (which hits
    //   upstream's `if (intval != INT_MIN)` guard and leaves the parameter unchanged).
    internal static int ParseClassicStreamInt32(string text)
    {
        // Upstream constructs std::stringstream(const char*), which stops at the first NUL.
        int nulIdx = text.IndexOf('\0');
        ReadOnlySpan<char> span = nulIdx >= 0 ? text.AsSpan(0, nulIdx) : text.AsSpan();

        int idx = 0;
        while (idx < span.Length && IsClassicSpace(span[idx]))
        {
            idx++;
        }

        if (idx >= span.Length)
        {
            return int.MinValue;
        }

        bool negative = false;
        if (span[idx] == '+' || span[idx] == '-')
        {
            negative = span[idx] == '-';
            idx++;
        }

        if (idx >= span.Length || span[idx] < '0' || span[idx] > '9')
        {
            return 0;
        }

        ulong acc = 0;
        bool overflow = false;
        while (idx < span.Length && span[idx] >= '0' && span[idx] <= '9')
        {
            uint digit = (uint)(span[idx] - '0');
            if (!overflow)
            {
                if (acc > 214748364UL)
                {
                    overflow = true;
                }
                else
                {
                    acc = acc * 10UL + digit;
                    if (!negative && acc > (ulong)int.MaxValue)
                    {
                        overflow = true;
                    }
                    else if (negative && acc > 2147483648UL)
                    {
                        overflow = true;
                    }
                }
            }

            idx++;
        }

        if (overflow)
        {
            return negative ? int.MinValue : int.MaxValue;
        }

        if (negative)
        {
            return acc == 2147483648UL ? int.MinValue : -(int)acc;
        }

        return (int)acc;
    }

    // libstdc++ std::stringstream (std::locale::classic()) `stream >> doubleval` with
    // `double doubleval = NAN;` from params.cpp:
    // - Skips leading C-locale whitespace.
    // - If EOF after whitespace, leaves `doubleval = NAN`.
    // - Accepts decimal float grammar `[+-]? (digits ('.' digits?)? | '.' digits) ([eE] [+-]? digits)?`.
    //   Note: C++ num_get Stage 2 rejects "inf"/"infinity"/"nan" and "0x..." hex floats:
    //   - "inf"/"nan" collect 0 valid characters -> doubleval = 0.0.
    //   - "0x10" collects "0" and stops before 'x' -> doubleval = 0.0.
    //   - "1e+" collects "1e+" with no exponent digits -> strtod fails -> doubleval = 0.0.
    // - Overflow clamps to +/-double.MaxValue (DBL_MAX), not +/-Infinity.
    internal static double ParseClassicStreamDouble(string text)
    {
        int nulIdx = text.IndexOf('\0');
        ReadOnlySpan<char> span = nulIdx >= 0 ? text.AsSpan(0, nulIdx) : text.AsSpan();

        int idx = 0;
        while (idx < span.Length && IsClassicSpace(span[idx]))
        {
            idx++;
        }

        if (idx >= span.Length)
        {
            return double.NaN;
        }

        int start = idx;
        bool negative = false;
        if (span[idx] == '+' || span[idx] == '-')
        {
            negative = span[idx] == '-';
            idx++;
        }

        int digitsBeforeDot = 0;
        while (idx < span.Length && span[idx] >= '0' && span[idx] <= '9')
        {
            digitsBeforeDot++;
            idx++;
        }

        int digitsAfterDot = 0;
        if (idx < span.Length && span[idx] == '.')
        {
            idx++;
            while (idx < span.Length && span[idx] >= '0' && span[idx] <= '9')
            {
                digitsAfterDot++;
                idx++;
            }
        }

        if (digitsBeforeDot == 0 && digitsAfterDot == 0)
        {
            return 0.0;
        }

        if (idx < span.Length && (span[idx] == 'e' || span[idx] == 'E'))
        {
            idx++;
            if (idx < span.Length && (span[idx] == '+' || span[idx] == '-'))
            {
                idx++;
            }

            int expDigits = 0;
            while (idx < span.Length && span[idx] >= '0' && span[idx] <= '9')
            {
                expDigits++;
                idx++;
            }

            if (expDigits == 0)
            {
                // Stage 2 in libstdc++ num_get::do_get accumulates 'e'/'E' and sign into the
                // candidate buffer, which then fails __convert_to_v / strtod, setting 0.0!
                return 0.0;
            }
        }

        ReadOnlySpan<char> token = span.Slice(start, idx - start);
        if (double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double parsed))
        {
            if (double.IsPositiveInfinity(parsed))
            {
                return double.MaxValue;
            }

            if (double.IsNegativeInfinity(parsed))
            {
                return -double.MaxValue;
            }

            return parsed;
        }

        // .NET 8/10 double.TryParse returns false with OverflowException semantics only on earlier frameworks;
        // on .NET Core 3.0+ TryParse returns true with PositiveInfinity/NegativeInfinity on overflow, handled above.
        return negative ? -double.MaxValue : double.MaxValue;
    }

    // Exact glibc printf("%.6g") / libstdc++ classic ostringstream default double formatter.
    // Uses exact BigInteger rational arithmetic on the IEEE-754 binary64 value with
    // round-half-to-even at 6 significant digits so Linux, Windows, and macOS produce
    // byte-identical output for every possible 64-bit IEEE-754 bit pattern.
    internal static string FormatClassicDouble(double value)
    {
        ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
        bool negative = (bits >> 63) != 0;
        int rawExp = (int)((bits >> 52) & 0x7FFUL);
        ulong rawFrac = bits & 0x000FFFFFFFFFFFFFUL;
        string prefix = negative ? "-" : string.Empty;

        if (rawExp == 0x7FF)
        {
            return rawFrac == 0 ? prefix + "inf" : prefix + "nan";
        }

        if (rawExp == 0 && rawFrac == 0)
        {
            return prefix + "0";
        }

        ulong mantissa;
        int exp2;
        if (rawExp == 0)
        {
            mantissa = rawFrac;
            exp2 = 1 - 1023 - 52;
        }
        else
        {
            mantissa = (1UL << 52) | rawFrac;
            exp2 = rawExp - 1023 - 52;
        }

        BigInteger num;
        BigInteger den;
        if (exp2 >= 0)
        {
            num = new BigInteger(mantissa) << exp2;
            den = BigInteger.One;
        }
        else
        {
            num = new BigInteger(mantissa);
            den = BigInteger.One << (-exp2);
        }

        int k = (int)Math.Floor(Math.Log10(Math.Abs(value)));
        while (GreaterOrEqualPow10(num, den, k + 1))
        {
            k++;
        }

        while (!GreaterOrEqualPow10(num, den, k))
        {
            k--;
        }

        int shift10 = 5 - k;
        BigInteger scaledNum;
        BigInteger scaledDen;
        if (shift10 >= 0)
        {
            scaledNum = num * BigInteger.Pow(Ten, shift10);
            scaledDen = den;
        }
        else
        {
            scaledNum = num;
            scaledDen = den * BigInteger.Pow(Ten, -shift10);
        }

        BigInteger q = BigInteger.DivRem(scaledNum, scaledDen, out BigInteger r);
        int cmp = (r << 1).CompareTo(scaledDen);
        if (cmp > 0 || (cmp == 0 && !q.IsEven))
        {
            q += BigInteger.One;
        }

        int qInt = (int)q;
        if (qInt == 1_000_000)
        {
            qInt = 100_000;
            k++;
        }

        string digits = qInt.ToString(CultureInfo.InvariantCulture);

        if (k >= -4 && k < 6)
        {
            if (k >= 0)
            {
                int intDigits = k + 1;
                if (intDigits >= 6)
                {
                    return prefix + digits;
                }

                int fracEnd = 6;
                while (fracEnd > intDigits && digits[fracEnd - 1] == '0')
                {
                    fracEnd--;
                }

                if (fracEnd == intDigits)
                {
                    return prefix + digits.Substring(0, intDigits);
                }

                return string.Concat(
                    prefix,
                    digits.AsSpan(0, intDigits),
                    ".",
                    digits.AsSpan(intDigits, fracEnd - intDigits));
            }
            else
            {
                int leadingZeros = -1 - k;
                int fracEnd = 6;
                while (fracEnd > 0 && digits[fracEnd - 1] == '0')
                {
                    fracEnd--;
                }

                var sb = new StringBuilder(prefix.Length + 2 + leadingZeros + fracEnd);
                sb.Append(prefix);
                sb.Append("0.");
                sb.Append('0', leadingZeros);
                sb.Append(digits, 0, fracEnd);
                return sb.ToString();
            }
        }
        else
        {
            int fracEnd = 6;
            while (fracEnd > 1 && digits[fracEnd - 1] == '0')
            {
                fracEnd--;
            }

            var sb = new StringBuilder(16);
            sb.Append(prefix);
            sb.Append(digits[0]);
            if (fracEnd > 1)
            {
                sb.Append('.');
                sb.Append(digits, 1, fracEnd - 1);
            }

            sb.Append('e');
            if (k >= 0)
            {
                sb.Append('+');
                if (k < 10)
                {
                    sb.Append('0');
                }

                sb.Append(k.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append('-');
                int absK = -k;
                if (absK < 10)
                {
                    sb.Append('0');
                }

                sb.Append(absK.ToString(CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }

    private static bool GreaterOrEqualPow10(BigInteger num, BigInteger den, int exp10)
    {
        if (exp10 >= 0)
        {
            return num >= den * BigInteger.Pow(Ten, exp10);
        }

        return num * BigInteger.Pow(Ten, -exp10) >= den;
    }

    private static bool IsClassicSpace(char c)
    {
        return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\v' || c == '\f';
    }
}

/// <summary>
/// Per-instance parameter registry for the LSTM-only Tesseract build, owning both
/// the former file-scope parameters (<c>GlobalParams</c>) and the engine member
/// parameters (<c>MemberParams</c>), plus config-loading and dump methods matching
/// <c>tessedit.cpp</c> and <c>baseapi.cpp</c>.
/// </summary>
internal sealed class LstmParams
{
    // OEM_LSTM_ONLY in include/tesseract/publictypes.h.
    internal const int OemLstmOnly = 1;

    private readonly IntParam tesseditOcrEngineMode;
    private readonly BoolParam tesseditInitConfigOnly;
    private readonly StringParam tesseditWriteParamsToFile;
    private readonly StringParam dotproductParam;

    // Instantiates all 487 parameters of the LSTM-only build in exact native registration order.
    internal LstmParams()
        : this(null)
    {
    }

    // Instantiates the member parameters of one more engine instance that shares the file-scope
    // (global) parameters of sharedGlobalsFrom, as the Tesseract objects of the sub-languages of
    // one process share the *_VAR parameters (tessedit.cpp: init_tesseract makes them with
    // `new Tesseract`). With null it makes all 487 parameters, global ones too.
    internal LstmParams(LstmParams? sharedGlobalsFrom)
    {
        GlobalParams = sharedGlobalsFrom != null ? sharedGlobalsFrom.GlobalParams : new ParamsVectors();
        MemberParams = new ParamsVectors();

        IntParam? oem = null;
        BoolParam? initOnly = null;
        StringParam? writeParams = null;
        StringParam? dotproduct = sharedGlobalsFrom?.dotproductParam;

        LstmParamDefinition[] defs = LstmParamsData.All;
        for (int i = 0; i < defs.Length; i++)
        {
            ref readonly LstmParamDefinition def = ref defs[i];
            if (sharedGlobalsFrom != null && def.IsGlobal)
            {
                continue;
            }

            ParamsVectors target = def.IsGlobal ? GlobalParams : MemberParams;
            switch (def.Kind)
            {
                case LstmParamKind.Int:
                {
                    var p = new IntParam(def.IntDefault, def.Name, def.Info, def.IsInit, target);
                    if (def.Name == "tessedit_ocr_engine_mode")
                    {
                        oem = p;
                    }

                    break;
                }
                case LstmParamKind.Bool:
                {
                    var p = new BoolParam(def.BoolDefault, def.Name, def.Info, def.IsInit, target);
                    if (def.Name == "tessedit_init_config_only")
                    {
                        initOnly = p;
                    }

                    break;
                }
                case LstmParamKind.String:
                {
                    var p = new StringParam(def.StringDefault, def.Name, def.Info, def.IsInit, target);
                    if (def.Name == "tessedit_write_params_to_file")
                    {
                        writeParams = p;
                    }
                    else if (def.Name == "dotproduct")
                    {
                        dotproduct = p;
                    }

                    break;
                }
                case LstmParamKind.Double:
                {
                    _ = new DoubleParam(def.DoubleDefault, def.Name, def.Info, def.IsInit, target);
                    break;
                }
            }
        }

        // Not an upstream parameter (this port only). It is not in LstmParamsData, so the upstream catalog, its counts and
        // the parameter dumps stay as they are.
        _ = new IntParam(1, "lstm_parallel_lines",
                         "Not in upstream Tesseract. Number of threads that recognize the text lines of one page " +
                         "(1 = sequential, 0 = automatic, N = N threads). The result does not depend on it.",
                         MemberParams);

        tesseditOcrEngineMode = oem!;
        tesseditInitConfigOnly = initOnly!;
        tesseditWriteParamsToFile = writeParams!;
        dotproductParam = dotproduct!;
    }

    /// <summary>Parameters that were file-scope globals (<c>*_VAR</c>) in upstream C++.</summary>
    internal ParamsVectors GlobalParams { get; }

    /// <summary>Parameters that were class members (<c>*_MEMBER</c> / <c>*_INIT_MEMBER</c>) in upstream C++.</summary>
    internal ParamsVectors MemberParams { get; }

    /// <summary>Normalized data directory ending with <c>/</c> or <c>\</c> (<c>CCUtil::datadir</c>).</summary>
    internal string DataDir { get; private set; } = "./";

    /// <summary>Active language code (<c>CCUtil::lang</c>).</summary>
    internal string Lang { get; private set; } = string.Empty;

    // ccutil.cpp: CCUtil::main_setup (datapath normalization without reading process env when datapath is given).
    internal void MainSetup(string? datapath)
    {
        string dir = string.IsNullOrEmpty(datapath) ? "./" : datapath;
        char last = dir[dir.Length - 1];
        if (last != '/' && last != '\\')
        {
            dir += "/";
        }

        DataDir = dir;
    }

    // tessedit.cpp: Tesseract::read_config_file.
    // Searches <DataDir>configs/<filename>, then <DataDir>tessconfigs/<filename>,
    // then <filename> as given.
    internal bool ReadConfigFile(string filename, SetParamConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(filename);

        string candidate = DataDir + "configs/" + filename;
        string path;
        if (IsReadableFile(candidate))
        {
            path = candidate;
        }
        else
        {
            candidate = DataDir + "tessconfigs/" + filename;
            if (IsReadableFile(candidate))
            {
                path = candidate;
            }
            else
            {
                path = filename;
            }
        }

        return ParamUtils.ReadParamsFile(path, constraint, GlobalParams, MemberParams);
    }

    // baseapi.cpp: TessBaseAPI::ReadConfigFile (non-init constraint).
    internal bool ReadConfigFile(string filename)
    {
        return ReadConfigFile(filename, SetParamConstraint.NonInitOnly);
    }

    // baseapi.cpp: TessBaseAPI::ReadDebugConfigFile (debug-only constraint).
    internal bool ReadDebugConfigFile(string filename)
    {
        return ReadConfigFile(filename, SetParamConstraint.DebugOnly);
    }

    // baseapi.cpp: TessBaseAPI::SetVariable (non-init constraint).
    internal bool SetVariable(string name, string value)
    {
        return ParamUtils.SetParam(name, value, SetParamConstraint.NonInitOnly, GlobalParams, MemberParams);
    }

    // baseapi.cpp: TessBaseAPI::SetDebugVariable (debug-only constraint).
    internal bool SetDebugVariable(string name, string value)
    {
        return ParamUtils.SetParam(name, value, SetParamConstraint.DebugOnly, GlobalParams, MemberParams);
    }

    // baseapi.cpp: TessBaseAPI::GetIntVariable.
    internal bool GetIntVariable(string name, out int value)
    {
        IntParam? p = ParamUtils.FindParam(name, GlobalParams.IntParams, MemberParams.IntParams) ??
                      ParamUtils.FindParam(name, GlobalParams.ExtraIntParams, MemberParams.ExtraIntParams);
        if (p == null)
        {
            value = 0;
            return false;
        }

        value = p.Value;
        return true;
    }

    // baseapi.cpp: TessBaseAPI::GetBoolVariable.
    internal bool GetBoolVariable(string name, out bool value)
    {
        BoolParam? p = ParamUtils.FindParam(name, GlobalParams.BoolParams, MemberParams.BoolParams);
        if (p == null)
        {
            value = false;
            return false;
        }

        value = p.Value;
        return true;
    }

    // baseapi.cpp: TessBaseAPI::GetStringVariable.
    internal string? GetStringVariable(string name)
    {
        StringParam? p = ParamUtils.FindParam(name, GlobalParams.StringParams, MemberParams.StringParams);
        return p?.CStr();
    }

    // baseapi.cpp: TessBaseAPI::GetDoubleVariable.
    internal bool GetDoubleVariable(string name, out double value)
    {
        DoubleParam? p = ParamUtils.FindParam(name, GlobalParams.DoubleParams, MemberParams.DoubleParams);
        if (p == null)
        {
            value = 0.0;
            return false;
        }

        value = p.Value;
        return true;
    }

    // baseapi.cpp: TessBaseAPI::GetVariableAsString.
    internal bool GetVariableAsString(string name, out string value)
    {
        return ParamUtils.GetParamAsString(name, GlobalParams, MemberParams, out value);
    }

    // params.cpp: ParamUtils::ResetToDefaults on both vectors.
    internal void ResetToDefaults()
    {
        ParamUtils.ResetToDefaults(GlobalParams, MemberParams);
    }

    // The value of the parameter dotproduct, for the scratch parameter sets that only read it.
    internal string DotProductValue => dotproductParam.CStr();

    // The value of tessedit_load_sublangs (the languages that the traineddata config asks for besides the main one).
    internal string LoadSublangsValue => ParamsLookupString("tessedit_load_sublangs");

    private string ParamsLookupString(string name)
    {
        foreach (StringParam p in MemberParams.StringParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p.CStr();
            }
        }
        return string.Empty;
    }

    // Records the kernel method that the loaded model uses as the value of dotproduct. Selecting the kernels is done
    // when a model is loaded (KernelSet.Select); a later SetVariable("dotproduct") only changes the text of the
    // parameter, as upstream: SIMDDetect::Update runs at initialization.
    internal void SetDotProductMethod(string method)
    {
        dotproductParam.SetValue(method);
    }

    // simddetect.cpp: SIMDDetect::Update() effect on the instance's dotproduct parameter. The value of the parameter
    // selects the float and int8 kernels (see KernelSet.Select) and is replaced by the method in use. Unlike upstream
    // the selection is not process wide: the returned set goes to the network that is loaded next.
    internal Arch.KernelSet UpdateDotProduct()
    {
        Arch.KernelSet set = Arch.KernelSet.Select(dotproductParam.CStr());
        dotproductParam.SetValue(set.Method);
        return set;
    }

    // tessedit.cpp: Tesseract::init_tesseract_lang_data (parameter & config initialization phase).
    // Loads <datadir>/<language>.traineddata via TessdataManager (or uses a pre-loaded manager),
    // sets tessedit_ocr_engine_mode = OEM_LSTM_ONLY, applies TESSDATA_LANG_CONFIG if present,
    // reads each config file in order, applies varsVec/varsValues overrides, writes
    // tessedit_write_params_to_file if non-empty, and updates dotproduct.
    internal bool InitLangConfig(
        string? datapath,
        string? language,
        IReadOnlyList<string>? configs = null,
        IReadOnlyList<string>? varsVec = null,
        IReadOnlyList<string>? varsValues = null,
        bool setOnlyNonDebugParams = false,
        TessdataManager? mgr = null)
    {
        MainSetup(datapath);
        Lang = !string.IsNullOrEmpty(language) ? language : "eng";

        TessdataManager activeMgr = mgr ?? new TessdataManager();
        string tessdataPath = DataDir + Lang + ".traineddata";
        if (!activeMgr.IsLoaded && !activeMgr.Init(tessdataPath))
        {
            TessLog.TPrintf("Error opening data file " + tessdataPath + "\n");
            TessLog.TPrintf("Please make sure the TESSDATA_PREFIX environment variable is set to your \"tessdata\" directory.\n");
            return false;
        }

        // DISABLED_LEGACY_ENGINE sets tessedit_ocr_engine_mode = OEM_LSTM_ONLY (1) before reading lang.config.
        tesseditOcrEngineMode.SetValue(OemLstmOnly);

        var langConfigFp = new TFile();
        if (activeMgr.GetComponent(TessdataType.TESSDATA_LANG_CONFIG, langConfigFp))
        {
            ParamUtils.ReadParamsFromFp(SetParamConstraint.None, langConfigFp, GlobalParams, MemberParams);
        }

        SetParamConstraint constraint = setOnlyNonDebugParams
            ? SetParamConstraint.NonDebugOnly
            : SetParamConstraint.None;

        if (configs != null)
        {
            for (int i = 0; i < configs.Count; i++)
            {
                ReadConfigFile(configs[i], constraint);
            }
        }

        if (varsVec != null && varsValues != null)
        {
            int count = Math.Min(varsVec.Count, varsValues.Count);
            for (int i = 0; i < count; i++)
            {
                if (!ParamUtils.SetParam(varsVec[i], varsValues[i], constraint, GlobalParams, MemberParams))
                {
                    TessLog.TPrintf("Warning: The parameter '" + varsVec[i] + "' was not found.\n");
                }
            }
        }

        if (!tesseditWriteParamsToFile.Empty())
        {
            try
            {
                string dumped = ParamUtils.PrintParamsToString(GlobalParams, MemberParams);
                File.WriteAllBytes(tesseditWriteParamsToFile.CStr(), Encoding.UTF8.GetBytes(dumped));
            }
            catch (IOException)
            {
                TessLog.TPrintf("Failed to open " + tesseditWriteParamsToFile.CStr() + " for writing params.\n");
            }
            catch (UnauthorizedAccessException)
            {
                TessLog.TPrintf("Failed to open " + tesseditWriteParamsToFile.CStr() + " for writing params.\n");
            }
        }

        if (!tesseditInitConfigOnly.Value && tesseditOcrEngineMode.Value == OemLstmOnly)
        {
            if (!activeMgr.IsComponentAvailable(TessdataType.TESSDATA_LSTM))
            {
                TessLog.TPrintf(
                    "Error: LSTM requested, but not present in " + tessdataPath +
                    "; the legacy engine is disabled in this build, so there is no fallback.\n");
                return false;
            }
        }

        return true;
    }

    // baseapi.cpp: TessBaseAPI::PrintVariables.
    internal string PrintVariables()
    {
        return ParamUtils.PrintParamsToString(GlobalParams, MemberParams);
    }

    // The parameter dump: "Tesseract parameters:\n" + PrintVariables() after UpdateDotProduct().
    internal string DumpParams()
    {
        UpdateDotProduct();
        return "Tesseract parameters:\n" + PrintVariables();
    }

    private static bool IsReadableFile(string path)
    {
        try
        {
            // Upstream uses `fopen(path, "rb") != nullptr`. On Linux fopen("dir", "rb")
            // succeeds on directories, whereas File.Exists returns true only for files
            // (and neither configs/ nor tessconfigs/ entries are directories).
            return File.Exists(path);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
