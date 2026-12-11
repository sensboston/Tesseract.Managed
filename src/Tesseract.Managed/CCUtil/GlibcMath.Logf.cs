// Port of Arm optimized-routines math/scalar/ha/logf.c and logf_data.c,
// commit 414526d7a12976a70f882082ed25d8c8752fea35, under the MIT license.
// Copyright (c) 2017-2026, Arm Limited. See licenses/Arm-logf-MIT.txt.
// This is the algorithm and table used by glibc 2.39 e_logf.c/e_logf_data.c.
// Double operations explicitly reproduce the x86_64 glibc FMA variant.
using System;

namespace Tesseract.CCUtil;

internal static partial class GlibcMath
{
    // e_logf_data.c: __logf_data.tab, exact binary64 constants.
    private static readonly double[] LogTab =
    {
        1.398907162146528, -0.33569133332882284,
        1.3403141896637998, -0.2929040563774074,
        1.286432210124115, -0.2518726580937369,
        1.2367150214269895, -0.21245868807117255,
        1.1906977166711752, -0.17453945183745634,
        1.1479821020556429, -0.1380057072319758,
        1.1082251448272158, -0.10275976698545139,
        1.0711297413057381, -0.06871392447020525,
        1.036437278977283, -0.0357891387398228,
        1.0, 0.0,
        0.9492859795739057, 0.05204517742929496,
        0.8951049428609004, 0.11081431298787942,
        0.8476821620351103, 0.1652495223695143,
        0.8050314851692001, 0.21687389031699977,
        0.7664671008843108, 0.2659635028121397,
        0.731428603316328, 0.3127556664073557,
    };

    // e_logf.c: __logf, FMA variant selected by the reference x86_64 glibc.
    internal static float Logf(float x)
    {
        uint ix = (uint)BitConverter.SingleToInt32Bits(x);
        if (ix == 0x3f800000)
        {
            return 0f;
        }
        if (unchecked(ix - 0x00800000u) >= 0x7f000000u)
        {
            if (unchecked(ix * 2) == 0)
            {
                return float.NegativeInfinity;
            }
            if (ix == 0x7f800000)
            {
                return x;
            }
            if ((ix & 0x80000000) != 0 || unchecked(ix * 2) >= 0xff000000)
            {
                if ((ix & 0x7fffffff) > 0x7f800000)
                {
                    return BitConverter.Int32BitsToSingle((int)(ix | 0x00400000));
                }
                return BitConverter.Int32BitsToSingle(unchecked((int)0xffc00000));
            }
            ix = unchecked((uint)BitConverter.SingleToInt32Bits(x * 8388608f) - (23u << 23));
        }
        uint tmp = unchecked(ix - 0x3f330000u);
        int i = (int)((tmp >> 19) % 16);
        int k = (int)tmp >> 23;
        uint iz = ix - (tmp & (0x1ffu << 23));
        double z = BitConverter.Int32BitsToSingle((int)iz);
        double r = Math.FusedMultiplyAdd(z, LogTab[i * 2], -1.0);
        double y0 = Math.FusedMultiplyAdd(k, 0.6931471805599453, LogTab[i * 2 + 1]);
        double r2 = r * r;
        double y = Math.FusedMultiplyAdd(0.333456765744066, r, -0.4999997485802103);
        y = Math.FusedMultiplyAdd(-0.25089342214237154, r2, y);
        y = Math.FusedMultiplyAdd(y, r2, y0 + r);
        return (float)y;
    }
}
