// Port of Tesseract 5.5.5 src/textord/baselinedetect.h and baselinedetect.cpp (tag 5.5.5,
// commit 4292f689).
//
// Not ported, and why:
// - Debug printing and drawing: BaselineRow::Print, the tprintf and tesserr output that is
//   guarded by debug_level_, the kDebugYCoord code (a macro that is not defined upstream),
//   BaselineBlock::DrawFinalRows (ScrollView, compiled out with GRAPHICS_DISABLED) and
//   BaselineBlock::DrawPixSpline (a debug rendering of the splines on a Pix). The debug levels
//   are still carried through the calls (a debug value above 1 only prints upstream).
// - The message "unexpected baseline vector (0,0)" of PerpDistanceFromBaseline (tprintf only; the
//   return value 0 is ported).
//
// Differences of the signatures (the C++ code reaches these through global functions and global
// parameters, which are instance members of Makerow and Textord here):
// - BaselineDetect gets the registry of the global parameters as a fourth constructor argument
//   (textord_restore_underlines of underlin.cpp is read from it by BaselineBlock).
// - BaselineBlock.PrepareForSplineFitting gets the Textord, because separate_underlines and
//   pre_associate_blobs are members of Makerow here (textord.makerow).
//
// Notes on fidelity: float and double arithmetic follows the C++ types operation by operation
// (FCOORD members are float; "double x = float * float" is a float product widened afterwards).
// tan is CoreMath.Tan (correctly rounded; glibc's tan can differ in the last bit),
// cos and sin are CoreMath.Cos and CoreMath.Sin, fmod is the % operator of
// double, the angle of an FCOORD is the float atan2f port.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;

namespace Tesseract.Textord;

/// <summary>Class to compute and hold baseline data for a TO_ROW (baselinedetect.h: BaselineRow).</summary>
internal sealed class BaselineRow
{
    // baselinedetect.cpp: kMaxDisplacementsModes. Number of displacement modes kept in
    // displacement_modes_.
    private const int kMaxDisplacementsModes = 3;

    // baselinedetect.cpp: kNumSkipPoints. Number of points to skip when retrying initial fit.
    private const int kNumSkipPoints = 3;

    // baselinedetect.cpp: kMaxSkewDeviation. Max angle deviation (in radians) allowed to keep the
    // independent baseline.
    internal const double kMaxSkewDeviation = 1.0 / 64;

    // baselinedetect.cpp: kOffsetQuantizationFactor. Fraction of line spacing estimate for
    // quantization of blob displacements.
    private const double kOffsetQuantizationFactor = 3.0 / 64;

    // baselinedetect.cpp: kFitHalfrangeFactor. Fraction of line spacing estimate for computing
    // blob fit error.
    private const double kFitHalfrangeFactor = 6.0 / 64;

    // baselinedetect.cpp: kMaxBaselineError. Max fraction of line spacing allowed before a
    // baseline counts as badly fitting.
    internal const double kMaxBaselineError = 3.0 / 64;

    // The blobs of the row to which this BaselineRow adds extra information during baseline
    // fitting. Note that blobs_ could easily come from either a TO_ROW or a ColPartition.
    private readonly BLOBNBOX_LIST blobs_;

    // Bounding box of all the blobs.
    private TBOX bounding_box_;

    // Fitter used to fit lines to the blobs.
    private readonly DetLineFit fitter_ = new DetLineFit();

    // 2 points on the straight baseline.
    private FCOORD baseline_pt1_;
    private FCOORD baseline_pt2_;

    // Set of modes of displacements. They indicate preferable baseline positions.
    private readonly List<double> displacement_modes_ = new List<double>();

    // Quantization factor used for displacement_modes_.
    private double disp_quant_factor_;

    // Half the acceptance range of blob displacements for computing the error during a
    // constrained fit.
    private double fit_halfrange_;

    // Max baseline error before a line is regarded as fitting badly.
    private double max_baseline_error_;

    // The error of fit of the baseline.
    private double baseline_error_;

    // True if this row seems to have a good baseline.
    private bool good_baseline_;

    // baselinedetect.cpp: BaselineRow::BaselineRow.
    internal BaselineRow(double line_spacing, TO_ROW to_row)
    {
        blobs_ = to_row.blob_list();
        baseline_pt1_ = new FCOORD(0.0f, 0.0f);
        baseline_pt2_ = new FCOORD(0.0f, 0.0f);
        baseline_error_ = 0.0;
        good_baseline_ = false;
        ComputeBoundingBox();
        // Compute a scale factor for rounding to ints.
        disp_quant_factor_ = kOffsetQuantizationFactor * line_spacing;
        fit_halfrange_ = kFitHalfrangeFactor * line_spacing;
        max_baseline_error_ = kMaxBaselineError * line_spacing;
    }

    // baselinedetect.h: BaselineRow::bounding_box.
    internal TBOX bounding_box()
    {
        return bounding_box_;
    }

