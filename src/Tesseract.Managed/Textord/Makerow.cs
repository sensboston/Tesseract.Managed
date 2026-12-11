// Port of Tesseract 5.5.5 src/textord/makerow.h and makerow.cpp: arranging the blobs of a block into
// rows of text, fitting the row lines, the x-height of rows and blocks, and the baseline splines.
//
// The free functions of makerow.cpp are members of the class Makerow, which holds the parameters of
// the file (they are file-scope parameters upstream). The Textord members of makerow.cpp
// (compute_block_xheight, compute_row_xheight, make_spline_rows) are in the second class of this
// file, a part of the partial class Textord.
//
// Not ported:
// - The ScrollView drawing (to_win, create_to_win, plot_to_row, plot_parallel_row, draw_occupation)
//   compiled out with GRAPHICS_DISABLED, and the tprintf debug output (the testing_on and
//   textord_debug_* / textord_oldbl_debug / textord_show_expanded_rows paths). None of it changes the
//   result. The variable ycoord of assign_blobs_to_rows only serves the drawing and is not computed.
// - make_old_baselines (oldbasel.cpp, milestone M3.9): make_spline_rows calls it when
//   textord_old_baselines is true (OldBasel.cs).
// Everything else of makerow.cpp is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - The integer arguments that upstream converts implicitly (the float line_size passed as the int
//   block_linesize of get_min_max_xheight and compute_row_xheight, the double passed as the float
//   margin of within_error_margin, the ints passed as TDimension to ICOORD) are converted here in the
//   same places, with the same truncation.
// - The float and double expression types follow the C++ code: a float times a double parameter is a
//   double expression narrowed on assignment, int16_t values are promoted to int or float where the
//   other operand asks for it.
// - ELIST::sort is std::sort (CCUtil/StdAlgorithms) and std::nth_element is StdAlgorithms.NthElement.
// - Lists, iterators and pointers: delete of an extracted element is the work of the garbage
//   collector; ELIST2_ITERATOR::data_relative takes an int8_t, so the offsets of find_best_dropout_row
//   are narrowed to sbyte as upstream does.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).
// - Floating-point math is exact (sqrt, floor, ceil, fmod); no transcendental function is used.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using CCStructBase = Tesseract.CCStruct.CCStruct;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;

namespace Tesseract.Textord;

// makerow.h: OVERLAP_STATE.
internal enum OVERLAP_STATE
{
    ASSIGN, // assign it to row
    REJECT, // reject it - dual overlap
    NEW_ROW,
}

// makerow.h: ROW_CATEGORY.
internal enum ROW_CATEGORY
{
    ROW_ASCENDERS_FOUND,
    ROW_DESCENDERS_FOUND,
    ROW_UNKNOWN,
    ROW_INVALID,
}

/// <summary>The row finding, row fitting and x-height functions of makerow.cpp.</summary>
internal sealed class Makerow
{
    // makerow.cpp: MAX_HEIGHT_MODES.
    private const int MAX_HEIGHT_MODES = 12;

    // makerow.cpp: kMinLeaderCount.
    private const int kMinLeaderCount = 5;

    // makerow.cpp: kNoiseSize. Fraction of xheight.
    private const double kNoiseSize = 0.5;

    // makerow.cpp: kMinSize. Min pixels to be xheight.
    private const int kMinSize = 8;

    // The parameters of makerow.cpp (file-scope parameters upstream, found in the registry by name).
    internal readonly BoolParam textord_heavy_nr;
    internal readonly BoolParam textord_show_initial_rows;
    internal readonly BoolParam textord_show_parallel_rows;
    internal readonly BoolParam textord_show_expanded_rows;
    internal readonly BoolParam textord_show_final_rows;
    internal readonly BoolParam textord_show_final_blobs;
    internal readonly BoolParam textord_test_landscape;
    internal readonly BoolParam textord_parallel_baselines;
    internal readonly BoolParam textord_straight_baselines;
    internal readonly BoolParam textord_old_baselines;
    internal readonly BoolParam textord_old_xheight;
    internal readonly BoolParam textord_fix_xheight_bug;
    internal readonly BoolParam textord_fix_makerow_bug;
    internal readonly BoolParam textord_debug_xheights;
    internal readonly BoolParam textord_biased_skewcalc;
    internal readonly BoolParam textord_interpolating_skew;
    internal readonly IntParam textord_skewsmooth_offset;
    internal readonly IntParam textord_skewsmooth_offset2;
    internal readonly IntParam textord_test_x;
    internal readonly IntParam textord_test_y;
    internal readonly IntParam textord_min_blobs_in_row;
    internal readonly IntParam textord_spline_minblobs;
    internal readonly IntParam textord_spline_medianwin;
    internal readonly IntParam textord_max_blob_overlaps;
    internal readonly IntParam textord_min_xheight;
    internal readonly DoubleParam textord_spline_shift_fraction;
    internal readonly DoubleParam textord_skew_ile;
    internal readonly DoubleParam textord_skew_lag;
    internal readonly DoubleParam textord_linespace_iqrlimit;
    internal readonly DoubleParam textord_width_limit;
    internal readonly DoubleParam textord_chop_width;
    internal readonly DoubleParam textord_expansion_factor;
    internal readonly DoubleParam textord_overlap_x;
    internal readonly DoubleParam textord_minxh;
    internal readonly DoubleParam textord_min_linesize;
    internal readonly DoubleParam textord_excess_blobsize;
    internal readonly DoubleParam textord_occupancy_threshold;
    internal readonly DoubleParam textord_underline_width;
    internal readonly DoubleParam textord_min_blob_height_fraction;
    internal readonly DoubleParam textord_xheight_mode_fraction;
    internal readonly DoubleParam textord_ascheight_mode_fraction;
    internal readonly DoubleParam textord_descheight_mode_fraction;
    internal readonly DoubleParam textord_ascx_ratio_min;
    internal readonly DoubleParam textord_ascx_ratio_max;
    internal readonly DoubleParam textord_descx_ratio_min;
    internal readonly DoubleParam textord_descx_ratio_max;
    internal readonly DoubleParam textord_xheight_error_margin;
    internal readonly IntParam textord_lms_line_trials;
    internal readonly BoolParam textord_new_initial_xheight;
    internal readonly BoolParam textord_debug_blob;

    // makerow.cpp: the BOOL_VAR, INT_VAR and double_VAR declarations, found in the registry by name.
    internal Makerow(ParamsVectors globalParams)
    {
        textord_heavy_nr = ParamsLookup.FindBool(globalParams, "textord_heavy_nr");
        textord_show_initial_rows = ParamsLookup.FindBool(globalParams, "textord_show_initial_rows");
        textord_show_parallel_rows = ParamsLookup.FindBool(globalParams, "textord_show_parallel_rows");
        textord_show_expanded_rows = ParamsLookup.FindBool(globalParams, "textord_show_expanded_rows");
        textord_show_final_rows = ParamsLookup.FindBool(globalParams, "textord_show_final_rows");
        textord_show_final_blobs = ParamsLookup.FindBool(globalParams, "textord_show_final_blobs");
        textord_test_landscape = ParamsLookup.FindBool(globalParams, "textord_test_landscape");
        textord_parallel_baselines = ParamsLookup.FindBool(globalParams, "textord_parallel_baselines");
        textord_straight_baselines = ParamsLookup.FindBool(globalParams, "textord_straight_baselines");
        textord_old_baselines = ParamsLookup.FindBool(globalParams, "textord_old_baselines");
        textord_old_xheight = ParamsLookup.FindBool(globalParams, "textord_old_xheight");
        textord_fix_xheight_bug = ParamsLookup.FindBool(globalParams, "textord_fix_xheight_bug");
        textord_fix_makerow_bug = ParamsLookup.FindBool(globalParams, "textord_fix_makerow_bug");
        textord_debug_xheights = ParamsLookup.FindBool(globalParams, "textord_debug_xheights");
        textord_biased_skewcalc = ParamsLookup.FindBool(globalParams, "textord_biased_skewcalc");
        textord_interpolating_skew = ParamsLookup.FindBool(globalParams, "textord_interpolating_skew");
        textord_skewsmooth_offset = ParamsLookup.FindInt(globalParams, "textord_skewsmooth_offset");
        textord_skewsmooth_offset2 = ParamsLookup.FindInt(globalParams, "textord_skewsmooth_offset2");
        textord_test_x = ParamsLookup.FindInt(globalParams, "textord_test_x");
        textord_test_y = ParamsLookup.FindInt(globalParams, "textord_test_y");
        textord_min_blobs_in_row = ParamsLookup.FindInt(globalParams, "textord_min_blobs_in_row");
        textord_spline_minblobs = ParamsLookup.FindInt(globalParams, "textord_spline_minblobs");
        textord_spline_medianwin = ParamsLookup.FindInt(globalParams, "textord_spline_medianwin");
        textord_max_blob_overlaps = ParamsLookup.FindInt(globalParams, "textord_max_blob_overlaps");
        textord_min_xheight = ParamsLookup.FindInt(globalParams, "textord_min_xheight");
        textord_spline_shift_fraction = ParamsLookup.FindDouble(globalParams, "textord_spline_shift_fraction");
        textord_skew_ile = ParamsLookup.FindDouble(globalParams, "textord_skew_ile");
        textord_skew_lag = ParamsLookup.FindDouble(globalParams, "textord_skew_lag");
        textord_linespace_iqrlimit = ParamsLookup.FindDouble(globalParams, "textord_linespace_iqrlimit");
        textord_width_limit = ParamsLookup.FindDouble(globalParams, "textord_width_limit");
        textord_chop_width = ParamsLookup.FindDouble(globalParams, "textord_chop_width");
        textord_expansion_factor = ParamsLookup.FindDouble(globalParams, "textord_expansion_factor");
        textord_overlap_x = ParamsLookup.FindDouble(globalParams, "textord_overlap_x");
        textord_minxh = ParamsLookup.FindDouble(globalParams, "textord_minxh");
        textord_min_linesize = ParamsLookup.FindDouble(globalParams, "textord_min_linesize");
        textord_excess_blobsize = ParamsLookup.FindDouble(globalParams, "textord_excess_blobsize");
        textord_occupancy_threshold = ParamsLookup.FindDouble(globalParams, "textord_occupancy_threshold");
        textord_underline_width = ParamsLookup.FindDouble(globalParams, "textord_underline_width");
        textord_min_blob_height_fraction = ParamsLookup.FindDouble(globalParams, "textord_min_blob_height_fraction");
        textord_xheight_mode_fraction = ParamsLookup.FindDouble(globalParams, "textord_xheight_mode_fraction");
        textord_ascheight_mode_fraction = ParamsLookup.FindDouble(globalParams, "textord_ascheight_mode_fraction");
        textord_descheight_mode_fraction = ParamsLookup.FindDouble(globalParams, "textord_descheight_mode_fraction");
        textord_ascx_ratio_min = ParamsLookup.FindDouble(globalParams, "textord_ascx_ratio_min");
        textord_ascx_ratio_max = ParamsLookup.FindDouble(globalParams, "textord_ascx_ratio_max");
        textord_descx_ratio_min = ParamsLookup.FindDouble(globalParams, "textord_descx_ratio_min");
        textord_descx_ratio_max = ParamsLookup.FindDouble(globalParams, "textord_descx_ratio_max");
        textord_xheight_error_margin = ParamsLookup.FindDouble(globalParams, "textord_xheight_error_margin");
        textord_lms_line_trials = ParamsLookup.FindInt(globalParams, "textord_lms_line_trials");
        textord_new_initial_xheight = ParamsLookup.FindBool(globalParams, "textord_new_initial_xheight");
        textord_debug_blob = ParamsLookup.FindBool(globalParams, "textord_debug_blob");
    }

