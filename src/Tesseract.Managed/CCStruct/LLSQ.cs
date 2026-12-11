// Port of Tesseract 5.5.5 src/ccstruct/linlsq.h and linlsq.cpp.
//
// All accumulator fields and intermediate expressions retain the upstream double type and
// evaluation order. The header's MedianOfCircularValues loop iterates values by value, so its
// apparent offset/undo-offset loops do not change the vector; this port preserves that behavior.
//
// Not ported: debug output through ERRCODE and the upstream file's documentation-only examples.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>Accumulates weighted points for line fitting and covariance queries.</summary>
internal sealed class LLSQ
{
    private double total_weight;
    private double sigx;
    private double sigy;
    private double sigxx;
    private double sigxy;
    private double sigyy;

    // linlsq.h: LLSQ::LLSQ.
    internal LLSQ()
    {
        clear();
    }

    // linlsq.cpp: LLSQ::clear.
    internal void clear()
    {
        total_weight = 0.0;
        sigx = 0.0;
        sigy = 0.0;
        sigxx = 0.0;
        sigxy = 0.0;
        sigyy = 0.0;
    }

    // linlsq.cpp: LLSQ::add(double, double).
    internal void add(double x, double y)
    {
        total_weight++;
        sigx += x;
        sigy += y;
        sigxx += x * x;
        sigxy += x * y;
        sigyy += y * y;
    }

    // linlsq.cpp: LLSQ::add(double, double, double).
    internal void add(double x, double y, double weight)
    {
        total_weight += weight;
        sigx += x * weight;
        sigy += y * weight;
        sigxx += x * x * weight;
        sigxy += x * y * weight;
        sigyy += y * y * weight;
    }

    // linlsq.cpp: LLSQ::add(const LLSQ&).
    internal void add(LLSQ other)
    {
        total_weight += other.total_weight;
        sigx += other.sigx;
        sigy += other.sigy;
        sigxx += other.sigxx;
        sigxy += other.sigxy;
        sigyy += other.sigyy;
    }

    // linlsq.cpp: LLSQ::remove.
    internal void remove(double x, double y)
    {
        if (total_weight <= 0.0)
        {
            throw new TessErrorException("LLSQ::remove: Can't delete from an empty LLSQ");
        }
        total_weight--;
        sigx -= x;
        sigy -= y;
        sigxx -= x * x;
        sigxy -= x * y;
        sigyy -= y * y;
    }

    // linlsq.h: LLSQ::count.
    internal int count() => unchecked((int)(total_weight + 0.5));

    // linlsq.cpp: LLSQ::m.
    internal double m()
    {
        double covar = covariance();
        double x_var = x_variance();
        if (x_var != 0.0)
        {
            return covar / x_var;
        }
        return 0.0;
    }

    // linlsq.cpp: LLSQ::c.
    internal double c(double gradient)
    {
        if (total_weight > 0.0)
        {
            return (sigy - gradient * sigx) / total_weight;
        }
        return 0.0;
    }

    // linlsq.cpp: LLSQ::rms.
    internal double rms(double gradient, double constant)
    {
        if (total_weight > 0.0)
        {
            double error = sigyy + gradient * (gradient * sigxx + 2 * (constant * sigx - sigxy)) +
                           constant * (total_weight * constant - 2 * sigy);
            if (error >= 0.0)
            {
                return IeeeMath.Sqrt(error / total_weight);
            }
            return 0.0;
        }
        return 0.0;
    }

    // linlsq.cpp: LLSQ::pearson.
    internal double pearson()
    {
        double r = 0.0;
        double covar = covariance();
        if (covar != 0.0)
        {
            double var_product = x_variance() * y_variance();
            if (var_product > 0.0)
            {
                r = covar / IeeeMath.Sqrt(var_product);
            }
        }
        return r;
    }

    // linlsq.cpp: LLSQ::mean_point.
    internal FCOORD mean_point()
    {
        if (total_weight > 0.0)
        {
            return new FCOORD((float)(sigx / total_weight), (float)(sigy / total_weight));
        }
        return new FCOORD(0.0f, 0.0f);
    }

    // linlsq.cpp: LLSQ::rms_orth.
    internal double rms_orth(FCOORD direction)
    {
        FCOORD perpendicular = !direction;
        perpendicular.normalise();
        return IeeeMath.Sqrt(x_variance() * perpendicular.x() * perpendicular.x() +
                              2 * covariance() * perpendicular.x() * perpendicular.y() +
                              y_variance() * perpendicular.y() * perpendicular.y());
    }

    // linlsq.cpp: LLSQ::vector_fit.
    internal FCOORD vector_fit()
    {
        double x_var = x_variance();
        double y_var = y_variance();
        double covar = covariance();
        double theta = 0.5 * CoreMath.Atan2(2.0 * covar, x_var - y_var);
        return new FCOORD((float)CoreMath.Cos(theta), (float)CoreMath.Sin(theta));
    }

    // linlsq.h: LLSQ::covariance.
    internal double covariance()
    {
        if (total_weight > 0.0)
        {
            return (sigxy - sigx * sigy / total_weight) / total_weight;
        }
        return 0.0;
    }

    // linlsq.h: LLSQ::x_variance.
    internal double x_variance()
    {
        if (total_weight > 0.0)
        {
            return (sigxx - sigx * sigx / total_weight) / total_weight;
        }
        return 0.0;
    }

    // linlsq.h: LLSQ::y_variance.
    internal double y_variance()
    {
        if (total_weight > 0.0)
        {
            return (sigyy - sigy * sigy / total_weight) / total_weight;
        }
        return 0.0;
    }
}

/// <summary>Algorithms declared alongside LLSQ in linlsq.h.</summary>
internal static class LinLsqFunctions
{
    // linlsq.h: MedianOfCircularValues.
    internal static T MedianOfCircularValues<T>(T modulus, List<T> values) where T : struct, INumber<T>
    {
        LLSQ stats = new LLSQ();
        T half_range = modulus / T.CreateChecked(2);
        int num_elements = values.Count;
        foreach (T value in values)
        {
            double x = double.CreateChecked(value);
            double y = double.CreateChecked(value + half_range);
            stats.add(x, y);
        }
        bool offset_needed = stats.y_variance() < stats.x_variance();
        if (offset_needed)
        {
            foreach (T value in values)
            {
                _ = value + half_range;
            }
        }
        int median_index = num_elements / 2;
        Span<T> span = CollectionsMarshal.AsSpan(values);
        StdAlgorithms.NthElement(span, median_index, static (first, second) => first < second);
        if (offset_needed)
        {
            foreach (T value in values)
            {
                _ = value - half_range;
            }
        }
        return values[median_index];
    }
}