    // Read access for tests and dumps: the fields of the row.
    internal FCOORD baseline_pt1() => baseline_pt1_;

    internal FCOORD baseline_pt2() => baseline_pt2_;

    internal IReadOnlyList<double> displacement_modes() => displacement_modes_;

    internal double disp_quant_factor() => disp_quant_factor_;

    internal double fit_halfrange() => fit_halfrange_;

    internal double max_baseline_error() => max_baseline_error_;

    internal double baseline_error() => baseline_error_;

    internal bool good_baseline() => good_baseline_;

    // baselinedetect.cpp: BaselineRow::SetupOldLineParameters.
    // Sets the TO_ROW with the output straight line.
    internal void SetupOldLineParameters(TO_ROW row)
    {
        // TODO(rays) get rid of this when m and c are no longer used.
        double gradient = CoreMath.Tan(BaselineAngle());
        // para_c is the actual intercept of the baseline on the y-axis.
        float para_c = (float)StraightYAtX(0.0);
        row.set_line((float)gradient, para_c, (float)baseline_error_);
        row.set_parallel_line((float)gradient, para_c, (float)baseline_error_);
    }

    // baselinedetect.cpp: BaselineRow::BaselineAngle.
    // Returns the skew angle (in radians) of the current baseline in [-pi,pi].
    internal double BaselineAngle()
    {
        FCOORD baseline_dir = baseline_pt2_ - baseline_pt1_;
        double angle = baseline_dir.angle();
        // Baseline directions are only unique in a range of pi so constrain to [-pi/2, pi/2].
        return (angle + Math.PI * 1.5) % Math.PI - Math.PI * 0.5;
    }

    // baselinedetect.cpp: BaselineRow::SpaceBetween.
    // Computes and returns the linespacing at the middle of the overlap between this and other.
    internal double SpaceBetween(BaselineRow other)
    {
        // Find the x-centre of overlap of the lines.
        float x = (Math.Max(bounding_box_.left(), other.bounding_box_.left()) +
                   Math.Min(bounding_box_.right(), other.bounding_box_.right())) /
                  2.0f;
        // Find the vertical centre between them.
        float y = (float)((StraightYAtX(x) + other.StraightYAtX(x)) / 2.0f);
        // Find the perpendicular distance of (x,y) from each line.
        FCOORD pt = new FCOORD(x, y);
        return PerpDistanceFromBaseline(pt) + other.PerpDistanceFromBaseline(pt);
    }

    // baselinedetect.cpp: BaselineRow::PerpDisp.
    // Computes and returns the displacement of the center of the line perpendicular to the given
    // direction.
    internal double PerpDisp(FCOORD direction)
    {
        float middle_x = (bounding_box_.left() + bounding_box_.right()) / 2.0f;
        FCOORD middle_pos = new FCOORD(middle_x, (float)StraightYAtX(middle_x));
        return direction * middle_pos / direction.length();
    }

    // baselinedetect.cpp: BaselineRow::StraightYAtX.
    // Computes the y coordinate at the given x using the straight baseline defined by
    // baseline_pt1_ and baseline_pt2__.
    internal double StraightYAtX(double x)
    {
        double denominator = baseline_pt2_.x() - baseline_pt1_.x();
        if (denominator == 0.0)
        {
            return (baseline_pt1_.y() + baseline_pt2_.y()) / 2.0;
        }
        return baseline_pt1_.y() + (x - baseline_pt1_.x()) * (baseline_pt2_.y() - baseline_pt1_.y()) / denominator;
    }