    // makerow.h: get_min_max_xheight.
    internal void get_min_max_xheight(int block_linesize, out int min_height, out int max_height)
    {
        min_height = (int)Math.Floor(block_linesize * textord_minxh.Value);
        if (min_height < textord_min_xheight.Value)
        {
            min_height = textord_min_xheight.Value;
        }
        max_height = (int)Math.Ceiling(block_linesize * 3.0);
    }

    // makerow.h: get_row_category.
    internal static ROW_CATEGORY get_row_category(TO_ROW row)
    {
        if (row.xheight <= 0)
        {
            return ROW_CATEGORY.ROW_INVALID;
        }
        return (row.ascrise > 0)
            ? ROW_CATEGORY.ROW_ASCENDERS_FOUND
            : (row.descdrop != 0) ? ROW_CATEGORY.ROW_DESCENDERS_FOUND : ROW_CATEGORY.ROW_UNKNOWN;
    }

    // makerow.h: within_error_margin.
    internal static bool within_error_margin(float test, float num, float margin)
    {
        return (test >= num * (1 - margin) && test <= num * (1 + margin));
    }

    // makerow.cpp: row_y_order.
    // Sort function to sort rows in y from page top.
    private static int row_y_order(TO_ROW row1, TO_ROW row2)
    {
        if (row1.parallel_c() > row2.parallel_c())
        {
            return -1;
        }
        else if (row1.parallel_c() < row2.parallel_c())
        {
            return 1;
        }
        else
        {
            return 0;
        }
    }

    // makerow.cpp: row_spacing_order.
    // Qsort style function to compare 2 TO_ROWS based on their spacing value.
    // (Used as the less-than of std::nth_element: the int result is converted to bool.)
    private static bool row_spacing_order(TO_ROW row1, TO_ROW row2)
    {
        return row1.spacing < row2.spacing;
    }

