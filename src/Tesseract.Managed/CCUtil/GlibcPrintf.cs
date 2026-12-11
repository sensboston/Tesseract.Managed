// Exact glibc %.9g formatting for float values, used by the diagnostic
// dumps, and the general %.Ng form behind it, which the engine needs once: Dropout::spec (lstm/dropout.h) prints the dropout rate
// with "%g" (precision 6), and the spec string must equal the native one. A
// managed dump can thus be compared byte for byte with the native dump on
// every platform, where the C# runtime formatter would differ in exponent
// style and special values.
//
// The conversion is done with exact integer arithmetic. A float is a
// dyadic rational m * 2^e, so its decimal expansion is finite: for e < 0
// the value is m * 5^(-e) * 10^e. Rounding to 9 significant digits is
// round-to-nearest with ties to even, which is what glibc printf does
// in the default rounding mode (checked against the native build for
// exact halfway cases such as 513/512 and 515/512). The %g layout then
// follows C99: fixed notation when the decimal exponent X satisfies
// -4 <= X < 9, exponential notation otherwise, trailing zeros removed,
// exponent with a sign and at least two digits.

using System;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>glibc printf %g for a float, independent of the platform runtime.</summary>
internal static class GlibcPrintf
{
    /// <summary>glibc snprintf with %.9g.</summary>
    internal static string FormatG9(float value)
    {
        return FormatG(value, 9);
    }

    /// <summary>snprintf "%.{precision}g" of a float (a float converted to double prints the same digits).</summary>
    internal static string FormatG(float value, int precision)
    {
        if (precision < 1)
        {
            // C99 7.21.6.1: a precision of zero is treated as 1 for %g.
            precision = 1;
        }
        var bits = BitConverter.SingleToInt32Bits(value);
        var sign = bits < 0;
        var exponentField = (bits >> 23) & 0xff;
        var fraction = bits & 0x7fffff;
        if (exponentField == 0xff)
        {
            if (fraction != 0)
            {
                return sign ? "-nan" : "nan";
            }
            return sign ? "-inf" : "inf";
        }
        if (exponentField == 0 && fraction == 0)
        {
            return sign ? "-0" : "0";
        }
        int mantissa;
        int binaryExponent;
        if (exponentField == 0)
        {
            mantissa = fraction;
            binaryExponent = -149;
        }
        else
        {
            mantissa = fraction | 0x800000;
            binaryExponent = exponentField - 127 - 23;
        }
        BigInteger numerator;
        int decimalExponentShift;
        if (binaryExponent >= 0)
        {
            numerator = new BigInteger(mantissa) << binaryExponent;
            decimalExponentShift = 0;
        }
        else
        {
            var power = -binaryExponent;
            numerator = new BigInteger(mantissa) * BigInteger.Pow(5, power);
            decimalExponentShift = -power;
        }
        var digits = numerator.ToString(CultureInfo.InvariantCulture);
        var exponent = digits.Length - 1 + decimalExponentShift;
        var rounded = RoundDigits(digits, precision, ref exponent);
        return FormatRounded(sign, rounded, exponent, precision);
    }

    /// <summary>snprintf "%.{precision}g" of a double, with exact decimal rounding.</summary>
    internal static string FormatG(double value, int precision)
    {
        if (precision < 1)
        {
            precision = 1;
        }
        long bits = BitConverter.DoubleToInt64Bits(value);
        bool sign = bits < 0;
        int exponentField = (int)((bits >> 52) & 0x7ff);
        ulong fraction = (ulong)bits & 0x000fffffffffffffUL;
        if (exponentField == 0x7ff)
        {
            if (fraction != 0)
            {
                return sign ? "-nan" : "nan";
            }
            return sign ? "-inf" : "inf";
        }
        if (exponentField == 0 && fraction == 0)
        {
            return sign ? "-0" : "0";
        }
        ulong mantissa;
        int binaryExponent;
        if (exponentField == 0)
        {
            mantissa = fraction;
            binaryExponent = -1074;
        }
        else
        {
            mantissa = fraction | (1UL << 52);
            binaryExponent = exponentField - 1023 - 52;
        }
        BigInteger numerator;
        int decimalExponentShift;
        if (binaryExponent >= 0)
        {
            numerator = new BigInteger(mantissa) << binaryExponent;
            decimalExponentShift = 0;
        }
        else
        {
            int power = -binaryExponent;
            numerator = new BigInteger(mantissa) * BigInteger.Pow(5, power);
            decimalExponentShift = -power;
        }
        string digits = numerator.ToString(CultureInfo.InvariantCulture);
        int exponent = digits.Length - 1 + decimalExponentShift;
        string rounded = RoundDigits(digits, precision, ref exponent);
        return FormatRounded(sign, rounded, exponent, precision);
    }