    // baselinedetect.cpp: BaselineRow::FitBaseline.
    // Fits a straight baseline to the points. Returns true if it had enough points to be
    // reasonably sure of the fitted baseline.
    // If use_box_bottoms is false, baselines positions are formed by considering the outlines of
    // the blobs.
    internal bool FitBaseline(bool use_box_bottoms)
    {
        // Deterministic fitting is used wherever possible.
        fitter_.Clear();
        // Linear least squares is a backup if the DetLineFit produces a bad line.
        LLSQ llsq = new LLSQ();
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs_);

        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (!use_box_bottoms)
            {
                blob.EstimateBaselinePosition();
            }
            TBOX box = blob.bounding_box();
            int x_middle = (box.left() + box.right()) / 2;
            fitter_.Add(new ICOORD(unchecked((short)x_middle), unchecked((short)blob.baseline_position())), box.width() / 2);
            llsq.add(x_middle, blob.baseline_position());
        }
        // Fit the line.
        ICOORD pt1;
        ICOORD pt2;
        baseline_error_ = fitter_.Fit(out pt1, out pt2);
        baseline_pt1_ = new FCOORD(pt1);
        baseline_pt2_ = new FCOORD(pt2);
        if (baseline_error_ > max_baseline_error_ && fitter_.SufficientPointsForIndependentFit())
        {
            // The fit was bad but there were plenty of points, so try skipping the first and last
            // few, and use the new line if it dramatically improves the error of fit.
            double error = fitter_.Fit(kNumSkipPoints, kNumSkipPoints, out pt1, out pt2);
            if (error < baseline_error_ / 2.0)
            {
                baseline_error_ = error;
                baseline_pt1_ = new FCOORD(pt1);
                baseline_pt2_ = new FCOORD(pt2);
            }
        }
        int debug = 0;
        // Now we obtained a direction from that fit, see if we can improve the fit using the same
        // direction and some other start point.
        FCOORD direction = new FCOORD(pt2 - pt1);
        double target_offset = direction * new FCOORD(pt1);
        good_baseline_ = false;
        FitConstrainedIfBetter(debug, direction, 0.0, target_offset);
        // Wild lines can be produced because DetLineFit allows vertical lines, but vertical text
        // has been rotated so angles over pi/4 should be disallowed. Near vertical lines can still
        // be produced by vertically aligned components on very short lines.
        double angle = BaselineAngle();
        if (Math.Abs(angle) > Math.PI * 0.25)
        {
            // Use the llsq fit as a backup.
            baseline_pt1_ = llsq.mean_point();
            baseline_pt2_ = baseline_pt1_ + new FCOORD(1.0f, (float)llsq.m());
            // TODO(rays) get rid of this when m and c are no longer used.
            double m = llsq.m();
            double c = llsq.c(m);
            baseline_error_ = llsq.rms(m, c);
            good_baseline_ = false;
        }
        return good_baseline_;
    }

    // baselinedetect.cpp: BaselineRow::AdjustBaselineToParallel.
    // Modifies an existing result of FitBaseline to be parallel to the given direction vector if
    // that produces a better result.
    internal void AdjustBaselineToParallel(int debug, FCOORD direction)
    {
        SetupBlobDisplacements(direction);
        if (displacement_modes_.Count == 0)
        {
            return;
        }
        FitConstrainedIfBetter(debug, direction, 0.0, displacement_modes_[0]);
    }

    // baselinedetect.cpp: BaselineRow::AdjustBaselineToGrid.
    // Modifies the baseline to snap to the textline grid if the existing result is not good
    // enough.
    internal double AdjustBaselineToGrid(int debug, FCOORD direction, double line_spacing, double line_offset)
    {
        if (blobs_.Empty())
        {
            return line_offset;
        }
        // Find the displacement_modes_ entry nearest to the grid.
        double best_error = 0.0;
        int best_index = -1;
        for (int i = 0; i < displacement_modes_.Count; ++i)
        {
            double blob_y = displacement_modes_[i];
            double error = BaselineBlock.SpacingModelError(blob_y, line_spacing, line_offset);
            if (best_index < 0 || error < best_error)
            {
                best_error = error;
                best_index = i;
            }
        }
        // We will move the baseline only if the chosen mode is close enough to the model.
        double model_margin = max_baseline_error_ - best_error;
        if (best_index >= 0 && model_margin > 0.0)
        {
            // But if the current baseline is already close to the mode there is no point, and only
            // the potential to damage accuracy by changing its angle.
            double perp_disp = PerpDisp(direction);
            double shift = displacement_modes_[best_index] - perp_disp;
            if (Math.Abs(shift) > max_baseline_error_)
            {
                FitConstrainedIfBetter(debug, direction, model_margin, displacement_modes_[best_index]);
            }
        }
        return PerpDisp(direction) % line_spacing;
    }

    // baselinedetect.cpp: BaselineRow::SetupBlobDisplacements.
    // Sets up displacement_modes_ with the top few modes of the perpendicular distance of each
    // blob from the given direction vector, after rounding.
    private void SetupBlobDisplacements(FCOORD direction)
    {
        // Set of perpendicular displacements of the blob bottoms from the required baseline
        // direction.
        List<double> perp_blob_dists = new List<double>();
        displacement_modes_.Clear();
        // Gather the skew-corrected position of every blob.
        double min_dist = float.MaxValue;
        double max_dist = -float.MaxValue;
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs_);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX box = blob.bounding_box();
            FCOORD blob_pos = new FCOORD((box.left() + box.right()) / 2.0f, blob.baseline_position());
            double offset = direction * blob_pos;
            perp_blob_dists.Add(offset);
            Helpers.UpdateRange(offset, ref min_dist, ref max_dist);
        }
        // Set up a histogram using disp_quant_factor_ as the bucket size.
        STATS dist_stats = new STATS(Helpers.IntCastRounded(min_dist / disp_quant_factor_),
                                     Helpers.IntCastRounded(max_dist / disp_quant_factor_));
        foreach (double perp_blob_dist in perp_blob_dists)
        {
            dist_stats.add(Helpers.IntCastRounded(perp_blob_dist / disp_quant_factor_), 1);
        }
        List<KDPairInc<float, int>> scaled_modes = new List<KDPairInc<float, int>>();
        dist_stats.top_n_modes(kMaxDisplacementsModes, scaled_modes);
        foreach (KDPairInc<float, int> scaled_mode in scaled_modes)
        {
            displacement_modes_.Add(disp_quant_factor_ * scaled_mode.key());
        }
    }

    // baselinedetect.cpp: BaselineRow::FitConstrainedIfBetter.
    // Fits a line in the given direction to blobs that are close to the given target_offset
    // perpendicular displacement from the direction. The fit error is allowed to be
    // cheat_allowance worse than the existing fit, and will still be used.
    // If cheat_allowance > 0, the new fit will be good and replace the current fit if it has
    // better fit (with cheat) OR its error is below max_baseline_error_ and the old fit is marked
    // bad.
    // Otherwise the new fit will only replace the old if it is really better, or the old fit is
    // marked bad and the new fit has sufficient points, as well as being within the
    // max_baseline_error_.
    private void FitConstrainedIfBetter(int debug, FCOORD direction, double cheat_allowance, double target_offset)
    {
        double halfrange = fit_halfrange_ * direction.length();
        double min_dist = target_offset - halfrange;
        double max_dist = target_offset + halfrange;
        ICOORD line_pt;
        double new_error = fitter_.ConstrainedFit(direction, min_dist, max_dist, debug > 2, out line_pt);
        // Allow cheat_allowance off the new error
        new_error -= cheat_allowance;
        double old_angle = BaselineAngle();
        double new_angle = direction.angle();
        bool new_good_baseline = new_error <= max_baseline_error_ &&
                                 (cheat_allowance > 0.0 || fitter_.SufficientPointsForIndependentFit());
        // The new will replace the old if any are true:
        // 1. the new error is better
        // 2. the old is NOT good, but the new is
        // 3. there is a wild angular difference between them (assuming that the new is a better
        //    guess at the angle.)
        if (new_error <= baseline_error_ || (!good_baseline_ && new_good_baseline) ||
            Math.Abs(new_angle - old_angle) > kMaxSkewDeviation)
        {
            baseline_error_ = new_error;
            baseline_pt1_ = new FCOORD(line_pt);
            baseline_pt2_ = baseline_pt1_ + direction;
            good_baseline_ = new_good_baseline;
        }
    }

    // baselinedetect.cpp: BaselineRow::PerpDistanceFromBaseline.
    // Returns the perpendicular distance of the point from the straight baseline.
    internal float PerpDistanceFromBaseline(FCOORD pt)
    {
        FCOORD baseline_vector = baseline_pt2_ - baseline_pt1_;
        FCOORD offset_vector = pt - baseline_pt1_;
        float distance = baseline_vector * offset_vector;
        float sqlength = baseline_vector.sqlength();
        if (sqlength == 0.0f)
        {
            return 0.0f;
        }
        return MathF.Sqrt(distance * distance / sqlength);
    }

    // baselinedetect.cpp: BaselineRow::ComputeBoundingBox.
    // Computes the bounding box of the row.
    private void ComputeBoundingBox()
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs_);
        TBOX box = new TBOX();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            box += it.Data().bounding_box();
        }
        bounding_box_ = box;
    }
}