    // makerow.cpp: MakeRowFromBlobs.
    // Factored-out helper to build a single row from a list of blobs.
    // Returns the mean blob size.
    private static float MakeRowFromBlobs(float line_size, BLOBNBOX_IT blob_it, TO_ROW_IT row_it)
    {
        blob_it.Sort(blob_x_order);
        blob_it.MoveToFirst();
        TO_ROW? row = null;
        float total_size = 0.0f;
        int blob_count = 0;
        // Add all the blobs to a single TO_ROW.
        for (; !blob_it.Empty(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Extract()!;
            int top = blob.bounding_box().top();
            int bottom = blob.bounding_box().bottom();
            if (row == null)
            {
                row = new TO_ROW(blob, top, bottom, line_size);
                row_it.AddBeforeThenMove(row);
            }
            else
            {
                row.add_blob(blob, top, bottom, line_size);
            }
            total_size += top - bottom;
            ++blob_count;
        }
        return blob_count > 0 ? total_size / blob_count : total_size;
    }

    // makerow.cpp: MakeRowFromSubBlobs.
    // Helper to make a row using the children of a single blob.
    // Returns the mean size of the blobs created.
    private static float MakeRowFromSubBlobs(TO_BLOCK block, C_BLOB blob, TO_ROW_IT row_it)
    {
        // The blobs made from the children will go in the small_blobs list.
        BLOBNBOX_IT bb_it = new BLOBNBOX_IT(block.small_blobs);
        C_OUTLINE_IT ol_it = new C_OUTLINE_IT(blob.out_list());
        // Get the children.
        ol_it.SetToList(ol_it.Data().child());
        if (ol_it.Empty())
        {
            return 0.0f;
        }
        for (ol_it.MarkCyclePt(); !ol_it.CycledList(); ol_it.Forward())
        {
            // Deep copy the child outline and use that to make a blob.
            blob = new C_BLOB(C_OUTLINE.deep_copy(ol_it.Data()));
            // Correct direction as needed.
            blob.CheckInverseFlagAndDirection();
            BLOBNBOX bbox = new BLOBNBOX(blob);
            // The copy belongs to nobody else, so the BLOBNBOX has to delete it
            // unless it is moved to a word later.
            bbox.set_owns_cblob(true);
            bb_it.AddAfterThenMove(bbox);
        }
        // Now we can make a row from the blobs.
        return MakeRowFromBlobs(block.line_size, bb_it, row_it);
    }

    // makerow.cpp: make_single_row.
    // Arrange the blobs into a single row... well actually, if there is
    // only a single blob, it makes 2 rows, in case the top-level blob
    // is a container of the real blobs to recognize.
    internal float make_single_row(bool allow_sub_blobs, TO_BLOCK block, TO_BLOCK_LIST blocks)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        // Include all the small blobs and large blobs.
        blob_it.AddListAfter(block.small_blobs);
        blob_it.AddListAfter(block.noise_blobs);
        blob_it.AddListAfter(block.large_blobs);
        if (block.blobs.Singleton() && allow_sub_blobs)
        {
            blob_it.MoveToFirst();
            float size = MakeRowFromSubBlobs(block, blob_it.Data().cblob()!, row_it);
            if (size > block.line_size)
            {
                block.line_size = size;
            }
        }
        else if (block.blobs.Empty())
        {
            // Make a fake blob.
            C_BLOB blob = C_BLOB.FakeBlob(block.block!.pdblk.bounding_box());
            // The blobnbox owns the blob.
            BLOBNBOX bblob = new BLOBNBOX(blob);
            blob_it.AddAfterThenMove(bblob);
        }
        MakeRowFromBlobs(block.line_size, blob_it, row_it);
        // Fit an LMS line to the rows.
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            fit_lms_line(row_it.Data());
        }
        float gradient;
        float fit_error;
        // Compute the skew based on the fitted line.
        compute_page_skew(blocks, out gradient, out fit_error);
        return gradient;
    }

    // makerow.cpp: make_rows.
    // Arrange the blobs into rows.
    internal float make_rows(ICOORD page_tr, TO_BLOCK_LIST port_blocks)
    {
        float port_m;         // global skew
        float port_err;       // global noise
        TO_BLOCK_IT block_it; // iterator

        block_it = new TO_BLOCK_IT(port_blocks);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            make_initial_textrows(page_tr, block_it.Data(), new FCOORD(1.0f, 0.0f), !textord_test_landscape.Value);
        }
        // compute globally
        compute_page_skew(port_blocks, out port_m, out port_err);
        block_it.SetToList(port_blocks);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            cleanup_rows_making(page_tr, block_it.Data(), port_m, new FCOORD(1.0f, 0.0f),
                                block_it.Data().block!.pdblk.bounding_box().left(),
                                !textord_test_landscape.Value);
        }
        return port_m; // global skew
    }

    // makerow.cpp: make_initial_textrows.
    // Arrange the good blobs into rows of text.
    internal void make_initial_textrows(ICOORD page_tr, TO_BLOCK block, // block to do
                                        FCOORD rotation,                // for drawing
                                        bool testing_on)                // correct orientation
    {
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        // guess skew
        assign_blobs_to_rows(block, null, 0, true, true, textord_show_initial_rows.Value && testing_on);
        row_it.MoveToFirst();
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            fit_lms_line(row_it.Data());
        }
    }

    // makerow.cpp: fit_lms_line.
    // Fit an LMS line to a row.
    internal static void fit_lms_line(TO_ROW row)
    {
        float m, c; // fitted line
        DetLineFit lms = new DetLineFit();
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());

        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            TBOX box = blob_it.Data().bounding_box();
            lms.Add(new ICOORD(unchecked((short)((box.left() + box.right()) / 2)), box.bottom()));
        }
        double error = lms.Fit(out m, out c);
        row.set_line(m, c, (float)error);
    }

    // makerow.cpp: compute_page_skew.
    // Compute the skew over a full page by averaging the gradients over
    // all the lines. Get the error of the same row.
    internal void compute_page_skew(TO_BLOCK_LIST blocks, // list of blocks
                                    out float page_m,     // average gradient
                                    out float page_err)   // average error
    {
        int row_count;            // total rows
        int blob_count;           // total_blobs
        int row_err;              // integer error
        int row_index;            // of total
        TO_ROW row;               // current row
        TO_BLOCK_IT block_it = new TO_BLOCK_IT(blocks); // iterator

        row_count = 0;
        blob_count = 0;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            POLY_BLOCK? pb = block_it.Data().block!.pdblk.poly_block();
            if (pb != null && !pb.IsText())
            {
                continue; // Pretend non-text blocks don't exist.
            }
            row_count += block_it.Data().get_rows().Length();
            // count up rows
            TO_ROW_IT row_it = new TO_ROW_IT(block_it.Data().get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                blob_count += row_it.Data().blob_list().Length();
            }
        }
        if (row_count == 0)
        {
            page_m = 0.0f;
            page_err = 0.0f;
            return;
        }
        // of rows
        float[] gradients = new float[blob_count];
        // of rows
        float[] errors = new float[blob_count];

        row_index = 0;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            POLY_BLOCK? pb = block_it.Data().block!.pdblk.poly_block();
            if (pb != null && !pb.IsText())
            {
                continue; // Pretend non-text blocks don't exist.
            }
            TO_ROW_IT row_it = new TO_ROW_IT(block_it.Data().get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                blob_count = row.blob_list().Length();
                row_err = (int)MathF.Ceiling(row.line_error());
                if (row_err <= 0)
                {
                    row_err = 1;
                }
                if (textord_biased_skewcalc.Value)
                {
                    blob_count /= row_err;
                    for (blob_count /= row_err; blob_count > 0; blob_count--)
                    {
                        gradients[row_index] = row.line_m();
                        errors[row_index] = row.line_error();
                        row_index++;
                    }
                }
                else if (blob_count >= textord_min_blobs_in_row.Value)
                {
                    // get gradient
                    gradients[row_index] = row.line_m();
                    errors[row_index] = row.line_error();
                    row_index++;
                }
            }
        }
        if (row_index == 0)
        {
            // desperate
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                POLY_BLOCK? pb = block_it.Data().block!.pdblk.poly_block();
                if (pb != null && !pb.IsText())
                {
                    continue; // Pretend non-text blocks don't exist.
                }
                TO_ROW_IT row_it = new TO_ROW_IT(block_it.Data().get_rows());
                for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
                {
                    row = row_it.Data();
                    gradients[row_index] = row.line_m();
                    errors[row_index] = row.line_error();
                    row_index++;
                }
            }
        }
        row_count = row_index;
        row_index = (int)(row_count * textord_skew_ile.Value);
        StdAlgorithms.NthElement<float>(gradients.AsSpan(0, row_count), row_index);
        page_m = gradients[row_index];
        row_index = (int)(row_count * textord_skew_ile.Value);
        StdAlgorithms.NthElement<float>(errors.AsSpan(0, row_count), row_index);
        page_err = errors[row_index];
    }

    // makerow.cpp: dot_of_i.
    // Return true if the dot looks like it is part of the i.
    // Doesn't work for any other diacritical.
    private static bool dot_of_i(BLOBNBOX dot, BLOBNBOX i, TO_ROW row)
    {
        TBOX ibox = i.bounding_box();
        TBOX dotbox = dot.bounding_box();

        // Must overlap horizontally by enough and be high enough.
        int overlap = Math.Min(dotbox.right(), ibox.right()) - Math.Max(dotbox.left(), ibox.left());
        if (ibox.height() <= 2 * dotbox.height() ||
            (overlap * 2 < ibox.width() && overlap < dotbox.width()))
        {
            return false;
        }

        // If the i is tall and thin then it is good.
        if (ibox.height() > ibox.width() * 2)
        {
            return true; // The i or ! must be tall and thin.
        }

        // It might still be tall and thin, but it might be joined to something.
        // So search the outline for a piece of large height close to the edges
        // of the dot.
        const double kHeightFraction = 0.6;
        double target_height = Math.Min(dotbox.bottom(), ibox.top());
        target_height -= row.line_m() * dotbox.left() + row.line_c();
        target_height *= kHeightFraction;
        int left_min = dotbox.left() - dotbox.width();
        int middle = (dotbox.left() + dotbox.right()) / 2;
        int right_max = dotbox.right() + dotbox.width();
        int left_miny = 0;
        int left_maxy = 0;
        int right_miny = 0;
        int right_maxy = 0;
        bool found_left = false;
        bool found_right = false;
        bool in_left = false;
        bool in_right = false;
        C_BLOB blob = i.cblob()!;
        C_OUTLINE_IT o_it = new C_OUTLINE_IT(blob.out_list());
        for (o_it.MarkCyclePt(); !o_it.CycledList(); o_it.Forward())
        {
            C_OUTLINE outline = o_it.Data();
            int length = outline.pathlength();
            ICOORD pos = outline.start_pos();
            for (int step = 0; step < length; pos += outline.step(step++))
            {
                int x = pos.x();
                int y = pos.y();
                if (x >= left_min && x < middle && !found_left)
                {
                    // We are in the left part so find min and max y.
                    if (in_left)
                    {
                        if (y > left_maxy)
                        {
                            left_maxy = y;
                        }
                        if (y < left_miny)
                        {
                            left_miny = y;
                        }
                    }
                    else
                    {
                        left_maxy = left_miny = y;
                        in_left = true;
                    }
                }
                else if (in_left)
                {
                    // We just left the left so look for size.
                    if (left_maxy - left_miny > target_height)
                    {
                        if (found_right)
                        {
                            return true;
                        }
                        found_left = true;
                    }
                    in_left = false;
                }
                if (x <= right_max && x > middle && !found_right)
                {
                    // We are in the right part so find min and max y.
                    if (in_right)
                    {
                        if (y > right_maxy)
                        {
                            right_maxy = y;
                        }
                        if (y < right_miny)
                        {
                            right_miny = y;
                        }
                    }
                    else
                    {
                        right_maxy = right_miny = y;
                        in_right = true;
                    }
                }
                else if (in_right)
                {
                    // We just left the right so look for size.
                    if (right_maxy - right_miny > target_height)
                    {
                        if (found_left)
                        {
                            return true;
                        }
                        found_right = true;
                    }
                    in_right = false;
                }
            }
        }
        return false;
    }

    // makerow.cpp: vigorous_noise_removal.
    internal static void vigorous_noise_removal(TO_BLOCK block)
    {
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            TO_ROW row = row_it.Data();
            BLOBNBOX_IT b_it = new BLOBNBOX_IT(row.blob_list());
            // Estimate the xheight on the row.
            int max_height = 0;
            for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
            {
                BLOBNBOX blob = b_it.Data();
                if (blob.bounding_box().height() > max_height)
                {
                    max_height = blob.bounding_box().height();
                }
            }
            STATS hstats = new STATS(0, max_height);
            for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
            {
                BLOBNBOX blob = b_it.Data();
                int height = blob.bounding_box().height();
                if (height >= kMinSize)
                {
                    hstats.add(blob.bounding_box().height(), 1);
                }
            }
            float xheight = (float)hstats.median();
            // Delete small objects.
            BLOBNBOX? prev = null;
            for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
            {
                BLOBNBOX blob = b_it.Data();
                TBOX box = blob.bounding_box();
                if (box.height() < kNoiseSize * xheight)
                {
                    // Small so delete unless it looks like an i dot.
                    if (prev != null)
                    {
                        if (dot_of_i(blob, prev, row))
                        {
                            continue; // Looks OK.
                        }
                    }
                    if (!b_it.AtLast())
                    {
                        BLOBNBOX next = b_it.DataRelative(1);
                        if (dot_of_i(blob, next, row))
                        {
                            continue; // Looks OK.
                        }
                    }
                    // It might be noise so get rid of it.
                    blob.remove_cblob();
                    b_it.Extract();
                }
                else
                {
                    prev = blob;
                }
            }
        }
    }

    // makerow.cpp: cleanup_rows_making.
    // Remove overlapping rows and fit all the blobs to what's left.
    internal void cleanup_rows_making(ICOORD page_tr,   // top right
                                      TO_BLOCK block,   // block to do
                                      float gradient,   // gradient to fit
                                      FCOORD rotation,  // for drawing
                                      int block_edge,   // edge of block
                                      bool testing_on)  // correct orientation
    {
        // iterators
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        // get row coords
        fit_parallel_rows(block, gradient, rotation, block_edge,
                          textord_show_parallel_rows.Value && testing_on);
        delete_non_dropout_rows(block, gradient, rotation, block_edge,
                                textord_show_parallel_rows.Value && testing_on);
        expand_rows(page_tr, block, gradient, rotation, block_edge, testing_on);
        blob_it.SetToList(block.blobs);
        row_it.SetToList(block.get_rows());
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            blob_it.AddListAfter(row_it.Data().blob_list());
        }
        // give blobs back
        assign_blobs_to_rows(block, gradient, 1, false, false, false);
        // now new rows must be genuine
        blob_it.SetToList(block.blobs);
        blob_it.AddListAfter(block.large_blobs);
        assign_blobs_to_rows(block, gradient, 2, true, true, false);
        // safe to use big ones now
        blob_it.SetToList(block.blobs);
        // throw all blobs in
        blob_it.AddListAfter(block.noise_blobs);
        blob_it.AddListAfter(block.small_blobs);
        assign_blobs_to_rows(block, gradient, 3, false, false, false);
    }

    // makerow.cpp: delete_non_dropout_rows.
    // Compute the linespacing and offset.
    internal void delete_non_dropout_rows(TO_BLOCK block, // block to do
                                          float gradient, // global skew
                                          FCOORD rotation, // deskew vector
                                          int block_edge, // left edge
                                          bool testing_on) // correct orientation
    {
        TBOX block_box; // deskewed block
        int max_y;      // in block
        int min_y;
        int line_index; // of scan line
        int line_count; // no of scan lines
        int distance;   // to drop-out
        int xleft;      // of block
        int ybottom;    // of block
        TO_ROW row;     // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);

        if (row_it.Empty())
        {
            return; // empty block
        }
        block_box = deskew_block_coords(block, gradient);
        xleft = block.block!.pdblk.bounding_box().left();
        ybottom = block.block!.pdblk.bounding_box().bottom();
        _ = xleft;
        _ = ybottom;
        min_y = block_box.bottom() - 1;
        max_y = block_box.top() + 1;
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            line_index = (int)MathF.Floor(row_it.Data().intercept());
            if (line_index <= min_y)
            {
                min_y = line_index - 1;
            }
            if (line_index >= max_y)
            {
                max_y = line_index + 1;
            }
        }
        line_count = max_y - min_y + 1;
        if (line_count <= 0)
        {
            return; // empty block
        }
        // change in occupation
        int[] deltas = new int[line_count];
        // of pixel coords
        int[] occupation = new int[line_count];

        compute_line_occupation(block, gradient, min_y, max_y, occupation, deltas);
        compute_occupation_threshold(
            (int)Math.Ceiling(block.line_spacing * (CCStructBase.kDescenderFraction +
                                                    CCStructBase.kAscenderFraction)),
            (int)Math.Ceiling(block.line_spacing * (CCStructBase.kXHeightFraction +
                                                    CCStructBase.kAscenderFraction)),
            max_y - min_y + 1, occupation, deltas);
        compute_dropout_distances(occupation, deltas, line_count);
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            line_index = (int)MathF.Floor(row.intercept());
            distance = deltas[line_index - min_y];
            if (find_best_dropout_row(row, distance, block.line_spacing / 2, line_index, row_it,
                                      testing_on))
            {
                blob_it.AddListAfter(row_it.Data().blob_list());
                row_it.Extract(); // too far away
            }
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            blob_it.AddListAfter(row_it.Data().blob_list());
        }
    }

    // makerow.cpp: find_best_dropout_row.
    // Delete this row if it has a neighbour with better dropout characteristics.
    // true is returned if the row should be deleted.
    internal static bool find_best_dropout_row(TO_ROW row,        // row to test
                                               int distance,      // dropout dist
                                               float dist_limit,  // threshold distance
                                               int line_index,    // index of row
                                               TO_ROW_IT row_it,  // current position
                                               bool testing_on)   // correct orientation
    {
        int next_index;    // of neighbouring row
        int row_offset;    // from current row
        int abs_dist;      // absolute distance
        sbyte row_inc;     // increment to row_index
        TO_ROW next_row;   // nextious row

        if (distance < 0)
        {
            row_inc = 1;
            abs_dist = -distance;
        }
        else
        {
            row_inc = -1;
            abs_dist = distance;
        }
        if (abs_dist > dist_limit)
        {
            return true;
        }
        if ((distance < 0 && !row_it.AtLast()) || (distance >= 0 && !row_it.AtFirst()))
        {
            row_offset = row_inc;
            do
            {
                next_row = row_it.DataRelative(unchecked((sbyte)row_offset));
                next_index = (int)MathF.Floor(next_row.intercept());
                if ((distance < 0 && next_index < line_index &&
                     next_index > line_index + distance + distance) ||
                    (distance >= 0 && next_index > line_index &&
                     next_index < line_index + distance + distance))
                {
                    return true; // other is nearer
                }
                else if (next_index == line_index || next_index == line_index + distance + distance)
                {
                    if (row.believability() <= next_row.believability())
                    {
                        return true; // other is more believable
                    }
                }
                row_offset += row_inc;
            }
            while ((next_index == line_index || next_index == line_index + distance + distance) &&
                   row_offset < row_it.Length());
        }
        return false;
    }

    // makerow.cpp: deskew_block_coords.
    // Compute the bounding box of all the blobs in the block
    // if they were deskewed without actually doing it.
    internal static TBOX deskew_block_coords(TO_BLOCK block, // block to do
                                             float gradient) // global skew
    {
        TBOX result = new TBOX(); // block bounds
        TBOX blob_box;            // of block
        FCOORD rotation;          // deskew vector
        float length;             // of gradient vector
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        TO_ROW row;               // current row
        BLOBNBOX blob;            // current blob
        BLOBNBOX_IT blob_it;      // iterator

        length = MathF.Sqrt(gradient * gradient + 1);
        rotation = new FCOORD(1 / length, -gradient / length);
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            blob_it = new BLOBNBOX_IT(row.blob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                blob_box = blob.bounding_box();
                blob_box.rotate(rotation); // de-skew it
                result += blob_box;
            }
        }
        return result;
    }

    // makerow.cpp: compute_line_occupation.
    // Compute the pixel projection back on the y axis given the global
    // skew. Also compute the 1st derivative.
    internal static void compute_line_occupation(TO_BLOCK block,   // block to do
                                                 float gradient,   // global skew
                                                 int min_y,        // min coord in block
                                                 int max_y,        // in block
                                                 int[] occupation, // output projection
                                                 int[] deltas)     // derivative
    {
        int line_count;     // maxy-miny+1
        int line_index;     // of scan line
        int index;          // array index for daft compilers
        TO_ROW row;         // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        BLOBNBOX blob;      // current blob
        BLOBNBOX_IT blob_it; // iterator
        float length;       // of skew vector
        TBOX blob_box;      // bounding box
        FCOORD rotation;    // inverse of skew

        line_count = max_y - min_y + 1;
        length = MathF.Sqrt(gradient * gradient + 1);
        rotation = new FCOORD(1 / length, -gradient / length);
        for (line_index = 0; line_index < line_count; line_index++)
        {
            deltas[line_index] = 0;
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            blob_it = new BLOBNBOX_IT(row.blob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                blob_box = blob.bounding_box();
                blob_box.rotate(rotation); // de-skew it
                int width = blob_box.right() - blob_box.left();
                index = blob_box.bottom() - min_y;
                if (!(index >= 0 && index < line_count))
                {
                    throw new TessErrorException("compute_line_occupation: ASSERT_HOST(index >= 0 && index < line_count) failed.");
                }
                // count transitions
                deltas[index] += width;
                index = blob_box.top() - min_y;
                if (!(index >= 0 && index < line_count))
                {
                    throw new TessErrorException("compute_line_occupation: ASSERT_HOST(index >= 0 && index < line_count) failed.");
                }
                deltas[index] -= width;
            }
        }
        occupation[0] = deltas[0];
        for (line_index = 1; line_index < line_count; line_index++)
        {
            occupation[line_index] = occupation[line_index - 1] + deltas[line_index];
        }
    }

    // makerow.cpp: compute_occupation_threshold.
    // Compute thresholds for textline or not for the occupation array.
    internal void compute_occupation_threshold(int low_window,    // below result point
                                               int high_window,   // above result point
                                               int line_count,    // array sizes
                                               int[] occupation,  // input projection
                                               int[] thresholds)  // output thresholds
    {
        int line_index;  // of thresholds line
        int low_index;   // in occupation
        int high_index;  // in occupation
        int sum;         // current average
        int divisor;     // to get thresholds
        int min_index;   // of min occ
        int min_occ;     // min in locality
        int test_index;  // for finding min

        divisor = (int)Math.Ceiling((low_window + high_window) / textord_occupancy_threshold.Value);
        if (low_window + high_window < line_count)
        {
            for (sum = 0, high_index = 0; high_index < low_window; high_index++)
            {
                sum += occupation[high_index];
            }
            for (low_index = 0; low_index < high_window; low_index++, high_index++)
            {
                sum += occupation[high_index];
            }
            min_occ = occupation[0];
            min_index = 0;
            for (test_index = 1; test_index < high_index; test_index++)
            {
                if (occupation[test_index] <= min_occ)
                {
                    min_occ = occupation[test_index];
                    min_index = test_index; // find min in region
                }
            }
            for (line_index = 0; line_index < low_window; line_index++)
            {
                thresholds[line_index] = (sum - min_occ) / divisor + min_occ;
            }
            // same out to end
            for (low_index = 0; high_index < line_count; low_index++, high_index++)
            {
                sum -= occupation[low_index];
                sum += occupation[high_index];
                if (occupation[high_index] <= min_occ)
                {
                    // find min in region
                    min_occ = occupation[high_index];
                    min_index = high_index;
                }
                // lost min from region
                if (min_index <= low_index)
                {
                    min_occ = occupation[low_index + 1];
                    min_index = low_index + 1;
                    for (test_index = low_index + 2; test_index <= high_index; test_index++)
                    {
                        if (occupation[test_index] <= min_occ)
                        {
                            min_occ = occupation[test_index];
                            // find min in region
                            min_index = test_index;
                        }
                    }
                }
                thresholds[line_index++] = (sum - min_occ) / divisor + min_occ;
            }
        }
        else
        {
            min_occ = occupation[0];
            min_index = 0;
            for (sum = 0, low_index = 0; low_index < line_count; low_index++)
            {
                if (occupation[low_index] < min_occ)
                {
                    min_occ = occupation[low_index];
                    min_index = low_index;
                }
                sum += occupation[low_index];
            }
            line_index = 0;
        }
        _ = min_index;
        for (; line_index < line_count; line_index++)
        {
            thresholds[line_index] = (sum - min_occ) / divisor + min_occ;
        }
        // same out to end
    }

    // makerow.cpp: compute_dropout_distances.
    // Compute the distance from each coordinate to the nearest dropout.
    internal static void compute_dropout_distances(int[] occupation,  // input projection
                                                   int[] thresholds,  // output thresholds
                                                   int line_count)    // array sizes
    {
        int line_index;      // of thresholds line
        int distance;        // from prev dropout
        int next_dist;       // to next dropout
        int back_index;      // for back filling
        int prev_threshold;  // before overwrite

        distance = -line_count;
        line_index = 0;
        do
        {
            do
            {
                distance--;
                prev_threshold = thresholds[line_index];
                // distance from prev
                thresholds[line_index] = distance;
                line_index++;
            }
            while (line_index < line_count && (occupation[line_index] < thresholds[line_index] ||
                                               occupation[line_index - 1] >= prev_threshold));
            if (line_index < line_count)
            {
                back_index = line_index - 1;
                next_dist = 1;
                while (next_dist < -distance && back_index >= 0)
                {
                    thresholds[back_index] = next_dist;
                    back_index--;
                    next_dist++;
                    distance++;
                }
                distance = 1;
            }
        }
        while (line_index < line_count);
    }

    // makerow.cpp: expand_rows.
    // Expand each row to the least of its allowed size and touching its
    // neighbours. If the expansion would entirely swallow a neighbouring row
    // then do so.
    internal void expand_rows(ICOORD page_tr,  // top right
                              TO_BLOCK block,  // block to do
                              float gradient,  // gradient to fit
                              FCOORD rotation, // for drawing
                              int block_edge,  // edge of block
                              bool testing_on) // correct orientation
    {
        bool swallowed_row;     // eaten a neighbour
        float y_max, y_min;     // new row limits
        float y_bottom, y_top;  // allowed limits
        TO_ROW test_row;        // next row
        TO_ROW row;             // current row
                                // iterators
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        adjust_row_limits(block); // shift min,max.
        if (textord_new_initial_xheight.Value)
        {
            if (block.get_rows().Empty())
            {
                return;
            }
            compute_row_stats(block, textord_show_expanded_rows.Value && testing_on);
        }
        assign_blobs_to_rows(block, gradient, 4, true, false, false);
        // get real membership
        if (block.get_rows().Empty())
        {
            return;
        }
        fit_parallel_rows(block, gradient, rotation, block_edge,
                          textord_show_expanded_rows.Value && testing_on);
        if (!textord_new_initial_xheight.Value)
        {
            compute_row_stats(block, textord_show_expanded_rows.Value && testing_on);
        }
        row_it.MoveToLast();
        do
        {
            row = row_it.Data();
            y_max = row.max_y(); // get current limits
            y_min = row.min_y();
            y_bottom = (float)(row.intercept() - block.line_size * textord_expansion_factor.Value *
                                                     CCStructBase.kDescenderFraction);
            y_top = (float)(row.intercept() +
                            block.line_size * textord_expansion_factor.Value *
                                (CCStructBase.kXHeightFraction + CCStructBase.kAscenderFraction));
            if (y_min > y_bottom)
            {
                // expansion allowed
                // expandable
                swallowed_row = true;
                while (swallowed_row && !row_it.AtLast())
                {
                    swallowed_row = false;
                    // get next one
                    test_row = row_it.DataRelative(1);
                    // overlaps space
                    if (test_row.max_y() > y_bottom)
                    {
                        if (test_row.min_y() > y_bottom)
                        {
                            row_it.Forward();
                            blob_it.SetToList(row.blob_list());
                            blob_it.AddListAfter(test_row.blob_list());
                            // swallow complete row
                            row_it.Extract();
                            row_it.Backward();
                            swallowed_row = true;
                        }
                        else if (test_row.max_y() < y_min)
                        {
                            // shorter limit
                            y_bottom = test_row.max_y();
                        }
                        else
                        {
                            y_bottom = y_min; // can't expand it
                        }
                    }
                }
                y_min = y_bottom; // expand it
            }
            if (y_max < y_top)
            {
                // expansion allowed
                swallowed_row = true;
                while (swallowed_row && !row_it.AtFirst())
                {
                    swallowed_row = false;
                    // get one above
                    test_row = row_it.DataRelative(-1);
                    if (test_row.min_y() < y_top)
                    {
                        if (test_row.max_y() < y_top)
                        {
                            row_it.Backward();
                            blob_it.SetToList(row.blob_list());
                            blob_it.AddListAfter(test_row.blob_list());
                            // swallow complete row
                            row_it.Extract();
                            row_it.Forward();
                            swallowed_row = true;
                        }
                        else if (test_row.min_y() < y_max)
                        {
                            // shorter limit
                            y_top = test_row.min_y();
                        }
                        else
                        {
                            y_top = y_max; // can't expand it
                        }
                    }
                }
                y_max = y_top;
            }
            // new limits
            row.set_limits(y_min, y_max);
            row_it.Backward();
        }
        while (!row_it.AtLast());
    }

    // makerow.cpp: adjust_row_limits.
    // Change the limits of rows to suit the default fractions.
    internal static void adjust_row_limits(TO_BLOCK block) // block to do
    {
        TO_ROW row;  // current row
        float size;  // size of row
        float ymax;  // top of row
        float ymin;  // bottom of row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            size = row.max_y() - row.min_y();
            size = (float)(size / (CCStructBase.kXHeightFraction + CCStructBase.kAscenderFraction +
                                   CCStructBase.kDescenderFraction));
            ymax = (float)(size * (CCStructBase.kXHeightFraction + CCStructBase.kAscenderFraction));
            ymin = (float)(-size * CCStructBase.kDescenderFraction);
            row.set_limits(row.intercept() + ymin, row.intercept() + ymax);
            row.merged = false;
        }
    }

    // makerow.cpp: compute_row_stats.
    // Compute the linespacing and offset.
    internal void compute_row_stats(TO_BLOCK block, // block to do
                                    bool testing_on) // correct orientation
    {
        int row_index;     // of median
        TO_ROW row;        // current row
        TO_ROW? prev_row;  // previous row
        float iqr;         // inter quartile range
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        // number of rows
        int rowcount = row_it.Length();
        // for choose nth
        TO_ROW[] rows = new TO_ROW[rowcount];
        rowcount = 0;
        prev_row = null;
        row_it.MoveToLast(); // start at bottom
        do
        {
            row = row_it.Data();
            if (prev_row != null)
            {
                rows[rowcount++] = prev_row;
                prev_row.spacing = row.intercept() - prev_row.intercept();
                if (prev_row.spacing < 0.1 && prev_row.spacing > -0.1)
                {
                    // Avoid small spacing values which give a small disp_quant_factor_.
                    // That can cause large memory allocations with out-of-memory.
                    prev_row.spacing = 0;
                }
            }
            prev_row = row;
            row_it.Backward();
        }
        while (!row_it.AtLast());
        block.key_row = prev_row;
        block.baseline_offset = prev_row!.parallel_c() % block.line_spacing;
        if (rowcount > 0)
        {
            Span<TO_ROW> span = rows.AsSpan(0, rowcount);
            row_index = rowcount * 3 / 4;
            StdAlgorithms.NthElement<TO_ROW>(span, row_index, row_spacing_order);
            iqr = rows[row_index].spacing;
            row_index = rowcount / 4;
            StdAlgorithms.NthElement<TO_ROW>(span, row_index, row_spacing_order);
            iqr -= rows[row_index].spacing;
            row_index = rowcount / 2;
            StdAlgorithms.NthElement<TO_ROW>(span, row_index, row_spacing_order);
            block.key_row = rows[row_index];
            if (rowcount > 2 && iqr < rows[row_index].spacing * textord_linespace_iqrlimit.Value)
            {
                if (!textord_new_initial_xheight.Value)
                {
                    if (rows[row_index].spacing < block.line_spacing &&
                        rows[row_index].spacing > block.line_size)
                    {
                        // within range
                        block.line_size = rows[row_index].spacing;
                        // spacing=size
                    }
                    else if (rows[row_index].spacing > block.line_spacing)
                    {
                        block.line_size = block.line_spacing;
                    }
                    // too big so use max
                }
                else
                {
                    if (rows[row_index].spacing < block.line_spacing)
                    {
                        block.line_size = rows[row_index].spacing;
                    }
                    else
                    {
                        block.line_size = block.line_spacing;
                    }
                    // too big so use max
                }
                if (block.line_size < textord_min_xheight.Value)
                {
                    block.line_size = (float)textord_min_xheight.Value;
                }
                block.line_spacing = rows[row_index].spacing;
                block.max_blob_size = (float)(block.line_spacing * textord_excess_blobsize.Value);
            }
            block.baseline_offset = rows[row_index].intercept() % block.line_spacing;
        }
    }

    // makerow.cpp: compute_xheight_from_modes.
    // Given a STATS object heights, looks for two most frequently occurring
    // heights that look like xheight and xheight + ascrise. If found, sets
    // the values of *xheight and *ascrise accordingly, otherwise sets xheight
    // to any most frequently occurring height and sets *ascrise to 0.
    // Returns the number of times xheight occurred in heights.
    // For each mode that is considered for being an xheight the count of
    // floating blobs (stored in floating_heights) is subtracted from the
    // total count of the blobs of this height. This is done because blobs
    // that sit far above the baseline could represent valid ascenders, but
    // it is highly unlikely that such a character's height will be an xheight
    // (e.g.  -, ', =, ^, `, ", ', etc)
    // If cap_only, then force finding of only the top mode.
    internal int compute_xheight_from_modes(STATS heights, STATS floating_heights, bool cap_only,
                                            int min_height, int max_height, ref float xheight,
                                            ref float ascrise)
    {
        int blob_index = heights.mode();                 // find mode
        int blob_count = heights.pile_count(blob_index); // get count of mode
        if (blob_count == 0)
        {
            return 0;
        }
        int[] modes = new int[MAX_HEIGHT_MODES]; // biggest piles
        bool in_best_pile = false;
        int prev_size = -int.MaxValue;
        int best_count = 0;
        int mode_count = compute_height_modes(heights, min_height, max_height, modes, MAX_HEIGHT_MODES);
        if (cap_only && mode_count > 1)
        {
            mode_count = 1;
        }
        int x;

        for (x = 0; x < mode_count - 1; x++)
        {
            if (modes[x] != prev_size + 1)
            {
                in_best_pile = false; // had empty height
            }
            int modes_x_count = heights.pile_count(modes[x]) - floating_heights.pile_count(modes[x]);
            if ((modes_x_count >= blob_count * textord_xheight_mode_fraction.Value) &&
                (in_best_pile || modes_x_count > best_count))
            {
                for (int asc = x + 1; asc < mode_count; asc++)
                {
                    float ratio = (float)modes[asc] / (float)modes[x];
                    if (textord_ascx_ratio_min.Value < ratio && ratio < textord_ascx_ratio_max.Value &&
                        (heights.pile_count(modes[asc]) >= blob_count * textord_ascheight_mode_fraction.Value))
                    {
                        if (modes_x_count > best_count)
                        {
                            in_best_pile = true;
                            best_count = modes_x_count;
                        }
                        prev_size = modes[x];
                        xheight = (float)modes[x];
                        ascrise = (float)(modes[asc] - modes[x]);
                    }
                }
            }
        }
        if (xheight == 0)
        {
            // single mode
            // Remove counts of the "floating" blobs (the one whose height is too
            // small in relation to it's top end of the bounding box) from heights
            // before computing the single-mode xheight.
            // Restore the counts in heights after the mode is found, since
            // floating blobs might be useful for determining potential ascenders
            // in compute_row_descdrop().
            if (floating_heights.get_total() > 0)
            {
                for (x = min_height; x < max_height; ++x)
                {
                    heights.add(x, -(floating_heights.pile_count(x)));
                }
                blob_index = heights.mode(); // find the modified mode
                for (x = min_height; x < max_height; ++x)
                {
                    heights.add(x, floating_heights.pile_count(x));
                }
            }
            xheight = (float)blob_index;
            ascrise = 0.0f;
            best_count = heights.pile_count(blob_index);
        }
        return best_count;
    }

    // makerow.cpp: compute_row_descdrop.
    // Estimates the descdrop of this row. This function looks for
    // "significant" descenders of lowercase letters (those that could
    // not just be the small descenders of upper case letters like Q,J).
    // The function also takes into account how many potential ascenders
    // this row might contain. If the number of potential ascenders along
    // with descenders is close to the expected fraction of the total
    // number of blobs in the row, the function returns the descender
    // height, returns 0 otherwise.
    internal int compute_row_descdrop(TO_ROW row, float gradient, int xheight_blob_count,
                                      STATS asc_heights)
    {
        // Count how many potential ascenders are in this row.
        // The ratio limits can only narrow the range of the histogram, so clip them
        // to it before the conversion to int: the conversion is undefined for
        // values out of range (e.g. a huge ratio from a config), and would
        // otherwise leave the loop below running over billions of indices.
        int i_min = asc_heights.min_bucket();
        int i_max = asc_heights.max_bucket();
        double lowest = i_min - 1.0;
        double highest = i_max + 1.0;
        if ((i_min / row.xheight) < textord_ascx_ratio_min.Value)
        {
            i_min = (int)Helpers.ClipToRange(Math.Floor(row.xheight * textord_ascx_ratio_min.Value + 0.5),
                                             lowest, highest);
        }
        if ((i_max / row.xheight) > textord_ascx_ratio_max.Value)
        {
            i_max = (int)Helpers.ClipToRange(Math.Floor(row.xheight * textord_ascx_ratio_max.Value),
                                             lowest, highest);
        }
        int num_potential_asc = 0;
        for (int i = i_min; i <= i_max; ++i)
        {
            num_potential_asc += asc_heights.pile_count(i);
        }
        // Likewise clip the descender limits before the conversion. Blob heights
        // are bounded by the page coordinates, so that is all the histogram needs.
        const double max_coord = short.MaxValue;
        int min_height = (int)Helpers.ClipToRange(
            Math.Floor(row.xheight * textord_descx_ratio_min.Value + 0.5), -max_coord, max_coord);
        int max_height = (int)Helpers.ClipToRange(
            Math.Floor(row.xheight * textord_descx_ratio_max.Value), -max_coord, max_coord);
        float xcentre; // centre of blob
        float height;  // height of blob
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        BLOBNBOX blob; // current blob
        STATS heights = new STATS(min_height, max_height);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                xcentre = (blob.bounding_box().left() + blob.bounding_box().right()) / 2.0f;
                height = (gradient * xcentre + row.parallel_c() - blob.bounding_box().bottom());
                if (height >= min_height && height <= max_height)
                {
                    heights.add((int)Math.Floor(height + 0.5), 1);
                }
            }
        }
        int blob_index = heights.mode();                 // find mode
        int blob_count = heights.pile_count(blob_index); // get count of mode
        float total_fraction = (float)(textord_descheight_mode_fraction.Value +
                                       textord_ascheight_mode_fraction.Value);
        if ((float)(blob_count + num_potential_asc) < xheight_blob_count * total_fraction)
        {
            blob_count = 0;
        }
        int descdrop = blob_count > 0 ? -blob_index : 0;
        return descdrop;
    }

    // makerow.cpp: compute_height_modes.
    // Find the top maxmodes values in the input array and put their
    // indices in the output in the order in which they occurred.
    internal static int compute_height_modes(STATS heights,   // stats to search
                                             int min_height,  // bottom of range
                                             int max_height,  // top of range
                                             int[] modes,     // output array
                                             int maxmodes)    // size of modes
    {
        int pile_count;   // no in source pile
        int src_count;    // no of source entries
        int src_index;    // current entry
        int least_count;  // height of smalllest
        int least_index;  // index of least
        int dest_count;   // index in modes

        src_count = max_height + 1 - min_height;
        dest_count = 0;
        least_count = int.MaxValue;
        least_index = -1;
        for (src_index = 0; src_index < src_count; src_index++)
        {
            pile_count = heights.pile_count(min_height + src_index);
            if (pile_count > 0)
            {
                if (dest_count < maxmodes)
                {
                    if (pile_count < least_count)
                    {
                        // find smallest in array
                        least_count = pile_count;
                        least_index = dest_count;
                    }
                    modes[dest_count++] = min_height + src_index;
                }
                else if (pile_count >= least_count)
                {
                    while (least_index < maxmodes - 1)
                    {
                        modes[least_index] = modes[least_index + 1];
                        // shuffle up
                        least_index++;
                    }
                    // new one on end
                    modes[maxmodes - 1] = min_height + src_index;
                    if (pile_count == least_count)
                    {
                        // new smallest
                        least_index = maxmodes - 1;
                    }
                    else
                    {
                        least_count = heights.pile_count(modes[0]);
                        least_index = 0;
                        for (dest_count = 1; dest_count < maxmodes; dest_count++)
                        {
                            pile_count = heights.pile_count(modes[dest_count]);
                            if (pile_count < least_count)
                            {
                                // find smallest
                                least_count = pile_count;
                                least_index = dest_count;
                            }
                        }
                    }
                }
            }
        }
        return dest_count;
    }

    // makerow.cpp: correct_row_xheight.
    // Adjust the xheight etc of this row if not within reasonable limits
    // of the average for the block.
    internal void correct_row_xheight(TO_ROW row, float xheight, float ascrise, float descdrop)
    {
        ROW_CATEGORY row_category = get_row_category(row);
        bool normal_xheight = within_error_margin(row.xheight, xheight, (float)textord_xheight_error_margin.Value);
        bool cap_xheight =
            within_error_margin(row.xheight, xheight + ascrise, (float)textord_xheight_error_margin.Value);
        // Use the average xheight/ascrise for the following cases:
        // -- the xheight of the row could not be determined at all
        // -- the row has descenders (e.g. "many groups", "ISBN 12345 p.3")
        //    and its xheight is close to either cap height or average xheight
        // -- the row does not have ascenders or descenders, but its xheight
        //    is close to the average block xheight (e.g. row with "www.mmm.com")
        if (row_category == ROW_CATEGORY.ROW_ASCENDERS_FOUND)
        {
            if (row.descdrop >= 0)
            {
                row.descdrop = row.xheight * (descdrop / xheight);
            }
        }
        else if (row_category == ROW_CATEGORY.ROW_INVALID ||
                 (row_category == ROW_CATEGORY.ROW_DESCENDERS_FOUND && (normal_xheight || cap_xheight)) ||
                 (row_category == ROW_CATEGORY.ROW_UNKNOWN && normal_xheight))
        {
            row.xheight = xheight;
            row.ascrise = ascrise;
            row.descdrop = descdrop;
        }
        else if (row_category == ROW_CATEGORY.ROW_DESCENDERS_FOUND)
        {
            // Assume this is a row with mostly lowercase letters and it's xheight
            // is computed correctly (unfortunately there is no way to distinguish
            // this from the case when descenders are found, but the most common
            // height is capheight).
            row.ascrise = row.xheight * (ascrise / xheight);
        }
        else if (row_category == ROW_CATEGORY.ROW_UNKNOWN)
        {
            // Otherwise assume this row is an all-caps or small-caps row
            // and adjust xheight and ascrise of the row.

            row.all_caps = true;
            if (cap_xheight)
            {
                // regular all caps
                row.xheight = xheight;
                row.ascrise = ascrise;
                row.descdrop = descdrop;
            }
            else
            {
                // small caps or caps with an odd xheight
                row.ascrise = row.xheight * (ascrise / (xheight + ascrise));
                row.xheight -= row.ascrise;
                row.descdrop = row.xheight * (descdrop / xheight);
            }
        }
    }

    // makerow.cpp: fill_heights.
    // Fill the given heights with heights of the blobs that are legal
    // candidates for estimating xheight.
    internal void fill_heights(TO_ROW row, float gradient, int min_height, int max_height,
                               STATS heights, STATS floating_heights)
    {
        float xcentre;   // centre of blob
        float top;       // top y coord of blob
        float height;    // height of blob
        BLOBNBOX blob;   // current blob
        int repeated_set;
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        if (blob_it.Empty())
        {
            return; // no blobs in this row
        }
        bool has_rep_chars = row.rep_chars_marked() && row.num_repeated_sets() > 0;
        do
        {
            blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                xcentre = (blob.bounding_box().left() + blob.bounding_box().right()) / 2.0f;
                top = blob.bounding_box().top();
                height = blob.bounding_box().height();
                if (textord_fix_xheight_bug.Value)
                {
                    top = (float)(top - row.baseline.y(xcentre));
                }
                else
                {
                    top -= gradient * xcentre + row.parallel_c();
                }
                if (top >= min_height && top <= max_height)
                {
                    heights.add((int)Math.Floor(top + 0.5), 1);
                    if (height / top < textord_min_blob_height_fraction.Value)
                    {
                        floating_heights.add((int)Math.Floor(top + 0.5), 1);
                    }
                }
            }
            // Skip repeated chars, since they are likely to skew the height stats.
            if (has_rep_chars && blob.repeated_set() != 0)
            {
                repeated_set = blob.repeated_set();
                blob_it.Forward();
                while (!blob_it.AtFirst() && blob_it.Data().repeated_set() == repeated_set)
                {
                    blob_it.Forward();
                }
            }
            else
            {
                blob_it.Forward();
            }
        }
        while (!blob_it.AtFirst());
    }

    // makerow.cpp: CountOverlaps.
    private static int CountOverlaps(TBOX box, int min_height, BLOBNBOX_LIST blobs)
    {
        int overlaps = 0;
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX blob_box = blob.bounding_box();
            if (blob_box.height() >= min_height && box.major_overlap(blob_box))
            {
                ++overlaps;
            }
        }
        return overlaps;
    }

    // makerow.cpp: separate_underlines.
    // Test wide objects for being potential underlines. If they are then
    // put them in a separate list in the block.
    internal void separate_underlines(TO_BLOCK block,   // block to do
                                      float gradient,   // skew angle
                                      FCOORD rotation,  // inverse landscape
                                      bool testing_on)  // correct orientation
    {
        BLOBNBOX blob;        // current blob
        C_BLOB rotated_blob;  // rotated blob
        TO_ROW row;           // current row
        float length;         // of g_vec
        TBOX blob_box;
        FCOORD blob_rotation; // inverse of rotation
        FCOORD g_vec;         // skew rotation
        BLOBNBOX_IT blob_it;  // iterator
                              // iterator
        BLOBNBOX_IT under_it = new BLOBNBOX_IT(block.underlines);
        BLOBNBOX_IT large_it = new BLOBNBOX_IT(block.large_blobs);
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        int min_blob_height = (int)(textord_min_blob_height_fraction.Value * block.line_size + 0.5);

        // length of vector
        length = MathF.Sqrt(1 + gradient * gradient);
        g_vec = new FCOORD(1 / length, -gradient / length);
        blob_rotation = new FCOORD(rotation.x(), -rotation.y());
        blob_rotation.rotate(g_vec); // undoing everything
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            // get blobs
            blob_it = new BLOBNBOX_IT(row.blob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                blob_box = blob.bounding_box();
                if (blob_box.width() > block.line_size * textord_underline_width.Value)
                {
                    if (blob.cblob() == null)
                    {
                        throw new TessErrorException("separate_underlines: ASSERT_HOST(blob->cblob() != nullptr) failed.");
                    }
                    rotated_blob = BlobBoxFunctions.crotate_cblob(blob.cblob()!, blob_rotation);
                    if (BlkOcc.test_underline(testing_on && textord_show_final_rows.Value, rotated_blob,
                                              (short)Helpers.ClipToRange<float>(row.intercept(), -short.MaxValue, short.MaxValue),
                                              (short)(block.line_size *
                                                      (CCStructBase.kXHeightFraction +
                                                       CCStructBase.kAscenderFraction / 2.0f))))
                    {
                        under_it.AddAfterThenMove(blob_it.Extract()!);
                    }
                    else if (CountOverlaps(blob.bounding_box(), min_blob_height, row.blob_list()) >
                             textord_max_blob_overlaps.Value)
                    {
                        large_it.AddAfterThenMove(blob_it.Extract()!);
                    }
                }
            }
        }
    }

    // makerow.cpp: pre_associate_blobs.
    // Associate overlapping blobs and fake chop wide blobs.
    internal void pre_associate_blobs(ICOORD page_tr,   // top right
                                      TO_BLOCK block,   // block to do
                                      FCOORD rotation,  // inverse landscape
                                      bool testing_on)  // correct orientation
    {
        BLOBNBOX blob;     // current blob
        BLOBNBOX nextblob; // next in list
        TBOX blob_box;
        FCOORD blob_rotation; // inverse of rotation
        BLOBNBOX_IT blob_it;  // iterator
        BLOBNBOX_IT start_it; // iterator
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        blob_rotation = new FCOORD(rotation.x(), -rotation.y());
        _ = blob_rotation;
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            // get blobs
            blob_it = new BLOBNBOX_IT(row_it.Data().blob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                blob_box = blob.bounding_box();
                start_it = new BLOBNBOX_IT(blob_it); // save start point
                bool overlap;
                do
                {
                    overlap = false;
                    if (!blob_it.AtLast())
                    {
                        nextblob = blob_it.DataRelative(1);
                        overlap = blob_box.major_x_overlap(nextblob.bounding_box());
                        if (overlap)
                        {
                            blob.merge(nextblob);           // merge new blob
                            blob_box = blob.bounding_box(); // get bigger box
                            blob_it.Forward();
                        }
                    }
                }
                while (overlap);
                blob.chop(start_it, blob_it,
                          (float)(block.line_size * CCStructBase.kXHeightFraction * textord_chop_width.Value));
                // attempt chop
            }
        }
    }

    // makerow.cpp: fit_parallel_rows.
    // Re-fit the rows in the block to the given gradient.
    internal void fit_parallel_rows(TO_BLOCK block,    // block to do
                                    float gradient,    // gradient to fit
                                    FCOORD rotation,   // for drawing
                                    int block_edge,    // edge of block
                                    bool testing_on)   // correct orientation
    {
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        row_it.MoveToFirst();
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            if (row_it.Data().blob_list().Empty())
            {
                row_it.Extract(); // nothing in it
            }
            else
            {
                fit_parallel_lms(gradient, row_it.Data());
            }
        }
        row_it.Sort(row_y_order); // may have gone out of order
    }

    // makerow.cpp: fit_parallel_lms.
    // Fit an LMS line to a row.
    // Make the fit parallel to the given gradient and set the
    // row accordingly.
    internal void fit_parallel_lms(float gradient, TO_ROW row)
    {
        float c;      // fitted line
        int blobcount; // no of blobs
        DetLineFit lms = new DetLineFit();
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());

        blobcount = 0;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            if (!blob_it.Data().joined_to_prev())
            {
                TBOX box = blob_it.Data().bounding_box();
                lms.Add(new ICOORD(unchecked((short)((box.left() + box.right()) / 2)), box.bottom()));
                blobcount++;
            }
        }
        double error = lms.ConstrainedFit(gradient, out c);
        row.set_parallel_line(gradient, c, (float)error);
        if (textord_straight_baselines.Value && blobcount > textord_lms_line_trials.Value)
        {
            error = lms.Fit(out gradient, out c);
        }
        // set the other too
        row.set_line(gradient, c, (float)error);
    }

    // makerow.cpp: make_baseline_spline.
    // Fit an LMS line to a row.
    // Make the fit parallel to the given gradient and set the
    // row accordingly.
    internal void make_baseline_spline(TO_ROW row,   // row to fit
                                       TO_BLOCK block) // block it came from
    {
        double[] coeffs;  // quadratic coeffs
        int segments;     // no of segments

        // spline boundaries
        int[] xstarts = new int[row.blob_list().Length() + 1];
        if (segment_baseline(row, block, out segments, xstarts) && !textord_straight_baselines.Value &&
            !textord_parallel_baselines.Value)
        {
            coeffs = linear_spline_baseline(row, ref segments, xstarts);
        }
        else
        {
            xstarts[1] = xstarts[segments];
            segments = 1;
            coeffs = new double[3];
            coeffs[0] = 0;
            coeffs[1] = row.line_m();
            coeffs[2] = row.line_c();
        }
        row.baseline = new QSPLINE(segments, xstarts, coeffs);
    }

    // makerow.cpp: segment_baseline.
    // Divide the baseline up into segments which require a different
    // quadratic fitted to them.
    // Return true if enough blobs were far enough away to need a quadratic.
    internal bool segment_baseline(TO_ROW row,       // row to fit
                                   TO_BLOCK block,   // block it came from
                                   out int segments, // no of segments
                                   int[] xstarts)    // coords of segments
    {
        bool needs_curve; // needs curved line
        int blobcount;    // no of blobs
        int blobindex;    // current blob
        int last_state;   // above, on , below
        int state;        // of current blob
        float yshift;     // from baseline
        TBOX box;         // blob box
        TBOX new_box;     // new_it box
        float middle;     // xcentre of blob
                          // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        BLOBNBOX_IT new_it = new BLOBNBOX_IT(blob_it); // front end
        SORTED_FLOATS yshifts = new SORTED_FLOATS();   // shifts from baseline

        needs_curve = false;
        box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
        xstarts[0] = box.left();
        segments = 1;
        blobcount = row.blob_list().Length();
        // A window size which is not positive cannot be used for the median below
        // nor as a divisor in linear_spline_baseline.
        if (textord_spline_medianwin.Value < 1 || blobcount <= textord_spline_medianwin.Value ||
            blobcount < textord_spline_minblobs.Value)
        {
            blob_it.MoveToLast();
            box = blob_it.Data().bounding_box();
            xstarts[1] = box.right();
            return false;
        }
        last_state = 0;
        new_it.MarkCyclePt();
        for (blobindex = 0; blobindex < textord_spline_medianwin.Value; blobindex++)
        {
            new_box = BlobBoxFunctions.box_next_pre_chopped(new_it);
            middle = (float)((new_box.left() + new_box.right()) / 2.0);
            yshift = new_box.bottom() - row.line_m() * middle - row.line_c();
            // record shift
            yshifts.add(yshift, blobindex);
            if (new_it.CycledList())
            {
                xstarts[1] = new_box.right();
                return false;
            }
        }
        for (blobcount = 0; blobcount < textord_spline_medianwin.Value / 2; blobcount++)
        {
            box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
        }
        do
        {
            new_box = BlobBoxFunctions.box_next_pre_chopped(new_it);
            // get middle one
            yshift = yshifts[textord_spline_medianwin.Value / 2];
            if (yshift > textord_spline_shift_fraction.Value * block.line_size)
            {
                state = 1;
            }
            else if (-yshift > textord_spline_shift_fraction.Value * block.line_size)
            {
                state = -1;
            }
            else
            {
                state = 0;
            }
            if (state != 0)
            {
                needs_curve = true;
            }
            if (state != last_state && blobcount > textord_spline_minblobs.Value)
            {
                xstarts[segments++] = box.left();
                blobcount = 0;
            }
            last_state = state;
            yshifts.remove(blobindex - textord_spline_medianwin.Value);
            box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
            middle = (float)((new_box.left() + new_box.right()) / 2.0);
            yshift = new_box.bottom() - row.line_m() * middle - row.line_c();
            yshifts.add(yshift, blobindex);
            blobindex++;
            blobcount++;
        }
        while (!new_it.CycledList());
        if (blobcount > textord_spline_minblobs.Value || segments == 1)
        {
            xstarts[segments] = new_box.right();
        }
        else
        {
            xstarts[--segments] = new_box.right();
        }
        return needs_curve;
    }

    // makerow.cpp: linear_spline_baseline.
    // Divide the baseline up into segments which require a different
    // quadratic fitted to them.
    internal double[] linear_spline_baseline(TO_ROW row,        // row to fit
                                           ref int segments,  // no of segments
                                           int[] xstarts)     // coords of segments
    {
        int blobcount;          // no of blobs
        int blobindex;          // current blob
        int index1, index2;     // blob numbers
        int blobs_per_segment;  // blobs in each
        TBOX box;               // blob box
        TBOX new_box;           // new_it box
                                // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        BLOBNBOX_IT new_it = new BLOBNBOX_IT(blob_it); // front end
        float b, c;                                    // fitted curve
        DetLineFit lms = new DetLineFit();
        int segment; // current segment

        box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
        xstarts[0] = box.left();
        blobcount = 1;
        while (!blob_it.AtFirst())
        {
            blobcount++;
            box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
        }
        segments = blobcount / textord_spline_medianwin.Value;
        if (segments < 1)
        {
            segments = 1;
        }
        blobs_per_segment = blobcount / segments;
        // quadratic coeffs
        double[] coeffs = new double[segments * 3];
        segment = 1;
        for (index2 = 0; index2 < blobs_per_segment / 2; index2++)
        {
            BlobBoxFunctions.box_next_pre_chopped(new_it);
        }
        index1 = 0;
        blobindex = index2;
        do
        {
            blobindex += blobs_per_segment;
            lms.Clear();
            while (index1 < blobindex || (segment == segments && index1 < blobcount))
            {
                box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                int middle = (box.left() + box.right()) / 2;
                lms.Add(new ICOORD(unchecked((short)middle), box.bottom()));
                index1++;
                if (index1 == blobindex - blobs_per_segment / 2 || index1 == blobcount - 1)
                {
                    xstarts[segment] = box.left();
                }
            }
            lms.Fit(out b, out c);
            coeffs[segment * 3 - 3] = 0;
            coeffs[segment * 3 - 2] = b;
            coeffs[segment * 3 - 1] = c;
            segment++;
            if (segment > segments)
            {
                break;
            }

            blobindex += blobs_per_segment;
            lms.Clear();
            while (index2 < blobindex || (segment == segments && index2 < blobcount))
            {
                new_box = BlobBoxFunctions.box_next_pre_chopped(new_it);
                int middle = (new_box.left() + new_box.right()) / 2;
                lms.Add(new ICOORD(unchecked((short)middle), new_box.bottom()));
                index2++;
                if (index2 == blobindex - blobs_per_segment / 2 || index2 == blobcount - 1)
                {
                    xstarts[segment] = new_box.left();
                }
            }
            lms.Fit(out b, out c);
            coeffs[segment * 3 - 3] = 0;
            coeffs[segment * 3 - 2] = b;
            coeffs[segment * 3 - 1] = c;
            segment++;
        }
        while (segment <= segments);
        return coeffs;
    }

    // makerow.cpp: assign_blobs_to_rows.
    // Make enough rows to allocate all the given blobs to one.
    // If a block skew is given, use that, else attempt to track it.
    internal void assign_blobs_to_rows(TO_BLOCK block,    // block to do
                                       float? gradient,   // block skew
                                       int pass,          // identification
                                       bool reject_misses, // chuck big ones out
                                       bool make_new_rows, // add rows for unmatched
                                       bool drawing_skew)  // draw smoothed skew
    {
        OVERLAP_STATE overlap_result; // what to do with it
        float top, bottom;            // of blob
        float g_length = 1.0f;        // from gradient
        int row_count;                // no of rows
        short left_x;                 // left edge
        short last_x;                 // previous edge
        float block_skew;             // y delta
        float smooth_factor;          // for new coords
        float near_dist;              // dist to nearest row
        ICOORD testpt;                // testing only
        BLOBNBOX blob;                // current blob
        TO_ROW row;                   // current row
        TO_ROW? dest_row = null;      // row to put blob in
                                      // iterators
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(block.blobs);
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        if (gradient != null)
        {
            g_length = MathF.Sqrt(1 + gradient.Value * gradient.Value);
        }
        testpt = new ICOORD(unchecked((short)textord_test_x.Value), unchecked((short)textord_test_y.Value));
        blob_it.Sort(blob_x_order);
        smooth_factor = 1.0f;
        block_skew = 0.0f;
        row_count = row_it.Length(); // might have rows
        if (!blob_it.Empty())
        {
            left_x = blob_it.Data().bounding_box().left();
        }
        else
        {
            left_x = block.block!.pdblk.bounding_box().left();
        }
        last_x = left_x;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            if (gradient != null)
            {
                block_skew = (1 - 1 / g_length) * blob.bounding_box().bottom() +
                             gradient.Value / g_length * blob.bounding_box().left();
            }
            else if (blob.bounding_box().left() - last_x > block.line_size / 2 &&
                     last_x - left_x > block.line_size * 2 && textord_interpolating_skew.Value)
            {
                block_skew *= (float)(blob.bounding_box().left() - left_x) / (last_x - left_x);
            }
            last_x = blob.bounding_box().left();
            top = blob.bounding_box().top() - block_skew;
            bottom = blob.bounding_box().bottom() - block_skew;
            if (!row_it.Empty())
            {
                for (row_it.MoveToFirst(); !row_it.AtLast() && row_it.Data().min_y() > top;
                     row_it.Forward())
                {
                }
                row = row_it.Data();
                if (row.min_y() <= top && row.max_y() >= bottom)
                {
                    // any overlap
                    dest_row = row;
                    overlap_result = most_overlapping_row(row_it, ref dest_row, top, bottom, block.line_size,
                                                          blob.bounding_box().contains(new FCOORD(testpt)));
                    if (overlap_result == OVERLAP_STATE.NEW_ROW && !reject_misses)
                    {
                        overlap_result = OVERLAP_STATE.ASSIGN;
                    }
                }
                else
                {
                    overlap_result = OVERLAP_STATE.NEW_ROW;
                    if (!make_new_rows)
                    {
                        near_dist = row_it.DataRelative(-1).min_y() - top;
                        // below bottom
                        if (bottom < row.min_y())
                        {
                            if (row.min_y() - bottom <= (block.line_spacing - block.line_size) *
                                                            CCStructBase.kDescenderFraction)
                            {
                                // done it
                                overlap_result = OVERLAP_STATE.ASSIGN;
                                dest_row = row;
                            }
                        }
                        else if (near_dist > 0 && near_dist < bottom - row.max_y())
                        {
                            row_it.Backward();
                            dest_row = row_it.Data();
                            if (dest_row.min_y() - bottom <= (block.line_spacing - block.line_size) *
                                                                 CCStructBase.kDescenderFraction)
                            {
                                // done it
                                overlap_result = OVERLAP_STATE.ASSIGN;
                            }
                        }
                        else
                        {
                            if (top - row.max_y() <=
                                (block.line_spacing - block.line_size) *
                                    (textord_overlap_x.Value + CCStructBase.kAscenderFraction))
                            {
                                // done it
                                overlap_result = OVERLAP_STATE.ASSIGN;
                                dest_row = row;
                            }
                        }
                    }
                }
                if (overlap_result == OVERLAP_STATE.ASSIGN)
                {
                    dest_row!.add_blob(blob_it.Extract()!, top, bottom, block.line_size);
                }
                if (overlap_result == OVERLAP_STATE.NEW_ROW)
                {
                    if (make_new_rows && top - bottom < block.max_blob_size)
                    {
                        dest_row = new TO_ROW(blob_it.Extract()!, top, bottom, block.line_size);
                        row_count++;
                        if (bottom > row_it.Data().min_y())
                        {
                            row_it.AddBeforeThenMove(dest_row);
                            // insert in right place
                        }
                        else
                        {
                            row_it.AddAfterThenMove(dest_row);
                        }
                        smooth_factor = (float)(1.0 / (row_count * textord_skew_lag.Value + textord_skewsmooth_offset.Value));
                    }
                    else
                    {
                        overlap_result = OVERLAP_STATE.REJECT;
                    }
                }
            }
            else if (make_new_rows && top - bottom < block.max_blob_size)
            {
                overlap_result = OVERLAP_STATE.NEW_ROW;
                dest_row = new TO_ROW(blob_it.Extract()!, top, bottom, block.line_size);
                row_count++;
                row_it.AddAfterThenMove(dest_row);
                smooth_factor = (float)(1.0 / (row_count * textord_skew_lag.Value + textord_skewsmooth_offset2.Value));
            }
            else
            {
                overlap_result = OVERLAP_STATE.REJECT;
            }
            if (overlap_result != OVERLAP_STATE.REJECT)
            {
                while (!row_it.AtFirst() && row_it.Data().min_y() > row_it.DataRelative(-1).min_y())
                {
                    row = row_it.Extract()!;
                    row_it.Backward();
                    row_it.AddBeforeThenMove(row);
                }
                while (!row_it.AtLast() && row_it.Data().min_y() < row_it.DataRelative(1).min_y())
                {
                    row = row_it.Extract()!;
                    row_it.Forward();
                    // Keep rows in order.
                    row_it.AddAfterThenMove(row);
                }
                BLOBNBOX_IT added_blob_it = new BLOBNBOX_IT(dest_row!.blob_list());
                added_blob_it.MoveToLast();
                TBOX prev_box = added_blob_it.DataRelative(-1).bounding_box();
                if (dest_row.blob_list().Singleton() || !prev_box.major_x_overlap(blob.bounding_box()))
                {
                    block_skew = (1 - smooth_factor) * block_skew +
                                 smooth_factor * (blob.bounding_box().bottom() - dest_row.initial_min_y());
                }
            }
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            if (row_it.Data().blob_list().Empty())
            {
                row_it.Extract(); // Discard empty rows.
            }
        }
    }

    // makerow.cpp: most_overlapping_row.
    // Return the row which most overlaps the blob.
    internal OVERLAP_STATE most_overlapping_row(TO_ROW_IT row_it,  // iterator
                                                       ref TO_ROW best_row, // output row
                                                       float top,         // top of blob
                                                       float bottom,      // bottom of blob
                                                       float rowsize,     // max row size
                                                       bool testing_blob) // test stuff
    {
        OVERLAP_STATE result;           // result of tests
        float overlap;                  // of blob & row
        float bestover;                 // nearest row
        float merge_top, merge_bottom;  // size of merged row
        TO_ROW row;                     // current row
        TO_ROW test_row;                // for multiple overlaps
        BLOBNBOX_IT blob_it;            // for merging rows

        result = OVERLAP_STATE.ASSIGN;
        row = row_it.Data();
        bestover = top - bottom;
        if (top > row.max_y())
        {
            bestover -= top - row.max_y();
        }
        if (bottom < row.min_y())
        {
            // compute overlap
            bestover -= row.min_y() - bottom;
        }
        test_row = row;
        do
        {
            if (!row_it.AtLast())
            {
                row_it.Forward();
                test_row = row_it.Data();
                if (test_row.min_y() <= top && test_row.max_y() >= bottom)
                {
                    merge_top = Math.Max(test_row.max_y(), row.max_y());
                    merge_bottom = Math.Min(test_row.min_y(), row.min_y());
                    if (merge_top - merge_bottom <= rowsize)
                    {
                        test_row.set_limits(merge_bottom, merge_top);
                        blob_it = new BLOBNBOX_IT(test_row.blob_list());
                        blob_it.AddListAfter(row.blob_list());
                        blob_it.Sort(blob_x_order);
                        row_it.Backward();
                        row_it.Extract();
                        row_it.Forward();
                        bestover = -1.0f; // force replacement
                    }
                    overlap = top - bottom;
                    if (top > test_row.max_y())
                    {
                        overlap -= top - test_row.max_y();
                    }
                    if (bottom < test_row.min_y())
                    {
                        overlap -= test_row.min_y() - bottom;
                    }
                    if (bestover >= rowsize - 1 && overlap >= rowsize - 1)
                    {
                        result = OVERLAP_STATE.REJECT;
                    }
                    if (overlap > bestover)
                    {
                        bestover = overlap; // find biggest overlap
                        row = test_row;
                    }
                }
            }
        }
        while (!row_it.AtLast() && test_row.min_y() <= top && test_row.max_y() >= bottom);
        while (!ReferenceEquals(row_it.Data(), row))
        {
            row_it.Backward(); // make it point to row
        }
        // doesn't overlap much
        if (top - bottom - bestover > rowsize * textord_overlap_x.Value &&
            (!textord_fix_makerow_bug.Value || bestover < rowsize * textord_overlap_x.Value) &&
            result == OVERLAP_STATE.ASSIGN)
        {
            result = OVERLAP_STATE.NEW_ROW; // doesn't overlap enough
        }
        best_row = row;
        return result;
    }

    // makerow.cpp: blob_x_order.
    // Sort function to sort blobs in x from page left.
    internal static int blob_x_order(BLOBNBOX blob1, BLOBNBOX blob2)
    {
        if (blob1.bounding_box().left() < blob2.bounding_box().left())
        {
            return -1;
        }
        else if (blob1.bounding_box().left() > blob2.bounding_box().left())
        {
            return 1;
        }
        else
        {
            return 0;
        }
    }

    // makerow.cpp: mark_repeated_chars.
    // Mark blobs marked with BTFT_LEADER in repeated sets using the
    // repeated_set member of BLOBNBOX.
    internal static void mark_repeated_chars(TO_ROW row)
    {
        BLOBNBOX_IT box_it = new BLOBNBOX_IT(row.blob_list()); // Iterator.
        int num_repeated_sets = 0;
        if (!box_it.Empty())
        {
            do
            {
                BLOBNBOX bblob = box_it.Data();
                int repeat_length = 1;
                if (bblob.flow() == BlobTextFlowType.BTFT_LEADER && !bblob.joined_to_prev() &&
                    bblob.cblob() != null)
                {
                    BLOBNBOX_IT test_it = new BLOBNBOX_IT(box_it);
                    for (test_it.Forward(); !test_it.AtFirst();)
                    {
                        bblob = test_it.Data();
                        if (bblob.flow() != BlobTextFlowType.BTFT_LEADER)
                        {
                            break;
                        }
                        test_it.Forward();
                        bblob = test_it.Data();
                        if (bblob.joined_to_prev() || bblob.cblob() == null)
                        {
                            repeat_length = 0;
                            break;
                        }
                        ++repeat_length;
                    }
                }
                if (repeat_length >= kMinLeaderCount)
                {
                    num_repeated_sets++;
                    for (; repeat_length > 0; box_it.Forward(), --repeat_length)
                    {
                        bblob = box_it.Data();
                        bblob.set_repeated_set(num_repeated_sets);
                    }
                }
                else
                {
                    bblob.set_repeated_set(0);
                    box_it.Forward();
                }
            }
            while (!box_it.AtFirst()); // until all done
        }
        row.set_num_repeated_sets(num_repeated_sets);
    }
}

