// Port of Tesseract 5.5.5 src/textord/topitch.h and topitch.cpp (tag 5.5.5, 4292f689): the
// decision whether a row or a block is fixed pitch and the fit of the character cells.
//
// Not ported: the tprintf output and the debug parameters that only feed it (textord_debug_pitch_test,
// textord_debug_pitch_metric, textord_show_page_cuts, textord_show_row_cuts), the ScrollView drawing
// (compiled out with GRAPHICS_DISABLED), print_block_counts, print_pitch_sd and plot_fp_word.
// The testing_on arguments are kept in the signatures; they only select the printing.
//
// Notes on fidelity:
// - The reference parameters of upstream (float &initial_pitch, float &sp_sd, int16_t &mid_cuts)
//   are ref parameters here. In fixed_pitch_row and fix_row_pitch the pitch is passed by reference
//   to the field of the row, like upstream, so the field is changed while tune_row_pitch runs.
// - C++ expression types are kept: float members times double parameters are double expressions
//   narrowed on assignment, int16_t values are short with an explicit narrowing cast.
// - Upstream leaves sp_sd and mid_cuts of fixed_pitch_row and fix_row_pitch uninitialized when
//   tune_row_pitch returns early (textord_disable_pitch_test); they start at zero here.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using FPSEGPT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>.Iterator;
using FPSEGPT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;

namespace Tesseract.Textord;

/// <summary>Fixed pitch analysis of the rows and blocks of textord (topitch.h, topitch.cpp).</summary>
internal sealed class TopPitch
{
    // topitch.cpp: BLOCK_STATS_CLUSTERS and MAX_ALLOWED_PITCH.
    private const int BLOCK_STATS_CLUSTERS = 10;
    private const int MAX_ALLOWED_PITCH = 100; // max pixel pitch.

    private readonly Tovars vars;
    private readonly PithSync pithsync;
    private readonly PitSync1 pitsync1;

    // topitch.cpp: the *_VAR declarations of the file and the parameters of other files that it reads.
    private readonly BoolParam textord_all_prop;
    private readonly BoolParam textord_disable_pitch_test;
    private readonly BoolParam textord_fast_pitch_test;
    private readonly BoolParam textord_blockndoc_fixed;
    private readonly DoubleParam textord_projection_scale;
    private readonly IntParam textord_min_xheight;
    private readonly IntParam pitsync_linear_version;

    // topitch.cpp: the parameters are found in the registry of the engine by name.
    internal TopPitch(ParamsVectors globalParams)
    {
        vars = new Tovars(globalParams);
        pithsync = new PithSync(globalParams);
        pitsync1 = new PitSync1(globalParams);
        textord_all_prop = ParamsLookup.FindBool(globalParams, "textord_all_prop");
        textord_disable_pitch_test = ParamsLookup.FindBool(globalParams, "textord_disable_pitch_test");
        textord_fast_pitch_test = ParamsLookup.FindBool(globalParams, "textord_fast_pitch_test");
        textord_blockndoc_fixed = ParamsLookup.FindBool(globalParams, "textord_blockndoc_fixed");
        textord_projection_scale = ParamsLookup.FindDouble(globalParams, "textord_projection_scale");
        textord_min_xheight = ParamsLookup.FindInt(globalParams, "textord_min_xheight");
        pitsync_linear_version = ParamsLookup.FindInt(globalParams, "pitsync_linear_version");
    }

    // topitch.cpp: sort_floats.
    // qsort function to sort 2 floats.
    private static int sort_floats(float arg1, float arg2)
    {
        float diff = arg1 - arg2;
        if (diff > 0)
        {
            return 1;
        }
        else if (diff < 0)
        {
            return -1;
        }
        else
        {
            return 0;
        }
    }

    // Test seam, not a part of upstream: the differential tests of the stages before compute_fixed_pitch
    // stop the run here, like the native harnesses that wrap the function.
    internal bool StopBeforeForTests;

    // topitch.cpp: compute_fixed_pitch.
    // Decide whether each row is fixed pitch individually.
    // Correlate definite and uncertain results to obtain an individual
    // result for each row in the TO_ROW class.
    internal void compute_fixed_pitch(ICOORD page_tr,             // top right
                                      TO_BLOCK_LIST port_blocks,  // input list
                                      float gradient,             // page skew
                                      bool testing_on)            // correct orientation
    {
        if (StopBeforeForTests)
        {
            throw new NotImplementedException("compute_fixed_pitch (stopped by a test)");
        }
        TO_BLOCK_IT block_it;                                     // iterator
        TO_BLOCK block;                                           // current block;
        TO_ROW row;                                               // current row
        int block_index;                                          // block number
        int row_index;                                            // row number

        block_it = new TO_BLOCK_IT(port_blocks);
        block_index = 1;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            compute_block_pitch(block, block_index, testing_on);
            block_index++;
        }

