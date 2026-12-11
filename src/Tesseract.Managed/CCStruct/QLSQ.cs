// Port of Tesseract 5.5.5 src/ccstruct/quadlsq.h and quadlsq.cpp.
//
// The long double accumulators and fit expressions use Extended80 so every intermediate follows
// the x87 80-bit precision and rounding of the Ubuntu native reference. The empty-accumulator
// tprintf diagnostic in QLSQ::remove is intentionally omitted; it has no effect on state.

using System;

namespace Tesseract.CCStruct;

/// <summary>Accumulates samples for a least-squares quadratic fit.</summary>
internal sealed class QLSQ
{
    private int n;
    private double a;
    private double b;
    private double c;
    private double sigx;
    private double sigy;
    private double sigxx;
    private double sigxy;
    private double sigyy;
    private Extended80 sigxxx;
    private Extended80 sigxxy;
    private Extended80 sigxxxx;

    // quadlsq.h: QLSQ::QLSQ.
    internal QLSQ()
    {
        clear();
    }

    // quadlsq.cpp: QLSQ::clear.
    internal void clear()
    {
        a = 0.0;
        b = 0.0;
        c = 0.0;
        n = 0;
        sigx = 0.0;
        sigy = 0.0;
        sigxx = 0.0;
        sigxy = 0.0;
        sigyy = 0.0;
        sigxxx = default;
        sigxxy = default;
        sigxxxx = default;
    }

    // quadlsq.cpp: QLSQ::add.
    internal void add(double x, double y)
    {
        n++;
        sigx += x;
        sigy += y;
        sigxx += x * x;
        sigxy += x * y;
        sigyy += y * y;
        Extended80 x_extended = Extended80.FromDouble(x);
        Extended80 y_extended = Extended80.FromDouble(y);
        sigxxx += x_extended * x_extended * x_extended;
        sigxxy += x_extended * x_extended * y_extended;
        sigxxxx += x_extended * x_extended * x_extended * x_extended;
    }

    // quadlsq.cpp: QLSQ::remove.
    internal void remove(double x, double y)
    {
        if (n <= 0)
        {
            return;
        }
        n--;
        sigx -= x;
        sigy -= y;
        sigxx -= x * x;
        sigxy -= x * y;
        sigyy -= y * y;
        Extended80 x_extended = Extended80.FromDouble(x);
        Extended80 y_extended = Extended80.FromDouble(y);
        sigxxx -= x_extended * x_extended * x_extended;
        sigxxy -= x_extended * x_extended * y_extended;
        sigxxxx -= x_extended * x_extended * x_extended * x_extended;
    }

    // quadlsq.h: QLSQ::count.
    internal int count() => n;

    // quadlsq.cpp: QLSQ::fit.
    internal void fit(int degree)
    {
        Extended80 n_extended = Extended80.FromInt(n);
        Extended80 x_variance = Extended80.FromDouble(sigxx) * n_extended -
                                Extended80.FromDouble(sigx) * Extended80.FromDouble(sigx);
        Extended80 minimum_variance = Extended80.FromDouble(1.0 / 1024.0);
        Extended80 linear_variance_limit = minimum_variance * n_extended * n_extended;
        if (x_variance < linear_variance_limit || degree < 1 || n < 2)
        {
            a = 0.0;
            b = 0.0;
            if (n >= 1 && degree >= 0)
            {
                c = sigy / n;
            }
            else
            {
                c = 0.0;
            }
            return;
        }
        Extended80 cubevar = sigxxx * n_extended - Extended80.FromDouble(sigxx) * Extended80.FromDouble(sigx);
        Extended80 covariance = Extended80.FromDouble(sigxy) * n_extended -
                                Extended80.FromDouble(sigx) * Extended80.FromDouble(sigy);
        Extended80 top96 = default;
        Extended80 bottom96 = default;
        if (n >= 4 && degree >= 2)
        {
            top96 = cubevar * covariance;
            Extended80 quadratic_top = Extended80.FromDouble(sigxx) * Extended80.FromDouble(sigy) -
                                       sigxxy * n_extended;
            top96 += x_variance * quadratic_top;
            bottom96 = cubevar * cubevar;
            Extended80 quadratic_bottom = sigxxxx * n_extended -
                                         Extended80.FromDouble(sigxx) * Extended80.FromDouble(sigxx);
            bottom96 -= x_variance * quadratic_bottom;
        }
        Extended80 minimum_quadratic_variance = minimum_variance * n_extended * n_extended *
                                                n_extended * n_extended;
        if (bottom96 >= minimum_quadratic_variance)
        {
            a = (top96 / bottom96).ToDouble();
            top96 = covariance - cubevar * Extended80.FromDouble(a);
            b = (top96 / x_variance).ToDouble();
        }
        else
        {
            a = 0.0;
            b = (covariance / x_variance).ToDouble();
        }
        c = (sigy - a * sigxx - b * sigx) / n;
    }

    // quadlsq.h: QLSQ::get_a.
    internal double get_a() => a;

    // quadlsq.h: QLSQ::get_b.
    internal double get_b() => b;

    // quadlsq.h: QLSQ::get_c.
    internal double get_c() => c;
}