internal sealed partial class Textord
{
    // makerow.cpp: Textord::compute_block_xheight.
    // Compute the xheight of the individual rows, then correlate them
    // and interpret ascenderless lines, correcting xheights.
    //
    // First we compute our best guess of the x-height of each row independently
    // with compute_row_xheight(), which looks for a pair of commonly occurring
    // heights that could be x-height and ascender height. This function also
    // attempts to find descenders of lowercase letters (i.e. not the small
    // descenders that could appear in upper case letters as Q,J).
    //
    // After this computation each row falls into one of the following categories:
    // ROW_ASCENDERS_FOUND: we found xheight and ascender modes, so this must be
    //                      a regular row; we'll use its xheight to compute
    //                      xheight and ascrise estimates for the block
    // ROW_DESCENDERS_FOUND: no ascenders, so we do not have a high confidence in
    //                       the xheight of this row (don't use it for estimating
    //                       block xheight), but this row can't contain all caps
    // ROW_UNKNOWN: a row with no ascenders/descenders, could be all lowercase
    //              (or mostly lowercase for fonts with very few ascenders),
    //              all upper case or small caps
    // ROW_INVALID: no meaningful xheight could be found for this row
    //
    // We then run correct_row_xheight() and use the computed xheight and ascrise
    // averages to correct xheight values of the rows in ROW_DESCENDERS_FOUND,
    // ROW_UNKNOWN and ROW_INVALID categories.
    internal void compute_block_xheight(TO_BLOCK block, float gradient)
    {
        TO_ROW row; // current row
        float asc_frac_xheight = (float)(CCStructBase.kAscenderFraction / CCStructBase.kXHeightFraction);
        float desc_frac_xheight = (float)(CCStructBase.kDescenderFraction / CCStructBase.kXHeightFraction);
        int min_height, max_height; // limits on xheight
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        if (row_it.Empty())
        {
            return; // no rows
        }

        // Compute the best guess of xheight of each row individually.
        // Use xheight and ascrise values of the rows where ascenders were found.
        makerow.get_min_max_xheight((int)block.line_size, out min_height, out max_height);
        STATS row_asc_xheights = new STATS(min_height, max_height);
        STATS row_asc_ascrise = new STATS((int)(min_height * asc_frac_xheight),
                                          (int)(max_height * asc_frac_xheight));
        int min_desc_height = (int)(min_height * desc_frac_xheight);
        int max_desc_height = (int)(max_height * desc_frac_xheight);
        STATS row_asc_descdrop = new STATS(min_desc_height, max_desc_height);
        STATS row_desc_xheights = new STATS(min_height, max_height);
        STATS row_desc_descdrop = new STATS(min_desc_height, max_desc_height);
        STATS row_cap_xheights = new STATS(min_height, max_height);
        STATS row_cap_floating_xheights = new STATS(min_height, max_height);
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            // Compute the xheight of this row if it has not been computed before.
            if (row.xheight <= 0)
            {
                compute_row_xheight(row, block.block!.classify_rotation(), gradient, (int)block.line_size);
            }
            ROW_CATEGORY row_category = Makerow.get_row_category(row);
            if (row_category == ROW_CATEGORY.ROW_ASCENDERS_FOUND)
            {
                row_asc_xheights.add((int)row.xheight, row.xheight_evidence);
                row_asc_ascrise.add((int)row.ascrise, row.xheight_evidence);
                row_asc_descdrop.add((int)-row.descdrop, row.xheight_evidence);
            }
            else if (row_category == ROW_CATEGORY.ROW_DESCENDERS_FOUND)
            {
                row_desc_xheights.add((int)row.xheight, row.xheight_evidence);
                row_desc_descdrop.add((int)-row.descdrop, row.xheight_evidence);
            }
            else if (row_category == ROW_CATEGORY.ROW_UNKNOWN)
            {
                makerow.fill_heights(row, gradient, min_height, max_height, row_cap_xheights,
                                     row_cap_floating_xheights);
            }
        }

