// Port of glibc 2.39 sysdeps/ieee754/flt-32/e_atan2f.c and s_atanf.c.
// Copyright (C) 1993 by Sun Microsystems, Inc. All rights reserved.
// Developed at SunPro, a Sun Microsystems, Inc. business.
// Permission to use, copy, modify, and distribute this software is freely granted,
// provided that this notice is preserved.
using System;

namespace Tesseract.CCUtil;

internal static partial class GlibcMath
{
    private static readonly float[] AtanHi = { 4.6364760399e-01f, 7.8539812565e-01f, 9.8279368877e-01f, 1.5707962513e+00f };
    private static readonly float[] AtanLo = { 5.0121582440e-09f, 3.7748947079e-08f, 3.4473217170e-08f, 7.5497894159e-08f };
    private static readonly float[] AtanCoeffs = { 3.3333334327e-01f, -2.0000000298e-01f, 1.4285714924e-01f, -1.1111110449e-01f, 9.0908870101e-02f, -7.6918758452e-02f, 6.6610731184e-02f, -5.8335702866e-02f, 4.9768779427e-02f, -3.6531571299e-02f, 1.6285819933e-02f };

    // __atanf, glibc 2.39 s_atanf.c.
    private static float Atanf(float x)
    {
        int hx = BitConverter.SingleToInt32Bits(x);
        int ix = hx & 0x7fffffff;
        if (ix >= 0x4c000000)
        {
            if (ix > 0x7f800000)
            {
                return x + x;
            }
            return hx > 0 ? AtanHi[3] + AtanLo[3] : -AtanHi[3] - AtanLo[3];
        }
        int id;
        if (ix < 0x3ee00000)
        {
            if (ix < 0x31000000)
            {
                return x;
            }
            id = -1;
        }
        else
        {
            x = MathF.Abs(x);
            if (ix < 0x3f980000)
            {
                if (ix < 0x3f300000)
                {
                    id = 0;
                    x = (2.0f * x - 1.0f) / (2.0f + x);
                }
                else
                {
                    id = 1;
                    x = (x - 1.0f) / (x + 1.0f);
                }
            }
            else if (ix < 0x401c0000)
            {
                id = 2;
                x = (x - 1.5f) / (1.0f + 1.5f * x);
            }
            else
            {
                id = 3;
                x = -1.0f / x;
            }
        }
        float z = x * x;
        float w = z * z;
        float s1 = z * (AtanCoeffs[0] + w * (AtanCoeffs[2] + w * (AtanCoeffs[4] + w * (AtanCoeffs[6] + w * (AtanCoeffs[8] + w * AtanCoeffs[10])))));
        float s2 = w * (AtanCoeffs[1] + w * (AtanCoeffs[3] + w * (AtanCoeffs[5] + w * (AtanCoeffs[7] + w * AtanCoeffs[9]))));
        if (id < 0)
        {
            return x - x * (s1 + s2);
        }
        z = AtanHi[id] - ((x * (s1 + s2) - AtanLo[id]) - x);
        return hx < 0 ? -z : z;
    }

    // __ieee754_atan2f, glibc 2.39 e_atan2f.c.
    internal static float Atan2f(float y, float x)
    {
        const float pi = 3.1415927410e+00f;
        const float piLo = -8.7422776573e-08f;
        const float pi2 = 1.5707963705e+00f;
        const float pi4 = 7.8539818525e-01f;
        int hx = BitConverter.SingleToInt32Bits(x);
        int hy = BitConverter.SingleToInt32Bits(y);
        int ix = hx & 0x7fffffff;
        int iy = hy & 0x7fffffff;
        if (ix > 0x7f800000 || iy > 0x7f800000)
        {
            return x + y;
        }
        if (hx == 0x3f800000)
        {
            return Atanf(y);
        }
        int m = ((hy >> 31) & 1) | ((hx >> 30) & 2);
        if (iy == 0)
        {
            return m < 2 ? y : (m == 2 ? pi : -pi);
        }
        if (ix == 0)
        {
            return hy < 0 ? -pi2 : pi2;
        }
        if (ix == 0x7f800000)
        {
            if (iy == 0x7f800000)
            {
                return m switch { 0 => pi4, 1 => -pi4, 2 => 3.0f * pi4, _ => -3.0f * pi4 };
            }
            return m switch { 0 => 0.0f, 1 => -0.0f, 2 => pi, _ => -pi };
        }
        if (iy == 0x7f800000)
        {
            return hy < 0 ? -pi2 : pi2;
        }
        int k = (iy - ix) >> 23;
        float z;
        if (k > 60)
        {
            z = pi2 + 0.5f * piLo;
        }
        else if (hx < 0 && k < -60)
        {
            z = 0.0f;
        }
        else
        {
            z = Atanf(MathF.Abs(y / x));
        }
        return m switch { 0 => z, 1 => -z, 2 => pi - (z - piLo), _ => (z - piLo) - pi };
    }
}
