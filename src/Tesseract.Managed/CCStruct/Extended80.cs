// Software x87 extended-precision arithmetic for the long double accumulators in quadlsq.cpp.
//
// Tesseract's x86_64 Ubuntu reference uses the 80-bit extended format (64-bit significand,
// round-to-nearest-even after every operation). .NET has no long double type, so QLSQ uses this
// finite-value implementation to preserve each native intermediate rounding before conversion
// back to double. The fitting inputs are finite; NaN and infinity cases are not used by QLSQ.

using System;
using System.Numerics;

namespace Tesseract.CCStruct;

/// <summary>Finite x87 extended value represented as a signed significand times a power of two.</summary>
internal readonly struct Extended80 : IComparable<Extended80>
{
    private static readonly BigInteger kSignificandLimit = BigInteger.One << 64;
    private readonly BigInteger significand;
    private readonly int exponent;

    // quadlsq.cpp: conversion of a double accumulator to long double.
    private Extended80(BigInteger significand, int exponent)
    {
        this.significand = significand;
        this.exponent = exponent;
    }

    // quadlsq.cpp: conversion of a double accumulator to long double.
    internal static Extended80 FromDouble(double value)
    {
        ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
        bool negative = (bits >> 63) != 0;
        int encoded_exponent = (int)((bits >> 52) & 0x7ffUL);
        ulong fraction = bits & 0x000fffffffffffffUL;
        if (encoded_exponent == 0 && fraction == 0)
        {
            return default;
        }
        if (encoded_exponent == 0x7ff)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "QLSQ extended arithmetic requires finite inputs.");
        }
        ulong mantissa;
        int binary_exponent;
        if (encoded_exponent == 0)
        {
            mantissa = fraction;
            binary_exponent = -1074;
        }
        else
        {
            mantissa = (1UL << 52) | fraction;
            binary_exponent = encoded_exponent - 1023 - 52;
        }
        BigInteger signed_mantissa = negative ? -new BigInteger(mantissa) : new BigInteger(mantissa);
        return Normalize(signed_mantissa, binary_exponent);
    }

    // quadlsq.cpp: conversion of integer counts to long double.
    internal static Extended80 FromInt(int value) => Normalize(new BigInteger(value), 0);

    // quadlsq.cpp: conversion of a long double fitting coefficient to double.
    internal double ToDouble()
    {
        if (significand.IsZero)
        {
            return 0.0;
        }

        bool negative = significand.Sign < 0;
        BigInteger magnitude = BigInteger.Abs(significand);
        int bit_length = checked((int)magnitude.GetBitLength());
        int value_exponent = bit_length - 1 + exponent;
        if (value_exponent < -1022)
        {
            // Round directly to units of the least subnormal. Converting to 53 bits first would
            // double-round values that are below the normal range.
            int subnormal_scale = exponent + 1074;
            BigInteger units = subnormal_scale >= 0
                ? magnitude << subnormal_scale
                : RoundShiftRight(magnitude, -subnormal_scale);
            double subnormal = Math.ScaleB((double)units, -1074);
            return negative ? -subnormal : subnormal;
        }

        int shift = bit_length - 53;
        BigInteger rounded = shift > 0
            ? RoundShiftRight(magnitude, shift)
            : magnitude << -shift;
        int result_exponent = exponent + shift;
        if (rounded >= (BigInteger.One << 53))
        {
            rounded >>= 1;
            result_exponent++;
        }
        double result = Math.ScaleB((double)rounded, result_exponent);
        return negative ? -result : result;
    }

    // quadlsq.cpp: comparison of long double variance values.
    public int CompareTo(Extended80 other)
    {
        int sign = significand.Sign.CompareTo(other.significand.Sign);
        if (sign != 0)
        {
            return sign;
        }
        if (significand.IsZero)
        {
            return 0;
        }
        int magnitude;
        if (exponent != other.exponent)
        {
            magnitude = exponent.CompareTo(other.exponent);
        }
        else
        {
            magnitude = BigInteger.Abs(significand).CompareTo(BigInteger.Abs(other.significand));
        }
        return significand.Sign < 0 ? -magnitude : magnitude;
    }

    // quadlsq.cpp: long double addition with x87 rounding.
    public static Extended80 operator +(Extended80 first, Extended80 second)
    {
        if (first.significand.IsZero)
        {
            return second;
        }
        if (second.significand.IsZero)
        {
            return first;
        }
        int common_exponent = Math.Min(first.exponent, second.exponent);
        BigInteger first_value = first.significand << (first.exponent - common_exponent);
        BigInteger second_value = second.significand << (second.exponent - common_exponent);
        return Normalize(first_value + second_value, common_exponent);
    }

    // quadlsq.cpp: long double subtraction with x87 rounding.
    public static Extended80 operator -(Extended80 first, Extended80 second)
    {
        return first + new Extended80(-second.significand, second.exponent);
    }

    // quadlsq.cpp: long double multiplication with x87 rounding.
    public static Extended80 operator *(Extended80 first, Extended80 second)
    {
        if (first.significand.IsZero || second.significand.IsZero)
        {
            return default;
        }
        return Normalize(first.significand * second.significand, first.exponent + second.exponent);
    }

    // quadlsq.cpp: long double division with x87 rounding.
    public static Extended80 operator /(Extended80 numerator, Extended80 denominator)
    {
        if (denominator.significand.IsZero)
        {
            throw new DivideByZeroException();
        }
        if (numerator.significand.IsZero)
        {
            return default;
        }
        BigInteger top = BigInteger.Abs(numerator.significand);
        BigInteger bottom = BigInteger.Abs(denominator.significand);
        int ratio_exponent = top < bottom ? -1 : 0;
        int shift = 63 - ratio_exponent;
        BigInteger quotient = BigInteger.DivRem(top << shift, bottom, out BigInteger remainder);
        int halfway = (remainder << 1).CompareTo(bottom);
        if (halfway > 0 || (halfway == 0 && !quotient.IsEven))
        {
            quotient += BigInteger.One;
        }
        bool negative = numerator.significand.Sign != denominator.significand.Sign;
        if (negative)
        {
            quotient = -quotient;
        }
        int result_exponent = numerator.exponent - denominator.exponent + ratio_exponent - 63;
        return Normalize(quotient, result_exponent);
    }

    // quadlsq.cpp: compare long double values in degree and variance guards.
    public static bool operator <(Extended80 first, Extended80 second) => first.CompareTo(second) < 0;

    // C# requires relational operators to be defined in opposing pairs.
    public static bool operator >(Extended80 first, Extended80 second) => first.CompareTo(second) > 0;

    // quadlsq.cpp: compare long double values in degree and variance guards.
    public static bool operator >=(Extended80 first, Extended80 second) => first.CompareTo(second) >= 0;

    // C# requires relational operators to be defined in opposing pairs.
    public static bool operator <=(Extended80 first, Extended80 second) => first.CompareTo(second) <= 0;

    // quadlsq.cpp: normalize and round a long double arithmetic result.
    private static Extended80 Normalize(BigInteger value, int exponent)
    {
        if (value.IsZero)
        {
            return default;
        }
        bool negative = value.Sign < 0;
        BigInteger magnitude = BigInteger.Abs(value);
        int bit_length = checked((int)magnitude.GetBitLength());
        if (bit_length > 64)
        {
            int shift = bit_length - 64;
            magnitude = RoundShiftRight(magnitude, shift);
            exponent += shift;
            if (magnitude >= kSignificandLimit)
            {
                magnitude >>= 1;
                exponent++;
            }
        }
        else if (bit_length < 64)
        {
            int shift = 64 - bit_length;
            magnitude <<= shift;
            exponent -= shift;
        }
        return new Extended80(negative ? -magnitude : magnitude, exponent);
    }

    // quadlsq.cpp: round a discarded significand tail to nearest, with ties to even.
    private static BigInteger RoundShiftRight(BigInteger value, int shift)
    {
        if (shift <= 0)
        {
            return value << -shift;
        }
        BigInteger rounded = value >> shift;
        BigInteger remainder = value - (rounded << shift);
        BigInteger halfway = BigInteger.One << (shift - 1);
        int comparison = remainder.CompareTo(halfway);
        if (comparison > 0 || (comparison == 0 && !rounded.IsEven))
        {
            rounded += BigInteger.One;
        }
        return rounded;
    }
}