        float xheight = 0.0f;
        float ascrise = 0.0f;
        float descdrop = 0.0f;
        // Compute our best guess of xheight of this block.
        if (row_asc_xheights.get_total() > 0)
        {
            // Determine xheight from rows where ascenders were found.
            xheight = (float)row_asc_xheights.median();
            ascrise = (float)row_asc_ascrise.median();
            descdrop = (float)-row_asc_descdrop.median();
        }
        else if (row_desc_xheights.get_total() > 0)
        {
            // Determine xheight from rows where descenders were found.
            xheight = (float)row_desc_xheights.median();
            descdrop = (float)-row_desc_descdrop.median();
        }
        else if (row_cap_xheights.get_total() > 0)
        {
            // All the rows in the block were (a/de)scenderless.
            // Try to search for two modes in row_cap_heights that could
            // be the xheight and the capheight (e.g. some of the rows
            // were lowercase, but did not have enough (a/de)scenders.
            // If such two modes cannot be found, this block is most
            // likely all caps (or all small caps, in which case the code
            // still works as intended).
            makerow.compute_xheight_from_modes(
                row_cap_xheights, row_cap_floating_xheights,
                textord_single_height_mode.Value && block.block!.classify_rotation().y() == 0.0, min_height,
                max_height, ref xheight, ref ascrise);
            if (ascrise == 0)
            {
                // assume only caps in the whole block
                xheight = (float)(row_cap_xheights.median() * CCStructBase.kXHeightCapRatio);
            }
        }
        else
        {
            // default block sizes
            xheight = (float)(block.line_size * CCStructBase.kXHeightFraction);
        }
        // Correct xheight, ascrise and descdrop if necessary.
        bool corrected_xheight = false;
        if (xheight < makerow.textord_min_xheight.Value)
        {
            xheight = (float)makerow.textord_min_xheight.Value;
            corrected_xheight = true;
        }
        if (corrected_xheight || ascrise <= 0)
        {
            ascrise = xheight * asc_frac_xheight;
        }
        if (corrected_xheight || descdrop >= 0)
        {
            descdrop = -(xheight * desc_frac_xheight);
        }
        block.xheight = xheight;