/// <summary>Class to compute and hold baseline data for a TO_BLOCK (baselinedetect.h: BaselineBlock).</summary>
internal sealed class BaselineBlock
{
    // baselinedetect.cpp: kMaxBlobSizeMultiple. Multiple of linespacing that sets max_blob_size in
    // TO_BLOCK. Copied from textord_excess_blobsize.
    private const double kMaxBlobSizeMultiple = 1.3;

    // baselinedetect.cpp: kMinFittingLinespacings. Min fraction of linespacing gaps that should be
    // close to the model before we will force the linespacing model on all the lines.
    private const double kMinFittingLinespacings = 0.25;

    // The block to which this class adds extra information used during baseline calculation.
    private readonly TO_BLOCK block_;

    // The rows in the block that we will be working with.
    private readonly List<BaselineRow> rows_ = new List<BaselineRow>();

    // Amount of debugging output to provide.
    private readonly int debug_level_;

    // True if the block is non-text (graphic).
    private readonly bool non_text_block_;

    // True if the block has at least one good enough baseline to compute the skew angle and
    // therefore skew_angle_ is valid.
    private bool good_skew_angle_;

    // Angle of skew in radians using the conventional anticlockwise from x-axis.
    private double skew_angle_;

    // Current best estimate line spacing in pixels perpendicular to skew_angle_.
    private double line_spacing_;

    // Offset for baseline positions, in pixels. Each baseline is at line_spacing_ * n +
    // line_offset_ for integer n, which represents [textline] line number in a line numbering
    // system that has line 0 on or at least near the x-axis. Not equal to the actual line number of
    // a line within a block as most blocks are not near the x-axis.
    private double line_offset_;

    // The error of the line spacing model.
    private double model_error_;

