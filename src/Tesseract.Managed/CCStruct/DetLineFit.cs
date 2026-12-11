// Port of Tesseract 5.5.5 src/ccstruct/detlinefit.h and detlinefit.cpp.
//
// The port retains point insertion order, integer cross products, reduced-point selection,
// upper-quartile scoring, and the libstdc++ nth_element order through StdAlgorithms.NthElement.
// The debug stream in ConstrainedFit is omitted; it does not change the fit.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>Deterministic upper-quartile line fit for ordered integer points.</summary>
internal sealed class DetLineFit
{
    private const int kNumEndPoints = 3;
    private const int kMinPointsForErrorCount = 16;
    private const int kMaxRealDistance = 2;

    private readonly List<PointWidth> pts_ = new List<PointWidth>();
    private readonly List<KDPairInc<double, ICOORD>> distances_ = new List<KDPairInc<double, ICOORD>>();
    private double square_length_;

    // detlinefit.cpp: DetLineFit::DetLineFit.
    internal DetLineFit()
    {
        square_length_ = 0.0;
    }

    // detlinefit.cpp: DetLineFit::Clear.
    internal void Clear()
    {
        pts_.Clear();
        distances_.Clear();
    }

    // detlinefit.cpp: DetLineFit::Add(const ICOORD&).
    internal void Add(ICOORD point)
    {
        pts_.Add(new PointWidth(point, 0));
    }

    // detlinefit.cpp: DetLineFit::Add(const ICOORD&, int).
    internal void Add(ICOORD point, int halfwidth)
    {
        pts_.Add(new PointWidth(point, halfwidth));
    }

    // detlinefit.h: DetLineFit::Fit(ICOORD*, ICOORD*).
    internal double Fit(out ICOORD point1, out ICOORD point2)
    {
        return Fit(0, 0, out point1, out point2);
    }

    // detlinefit.cpp: DetLineFit::Fit(int, int, ICOORD*, ICOORD*).
    internal double Fit(int skip_first, int skip_last, out ICOORD point1, out ICOORD point2)
    {
        if (pts_.Count == 0)
        {
            point1 = new ICOORD(0, 0);
            point2 = point1;
            return 0.0;
        }
        int point_count = pts_.Count;
        ICOORD[] starts = new ICOORD[kNumEndPoints];
        if (skip_first >= point_count)
        {
            skip_first = point_count - 1;
        }
        int start_count = 0;
        int end_index = Math.Min(skip_first + kNumEndPoints, point_count);
        for (int index = skip_first; index < end_index; index++)
        {
            starts[start_count++] = pts_[index].point;
        }
        ICOORD[] ends = new ICOORD[kNumEndPoints];
        if (skip_last >= point_count)
        {
            skip_last = point_count - 1;
        }
        int end_count = 0;
        end_index = Math.Max(0, point_count - kNumEndPoints - skip_last);
        for (int index = point_count - 1 - skip_last; index >= end_index; index--)
        {
            ends[end_count++] = pts_[index].point;
        }
        if (point_count <= 2)
        {
            point1 = starts[0];
            point2 = point_count > 1 ? ends[0] : point1;
            return 0.0;
        }
        double best_uq = -1.0;
        point1 = default;
        point2 = default;
        for (int i = 0; i < start_count; i++)
        {
            ICOORD start = starts[i];
            for (int j = 0; j < end_count; j++)
            {
                ICOORD end = ends[j];
                if (start != end)
                {
                    ComputeDistances(start, end);
                    double distance = EvaluateLineFit();
                    if (distance < best_uq || best_uq < 0.0)
                    {
                        best_uq = distance;
                        point1 = start;
                        point2 = end;
                    }
                }
            }
        }
        return best_uq > 0.0 ? IeeeMath.Sqrt(best_uq) : best_uq;
    }

    // detlinefit.cpp: DetLineFit::ConstrainedFit(const FCOORD&, double, double, bool, ICOORD*).
    internal double ConstrainedFit(FCOORD direction, double min_dist, double max_dist, bool debug,
                                   out ICOORD line_point)
    {
        ComputeConstrainedDistances(direction, min_dist, max_dist);
        if (pts_.Count == 0 || distances_.Count == 0)
        {
            line_point = new ICOORD(0, 0);
            return 0.0;
        }
        int median_index = distances_.Count / 2;
        Span<KDPairInc<double, ICOORD>> distance_span = CollectionsMarshal.AsSpan(distances_);
        StdAlgorithms.NthElement(distance_span, median_index);
        line_point = distance_span[median_index].data();
        _ = debug;
        double dist_origin = direction.x() * line_point.y() - direction.y() * line_point.x();
        for (int index = 0; index < distance_span.Length; index++)
        {
            distance_span[index].key(distance_span[index].key() - dist_origin);
        }
        return IeeeMath.Sqrt(EvaluateLineFit());
    }

    // detlinefit.cpp: DetLineFit::SufficientPointsForIndependentFit.
    internal bool SufficientPointsForIndependentFit() => distances_.Count >= kMinPointsForErrorCount;