        // Correct xheight, ascrise, descdrop of rows based on block averages.
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            makerow.correct_row_xheight(row_it.Data(), xheight, ascrise, descdrop);
        }
    }

    // makerow.cpp: Textord::compute_row_xheight.
    // Estimate the xheight of this row.
    // Compute the ascender rise and descender drop at the same time.
    // Set xheigh_evidence to the number of blobs with the chosen xheight
    // that appear in this row.
    internal void compute_row_xheight(TO_ROW row, // row to do
                                      FCOORD rotation,
                                      float gradient, // global skew
                                      int block_line_size)
    {
        // Find blobs representing repeated characters in rows and mark them.
        // This information is used for computing row xheight and at a later
        // stage when words are formed by make_words.
        if (!row.rep_chars_marked())
        {
            Makerow.mark_repeated_chars(row);
        }

        int min_height, max_height;
        makerow.get_min_max_xheight(block_line_size, out min_height, out max_height);
        STATS heights = new STATS(min_height, max_height);
        STATS floating_heights = new STATS(min_height, max_height);
        makerow.fill_heights(row, gradient, min_height, max_height, heights, floating_heights);
        row.ascrise = 0.0f;
        row.xheight = 0.0f;
        row.xheight_evidence = makerow.compute_xheight_from_modes(
            heights, floating_heights, textord_single_height_mode.Value && rotation.y() == 0.0, min_height,
            max_height, ref row.xheight, ref row.ascrise);
        row.descdrop = 0.0f;
        if (row.xheight > 0)
        {
            row.descdrop =
                (float)makerow.compute_row_descdrop(row, gradient, row.xheight_evidence, heights);
        }
    }

    // makerow.cpp: Textord::make_spline_rows.
    // Re-fit the rows in the block to the given gradient.
    internal void make_spline_rows(TO_BLOCK block, // block to do
                                   float gradient, // gradient to fit
                                   bool testing_on)
    {
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        row_it.MoveToFirst();
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            if (row_it.Data().blob_list().Empty())
            {
                row_it.Extract(); // nothing in it
            }
            else
            {
                makerow.make_baseline_spline(row_it.Data(), block);
            }
        }
        if (makerow.textord_old_baselines.Value)
        {
            make_old_baselines(block, gradient);
        }
    }
}
