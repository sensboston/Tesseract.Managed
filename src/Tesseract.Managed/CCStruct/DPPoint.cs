// Port of Tesseract 5.5.5 src/ccstruct/dppoint.h and dppoint.cpp.
//
// The dynamic-programming state and 32-bit/64-bit arithmetic follow upstream. The optional
// tprintf diagnostics controlled by debug are omitted; the parameter is retained for signature
// compatibility. A managed array index replaces pointer subtraction in CostWithVariance.

using System;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>A point in a first-order dynamic-programming path.</summary>
internal sealed class DPPoint
{
    internal delegate long CostFunc(DPPoint point, DPPoint? previous);

    private int local_cost_;
    private int total_cost_;
    private int total_steps_;
    private DPPoint? best_prev_;
    private int n_;
    private int sig_x_;
    private long sig_xsq_;
    private int array_index_;

    // dppoint.h: DPPoint::DPPoint.
    internal DPPoint()
    {
        local_cost_ = 0;
        total_cost_ = int.MaxValue;
        total_steps_ = 1;
        best_prev_ = null;
        n_ = 0;
        sig_x_ = 0;
        sig_xsq_ = 0;
        array_index_ = 0;
    }

    // dppoint.cpp: DPPoint::Solve.
    internal static DPPoint? Solve(int min_step, int max_step, bool debug, CostFunc cost_func,
                                   int size, DPPoint[] points)
    {
        if (size <= 0 || max_step < min_step || min_step >= size)
        {
            return null;
        }
        if (min_step <= 0)
        {
            throw new TessErrorException("DPPoint::Solve: ASSERT_HOST(min_step > 0) failed.");
        }
        _ = debug;
        for (int index = 0; index < size; index++)
        {
            points[index].array_index_ = index;
        }
        for (int index = 0; index < size; index++)
        {
            for (int offset = min_step; offset <= max_step; offset++)
            {
                DPPoint? previous = offset <= index ? points[index - offset] : null;
                long new_cost = cost_func(points[index], previous);
                if (points[index].best_prev_ != null && offset > min_step * 2 &&
                    new_cost > points[index].total_cost_)
                {
                    break;
                }
            }
            points[index].total_cost_ = unchecked(points[index].total_cost_ + points[index].local_cost_);
        }
        int best_cost = points[size - 1].total_cost_;
        int best_end = size - 1;
        for (int end = best_end - 1; end >= size - min_step; end--)
        {
            int cost = points[end].total_cost_;
            if (cost < best_cost)
            {
                best_cost = cost;
                best_end = end;
            }
        }
        return points[best_end];
    }

    // dppoint.cpp: DPPoint::CostWithVariance.
    internal long CostWithVariance(DPPoint? previous)
    {
        if (previous == null || ReferenceEquals(previous, this))
        {
            UpdateIfBetter(0, 1, null, 0, 0, 0);
            return 0;
        }
        int delta = array_index_ - previous.array_index_;
        int n = unchecked(previous.n_ + 1);
        int sig_x = unchecked(previous.sig_x_ + delta);
        long sig_xsq = previous.sig_xsq_ + (long)delta * delta;
        int integer_variance = unchecked(sig_x * sig_x) / n;
        long cost = (sig_xsq - integer_variance) / n;
        cost += previous.total_cost_;
        UpdateIfBetter(cost, unchecked(previous.total_steps_ + 1), previous, n, sig_x, sig_xsq);
        return cost;
    }

    // dppoint.h: DPPoint::total_cost.
    internal int total_cost() => total_cost_;

    // dppoint.h: DPPoint::Pathlength.
    internal int Pathlength() => total_steps_;

    // dppoint.h: DPPoint::best_prev.
    internal DPPoint? best_prev() => best_prev_;

    // dppoint.h: DPPoint::AddLocalCost.
    internal void AddLocalCost(int new_cost)
    {
        local_cost_ = unchecked(local_cost_ + new_cost);
    }

    // dppoint.cpp: DPPoint::UpdateIfBetter.
    private void UpdateIfBetter(long cost, int steps, DPPoint? previous, int n, int sig_x, long sig_xsq)
    {
        if (cost < total_cost_)
        {
            total_cost_ = unchecked((int)cost);
            total_steps_ = steps;
            best_prev_ = previous;
            n_ = n;
            sig_x_ = sig_x;
            sig_xsq_ = sig_xsq;
        }
    }
}