    // baselinedetect.cpp: BaselineBlock::BaselineBlock.
    internal BaselineBlock(int debug_level, bool non_text, TO_BLOCK block)
    {
        block_ = block;
        debug_level_ = debug_level;
        non_text_block_ = non_text;
        good_skew_angle_ = false;
        skew_angle_ = 0.0;
        line_spacing_ = block.line_spacing;
        line_offset_ = 0.0;
        model_error_ = 0.0;
        TO_ROW_IT row_it = new TO_ROW_IT(block_.get_rows());
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            // Sort the blobs on the rows.
            row_it.Data().blob_list().Sort(Makerow.blob_x_order);
            rows_.Add(new BaselineRow(block.line_spacing, row_it.Data()));
        }
    }

    // baselinedetect.h: BaselineBlock::block.
    internal TO_BLOCK block()
    {
        return block_;
    }

    // baselinedetect.h: BaselineBlock::skew_angle.
    internal double skew_angle()
    {
        return skew_angle_;
    }

    // Read access for tests and dumps.
    internal IReadOnlyList<BaselineRow> rows() => rows_;

    internal bool good_skew_angle() => good_skew_angle_;

    internal double line_spacing() => line_spacing_;

    internal double line_offset() => line_offset_;

    internal double model_error() => model_error_;

    internal bool non_text_block() => non_text_block_;

    // baselinedetect.cpp: BaselineBlock::SpacingModelError.
    // Computes and returns the absolute error of the given perp_disp from the given linespacing
    // model.
    internal static double SpacingModelError(double perp_disp, double line_spacing, double line_offset)
    {
        // Round to the nearest multiple of line_spacing + line offset.
        int multiple = Helpers.IntCastRounded((perp_disp - line_offset) / line_spacing);
        double model_y = line_spacing * multiple + line_offset;
        return Math.Abs(perp_disp - model_y);
    }

    // baselinedetect.cpp: BaselineBlock::FitBaselinesAndFindSkew.
    // Fits straight line baselines and computes the skew angle from the median angle. Returns true
    // if a good angle is found.
    // If use_box_bottoms is false, baseline positions are formed by considering the outlines of the
    // blobs.
    internal bool FitBaselinesAndFindSkew(bool use_box_bottoms)
    {
        if (non_text_block_)
        {
            return false;
        }
        List<double> angles = new List<double>();
        foreach (BaselineRow row in rows_)
        {
            if (row.FitBaseline(use_box_bottoms))
            {
                double angle = row.BaselineAngle();
                angles.Add(angle);
            }
        }

        if (angles.Count != 0)
        {
            skew_angle_ = LinLsqFunctions.MedianOfCircularValues(Math.PI, angles);
            good_skew_angle_ = true;
        }
        else
        {
            skew_angle_ = 0.0f;
            good_skew_angle_ = false;
        }
        return good_skew_angle_;
    }

    // baselinedetect.cpp: BaselineBlock::ParallelizeBaselines.
    // Refits the baseline to a constrained angle, using the stored block skew if good enough,
    // otherwise the supplied default skew.
    internal void ParallelizeBaselines(double default_block_skew)
    {
        if (non_text_block_)
        {
            return;
        }
        if (!good_skew_angle_)
        {
            skew_angle_ = default_block_skew;
        }
        FCOORD direction = new FCOORD((float)CoreMath.Cos(skew_angle_), (float)CoreMath.Sin(skew_angle_));
        foreach (BaselineRow row in rows_)
        {
            row.AdjustBaselineToParallel(debug_level_, direction);
        }
        if (rows_.Count < 3 || !ComputeLineSpacing())
        {
            return;
        }
        // Enforce the line spacing model on all lines that don't yet have a good baseline.
        // Start by finding the row that is best fitted to the model.
        int best_row = 0;
        double best_error = SpacingModelError(rows_[0].PerpDisp(direction), line_spacing_, line_offset_);
        for (int r = 1; r < rows_.Count; ++r)
        {
            double error = SpacingModelError(rows_[r].PerpDisp(direction), line_spacing_, line_offset_);
            if (error < best_error)
            {
                best_error = error;
                best_row = r;
            }
        }
        // Starting at the best fitting row, work outwards, syncing the offset.
        double offset = line_offset_;
        for (int r = best_row + 1; r < rows_.Count; ++r)
        {
            offset = rows_[r].AdjustBaselineToGrid(debug_level_, direction, line_spacing_, offset);
        }
        offset = line_offset_;
        for (int r = best_row - 1; r >= 0; --r)
        {
            offset = rows_[r].AdjustBaselineToGrid(debug_level_, direction, line_spacing_, offset);
        }
    }

    // baselinedetect.cpp: BaselineBlock::SetupBlockParameters.
    // Sets the parameters in TO_BLOCK that are needed by subsequent processes.
    internal void SetupBlockParameters()
    {
        if (line_spacing_ > 0.0)
        {
            // Where was block_line_spacing set before?
            // std::min(a, b) is (b < a) ? b : a.
            float min_spacing = (float)line_spacing_ < block_.line_spacing ? (float)line_spacing_ : block_.line_spacing;
            if (min_spacing < block_.line_size)
            {
                block_.line_size = min_spacing;
            }
            block_.line_spacing = (float)line_spacing_;
            block_.baseline_offset = (float)line_offset_;
            block_.max_blob_size = (float)(line_spacing_ * kMaxBlobSizeMultiple);
        }
        // Setup the parameters on all the rows.
        TO_ROW_IT row_it = new TO_ROW_IT(block_.get_rows());
        for (int r = 0; r < rows_.Count; ++r, row_it.Forward())
        {
            BaselineRow row = rows_[r];
            TO_ROW to_row = row_it.Data();
            row.SetupOldLineParameters(to_row);
        }
    }

    // baselinedetect.cpp: BaselineBlock::PrepareForSplineFitting.
    // Processing that is required before fitting baseline splines, but requires linear baselines
    // in order to be successful:
    //   Removes noise if required
    //   Separates out underlines
    //   Pre-associates blob fragments.
    // page_tr is used to size a debug window.
    internal void PrepareForSplineFitting(Textord textord, ICOORD page_tr, bool remove_noise)
    {
        if (non_text_block_)
        {
            return;
        }
        if (remove_noise)
        {
            Makerow.vigorous_noise_removal(block_);
        }
        FCOORD rotation = new FCOORD(1.0f, 0.0f);
        double gradient = CoreMath.Tan(skew_angle_);
        textord.makerow.separate_underlines(block_, (float)gradient, rotation, true);
        textord.makerow.pre_associate_blobs(page_tr, block_, rotation, true);
    }

    // baselinedetect.cpp: BaselineBlock::FitBaselineSplines.
    // Fits splines to the textlines, or creates fake QSPLINES from the straight baselines that are
    // already on the TO_ROWs.
    // As a side-effect, computes the xheights of the rows and the block.
    // Although x-height estimation is conceptually separate, it is part of detecting perspective
    // distortion and therefore baseline fitting.
    internal void FitBaselineSplines(bool enable_splines, bool show_final_rows, Textord textord,
                                     BoolParam textord_restore_underlines)
    {
        double gradient = CoreMath.Tan(skew_angle_);

        if (enable_splines)
        {
            textord.make_spline_rows(block_, (float)gradient, show_final_rows);
        }
        else
        {
            // Make a fake spline from the existing line.
            TBOX block_box = block_.block!.pdblk.bounding_box();
            TO_ROW_IT row_it = new TO_ROW_IT(block_.get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                TO_ROW row = row_it.Data();
                int[] xstarts = { block_box.left(), block_box.right() };
                double[] coeffs = { 0.0, row.line_m(), row.line_c() };
                row.baseline = new QSPLINE(1, xstarts, coeffs);
                textord.compute_row_xheight(row, block_.block!.classify_rotation(), row.line_m(),
                                            (int)block_.line_size);
            }
        }
        textord.compute_block_xheight(block_, (float)gradient);
        block_.block!.set_xheight((int)block_.xheight);
        if (textord_restore_underlines.Value)
        {
            // fix underlines
            Underlin.restore_underlined_blobs(block_);
        }
    }

    // baselinedetect.cpp: BaselineBlock::ComputeLineSpacing.
    // Top-level line-spacing calculation. Computes an estimate of the line-spacing, using the
    // current baselines in the TO_ROWS of the block, and then refines it by fitting a regression
    // line to the baseline positions as a function of their integer index.
    // Returns true if it seems that the model is a reasonable fit to the observations.
    private bool ComputeLineSpacing()
    {
        FCOORD direction = new FCOORD((float)CoreMath.Cos(skew_angle_), (float)CoreMath.Sin(skew_angle_));
        List<double> row_positions = new List<double>();
        ComputeBaselinePositions(direction, row_positions);
        if (row_positions.Count < 2)
        {
            return false;
        }
        EstimateLineSpacing();
        RefineLineSpacing(row_positions);
        // Verify that the model is reasonable.
        double max_baseline_error = BaselineRow.kMaxBaselineError * line_spacing_;
        int non_trivial_gaps = 0;
        int fitting_gaps = 0;
        for (int i = 1; i < row_positions.Count; ++i)
        {
            double row_gap = Math.Abs(row_positions[i - 1] - row_positions[i]);
            if (row_gap > max_baseline_error)
            {
                ++non_trivial_gaps;
                if (Math.Abs(row_gap - line_spacing_) <= max_baseline_error)
                {
                    ++fitting_gaps;
                }
            }
        }
        return fitting_gaps > non_trivial_gaps * kMinFittingLinespacings;
    }

    // baselinedetect.cpp: BaselineBlock::ComputeBaselinePositions.
    // Computes the deskewed vertical position of each baseline in the block and stores them in the
    // given vector.
    // This is calculated as the perpendicular distance of the middle of each baseline (in case it
    // has a different skew angle) from the line passing through the origin parallel to the block
    // baseline angle.
    // NOTE that "distance" above is a signed quantity so we can tell which side of the block
    // baseline a line sits, hence the function and argument name positions not distances.
    private void ComputeBaselinePositions(FCOORD direction, List<double> positions)
    {
        positions.Clear();
        foreach (BaselineRow row in rows_)
        {
            TBOX row_box = row.bounding_box();
            float x_middle = (row_box.left() + row_box.right()) / 2.0f;
            FCOORD row_pos = new FCOORD(x_middle, (float)row.StraightYAtX(x_middle));
            float offset = direction * row_pos;
            positions.Add(offset);
        }
    }

    // baselinedetect.cpp: BaselineBlock::EstimateLineSpacing.
    // Computes an estimate of the line spacing of the block from the median of the spacings
    // between adjacent overlapping textlines.
    private void EstimateLineSpacing()
    {
        List<float> spacings = new List<float>();
        for (int r = 0; r < rows_.Count; ++r)
        {
            BaselineRow row = rows_[r];
            // Exclude silly lines.
            if (Math.Abs(row.BaselineAngle()) > Math.PI * 0.25)
            {
                continue;
            }
            // Find the first row after row that overlaps it significantly.
            TBOX row_box = row.bounding_box();
            int r2;
            for (r2 = r + 1; r2 < rows_.Count && !row_box.major_x_overlap(rows_[r2].bounding_box()); ++r2)
            {
            }
            if (r2 < rows_.Count)
            {
                BaselineRow row2 = rows_[r2];
                // Exclude silly lines.
                if (Math.Abs(row2.BaselineAngle()) > Math.PI * 0.25)
                {
                    continue;
                }
                float spacing = (float)row.SpaceBetween(row2);
                spacings.Add(spacing);
            }
        }
        // If we have at least one value, use it, otherwise leave the previous value unchanged.
        if (spacings.Count != 0)
        {
            StdAlgorithms.NthElement(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(spacings),
                                     spacings.Count / 2, static (a, b) => a < b);
            line_spacing_ = spacings[spacings.Count / 2];
        }
    }

    // baselinedetect.cpp: BaselineBlock::RefineLineSpacing.
    // Refines the line spacing of the block by fitting a regression line to the deskewed
    // y-position of each baseline as a function of its estimated line index, allowing for a small
    // error in the initial linespacing and choosing the best available model.
    private void RefineLineSpacing(List<double> positions)
    {
        double[] spacings = new double[3];
        double[] offsets = new double[3];
        double[] errors = new double[3];
        int index_range;
        errors[0] = FitLineSpacingModel(positions, line_spacing_, out spacings[0], out offsets[0], out index_range);
        if (index_range > 1)
        {
            double spacing_plus = line_spacing_ / (1.0 + 1.0 / index_range);
            // Try the hypotheses that there might be index_range +/- 1 line spaces.
            errors[1] = FitLineSpacingModel(positions, spacing_plus, out spacings[1], out offsets[1], out _);
            double spacing_minus = line_spacing_ / (1.0 - 1.0 / index_range);
            errors[2] = FitLineSpacingModel(positions, spacing_minus, out spacings[2], out offsets[2], out _);
            for (int i = 1; i <= 2; ++i)
            {
                if (errors[i] < errors[0])
                {
                    spacings[0] = spacings[i];
                    offsets[0] = offsets[i];
                    errors[0] = errors[i];
                }
            }
        }
        if (spacings[0] > 0.0)
        {
            line_spacing_ = spacings[0];
            line_offset_ = offsets[0];
            model_error_ = errors[0];
        }
    }

    // baselinedetect.cpp: BaselineBlock::FitLineSpacingModel.
    // Given an initial estimate of line spacing (m_in) and the positions of each baseline,
    // computes the line spacing of the block more accurately in m_out, and the corresponding
    // intercept in c_out, and the number of spacings seen in index_delta. Returns the error of fit
    // to the line spacing model.
    // Uses a simple linear regression, but optimized the offset using the median.
    // (The C++ index_delta pointer may be null; the callers that pass null discard the value.)
    internal double FitLineSpacingModel(List<double> positions, double m_in, out double m_out, out double c_out,
                                       out int index_delta)
    {
        if (m_in == 0.0f || positions.Count < 2)
        {
            m_out = m_in;
            c_out = 0.0;
            index_delta = 0;
            return 0.0;
        }
        List<double> offsets = new List<double>();
        // Get the offset (remainder) linespacing for each line and choose the median.
        foreach (double position in positions)
        {
            offsets.Add(position % m_in);
        }
        // Get the median offset.
        double median_offset = LinLsqFunctions.MedianOfCircularValues(m_in, offsets);
        // Now fit a line to quantized line number and offset.
        LLSQ llsq = new LLSQ();
        int min_index = int.MaxValue;
        int max_index = -int.MaxValue;
        foreach (double y_pos in positions)
        {
            int row_index = Helpers.IntCastRounded((y_pos - median_offset) / m_in);
            Helpers.UpdateRange(row_index, ref min_index, ref max_index);
            llsq.add(row_index, y_pos);
        }
        // Get the refined line spacing.
        m_out = llsq.m();
        // Use the median offset rather than the mean.
        offsets.Clear();
        if (m_out != 0.0)
        {
            foreach (double position in positions)
            {
                offsets.Add(position % m_out);
            }
            // Get the median offset.
            c_out = LinLsqFunctions.MedianOfCircularValues(m_out, offsets);
        }
        else
        {
            c_out = 0.0;
        }
        // Index_delta is the number of hypothesized line gaps present.
        index_delta = max_index - min_index;
        // Use the regression model's intercept to compute the error, as it may be a full
        // line-spacing in disagreement with the median.
        double rms_error = llsq.rms(m_out, llsq.c(m_out));
        return rms_error;
    }
}