    /// <summary>Formats a float with a fixed number of decimal places using ties-to-even rounding.</summary>
    internal static string FormatF(float value, int precision)
    {
        if (precision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(precision));
        }
        int bits = BitConverter.SingleToInt32Bits(value);
        bool sign = bits < 0;
        int exponentField = (bits >> 23) & 0xff;
        int fraction = bits & 0x7fffff;
        if (exponentField == 0xff)
        {
            if (fraction != 0)
            {
                return sign ? "-nan" : "nan";
            }
            return sign ? "-inf" : "inf";
        }
        int mantissa;
        int binaryExponent;
        if (exponentField == 0)
        {
            mantissa = fraction;
            binaryExponent = -149;
        }
        else
        {
            mantissa = fraction | 0x800000;
            binaryExponent = exponentField - 127 - 23;
        }
        BigInteger scaled = new BigInteger(mantissa) * BigInteger.Pow(10, precision);
        if (binaryExponent >= 0)
        {
            scaled <<= binaryExponent;
        }
        else
        {
            BigInteger denominator = BigInteger.One << -binaryExponent;
            BigInteger quotient = BigInteger.DivRem(scaled, denominator, out BigInteger remainder);
            int compare = (remainder * 2).CompareTo(denominator);
            if (compare > 0 || (compare == 0 && !quotient.IsEven))
            {
                quotient += BigInteger.One;
            }
            scaled = quotient;
        }
        string digits = scaled.ToString(CultureInfo.InvariantCulture);
        if (precision > 0)
        {
            digits = digits.PadLeft(precision + 1, '0');
            digits = digits.Substring(0, digits.Length - precision) + "." + digits.Substring(digits.Length - precision);
        }
        return sign ? "-" + digits : digits;
    }

    /// <summary>Rounds exact decimal digits to the given number of significant digits, ties to even.</summary>
    private static string RoundDigits(string digits, int precision, ref int exponent)
    {
        if (digits.Length <= precision)
        {
            return TrimTrailingZeros(digits);
        }
        var kept = digits.Substring(0, precision);
        var rest = digits.Substring(precision);
        var roundUp = false;
        if (rest[0] > '5')
        {
            roundUp = true;
        }
        else if (rest[0] == '5')
        {
            var anyNonZero = false;
            for (var i = 1; i < rest.Length; i++)
            {
                if (rest[i] != '0')
                {
                    anyNonZero = true;
                }
            }
            if (anyNonZero)
            {
                roundUp = true;
            }
            else if ((kept[precision - 1] - '0') % 2 != 0)
            {
                roundUp = true;
            }
        }
        if (!roundUp)
        {
            return TrimTrailingZeros(kept);
        }
        var chars = kept.ToCharArray();
        var index = chars.Length - 1;
        while (index >= 0 && chars[index] == '9')
        {
            chars[index] = '0';
            index--;
        }
        if (index < 0)
        {
            exponent++;
            return "1";
        }
        chars[index] = (char)(chars[index] + 1);
        return TrimTrailingZeros(new string(chars));
    }

    /// <summary>Removes trailing zeros from a digit string, keeping one digit.</summary>
    private static string TrimTrailingZeros(string digits)
    {
        var length = digits.Length;
        while (length > 1 && digits[length - 1] == '0')
        {
            length--;
        }
        return digits.Substring(0, length);
    }

    /// <summary>Applies the C %g layout to rounded digits and a decimal exponent.</summary>
    private static string FormatRounded(bool sign, string digits, int exponent, int precision)
    {
        var output = new StringBuilder();
        if (sign)
        {
            output.Append('-');
        }
        if (exponent >= -4 && exponent < precision)
        {
            AppendFixed(output, digits, exponent);
        }
        else
        {
            AppendExponential(output, digits, exponent);
        }
        return output.ToString();
    }

    /// <summary>Fixed notation for -4 &lt;= exponent &lt; precision.</summary>
    private static void AppendFixed(StringBuilder output, string digits, int exponent)
    {
        if (exponent >= 0)
        {
            var integerDigits = exponent + 1;
            if (digits.Length > integerDigits)
            {
                output.Append(digits.Substring(0, integerDigits));
                output.Append('.');
                output.Append(digits.Substring(integerDigits));
            }
            else
            {
                output.Append(digits);
                for (var i = digits.Length; i < integerDigits; i++)
                {
                    output.Append('0');
                }
            }
        }
        else
        {
            output.Append("0.");
            for (var i = 0; i < -exponent - 1; i++)
            {
                output.Append('0');
            }
            output.Append(digits);
        }
    }

    /// <summary>Exponential notation outside the fixed range.</summary>
    private static void AppendExponential(StringBuilder output, string digits, int exponent)
    {
        output.Append(digits[0]);
        if (digits.Length > 1)
        {
            output.Append('.');
            output.Append(digits.Substring(1));
        }
        output.Append('e');
        output.Append(exponent >= 0 ? '+' : '-');
        var absolute = Math.Abs(exponent);
        if (absolute < 10)
        {
            output.Append('0');
        }
        output.Append(absolute.ToString(CultureInfo.InvariantCulture));
    }
}
