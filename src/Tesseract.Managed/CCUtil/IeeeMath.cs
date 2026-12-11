// IEEE-exact square roots for ports whose upstream source calls sqrt or sqrtf.
//
// Sqrt and Sqrtf use the hardware IEEE square-root operations exposed by the runtime; the
// result is correctly rounded on every platform. Transcendental functions are in CoreMath
// (double sin, cos, atan2) and GlibcMath (float expf, logf, atan2f).
using System;

namespace Tesseract.CCUtil;

internal static class IeeeMath
{
    // sqrt. On negative inputs, glibc's x87 invalid-operation result is a negative quiet NaN;
    // Math.Sqrt canonicalizes it to positive.
    internal static double Sqrt(double value)
    {
        if (value < 0.0)
        {
            return BitConverter.Int64BitsToDouble(unchecked((long)0xfff8000000000000UL));
        }
        return Math.Sqrt(value);
    }

    // sqrtf.
    internal static float Sqrtf(float value) => MathF.Sqrt(value);
}