/// <summary>Initial baseline determination for all the blocks of a page (baselinedetect.h: BaselineDetect).</summary>
internal sealed class BaselineDetect
{
    // Average (median) skew of the blocks on the page among those that have a good angle of their
    // own.
    private readonly FCOORD page_skew_;

    // Amount of debug output to produce.
    private readonly int debug_level_;

    // The blocks that we are working with.
    private readonly List<BaselineBlock> blocks_ = new List<BaselineBlock>();

    // The global textord_restore_underlines parameter (underlin.cpp).
    private readonly BoolParam textord_restore_underlines_;

    // baselinedetect.cpp: BaselineDetect::BaselineDetect.
    internal BaselineDetect(int debug_level, FCOORD page_skew, TO_BLOCK_LIST blocks, ParamsVectors globalParams)
    {
        page_skew_ = page_skew;
        debug_level_ = debug_level;
        textord_restore_underlines_ = ParamsLookup.FindBool(globalParams, "textord_restore_underlines");
        TO_BLOCK_IT it = new TO_BLOCK_IT(blocks);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TO_BLOCK to_block = it.Data();
            BLOCK block = to_block.block!;
            POLY_BLOCK? pb = block.pdblk.poly_block();
            // A note about non-text blocks.
            // On output, non-text blocks are supposed to contain a single empty word in each
            // incoming text line. These mark out the polygonal bounds of the block. Ideally no
            // baselines should be required, but currently make_words crashes if a baseline and
            // xheight are not provided, so we include non-text blocks here, but flag them for
            // special treatment.
            bool non_text = pb != null && !pb.IsText();
            blocks_.Add(new BaselineBlock(debug_level_, non_text, to_block));
        }
    }

    // Read access for tests and dumps.
    internal IReadOnlyList<BaselineBlock> blocks() => blocks_;

    // baselinedetect.cpp: BaselineDetect::ComputeStraightBaselines.
    // Finds the initial baselines for each TO_ROW in each TO_BLOCK, gathers block-wise and
    // page-wise data to smooth small blocks/rows, and applies smoothing based on block/page-level
    // skew and block-level linespacing.
    internal void ComputeStraightBaselines(bool use_box_bottoms)
    {
        List<double> block_skew_angles = new List<double>();
        foreach (BaselineBlock bl_block in blocks_)
        {
            if (bl_block.FitBaselinesAndFindSkew(use_box_bottoms))
            {
                block_skew_angles.Add(bl_block.skew_angle());
            }
        }
        // Compute a page-wide default skew for blocks with too little information.
        double default_block_skew = page_skew_.angle();
        if (block_skew_angles.Count != 0)
        {
            default_block_skew = LinLsqFunctions.MedianOfCircularValues(Math.PI, block_skew_angles);
        }
        // Set bad lines in each block to the default block skew and then force fit a linespacing
        // model where it makes sense to do so.
        foreach (BaselineBlock bl_block in blocks_)
        {
            bl_block.ParallelizeBaselines(default_block_skew);
            bl_block.SetupBlockParameters(); // This replaced compute_row_stats.
        }
    }

    // baselinedetect.cpp: BaselineDetect::ComputeBaselineSplinesAndXheights.
    // Computes the baseline splines for each TO_ROW in each TO_BLOCK and other associated
    // side-effects, including pre-associating blobs, computing x-heights and displaying debug
    // information.
    // NOTE that ComputeStraightBaselines must have been called first as this sets up data in the
    // TO_ROWs upon which this function depends.
    internal void ComputeBaselineSplinesAndXheights(ICOORD page_tr, bool enable_splines, bool remove_noise,
                                                    bool show_final_rows, Textord textord)
    {
        foreach (BaselineBlock bl_block in blocks_)
        {
            if (enable_splines)
            {
                bl_block.PrepareForSplineFitting(textord, page_tr, remove_noise);
            }
            bl_block.FitBaselineSplines(enable_splines, show_final_rows, textord, textord_restore_underlines_);
        }
    }
}