    // detlinefit.cpp: DetLineFit::Fit(float*, float*).
    internal double Fit(out float gradient, out float constant)
    {
        double error = Fit(out ICOORD start, out ICOORD end);
        if (end.x() != start.x())
        {
            gradient = (float)(end.y() - start.y()) / (end.x() - start.x());
            constant = start.y() - gradient * start.x();
        }
        else
        {
            gradient = 0.0f;
            constant = 0.0f;
        }
        return error;
    }

    // detlinefit.cpp: DetLineFit::ConstrainedFit(double, float*).
    internal double ConstrainedFit(double gradient, out float constant)
    {
        if (pts_.Count == 0)
        {
            constant = 0.0f;
            return 0.0;
        }
        double cosine = 1.0 / IeeeMath.Sqrt(1.0 + gradient * gradient);
        FCOORD direction = new FCOORD((float)cosine, (float)(gradient * cosine));
        double error = ConstrainedFit(direction, -float.MaxValue, float.MaxValue, false, out ICOORD line_point);
        constant = (float)(line_point.y() - line_point.x() * gradient);
        return error;
    }

    // detlinefit.cpp: DetLineFit::EvaluateLineFit.
    private double EvaluateLineFit()
    {
        double distance = ComputeUpperQuartileError();
        if (distances_.Count >= kMinPointsForErrorCount && distance > kMaxRealDistance * kMaxRealDistance)
        {
            double threshold = kMaxRealDistance * IeeeMath.Sqrt(square_length_);
            distance = NumberOfMisfittedPoints(threshold);
        }
        return distance;
    }

    // detlinefit.cpp: DetLineFit::ComputeUpperQuartileError.
    private double ComputeUpperQuartileError()
    {
        int number_of_errors = distances_.Count;
        if (number_of_errors == 0)
        {
            return 0.0;
        }
        Span<KDPairInc<double, ICOORD>> distance_span = CollectionsMarshal.AsSpan(distances_);
        for (int index = 0; index < number_of_errors; index++)
        {
            double distance = distance_span[index].key();
            if (distance < 0.0)
            {
                distance_span[index].key(-distance);
            }
        }
        int quartile_index = 3 * number_of_errors / 4;
        StdAlgorithms.NthElement(distance_span, quartile_index);
        double quartile_distance = distance_span[quartile_index].key();
        return square_length_ > 0.0 ? quartile_distance * quartile_distance / square_length_ : 0.0;
    }

    // detlinefit.cpp: DetLineFit::NumberOfMisfittedPoints.
    private int NumberOfMisfittedPoints(double threshold)
    {
        int number_of_misfits = 0;
        for (int index = 0; index < distances_.Count; index++)
        {
            if (distances_[index].key() > threshold)
            {
                number_of_misfits++;
            }
        }
        return number_of_misfits;
    }

    // detlinefit.cpp: DetLineFit::ComputeDistances.
    private void ComputeDistances(ICOORD start, ICOORD end)
    {
        distances_.Clear();
        ICOORD line_vector = end - start;
        square_length_ = line_vector.sqlength();
        int line_length = Helpers.IntCastRounded(IeeeMath.Sqrt(square_length_));
        int previous_absolute_distance = 0;
        int previous_dot = 0;
        for (int index = 0; index < pts_.Count; index++)
        {
            ICOORD point_vector = pts_[index].point - start;
            int dot = line_vector % point_vector;
            int distance = line_vector * point_vector;
            int absolute_distance = distance < 0 ? -distance : distance;
            if (absolute_distance > previous_absolute_distance && index > 0)
            {
                int separation = Math.Abs(dot - previous_dot);
                if (separation < line_length * pts_[index].halfwidth ||
                    separation < line_length * pts_[index - 1].halfwidth)
                {
                    continue;
                }
            }
            distances_.Add(new KDPairInc<double, ICOORD>(distance, pts_[index].point));
            previous_absolute_distance = absolute_distance;
            previous_dot = dot;
        }
    }

    // detlinefit.cpp: DetLineFit::ComputeConstrainedDistances.
    private void ComputeConstrainedDistances(FCOORD direction, double min_dist, double max_dist)
    {
        distances_.Clear();
        square_length_ = direction.sqlength();
        foreach (PointWidth point in pts_)
        {
            float distance = direction.x() * point.point.y() - direction.y() * point.point.x();
            if (min_dist <= distance && distance <= max_dist)
            {
                distances_.Add(new KDPairInc<double, ICOORD>(distance, point.point));
            }
        }
    }

    // detlinefit.h: DetLineFit::PointWidth::PointWidth.
    private readonly struct PointWidth
    {
        internal readonly ICOORD point;
        internal readonly int halfwidth;

        // detlinefit.h: DetLineFit::PointWidth::PointWidth.
        internal PointWidth(ICOORD point, int halfwidth)
        {
            this.point = point;
            this.halfwidth = halfwidth;
        }
    }
}