        if (!try_doc_fixed(port_blocks, gradient))
        {
            block_index = 1;
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                block = block_it.Data();
                try_rows_fixed(block, block_index, testing_on);
                block_index++;
            }
        }

        block_index = 1;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            POLY_BLOCK? pb = block.block!.pdblk.poly_block();
            if (pb != null && !pb.IsText())
            {
                continue; // Non-text doesn't exist!
            }
            // row iterator
            TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
            row_index = 1;
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                fix_row_pitch(row, port_blocks, row_index, block_index);
                row_index++;
            }
            block_index++;
        }
    }

    // topitch.cpp: fix_row_pitch.
    // Get a pitch_decision for this row by voting among similar rows in the
    // block, then similar rows over all the page, or any other rows at all.
    internal void fix_row_pitch(TO_ROW bad_row,        // row to fix
                                TO_BLOCK_LIST blocks,  // blocks to scan
                                int row_target,        // number of row
                                int block_target)      // number of block
    {
        short mid_cuts = 0;
        int block_votes;                 // votes in block
        int like_votes;                  // votes over page
        int other_votes;                 // votes of unlike blocks
        int block_index;                 // number of block
        int maxwidth;                    // max pitch
        TO_BLOCK_IT block_it = new TO_BLOCK_IT(blocks); // block iterator
        TO_BLOCK block;                  // current block
        TO_ROW row;                      // current row
        float sp_sd = 0.0f;              // space deviation
        STATS block_stats = new STATS(); // pitches in block
        STATS like_stats = new STATS();  // pitches in page

        block_votes = like_votes = other_votes = 0;
        maxwidth = (int)Math.Ceiling(bad_row.xheight * vars.textord_words_maxspace.Value);
        if (bad_row.pitch_decision != PITCH_TYPE.PITCH_DEF_FIXED &&
            bad_row.pitch_decision != PITCH_TYPE.PITCH_DEF_PROP)
        {
            block_stats.set_range(0, maxwidth - 1);
            like_stats.set_range(0, maxwidth - 1);
            block_index = 1;
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                block = block_it.Data();
                POLY_BLOCK? pb = block.block!.pdblk.poly_block();
                if (pb != null && !pb.IsText())
                {
                    continue; // Non text doesn't exist!
                }
                TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
                for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
                {
                    row = row_it.Data();
                    if ((bad_row.all_caps &&
                         row.xheight + row.ascrise <
                             (bad_row.xheight + bad_row.ascrise) * (1 + vars.textord_pitch_rowsimilarity.Value) &&
                         row.xheight + row.ascrise >
                             (bad_row.xheight + bad_row.ascrise) * (1 - vars.textord_pitch_rowsimilarity.Value)) ||
                        (!bad_row.all_caps &&
                         row.xheight < bad_row.xheight * (1 + vars.textord_pitch_rowsimilarity.Value) &&
                         row.xheight > bad_row.xheight * (1 - vars.textord_pitch_rowsimilarity.Value)))
                    {
                        if (block_index == block_target)
                        {
                            if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_FIXED)
                            {
                                block_votes += vars.textord_words_veto_power.Value;
                                block_stats.add((int)row.fixed_pitch, vars.textord_words_veto_power.Value);
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_FIXED ||
                                     row.pitch_decision == PITCH_TYPE.PITCH_CORR_FIXED)
                            {
                                block_votes++;
                                block_stats.add((int)row.fixed_pitch, 1);
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP)
                            {
                                block_votes -= vars.textord_words_veto_power.Value;
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_PROP ||
                                     row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)
                            {
                                block_votes--;
                            }
                        }
                        else
                        {
                            if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_FIXED)
                            {
                                like_votes += vars.textord_words_veto_power.Value;
                                like_stats.add((int)row.fixed_pitch, vars.textord_words_veto_power.Value);
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_FIXED ||
                                     row.pitch_decision == PITCH_TYPE.PITCH_CORR_FIXED)
                            {
                                like_votes++;
                                like_stats.add((int)row.fixed_pitch, 1);
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP)
                            {
                                like_votes -= vars.textord_words_veto_power.Value;
                            }
                            else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_PROP ||
                                     row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)
                            {
                                like_votes--;
                            }
                        }
                    }
                    else
                    {
                        if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_FIXED)
                        {
                            other_votes += vars.textord_words_veto_power.Value;
                        }
                        else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_FIXED ||
                                 row.pitch_decision == PITCH_TYPE.PITCH_CORR_FIXED)
                        {
                            other_votes++;
                        }
                        else if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP)
                        {
                            other_votes -= vars.textord_words_veto_power.Value;
                        }
                        else if (row.pitch_decision == PITCH_TYPE.PITCH_MAYBE_PROP ||
                                 row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)
                        {
                            other_votes--;
                        }
                    }
                }
                block_index++;
            }
            if (block_votes > vars.textord_words_veto_power.Value)
            {
                bad_row.fixed_pitch = (float)block_stats.ile(0.5);
                bad_row.pitch_decision = PITCH_TYPE.PITCH_CORR_FIXED;
            }
            else if (block_votes <= vars.textord_words_veto_power.Value && like_votes > 0)
            {
                bad_row.fixed_pitch = (float)like_stats.ile(0.5);
                bad_row.pitch_decision = PITCH_TYPE.PITCH_CORR_FIXED;
            }
            else
            {
                bad_row.pitch_decision = PITCH_TYPE.PITCH_CORR_PROP;
            }
        }
        if (bad_row.pitch_decision == PITCH_TYPE.PITCH_CORR_FIXED)
        {
            if (bad_row.fixed_pitch < textord_min_xheight.Value)
            {
                if (block_votes > 0)
                {
                    bad_row.fixed_pitch = (float)block_stats.ile(0.5);
                }
                else if (block_votes == 0 && like_votes > 0)
                {
                    bad_row.fixed_pitch = (float)like_stats.ile(0.5);
                }
                else
                {
                    // upstream: tprintf("Warning:guessing pitch as xheight on row %d, block %d\n").
                    bad_row.fixed_pitch = bad_row.xheight;
                }
            }
            if (bad_row.fixed_pitch < textord_min_xheight.Value)
            {
                bad_row.fixed_pitch = (float)textord_min_xheight.Value;
            }
            bad_row.kern_size = bad_row.fixed_pitch / 4;
            bad_row.min_space = (int)(bad_row.fixed_pitch * 0.6);
            bad_row.max_nonspace = (int)(bad_row.fixed_pitch * 0.4);
            bad_row.space_threshold = (bad_row.min_space + bad_row.max_nonspace) / 2;
            bad_row.space_size = bad_row.fixed_pitch;
            if (bad_row.char_cells.Empty() && !bad_row.blob_list().Empty())
            {
                tune_row_pitch(bad_row, bad_row.projection, bad_row.projection_left,
                               bad_row.projection_right,
                               (bad_row.fixed_pitch + bad_row.max_nonspace * 3) / 4, ref bad_row.fixed_pitch,
                               ref sp_sd, ref mid_cuts, bad_row.char_cells, false);
            }
        }
        else if (bad_row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP ||
                 bad_row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP)
        {
            bad_row.fixed_pitch = 0.0f;
            bad_row.char_cells.Clear();
        }
    }

    // topitch.cpp: compute_block_pitch.
    // Decide whether each block is fixed pitch individually.
    internal void compute_block_pitch(TO_BLOCK block,     // input list
                                      int block_index,    // block number
                                      bool testing_on)    // correct orientation
    {
        block.min_space = (int)Math.Floor(block.xheight * vars.textord_words_default_minspace.Value);
        block.max_nonspace = (int)Math.Ceiling(block.xheight * vars.textord_words_default_nonspace.Value);
        block.fixed_pitch = 0.0f;
        block.space_size = (float)block.min_space;
        block.kern_size = (float)block.max_nonspace;
        block.pr_nonsp = (float)(block.xheight * vars.words_default_prop_nonspace.Value);
        block.pr_space = (float)(block.pr_nonsp * vars.textord_spacesize_ratioprop.Value);
        if (!block.get_rows().Empty())
        {
            if (!(block.xheight > 0))
            {
                throw new TessErrorException("compute_block_pitch: ASSERT_HOST(block->xheight > 0) failed.");
            }
            find_repeated_chars(block);
            // upstream passes textord_debug_pitch_test && testing_on, which only selects the printing.
            compute_rows_pitch(block, block_index, false);
        }
    }

    // topitch.cpp: compute_rows_pitch.
    // Decide whether each row is fixed pitch individually.
    internal bool compute_rows_pitch(TO_BLOCK block,     // block to do
                                     int block_index,    // block number
                                     bool testing_on)    // correct orientation
    {
        int maxwidth;      // of spaces
        TO_ROW row;        // current row
        int row_index;     // row number.
        float lower, upper; // cluster thresholds
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        row_index = 1;
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (!(row.xheight > 0))
            {
                throw new TessErrorException("compute_rows_pitch: ASSERT_HOST(row->xheight > 0) failed.");
            }
            row.compute_vertical_projection();
            maxwidth = (int)Math.Ceiling(row.xheight * vars.textord_words_maxspace.Value);
            if (row_pitch_stats(row, maxwidth, testing_on) &&
                find_row_pitch(row, maxwidth, vars.textord_dotmatrix_gap.Value + 1, block, block_index, row_index,
                               testing_on))
            {
                if (row.fixed_pitch == 0)
                {
                    lower = row.pr_nonsp;
                    upper = row.pr_space;
                    row.space_size = upper;
                    row.kern_size = lower;
                }
            }
            else
            {
                row.fixed_pitch = 0.0f; // insufficient data
                row.pitch_decision = PITCH_TYPE.PITCH_DUNNO;
            }
            row_index++;
        }
        return false;
    }

    // topitch.cpp: try_doc_fixed.
    // Attempt to call the entire document fixed pitch.
    internal bool try_doc_fixed(TO_BLOCK_LIST port_blocks, // input list
                                float gradient)            // page skew
    {
        int master_x;          // uniform shifts
        short pitch;           // median pitch.
        int x;                 // profile coord
        int total_row_count;   // total in page
        // iterator
        TO_BLOCK_IT block_it = new TO_BLOCK_IT(port_blocks);
        TO_BLOCK block;        // current block;
        TO_ROW row;            // current row
        int projection_left;   // edges
        int projection_right;
        int row_left;          // edges of row
        int row_right;
        float master_y;        // uniform shifts
        float shift_factor;    // page skew correction
        float final_pitch;     // output pitch
        float row_y;           // baseline
        STATS projection = new STATS(); // entire page
        STATS pitches = new STATS(0, MAX_ALLOWED_PITCH - 1);
        // for median
        float sp_sd = 0.0f;    // space sd
        short mid_cuts = 0;    // no of cheap cuts
        float pitch_sd;        // sync rating

        if (!textord_blockndoc_fixed.Value ||
            block_it.Empty() || block_it.Data().get_rows().Empty())
        {
            return false;
        }
        shift_factor = gradient / (gradient * gradient + 1);
        // row iterator
        TO_ROW_IT row_it = new TO_ROW_IT(block_it.Data().get_rows());
        master_x = row_it.Data().projection_left;
        master_y = (float)row_it.Data().baseline.y(master_x);
        projection_left = int.MaxValue;
        projection_right = -int.MaxValue;
        total_row_count = 0;

        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            row_it.SetToList(block.get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                total_row_count++;
                if (row.fixed_pitch > 0)
                {
                    pitches.add((int)row.fixed_pitch, 1);
                }
                // find median
                row_y = (float)row.baseline.y(master_x);
                row_left = (int)(row.projection_left - shift_factor * (master_y - row_y));
                row_right = (int)(row.projection_right - shift_factor * (master_y - row_y));
                if (row_left < projection_left)
                {
                    projection_left = row_left;
                }
                if (row_right > projection_right)
                {
                    projection_right = row_right;
                }
            }
        }
        if (pitches.get_total() == 0)
        {
            return false;
        }
        projection.set_range(projection_left, projection_right - 1);

        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            row_it.SetToList(block.get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                row_y = (float)row.baseline.y(master_x);
                row_left = (int)(row.projection_left - shift_factor * (master_y - row_y));
                for (x = row.projection_left; x < row.projection_right; x++, row_left++)
                {
                    projection.add(row_left, row.projection.pile_count(x));
                }
            }
        }

        row_it.SetToList(block_it.Data().get_rows());
        row = row_it.Data();
        final_pitch = (float)pitches.ile(0.5);
        pitch = (short)final_pitch;
        pitch_sd = tune_row_pitch(row, projection, projection_left, projection_right, (float)(pitch * 0.75),
                                  ref final_pitch, ref sp_sd, ref mid_cuts, row.char_cells, false);

        row.char_cells.Clear();
        return false;
    }

    // topitch.cpp: try_rows_fixed.
    // Decide whether each row is fixed pitch individually.
    internal bool try_rows_fixed(TO_BLOCK block,     // block to do
                                 int block_index,    // block number
                                 bool testing_on)    // correct orientation
    {
        TO_ROW row;            // current row
        int def_fixed = 0;     // counters
        int def_prop = 0;
        int maybe_fixed = 0;
        int maybe_prop = 0;
        int dunno = 0;
        int corr_fixed = 0;
        int corr_prop = 0;
        float lower, upper;    // cluster thresholds
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (!(row.xheight > 0))
            {
                throw new TessErrorException("try_rows_fixed: ASSERT_HOST(row->xheight > 0) failed.");
            }
            if (row.fixed_pitch > 0 && fixed_pitch_row(row, block.block, block_index))
            {
                if (row.fixed_pitch == 0)
                {
                    lower = row.pr_nonsp;
                    upper = row.pr_space;
                    row.space_size = upper;
                    row.kern_size = lower;
                }
            }
        }
        count_block_votes(block, ref def_fixed, ref def_prop, ref maybe_fixed, ref maybe_prop, ref corr_fixed,
                          ref corr_prop, ref dunno);
        if (def_fixed > def_prop * vars.textord_words_veto_power.Value)
        {
            block.pitch_decision = PITCH_TYPE.PITCH_DEF_FIXED;
        }
        else if (def_prop > def_fixed * vars.textord_words_veto_power.Value)
        {
            block.pitch_decision = PITCH_TYPE.PITCH_DEF_PROP;
        }
        else if (def_fixed > 0 || def_prop > 0)
        {
            block.pitch_decision = PITCH_TYPE.PITCH_DUNNO;
        }
        else if (maybe_fixed > maybe_prop * vars.textord_words_veto_power.Value)
        {
            block.pitch_decision = PITCH_TYPE.PITCH_MAYBE_FIXED;
        }
        else if (maybe_prop > maybe_fixed * vars.textord_words_veto_power.Value)
        {
            block.pitch_decision = PITCH_TYPE.PITCH_MAYBE_PROP;
        }
        else
        {
            block.pitch_decision = PITCH_TYPE.PITCH_DUNNO;
        }
        return false;
    }

    // topitch.cpp: count_block_votes.
    // Count the number of rows in the block with each kind of pitch_decision.
    internal static void count_block_votes(TO_BLOCK block,    // block to do
                                           ref int def_fixed, // add to counts
                                           ref int def_prop, ref int maybe_fixed, ref int maybe_prop,
                                           ref int corr_fixed, ref int corr_prop, ref int dunno)
    {
        TO_ROW row; // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            switch (row.pitch_decision)
            {
                case PITCH_TYPE.PITCH_DUNNO:
                    dunno++;
                    break;
                case PITCH_TYPE.PITCH_DEF_PROP:
                    def_prop++;
                    break;
                case PITCH_TYPE.PITCH_MAYBE_PROP:
                    maybe_prop++;
                    break;
                case PITCH_TYPE.PITCH_DEF_FIXED:
                    def_fixed++;
                    break;
                case PITCH_TYPE.PITCH_MAYBE_FIXED:
                    maybe_fixed++;
                    break;
                case PITCH_TYPE.PITCH_CORR_PROP:
                    corr_prop++;
                    break;
                case PITCH_TYPE.PITCH_CORR_FIXED:
                    corr_fixed++;
                    break;
            }
        }
    }

    // topitch.cpp: row_pitch_stats.
    // Decide whether each row is fixed pitch individually.
    internal bool row_pitch_stats(TO_ROW row,      // current row
                                  int maxwidth,    // of spaces
                                  bool testing_on) // correct orientation
    {
        BLOBNBOX blob;         // current blob
        int gap_index;         // current gap
        int prev_x;            // end of prev blob
        int cluster_count;     // no of clusters
        int prev_count;        // of clusters
        int smooth_factor;     // for smoothing stats
        TBOX blob_box;         // bounding box
        float lower, upper;    // cluster thresholds
        // gap sizes
        float[] gaps = new float[BLOCK_STATS_CLUSTERS];
        // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        STATS gap_stats = new STATS(0, maxwidth - 1);
        STATS[] cluster_stats = new STATS[BLOCK_STATS_CLUSTERS + 1];
        for (int i = 0; i < cluster_stats.Length; i++)
        {
            cluster_stats[i] = new STATS();
        }
        // clusters

        smooth_factor = (int)(row.xheight * vars.textord_wordstats_smooth_factor.Value + 1.5);
        if (!blob_it.Empty())
        {
            prev_x = blob_it.Data().bounding_box().right();
            blob_it.Forward();
            while (!blob_it.AtFirst())
            {
                blob = blob_it.Data();
                if (!blob.joined_to_prev())
                {
                    blob_box = blob.bounding_box();
                    if (blob_box.left() - prev_x < maxwidth)
                    {
                        gap_stats.add(blob_box.left() - prev_x, 1);
                    }
                    prev_x = blob_box.right();
                }
                blob_it.Forward();
            }
        }
        if (gap_stats.get_total() == 0)
        {
            return false;
        }
        cluster_count = 0;
        lower = (float)(row.xheight * vars.words_initial_lower.Value);
        upper = (float)(row.xheight * vars.words_initial_upper.Value);
        gap_stats.smooth(smooth_factor);
        do
        {
            prev_count = cluster_count;
            cluster_count = gap_stats.cluster(lower, upper, (float)vars.textord_spacesize_ratioprop.Value,
                                              BLOCK_STATS_CLUSTERS, cluster_stats);
        }
        while (cluster_count > prev_count && cluster_count < BLOCK_STATS_CLUSTERS);
        if (cluster_count < 1)
        {
            return false;
        }
        for (gap_index = 0; gap_index < cluster_count; gap_index++)
        {
            gaps[gap_index] = (float)cluster_stats[gap_index + 1].ile(0.5);
        }
        // get medians
        StdAlgorithms.QSort(gaps.AsSpan(0, cluster_count), sizeof(float), sort_floats);

        // Try to find proportional non-space and space for row.
        lower = (float)(row.xheight * vars.words_default_prop_nonspace.Value);
        upper = (float)(row.xheight * vars.textord_words_min_minspace.Value);
        for (gap_index = 0; gap_index < cluster_count && gaps[gap_index] < lower; gap_index++)
        {
        }
        if (gap_index == 0)
        {
            if (cluster_count > 1)
            {
                row.pr_nonsp = gaps[0];
                row.pr_space = gaps[1];
            }
            else
            {
                row.pr_nonsp = lower;
                row.pr_space = gaps[0];
            }
        }
        else
        {
            row.pr_nonsp = gaps[gap_index - 1];
            while (gap_index < cluster_count && gaps[gap_index] < upper)
            {
                gap_index++;
            }
            if (gap_index == cluster_count)
            {
                row.pr_space = (float)(lower * vars.textord_spacesize_ratioprop.Value);
            }
            else
            {
                row.pr_space = gaps[gap_index];
            }
        }

        // Now try to find the fixed pitch space and non-space.
        upper = (float)(row.xheight * vars.words_default_fixed_space.Value);
        for (gap_index = 0; gap_index < cluster_count && gaps[gap_index] < upper; gap_index++)
        {
        }
        if (gap_index == 0)
        {
            row.fp_nonsp = upper;
            row.fp_space = gaps[0];
        }
        else
        {
            row.fp_nonsp = gaps[gap_index - 1];
            if (gap_index == cluster_count)
            {
                row.fp_space = row.xheight;
            }
            else
            {
                row.fp_space = gaps[gap_index];
            }
        }
        return true; // computed some stats
    }

    // topitch.cpp: find_row_pitch.
    // Check to see if this row could be fixed pitch using the given spacings.
    // Blobs with gaps smaller than the lower threshold are assumed to be one.
    // The larger threshold is the word gap threshold.
    internal bool find_row_pitch(TO_ROW row,        // row to do
                                 int maxwidth,      // max permitted space
                                 int dm_gap,        // ignorable gaps
                                 TO_BLOCK block,    // block of row
                                 int block_index,   // block_number
                                 int row_index,     // number of row
                                 bool testing_on)   // correct orientation
    {
        bool used_dm_model;  // looks like dot matrix
        float min_space;     // estimate threshold
        float non_space;     // gap size
        float gap_iqr;       // interquartile range
        float pitch_iqr;
        float dm_gap_iqr;    // interquartile range
        float dm_pitch_iqr;
        float dm_pitch;      // pitch with dm on
        float pitch;         // revised estimate
        float initial_pitch; // guess at pitch
        STATS gap_stats = new STATS(0, maxwidth - 1);
        // centre-centre
        STATS pitch_stats = new STATS(0, maxwidth - 1);

        row.fixed_pitch = 0.0f;
        initial_pitch = row.fp_space;
        if (initial_pitch > row.xheight * (1 + vars.words_default_fixed_limit.Value))
        {
            initial_pitch = row.xheight; // keep pitch decent
        }
        non_space = row.fp_nonsp;
        if (non_space > initial_pitch)
        {
            non_space = initial_pitch;
        }
        min_space = (initial_pitch + non_space) / 2;

        if (!count_pitch_stats(row, gap_stats, pitch_stats, initial_pitch, min_space, true, false, dm_gap))
        {
            dm_gap_iqr = 0.0001f;
            dm_pitch_iqr = maxwidth * 2.0f;
            dm_pitch = initial_pitch;
        }
        else
        {
            dm_gap_iqr = (float)(gap_stats.ile(0.75) - gap_stats.ile(0.25));
            dm_pitch_iqr = (float)(pitch_stats.ile(0.75) - pitch_stats.ile(0.25));
            dm_pitch = (float)pitch_stats.ile(0.5);
        }
        gap_stats.clear();
        pitch_stats.clear();
        if (!count_pitch_stats(row, gap_stats, pitch_stats, initial_pitch, min_space, true, false, 0))
        {
            gap_iqr = 0.0001f;
            pitch_iqr = maxwidth * 3.0f;
        }
        else
        {
            gap_iqr = (float)(gap_stats.ile(0.75) - gap_stats.ile(0.25));
            pitch_iqr = (float)(pitch_stats.ile(0.75) - pitch_stats.ile(0.25));
            initial_pitch = (float)pitch_stats.ile(0.5);
            if (min_space > initial_pitch &&
                count_pitch_stats(row, gap_stats, pitch_stats, initial_pitch, initial_pitch, true, false, 0))
            {
                min_space = initial_pitch;
                gap_iqr = (float)(gap_stats.ile(0.75) - gap_stats.ile(0.25));
                pitch_iqr = (float)(pitch_stats.ile(0.75) - pitch_stats.ile(0.25));
                initial_pitch = (float)pitch_stats.ile(0.5);
            }
        }
        if (pitch_iqr > maxwidth && dm_pitch_iqr > maxwidth)
        {
            row.pitch_decision = PITCH_TYPE.PITCH_DUNNO;
            return false; // insufficient data
        }
        if (pitch_iqr * dm_gap_iqr <= dm_pitch_iqr * gap_iqr)
        {
            gap_iqr = (float)(gap_stats.ile(0.75) - gap_stats.ile(0.25));
            pitch_iqr = (float)(pitch_stats.ile(0.75) - pitch_stats.ile(0.25));
            pitch = (float)pitch_stats.ile(0.5);
            used_dm_model = false;
        }
        else
        {
            gap_iqr = dm_gap_iqr;
            pitch_iqr = dm_pitch_iqr;
            pitch = dm_pitch;
            used_dm_model = true;
        }
        if (pitch_iqr < gap_iqr * vars.textord_fpiqr_ratio.Value &&
            pitch_iqr < block.xheight * vars.textord_max_pitch_iqr.Value &&
            pitch < block.xheight * vars.textord_words_default_maxspace.Value)
        {
            row.pitch_decision = PITCH_TYPE.PITCH_MAYBE_FIXED;
        }
        else
        {
            row.pitch_decision = PITCH_TYPE.PITCH_MAYBE_PROP;
        }
        row.fixed_pitch = pitch;
        row.kern_size = (float)gap_stats.ile(0.5);
        row.min_space = (int)(row.fixed_pitch + non_space) / 2;
        if (row.min_space > row.fixed_pitch)
        {
            row.min_space = (int)row.fixed_pitch;
        }
        row.max_nonspace = row.min_space;
        row.space_size = row.fixed_pitch;
        row.space_threshold = (row.max_nonspace + row.min_space) / 2;
        row.used_dm_model = used_dm_model;
        return true;
    }

    // topitch.cpp: fixed_pitch_row.
    // Check to see if this row could be fixed pitch using the given spacings.
    // Blobs with gaps smaller than the lower threshold are assumed to be one.
    // The larger threshold is the word gap threshold.
    internal bool fixed_pitch_row(TO_ROW row,        // row to do
                                  BLOCK? block,
                                  int block_index)   // block_number
    {
        short mid_cuts = 0;  // no of cheap cuts
        float non_space;     // gap size
        float pitch_sd;      // error on pitch
        float sp_sd = 0.0f;  // space sd

        non_space = row.fp_nonsp;
        if (non_space > row.fixed_pitch)
        {
            non_space = row.fixed_pitch;
        }
        POLY_BLOCK? pb = block != null ? block.pdblk.poly_block() : null;
        if (textord_all_prop.Value || (pb != null && !pb.IsText()))
        {
            // Set the decision to definitely proportional.
            pitch_sd = (float)(vars.textord_words_def_prop.Value * row.fixed_pitch);
            row.pitch_decision = PITCH_TYPE.PITCH_DEF_PROP;
        }
        else
        {
            pitch_sd = tune_row_pitch(row, row.projection, row.projection_left, row.projection_right,
                                      (row.fixed_pitch + non_space * 3) / 4, ref row.fixed_pitch, ref sp_sd,
                                      ref mid_cuts, row.char_cells, block_index == vars.textord_debug_block.Value);
            if (pitch_sd < vars.textord_words_pitchsd_threshold.Value * row.fixed_pitch &&
                ((pitsync_linear_version.Value & 3) < 3 ||
                 ((pitsync_linear_version.Value & 3) >= 3 &&
                  (row.used_dm_model || sp_sd > 20 || (pitch_sd == 0 && sp_sd > 10)))))
            {
                if (pitch_sd < vars.textord_words_def_fixed.Value * row.fixed_pitch && !row.all_caps &&
                    ((pitsync_linear_version.Value & 3) < 3 || sp_sd > 20))
                {
                    row.pitch_decision = PITCH_TYPE.PITCH_DEF_FIXED;
                }
                else
                {
                    row.pitch_decision = PITCH_TYPE.PITCH_MAYBE_FIXED;
                }
            }
            else if ((pitsync_linear_version.Value & 3) < 3 || sp_sd > 20 || mid_cuts > 0 ||
                     pitch_sd >= vars.textord_words_pitchsd_threshold.Value * row.fixed_pitch)
            {
                if (pitch_sd < vars.textord_words_def_prop.Value * row.fixed_pitch)
                {
                    row.pitch_decision = PITCH_TYPE.PITCH_MAYBE_PROP;
                }
                else
                {
                    row.pitch_decision = PITCH_TYPE.PITCH_DEF_PROP;
                }
            }
            else
            {
                row.pitch_decision = PITCH_TYPE.PITCH_DUNNO;
            }
        }
        return true;
    }

    // topitch.cpp: count_pitch_stats.
    // Count up the gap and pitch stats on the block to see if it is fixed pitch.
    // Blobs with gaps smaller than the lower threshold are assumed to be one.
    // The larger threshold is the word gap threshold.
    // The return value indicates whether there were any decent values to use.
    internal bool count_pitch_stats(TO_ROW row,          // row to do
                                    STATS gap_stats,     // blob gaps
                                    STATS pitch_stats,   // centre-centre stats
                                    float initial_pitch, // guess at pitch
                                    float min_space,     // estimate space size
                                    bool ignore_outsize, // discard big objects
                                    bool split_outsize,  // split big objects
                                    int dm_gap)          // ignorable gaps
    {
        bool prev_valid;     // not word broken
        BLOBNBOX blob;       // current blob
        // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        int prev_right;      // end of prev blob
        int prev_centre;     // centre of previous blob
        int x_centre;        // centre of this blob
        int blob_width;      // width of blob
        int width_units;     // no of widths in blob
        float width;         // blob width
        TBOX blob_box;       // bounding box
        TBOX joined_box;     // of super blob

        gap_stats.clear();
        pitch_stats.clear();
        if (blob_it.Empty())
        {
            return false;
        }
        prev_valid = false;
        prev_centre = 0;
        prev_right = 0; // stop compiler warning
        joined_box = blob_it.Data().bounding_box();
        do
        {
            blob_it.Forward();
            blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                blob_box = blob.bounding_box();
                if ((blob_box.left() - joined_box.right() < dm_gap && !blob_it.AtFirst()) ||
                    blob.cblob() == null)
                {
                    joined_box += blob_box; // merge blobs
                }
                else
                {
                    blob_width = joined_box.width();
                    if (split_outsize)
                    {
                        width_units = (int)Math.Floor((float)blob_width / initial_pitch + 0.5);
                        if (width_units < 1)
                        {
                            width_units = 1;
                        }
                        width_units--;
                    }
                    else if (ignore_outsize)
                    {
                        width = (float)blob_width / initial_pitch;
                        width_units = width < 1 + vars.words_default_fixed_limit.Value &&
                                      width > 1 - vars.words_default_fixed_limit.Value
                                          ? 0
                                          : -1;
                    }
                    else
                    {
                        width_units = 0; // everything in
                    }
                    x_centre = (int)(joined_box.left() + (blob_width - width_units * initial_pitch) / 2);
                    if (prev_valid && width_units >= 0)
                    {
                        gap_stats.add(joined_box.left() - prev_right, 1);
                        pitch_stats.add(x_centre - prev_centre, 1);
                    }
                    prev_centre = (int)(x_centre + width_units * initial_pitch);
                    prev_right = joined_box.right();
                    prev_valid = blob_box.left() - joined_box.right() < min_space;
                    prev_valid = prev_valid && width_units >= 0;
                    joined_box = blob_box;
                }
            }
        }
        while (!blob_it.AtFirst());
        return gap_stats.get_total() >= 3;
    }

    // topitch.cpp: tune_row_pitch.
    // Use a dp algorithm to fit the character cells and return the sd of
    // the cell size over the row.
    internal float tune_row_pitch(TO_ROW row,                // row to do
                                  STATS projection,          // vertical projection
                                  int projection_left,       // edge of projection
                                  int projection_right,      // edge of projection
                                  float space_size,          // size of blank
                                  ref float initial_pitch,   // guess at pitch
                                  ref float best_sp_sd,      // space sd
                                  ref short best_mid_cuts,   // no of cheap cuts
                                  ICOORDELT_LIST best_cells, // row cells
                                  bool testing_on)           // individual words
    {
        int pitch_delta;                    // offset pitch
        short mid_cuts = 0;                 // cheap cuts
        float pitch_sd;                     // current sd
        float best_sd;                      // best result
        float best_pitch;                   // pitch for best result
        float initial_sd;                   // starting error
        float sp_sd = 0.0f;                 // space sd
        ICOORDELT_LIST test_cells = new ICOORDELT_LIST(); // row cells
        ICOORDELT_IT best_it = new ICOORDELT_IT();        // start of best list

        if (textord_fast_pitch_test.Value)
        {
            return tune_row_pitch2(row, projection, projection_left, projection_right, space_size,
                                   ref initial_pitch, ref best_sp_sd,
                                   // space sd
                                   ref best_mid_cuts, best_cells, testing_on);
        }
        if (textord_disable_pitch_test.Value)
        {
            best_sp_sd = initial_pitch;
            return initial_pitch;
        }
        initial_sd = compute_pitch_sd(row, projection, projection_left, projection_right, space_size,
                                      initial_pitch, ref best_sp_sd, ref best_mid_cuts, best_cells, testing_on);
        best_sd = initial_sd;
        best_pitch = initial_pitch;
        for (pitch_delta = 1; pitch_delta <= vars.textord_pitch_range.Value; pitch_delta++)
        {
            pitch_sd = compute_pitch_sd(row, projection, projection_left, projection_right, space_size,
                                        initial_pitch + pitch_delta, ref sp_sd, ref mid_cuts, test_cells,
                                        testing_on);
            if (pitch_sd < best_sd)
            {
                best_sd = pitch_sd;
                best_mid_cuts = mid_cuts;
                best_sp_sd = sp_sd;
                best_pitch = initial_pitch + pitch_delta;
                best_cells.Clear();
                best_it.SetToList(best_cells);
                best_it.AddListAfter(test_cells);
            }
            else
            {
                test_cells.Clear();
            }
            if (pitch_sd > initial_sd)
            {
                break; // getting worse
            }
        }
        for (pitch_delta = 1; pitch_delta <= vars.textord_pitch_range.Value; pitch_delta++)
        {
            pitch_sd = compute_pitch_sd(row, projection, projection_left, projection_right, space_size,
                                        initial_pitch - pitch_delta, ref sp_sd, ref mid_cuts, test_cells,
                                        testing_on);
            if (pitch_sd < best_sd)
            {
                best_sd = pitch_sd;
                best_mid_cuts = mid_cuts;
                best_sp_sd = sp_sd;
                best_pitch = initial_pitch - pitch_delta;
                best_cells.Clear();
                best_it.SetToList(best_cells);
                best_it.AddListAfter(test_cells);
            }
            else
            {
                test_cells.Clear();
            }
            if (pitch_sd > initial_sd)
            {
                break;
            }
        }
        initial_pitch = best_pitch;

        return best_sd;
    }

    // topitch.cpp: tune_row_pitch2.
    // Use a dp algorithm to fit the character cells and return the sd of
    // the cell size over the row.
    internal float tune_row_pitch2(TO_ROW row,                // row to do
                                   STATS projection,          // vertical projection
                                   int projection_left,       // edge of projection
                                   int projection_right,      // edge of projection
                                   float space_size,          // size of blank
                                   ref float initial_pitch,   // guess at pitch
                                   ref float best_sp_sd,      // space sd
                                   ref short best_mid_cuts,   // no of cheap cuts
                                   ICOORDELT_LIST best_cells, // row cells
                                   bool testing_on)           // individual words
    {
        int pitch_delta;      // offset pitch
        int pixel;            // pixel coord
        short best_pixel;     // pixel coord
        short best_delta;     // best pitch
        short best_pitch;     // best pitch
        short start;          // of good range
        short end;            // of good range
        int best_count;       // lowest sum
        float best_sd;        // best result

        best_sp_sd = initial_pitch;

        best_pitch = (short)(int)initial_pitch;
        if (textord_disable_pitch_test.Value || best_pitch <= vars.textord_pitch_range.Value)
        {
            return initial_pitch;
        }
        STATS[] sum_proj = new STATS[vars.textord_pitch_range.Value * 2 + 1]; // summed projection
        for (int i = 0; i < sum_proj.Length; i++)
        {
            sum_proj[i] = new STATS();
        }

        for (pitch_delta = -vars.textord_pitch_range.Value; pitch_delta <= vars.textord_pitch_range.Value;
             pitch_delta++)
        {
            sum_proj[vars.textord_pitch_range.Value + pitch_delta].set_range(0, best_pitch + pitch_delta);
        }
        for (pixel = projection_left; pixel <= projection_right; pixel++)
        {
            for (pitch_delta = -vars.textord_pitch_range.Value; pitch_delta <= vars.textord_pitch_range.Value;
                 pitch_delta++)
            {
                sum_proj[vars.textord_pitch_range.Value + pitch_delta].add(
                    (pixel - projection_left) % (best_pitch + pitch_delta), projection.pile_count(pixel));
            }
        }
        best_count = sum_proj[vars.textord_pitch_range.Value].pile_count(0);
        best_delta = 0;
        best_pixel = 0;
        for (pitch_delta = -vars.textord_pitch_range.Value; pitch_delta <= vars.textord_pitch_range.Value;
             pitch_delta++)
        {
            for (pixel = 0; pixel < best_pitch + pitch_delta; pixel++)
            {
                if (sum_proj[vars.textord_pitch_range.Value + pitch_delta].pile_count(pixel) < best_count)
                {
                    best_count = sum_proj[vars.textord_pitch_range.Value + pitch_delta].pile_count(pixel);
                    best_delta = (short)pitch_delta;
                    best_pixel = (short)pixel;
                }
            }
        }
        best_pitch += best_delta;
        initial_pitch = best_pitch;
        best_count++;
        best_count += best_count;
        for (start = (short)(best_pixel - 2);
             start > best_pixel - best_pitch &&
             sum_proj[vars.textord_pitch_range.Value + best_delta].pile_count(start % best_pitch) <= best_count;
             start--)
        {
        }
        for (end = (short)(best_pixel + 2);
             end < best_pixel + best_pitch &&
             sum_proj[vars.textord_pitch_range.Value + best_delta].pile_count(end % best_pitch) <= best_count;
             end++)
        {
        }

        best_sd = compute_pitch_sd(row, projection, projection_left, projection_right, space_size,
                                   initial_pitch, ref best_sp_sd, ref best_mid_cuts, best_cells, testing_on,
                                   start, end);

        return best_sd;
    }

    // topitch.cpp: compute_pitch_sd.
    // Use a dp algorithm to fit the character cells and return the sd of
    // the cell size over the row.
    internal float compute_pitch_sd(TO_ROW row,                // row to do
                                    STATS projection,          // vertical projection
                                    int projection_left,       // edge
                                    int projection_right,      // edge
                                    float space_size,          // size of blank
                                    float initial_pitch,       // guess at pitch
                                    ref float sp_sd,           // space sd
                                    ref short mid_cuts,        // no of free cuts
                                    ICOORDELT_LIST row_cells,  // list of chop pts
                                    bool testing_on,           // individual words
                                    short start = 0,           // start of good range
                                    short end = 0)             // end of good range
    {
        short occupation;           // no of cells in word.
        // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        BLOBNBOX_IT start_it;       // start of word
        short blob_count;           // no of blobs
        TBOX blob_box;              // bounding box
        TBOX prev_box;              // of super blob
        int prev_right;             // of word sync
        int scale_factor;           // on scores for big words
        int sp_count;               // spaces
        FPSEGPT_LIST seg_list = new FPSEGPT_LIST(); // char cells
        FPSEGPT_IT seg_it;          // iterator
        short segpos;               // position of segment
        short cellpos;              // previous cell boundary
        // iterator
        ICOORDELT_IT cell_it = new ICOORDELT_IT(row_cells);
        ICOORDELT cell;             // new cell
        double sqsum;               // sum of squares
        double spsum;               // of spaces
        double sp_var;              // space error
        double word_sync;           // result for word
        int total_count;            // total blobs

        if ((pitsync_linear_version.Value & 3) > 1)
        {
            word_sync = compute_pitch_sd2(row, projection, projection_left, projection_right, initial_pitch,
                                          out occupation, ref mid_cuts, row_cells, testing_on, start, end);
            sp_sd = occupation;
            return (float)word_sync;
        }
        // check_pitch_sync(2) clamp their copy of the pitch, but the cell filling
        // loop below steps by initial_pitch and never advances for a pitch below 1.
        if (initial_pitch < 3)
        {
            initial_pitch = 3; // nothing ludicrous
        }
        mid_cuts = 0;
        cellpos = 0;
        total_count = 0;
        sqsum = 0;
        sp_count = 0;
        spsum = 0;
        prev_right = -1;
        if (blob_it.Empty())
        {
            return space_size * 10;
        }
        start_it = new BLOBNBOX_IT(blob_it);
        blob_count = 0;
        blob_box = BlobBoxFunctions.box_next(blob_it); // first blob
        blob_it.MarkCyclePt();
        do
        {
            for (; blob_count > 0; blob_count--)
            {
                BlobBoxFunctions.box_next(start_it);
            }
            do
            {
                prev_box = blob_box;
                blob_count++;
                blob_box = BlobBoxFunctions.box_next(blob_it);
            }
            while (!blob_it.CycledList() && blob_box.left() - prev_box.right() < space_size);
            if ((pitsync_linear_version.Value & 3) != 0)
            {
                word_sync = pithsync.check_pitch_sync2(start_it, blob_count, (short)initial_pitch, 2,
                                                       projection, projection_left, projection_right,
                                                       (float)(row.xheight * textord_projection_scale.Value),
                                                       out occupation, seg_list, start, end);
            }
            else
            {
                word_sync = pitsync1.check_pitch_sync(start_it, blob_count, (short)initial_pitch, 2,
                                                      projection, seg_list);
            }
            seg_it = new FPSEGPT_IT(seg_list);
            if (prev_right >= 0)
            {
                sp_var = seg_it.Data().position() - prev_right;
                sp_var -= Math.Floor(sp_var / initial_pitch + 0.5) * initial_pitch;
                sp_var *= sp_var;
                spsum += sp_var;
                sp_count++;
            }
            for (seg_it.MarkCyclePt(); !seg_it.CycledList(); seg_it.Forward())
            {
                // cuts may lie up to a pitch outside the image
                segpos = (short)Helpers.ClipToRange<int>(seg_it.Data().position(), short.MinValue, short.MaxValue);
                if (cell_it.Empty() || segpos > cellpos + initial_pitch / 2)
                {
                    // big gap
                    while (!cell_it.Empty() && segpos > cellpos + initial_pitch * 3 / 2)
                    {
                        cell = new ICOORDELT((short)(cellpos + (short)initial_pitch), 0);
                        cell_it.AddAfterThenMove(cell);
                        cellpos += (short)initial_pitch;
                    }
                    // make new one
                    cell = new ICOORDELT(segpos, 0);
                    cell_it.AddAfterThenMove(cell);
                    cellpos = segpos;
                }
                else if (segpos > cellpos - initial_pitch / 2)
                {
                    cell = cell_it.Data();
                    // average positions
                    cell.set_x((short)((cellpos + segpos) / 2));
                    cellpos = cell.x();
                }
            }
            seg_it.MoveToLast();
            prev_right = seg_it.Data().position();
            if (vars.textord_pitch_scalebigwords.Value)
            {
                scale_factor = (seg_list.Length() - 2) / 2;
                if (scale_factor < 1)
                {
                    scale_factor = 1;
                }
            }
            else
            {
                scale_factor = 1;
            }
            sqsum += word_sync * scale_factor;
            total_count += (seg_list.Length() - 1) * scale_factor;
            seg_list.Clear();
        }
        while (!blob_it.CycledList());
        sp_sd = (float)(sp_count > 0 ? Math.Sqrt(spsum / sp_count) : 0);
        return (float)(total_count > 0 ? Math.Sqrt(sqsum / total_count) : space_size * 10);
    }

    // topitch.cpp: compute_pitch_sd2.
    // Use a dp algorithm to fit the character cells and return the sd of
    // the cell size over the row.
    internal float compute_pitch_sd2(TO_ROW row,                // row to do
                                     STATS projection,          // vertical projection
                                     int projection_left,       // edge
                                     int projection_right,      // edge
                                     float initial_pitch,       // guess at pitch
                                     out short occupation,      // no of occupied cells
                                     ref short mid_cuts,        // no of free cuts
                                     ICOORDELT_LIST row_cells,  // list of chop pts
                                     bool testing_on,           // individual words
                                     short start,               // start of good range
                                     short end)                 // end of good range
    {
        // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        short blob_count;           // no of blobs
        TBOX blob_box;              // bounding box
        FPSEGPT_LIST seg_list = new FPSEGPT_LIST(); // char cells
        FPSEGPT_IT seg_it;          // iterator
        short segpos;               // position of segment
        // iterator
        ICOORDELT_IT cell_it = new ICOORDELT_IT(row_cells);
        ICOORDELT cell;             // new cell
        double word_sync;           // result for word

        mid_cuts = 0;
        if (blob_it.Empty())
        {
            occupation = 0;
            return initial_pitch * 10;
        }
        blob_count = 0;
        blob_it.MarkCyclePt();
        do
        {
            // first blob
            blob_box = BlobBoxFunctions.box_next(blob_it);
            blob_count++;
        }
        while (!blob_it.CycledList());
        word_sync = pithsync.check_pitch_sync2(blob_it, blob_count, (short)initial_pitch, 2, projection,
                                               projection_left, projection_right,
                                               (float)(row.xheight * textord_projection_scale.Value),
                                               out occupation, seg_list, start, end);
        seg_it = new FPSEGPT_IT(seg_list);
        for (seg_it.MarkCyclePt(); !seg_it.CycledList(); seg_it.Forward())
        {
            // cuts may lie up to a pitch outside the image
            segpos = (short)Helpers.ClipToRange<int>(seg_it.Data().position(), short.MinValue, short.MaxValue);
            // make new one
            cell = new ICOORDELT(segpos, 0);
            cell_it.AddAfterThenMove(cell);
            if (seg_it.AtLast())
            {
                mid_cuts = seg_it.Data().cheap_cuts();
            }
        }
        seg_list.Clear();
        return (float)(occupation > 0 ? Math.Sqrt(word_sync / occupation) : initial_pitch * 10);
    }

    // topitch.cpp: find_repeated_chars.
    // Extract marked leader blobs and put them
    // into words in advance of fixed pitch checking and word generation.
    internal void find_repeated_chars(TO_BLOCK block) // Block to search.
    {
        POLY_BLOCK? pb = block.block!.pdblk.poly_block();
        if (pb != null && !pb.IsText())
        {
            return; // Don't find repeated chars in non-text blocks.
        }

        TO_ROW row;
        BLOBNBOX_IT box_it = new BLOBNBOX_IT();
        BLOBNBOX_IT search_it; // forward search
        WERD word;             // new word
        int blobcount, repeated_set;

        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        if (row_it.Empty())
        {
            return; // empty block
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            box_it.SetToList(row.blob_list());
            if (box_it.Empty())
            {
                continue; // no blobs in this row
            }
            if (!row.rep_chars_marked())
            {
                Makerow.mark_repeated_chars(row);
            }
            if (row.num_repeated_sets() == 0)
            {
                continue; // nothing to do for this row
            }
            // new words
            WERD_IT word_it = new WERD_IT(row.rep_words);
            do
            {
                if (box_it.Data().repeated_set() != 0 && !box_it.Data().joined_to_prev())
                {
                    blobcount = 1;
                    repeated_set = box_it.Data().repeated_set();
                    search_it = new BLOBNBOX_IT(box_it);
                    search_it.Forward();
                    while (!search_it.AtFirst() && search_it.Data().repeated_set() == repeated_set)
                    {
                        blobcount++;
                        search_it.Forward();
                    }
                    // After the call to make_real_word() all the blobs from this
                    // repeated set will be removed from the blob list. box_it will be
                    // set to point to the blob after the end of the extracted sequence.
                    word = Wordseg.make_real_word(box_it, blobcount, box_it.AtFirst(), 1);
                    if (!(box_it.Empty() || !box_it.Data().joined_to_prev()))
                    {
                        throw new TessErrorException(
                            "find_repeated_chars: ASSERT_HOST(box_it.empty() || !box_it.data()->joined_to_prev()) failed.");
                    }
                    word.set_flag(WERD_FLAGS.W_REP_CHAR, true);
                    word.set_flag(WERD_FLAGS.W_DONT_CHOP, true);
                    word_it.AddAfterThenMove(word);
                }
                else
                {
                    box_it.Forward();
                }
            }
            while (!box_it.AtFirst());
        }
    }
}
