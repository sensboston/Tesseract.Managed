// Port of Tesseract 5.5.5 src/textord/wordseg.h and wordseg.cpp: the segmentation of the blobs of
// the rows of a block into words (make_single_word, make_words, set_row_spaces, row_words,
// row_words2, make_real_words, make_rep_words, make_real_word).
//
// Not ported:
// - The tprintf output and the testpt / testing_row bookkeeping that only feeds it (testing_on
//   and textord_show_initial_words), the plot_word_decisions drawing (compiled out with
//   GRAPHICS_DISABLED), and the block / row disagreement check of row_words that only prints.
// The fixed-pitch stages are ported: compute_fixed_pitch (topitch.cpp, M3.11), fixed_pitch_words
// (fpchop.cpp, M3.12; its chop helpers are shared with underline restoration through FpChop.cs),
// and compute_fixed_pitch_cjk (cjkpitch.cpp, M3.14). The debug-only portions of upstream
// wordseg.cpp are excluded.
// Everything else is ported, including set_row_spaces, row_words, row_words2 and make_rep_words,
// which the proportional path of the corpus pages does not run.
//
// Notes on fidelity:
// - textord_force_make_prop_words and textord_chopper_test are file-scope parameters upstream;
//   they and the Tovars parameters are found in the global registry of the engine.
// - The expression types follow C++: float members times double parameters are double
//   expressions narrowed on assignment, int16_t values are short, a float cast to uint8_t goes
//   through int like the native conversion.
// - make_real_words keeps real_row outside the loop like upstream: a row without blobs and
//   without repeated words adds the previous row again.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using ROW_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>.Iterator;
using ROW_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using TO_ROW_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;

namespace Tesseract.Textord;

/// <summary>The word segmentation of textord (wordseg.h, wordseg.cpp).</summary>
internal sealed class Wordseg
{
    // wordseg.cpp: BLOCK_STATS_CLUSTERS.
    private const int BLOCK_STATS_CLUSTERS = 10;

    // wordseg.cpp: textord_force_make_prop_words and textord_chopper_test.
    internal readonly BoolParam textord_force_make_prop_words;
    internal readonly BoolParam textord_chopper_test;

    // fpchop.cpp: textord_fp_chop_error.
    internal readonly IntParam textord_fp_chop_error;

    // cjkpitch.cpp: textord_space_size_is_variable (read by compute_fixed_pitch_cjk).
    internal readonly BoolParam textord_space_size_is_variable;

    private readonly Tovars tovars_;
    internal readonly TopPitch topitch_;

    internal Wordseg(ParamsVectors globalParams)
    {
        textord_force_make_prop_words = ParamsLookup.FindBool(globalParams, "textord_force_make_prop_words");
        textord_chopper_test = ParamsLookup.FindBool(globalParams, "textord_chopper_test");
        textord_fp_chop_error = ParamsLookup.FindInt(globalParams, "textord_fp_chop_error");
        textord_space_size_is_variable = ParamsLookup.FindBool(globalParams, "textord_space_size_is_variable");
        tovars_ = new Tovars(globalParams);
        topitch_ = new TopPitch(globalParams);
    }

    // A call site of a stage that is ported by a later task: it always throws. The method is not
    // marked as throwing for the compiler, so the code after the call is still compiled and kept
    // for the day the stage exists.
    private static void NotYetPorted(string stage)
    {
        throw new NotImplementedException(stage);
    }

