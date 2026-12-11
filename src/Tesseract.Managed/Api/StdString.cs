// The formatting that C++ std::to_string does for a float (std::to_string(float) is the printf format "%f" of the
// value converted to double: six digits after the decimal point, the exact decimal value rounded to nearest with
// ties to even, as glibc does). The runtime formatter of .NET rounds ties away from zero, so the digits are made with
// exact integer arithmetic.
//
// Used by TessBaseApi.GetTSVText (baseapi.cpp: std::to_string(res_it->Confidence(RIL_WORD))).

using System;
using System.Globalization;
using System.Numerics;

namespace Tesseract;

internal static class StdString
{
    // std::to_string(float): "%f".
    internal static string Float(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        bool negative = bits < 0;
        int exponent = (bits >> 23) & 0xff;
        int fraction = bits & 0x7fffff;
        if (exponent == 0xff)
        {
            string special = fraction == 0 ? "inf" : "nan";
            return negative ? "-" + special : special;
        }
        long mantissa = fraction;
        int power;
        if (exponent == 0)
        {
            power = -149; // Subnormal (or zero).
        }
        else
        {
            mantissa |= 1L << 23;
            power = exponent - 150;
        }
        // |value| = mantissa * 2^power; scaled = round(|value| * 10^6), ties to even.
        BigInteger scaled = new BigInteger(mantissa) * BigInteger.Pow(10, 6);
        if (power >= 0)
        {
            scaled <<= power;
        }
        else
        {
            BigInteger denominator = BigInteger.One << -power;
            BigInteger quotient = BigInteger.DivRem(scaled, denominator, out BigInteger remainder);
            BigInteger twice = remainder * 2;
            int compare = twice.CompareTo(denominator);
            if (compare > 0 || (compare == 0 && !quotient.IsEven))
            {
                quotient += 1;
            }
            scaled = quotient;
        }
        string digits = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(7, '0');
        string text = digits.Substring(0, digits.Length - 6) + "." + digits.Substring(digits.Length - 6);
        return negative ? "-" + text : text;
    }
}