    // wordseg.cpp: make_single_word.
    // For each row, arrange the blobs into one word. There is no fixed pitch detection.
    internal static void make_single_word(bool one_blob, TO_ROW_LIST rows, ROW_LIST real_rows)
    {
        TO_ROW_IT to_row_it = new TO_ROW_IT(rows);
        ROW_IT row_it = new ROW_IT(real_rows);
        for (to_row_it.MarkCyclePt(); !to_row_it.CycledList(); to_row_it.Forward())
        {
            TO_ROW row = to_row_it.Data();
            // The blobs have to come out of the BLOBNBOX into the C_BLOB_LIST ready
            // to create the word.
            C_BLOB_LIST cblobs = new C_BLOB_LIST();
            C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs);
            BLOBNBOX_IT box_it = new BLOBNBOX_IT(row.blob_list());
            for (; !box_it.Empty(); box_it.Forward())
            {
                BLOBNBOX bblob = box_it.Extract()!;
                if (bblob.joined_to_prev() || (one_blob && !cblob_it.Empty()))
                {
                    C_BLOB? cblob = bblob.remove_cblob();
                    if (cblob != null)
                    {
                        C_OUTLINE_IT cout_it = new C_OUTLINE_IT(cblob_it.Data().out_list());
                        cout_it.MoveToLast();
                        cout_it.AddListAfter(cblob.out_list());
                    }
                }
                else
                {
                    C_BLOB? cblob = bblob.remove_cblob();
                    if (cblob != null)
                    {
                        cblob_it.AddAfterThenMove(cblob);
                    }
                }
            }
            // Convert the TO_ROW to a ROW.
            ROW real_row = new ROW(row, (short)row.kern_size, (short)row.space_size);
            WERD_IT word_it = new WERD_IT(real_row.word_list());
            WERD word = new WERD(cblobs, 0, null);
            word.set_flag(WERD_FLAGS.W_BOL, true);
            word.set_flag(WERD_FLAGS.W_EOL, true);
            word.set_flag(WERD_FLAGS.W_DONT_CHOP, one_blob);
            word_it.AddAfterThenMove(word);
            real_row.recalc_bounding_box();
            row_it.AddAfterThenMove(real_row);
        }
    }

    // wordseg.cpp: make_words.
    // Arrange the blobs into words.
    internal void make_words(Textord textord,
                             ICOORD page_tr,                 // top right
                             float gradient,                 // page skew
                             TO_BLOCK_LIST port_blocks)      // output list
    {
        TO_BLOCK_IT block_it;                                // iterator
        TO_BLOCK block;                                      // current block

        if (textord.use_cjk_fp_model())
        {
            // compute_fixed_pitch_cjk(page_tr, port_blocks) (textord/cjkpitch.cpp).
            CjkPitch.compute_fixed_pitch_cjk(page_tr, port_blocks, textord_space_size_is_variable.Value);
        }
        else
        {
            // compute_fixed_pitch(page_tr, port_blocks, gradient, !bool(textord_test_landscape))
            // (textord/topitch.cpp).
            topitch_.compute_fixed_pitch(page_tr, port_blocks, gradient, !textord.textord_test_landscape.Value);
        }
        textord.to_spacing(port_blocks);
        block_it = new TO_BLOCK_IT(port_blocks);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            make_real_words(textord, block);
        }
    }

    // wordseg.cpp: set_row_spaces.
    // Set the min_space and max_nonspace members of the row so that the blobs can be arranged
    // into words.
    internal void set_row_spaces(TO_BLOCK block, // block to do
                                 bool testing_on) // correct orientation
    {
        TO_ROW row; // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        if (row_it.Empty())
        {
            return; // empty block
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (row.fixed_pitch == 0)
            {
                row.min_space = (int)Math.Ceiling(
                    row.pr_space - (row.pr_space - row.pr_nonsp) * tovars_.textord_words_definite_spread.Value);
                row.max_nonspace = (int)Math.Floor(
                    row.pr_nonsp + (row.pr_space - row.pr_nonsp) * tovars_.textord_words_definite_spread.Value);
                row.space_threshold = (row.max_nonspace + row.min_space) / 2;
                row.space_size = row.pr_space;
                row.kern_size = row.pr_nonsp;
            }
        }
    }

    // wordseg.cpp: row_words.
    // Compute the max nonspace and min space for the row.
    internal int row_words(TO_BLOCK block, // block it came from
                           TO_ROW row,     // row to operate on
                           int maxwidth,   // max expected space size
                           bool testing_on) // for debug
    {
        bool prev_valid;       // if decent size
        int prev_x;            // end of prev blob
        int cluster_count;     // no of clusters
        int gap_index;         // which cluster
        int smooth_factor;     // for smoothing stats
        BLOBNBOX blob;         // current blob
        float lower, upper;    // clustering parameters
        float[] gaps = new float[3]; // gap clusers
        TBOX blob_box;         // bounding box
                               // iterator
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        STATS gap_stats = new STATS(0, maxwidth - 1);
        STATS[] cluster_stats = new STATS[4]; // clusters
        for (int i = 0; i < cluster_stats.Length; i++)
        {
            cluster_stats[i] = new STATS();
        }

        smooth_factor = (int)(block.xheight * tovars_.textord_wordstats_smooth_factor.Value + 1.5);
        prev_valid = false;
        prev_x = -int.MaxValue;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            blob_box = blob.bounding_box();
            gap_stats.add(blob_box.width(), 1);
        }
        gap_stats.clear();
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                blob_box = blob.bounding_box();
                if (prev_valid && blob_box.left() - prev_x < maxwidth)
                {
                    gap_stats.add(blob_box.left() - prev_x, 1);
                }
                prev_valid = true;
                prev_x = blob_box.right();
            }
        }
        if (gap_stats.get_total() == 0)
        {
            row.min_space = 0; // no evidence
            row.max_nonspace = 0;
            return 0;
        }
        gap_stats.smooth(smooth_factor);
        lower = (float)(row.xheight * tovars_.textord_words_initial_lower.Value);
        upper = (float)(row.xheight * tovars_.textord_words_initial_upper.Value);
        cluster_count = gap_stats.cluster(lower, upper, (float)tovars_.textord_spacesize_ratioprop.Value, 3,
                                          cluster_stats);
        while (cluster_count < 2 && MathF.Ceiling(lower) < MathF.Floor(upper))
        {
            // shrink gap
            upper = (upper * 3 + lower) / 4;
            lower = (lower * 3 + upper) / 4;
            cluster_count = gap_stats.cluster(lower, upper, (float)tovars_.textord_spacesize_ratioprop.Value, 3,
                                              cluster_stats);
        }
        if (cluster_count < 2)
        {
            row.min_space = 0; // no evidence
            row.max_nonspace = 0;
            return 0;
        }
        for (gap_index = 0; gap_index < cluster_count; gap_index++)
        {
            gaps[gap_index] = (float)cluster_stats[gap_index + 1].ile(0.5);
        }
        // get medians
        if (cluster_count > 2)
        {
            lower = gaps[0];
            if (gaps[1] > lower)
            {
                upper = gaps[1]; // prefer most frequent
                if (upper < block.xheight * tovars_.textord_words_min_minspace.Value && gaps[2] > gaps[1])
                {
                    upper = gaps[2];
                }
            }
            else if (gaps[2] > lower && gaps[2] >= block.xheight * tovars_.textord_words_min_minspace.Value)
            {
                upper = gaps[2];
            }
            else if (lower >= block.xheight * tovars_.textord_words_min_minspace.Value)
            {
                upper = lower; // not nice
                lower = gaps[1];
            }
            else
            {
                row.min_space = 0; // no evidence
                row.max_nonspace = 0;
                return 0;
            }
        }
        else
        {
            if (gaps[1] < gaps[0])
            {
                lower = gaps[1];
                upper = gaps[0];
            }
            else
            {
                upper = gaps[1];
                lower = gaps[0];
            }
        }
        if (upper < block.xheight * tovars_.textord_words_min_minspace.Value)
        {
            row.min_space = 0; // no evidence
            row.max_nonspace = 0;
            return 0;
        }
        row.min_space =
            (int)Math.Ceiling(upper - (upper - lower) * tovars_.textord_words_definite_spread.Value);
        row.max_nonspace =
            (int)Math.Floor(lower + (upper - lower) * tovars_.textord_words_definite_spread.Value);
        row.space_threshold = (row.max_nonspace + row.min_space) / 2;
        row.space_size = upper;
        row.kern_size = lower;
        return cluster_stats[2].get_total();
    }

    // wordseg.cpp: row_words2.
    // Compute the max nonspace and min space for the row.
    internal int row_words2(TO_BLOCK block, // block it came from
                            TO_ROW row,     // row to operate on
                            int maxwidth,   // max expected space size
                            bool testing_on) // for debug
    {
        bool prev_valid;       // if decent size
        bool this_valid;       // current blob big enough
        int prev_x;            // end of prev blob
        int min_width;         // min interesting width
        int valid_count;       // good gaps
        int total_count;       // total gaps
        int cluster_count;     // no of clusters
        int prev_count;        // previous cluster_count
        int gap_index;         // which cluster
        int smooth_factor;     // for smoothing stats
        BLOBNBOX blob;         // current blob
        float lower, upper;    // clustering parameters
        TBOX blob_box;         // bounding box
                               // iterator
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        STATS gap_stats = new STATS(0, maxwidth - 1);
        // gap sizes
        float[] gaps = new float[BLOCK_STATS_CLUSTERS];
        STATS[] cluster_stats = new STATS[BLOCK_STATS_CLUSTERS + 1];
        for (int i = 0; i < cluster_stats.Length; i++)
        {
            cluster_stats[i] = new STATS();
        }
        // clusters

        smooth_factor = (int)(block.xheight * tovars_.textord_wordstats_smooth_factor.Value + 1.5);
        prev_valid = false;
        prev_x = -short.MaxValue;
        // min blob size
        min_width = (int)block.pr_space;
        total_count = 0;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                blob_box = blob.bounding_box();
                this_valid = blob_box.width() >= min_width;
                if (this_valid && prev_valid && blob_box.left() - prev_x < maxwidth)
                {
                    gap_stats.add(blob_box.left() - prev_x, 1);
                }
                total_count++; // count possibles
                prev_x = blob_box.right();
                prev_valid = this_valid;
            }
        }
        valid_count = gap_stats.get_total();
        if (valid_count < total_count * tovars_.textord_words_minlarge.Value)
        {
            gap_stats.clear();
            prev_x = -short.MaxValue;
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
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
            }
        }
        if (gap_stats.get_total() == 0)
        {
            row.min_space = 0; // no evidence
            row.max_nonspace = 0;
            return 0;
        }

        cluster_count = 0;
        lower = (float)(block.xheight * tovars_.words_initial_lower.Value);
        upper = (float)(block.xheight * tovars_.words_initial_upper.Value);
        gap_stats.smooth(smooth_factor);
        do
        {
            prev_count = cluster_count;
            cluster_count = gap_stats.cluster(lower, upper, (float)tovars_.textord_spacesize_ratioprop.Value,
                                              BLOCK_STATS_CLUSTERS, cluster_stats);
        }
        while (cluster_count > prev_count && cluster_count < BLOCK_STATS_CLUSTERS);
        if (cluster_count < 1)
        {
            row.min_space = 0;
            row.max_nonspace = 0;
            return 0;
        }
        for (gap_index = 0; gap_index < cluster_count; gap_index++)
        {
            gaps[gap_index] = (float)cluster_stats[gap_index + 1].ile(0.5);
        }
        // get medians

        // Try to find proportional non-space and space for row.
        for (gap_index = 0; gap_index < cluster_count && gaps[gap_index] > block.max_nonspace; gap_index++)
        {
        }
        if (gap_index < cluster_count)
        {
            lower = gaps[gap_index]; // most frequent below
        }
        else
        {
            lower = block.pr_nonsp;
        }
        for (gap_index = 0; gap_index < cluster_count && gaps[gap_index] <= block.max_nonspace; gap_index++)
        {
        }
        if (gap_index < cluster_count)
        {
            upper = gaps[gap_index]; // most frequent above
        }
        else
        {
            upper = block.pr_space;
        }
        row.min_space =
            (int)Math.Ceiling(upper - (upper - lower) * tovars_.textord_words_definite_spread.Value);
        row.max_nonspace =
            (int)Math.Floor(lower + (upper - lower) * tovars_.textord_words_definite_spread.Value);
        row.space_threshold = (row.max_nonspace + row.min_space) / 2;
        row.space_size = upper;
        row.kern_size = lower;
        return 1;
    }

    // wordseg.cpp: make_real_words.
    // Convert a TO_BLOCK to a BLOCK.
    internal void make_real_words(Textord textord,
                                  TO_BLOCK block) // block to do
    {
        TO_ROW row; // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        ROW? real_row = null; // output row
        ROW_IT real_row_it = new ROW_IT(block.block!.row_list());

        if (row_it.Empty())
        {
            return; // empty block
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (row.blob_list().Empty() && !row.rep_words.Empty())
            {
                real_row = make_rep_words(row, block);
            }
            else if (!row.blob_list().Empty())
            {
                // In a fixed pitch document, some lines may be detected as fixed pitch
                // while others don't, and will go through different path.
                // For non-space delimited language like CJK, fixed pitch chop always
                // leave the entire line as one word.  We can force consistent chopping
                // with force_make_prop_words flag.
                POLY_BLOCK? pb = block.block!.pdblk.poly_block();
                if (textord_chopper_test.Value)
                {
                    real_row = textord.make_blob_words(row);
                }
                else if (textord_force_make_prop_words.Value || (pb != null && !pb.IsText()) ||
                         row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP ||
                         row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)
                {
                    real_row = textord.make_prop_words(row);
                }
                else if (row.pitch_decision == PITCH_TYPE.PITCH_DEF_FIXED ||
                         row.pitch_decision == PITCH_TYPE.PITCH_CORR_FIXED)
                {
                    // real_row = fixed_pitch_words(row) (textord/fpchop.cpp).
                    real_row = FpChop.fixed_pitch_words(row, textord_fp_chop_error);
                }
                else
                {
                    throw new TessErrorException("make_real_words: ASSERT_HOST(false) failed.");
                }
            }
            if (real_row != null)
            {
                // put row in block
                real_row_it.AddAfterThenMove(real_row);
            }
        }
        block.block!.set_stats(block.fixed_pitch == 0, (short)block.kern_size, (short)block.space_size,
                               (short)block.fixed_pitch);
        block.block!.check_pitch();
    }

    // wordseg.cpp: make_rep_words.
    // Fabricate a real row from only the repeated blob words.
    // Get the xheight from the block as it may be more meaningful.
    internal static ROW? make_rep_words(TO_ROW row,    // row to convert
                                        TO_BLOCK block) // block it lives in
    {
        ROW real_row; // output row
        TBOX word_box; // bounding box
                       // iterator
        WERD_IT word_it = new WERD_IT(row.rep_words);

        if (word_it.Empty())
        {
            return null;
        }
        word_box = word_it.Data().bounding_box();
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            word_box += word_it.Data().bounding_box();
        }
        row.xheight = block.xheight;
        real_row = new ROW(row, (short)block.kern_size, (short)block.space_size);
        word_it.SetToList(real_row.word_list());
        // put words in row
        word_it.AddListAfter(row.rep_words);
        real_row.recalc_bounding_box();
        return real_row;
    }

    // wordseg.cpp: make_real_word.
    // Construct a WERD from a given number of adjacent entries in a list of BLOBNBOXs.
    internal static WERD make_real_word(BLOBNBOX_IT box_it, // iterator
                                        int blobcount,      // no of blobs to use
                                        bool bol,           // start of line
                                        byte blanks)        // no of blanks
    {
        C_OUTLINE_IT cout_it = new C_OUTLINE_IT();
        C_BLOB_LIST cblobs = new C_BLOB_LIST();
        C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs);

        for (int blobindex = 0; blobindex < blobcount; blobindex++)
        {
            BLOBNBOX bblob = box_it.Extract()!;
            if (bblob.joined_to_prev())
            {
                C_BLOB? cblob = bblob.remove_cblob();
                if (cblob != null)
                {
                    cout_it.SetToList(cblob_it.Data().out_list());
                    cout_it.MoveToLast();
                    cout_it.AddListAfter(cblob.out_list());
                }
            }
            else
            {
                C_BLOB? cblob = bblob.remove_cblob();
                if (cblob != null)
                {
                    cblob_it.AddAfterThenMove(cblob);
                }
            }
            box_it.Forward(); // next one
        }

        if (blanks < 1)
        {
            blanks = 1;
        }

        WERD word = new WERD(cblobs, blanks, null);

        if (bol)
        {
            word.set_flag(WERD_FLAGS.W_BOL, true);
        }
        if (box_it.AtFirst())
        {
            word.set_flag(WERD_FLAGS.W_EOL, true); // at end of line
        }

        return word;
    }
}
