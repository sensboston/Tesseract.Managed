// Port of Tesseract 5.5.5 src/textord/tospace.cpp: the word spacing thresholds of every row
// (to_spacing, block_spacing_stats, row_spacing_stats, old_to_method, isolated_row_stats,
// improve_row_threshold) and the making of the words of a proportional row (make_prop_words,
// make_blob_words, make_a_word_break and the blob measures it uses). They are members of the
// Textord class (textord.h), here in the partial class.
//
// Not ported:
// - The tprintf output controlled by tosp_debug_level, and the branches that only print.
// - mark_gap, the ScrollView drawing of the flipped gaps, and the plot_word_decisions /
//   reduced_box.plot drawing of textord_show_initial_words: compiled out with GRAPHICS_DISABLED.
// Everything else is ported.
//
// Notes on fidelity:
// - The expression types follow C++: float members times the double parameters are double
//   expressions narrowed on assignment, int16_t values are short and every int expression that
//   is assigned to one is narrowed, a float cast to uint8_t goes through int like the native
//   conversion, std::max / std::min of two floats are float.
// - BLOBNBOX_IT parameters that upstream takes by value are copied with Clone.
// - GAPMAP is created with the global registry of the engine (it reads the gapmap_* parameters).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;
using WERD_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>;

namespace Tesseract.Textord;

internal sealed partial class Textord
{
    // tospace.cpp: MAXSPACING. Max expected spacing in pix.
    private const int MAXSPACING = 128;

    private Wordseg? wordseg_;
    private DoubleParam? gapmap_big_gaps_;

    // The file-scope parameters and functions of wordseg.cpp, found in the registry of the engine.
    internal Wordseg wordseg
    {
        get
        {
            wordseg_ ??= new Wordseg(ccstruct_.Params.GlobalParams);
            return wordseg_;
        }
    }

    // gap_map.cpp: gapmap_big_gaps (read by ignore_big_gap).
    private DoubleParam gapmap_big_gaps
    {
        get
        {
            gapmap_big_gaps_ ??= ParamsLookup.FindDouble(ccstruct_.Params.GlobalParams, "gapmap_big_gaps");
            return gapmap_big_gaps_;
        }
    }

    // tospace.cpp: Textord::to_spacing.
    internal void to_spacing(TO_BLOCK_LIST blocks)
    {
        TO_BLOCK_IT block_it; // iterator
        TO_BLOCK block;       // current block;
        TO_ROW row;           // current row
        int block_index;      // block number
        int row_index;        // row number
        // estimated width of real spaces for whole block
        short block_space_gap_width;
        // estimated width of non space gaps for whole block
        short block_non_space_gap_width;
        bool old_text_ord_proportional; // old fixed/prop result

        block_it = new TO_BLOCK_IT(blocks);
        block_index = 1;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            GAPMAP gapmap = new GAPMAP(block, ccstruct_.Params.GlobalParams); // map of big vert gaps in blk
            block_spacing_stats(block, gapmap, out old_text_ord_proportional, out block_space_gap_width,
                                out block_non_space_gap_width);
            // Make sure relative values of block-level space and non-space gap
            // widths are reasonable. The ratio of 1:3 is also used in
            // block_spacing_stats, to correct the block_space_gap_width.
            // Useful for arabic and hindi, when the non-space gap width is
            // often over-estimated and should not be trusted. A similar ratio
            // is found in block_spacing_stats.
            if (tosp_old_to_method.Value && tosp_old_to_constrain_sp_kn.Value &&
                block_non_space_gap_width > block_space_gap_width / 3)
            {
                block_non_space_gap_width = (short)(block_space_gap_width / 3);
            }
            // row iterator
            TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
            row_index = 1;
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                if ((row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP) ||
                    (row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP))
                {
                    row_spacing_stats(row, gapmap, (short)block_index, (short)row_index, block_space_gap_width,
                                      block_non_space_gap_width);
                }
                row_index++;
            }
            block_index++;
        }
    }

    // tospace.cpp: Textord::block_spacing_stats.
    internal void block_spacing_stats(TO_BLOCK block, GAPMAP gapmap, out bool old_text_ord_proportional,
                                      out short block_space_gap_width,    // resulting estimate
                                      out short block_non_space_gap_width) // resulting estimate
    {
        TO_ROW row;          // current row
        BLOBNBOX_IT blob_it; // iterator

        STATS centre_to_centre_stats = new STATS(0, MAXSPACING - 1);
        // DEBUG USE ONLY
        STATS all_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS space_gap_stats = new STATS(0, MAXSPACING - 1);
        short minwidth = MAXSPACING; // narrowest blob
        TBOX blob_box;
        TBOX prev_blob_box;
        short centre_to_centre;
        short gap_width;
        float real_space_threshold;
        float iqr_centre_to_centre; // DEBUG USE ONLY
        float iqr_all_gap_stats;    // DEBUG USE ONLY
        int end_of_row;
        int row_length;

        // row iterator
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (!row.blob_list().Empty() &&
                (!tosp_only_use_prop_rows.Value || (row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP) ||
                 (row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)))
            {
                blob_it = new BLOBNBOX_IT(row.blob_list());
                blob_it.MarkCyclePt();
                end_of_row = blob_it.DataRelative(-1).bounding_box().right();
                if (tosp_use_pre_chopping.Value)
                {
                    blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                }
                else if (tosp_stats_use_xht_gaps.Value)
                {
                    blob_box = reduced_box_next(row, blob_it);
                }
                else
                {
                    blob_box = BlobBoxFunctions.box_next(blob_it);
                }
                row_length = end_of_row - blob_box.left();
                if (blob_box.width() < minwidth)
                {
                    minwidth = blob_box.width();
                }
                prev_blob_box = blob_box;
                while (!blob_it.CycledList())
                {
                    if (tosp_use_pre_chopping.Value)
                    {
                        blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                    }
                    else if (tosp_stats_use_xht_gaps.Value)
                    {
                        blob_box = reduced_box_next(row, blob_it);
                    }
                    else
                    {
                        blob_box = BlobBoxFunctions.box_next(blob_it);
                    }
                    if (blob_box.width() < minwidth)
                    {
                        minwidth = blob_box.width();
                    }
                    short left = prev_blob_box.right();
                    short right = blob_box.left();
                    gap_width = (short)(right - left);
                    if (!ignore_big_gap(row, row_length, gapmap, left, right))
                    {
                        all_gap_stats.add(gap_width, 1);

                        centre_to_centre = (short)((right + blob_box.right() - (prev_blob_box.left() + left)) / 2);
                        // DEBUG
                        centre_to_centre_stats.add(centre_to_centre, 1);
                        // DEBUG
                    }
                    prev_blob_box = blob_box;
                }
            }
        }

        // Inadequate samples
        if (all_gap_stats.get_total() <= 1)
        {
            block_non_space_gap_width = minwidth;
            block_space_gap_width = -1; // No est. space width
                                        // DEBUG
            old_text_ord_proportional = true;
        }
        else
        {
            /* For debug only ..... */
            iqr_centre_to_centre = (float)(centre_to_centre_stats.ile(0.75) - centre_to_centre_stats.ile(0.25));
            iqr_all_gap_stats = (float)(all_gap_stats.ile(0.75) - all_gap_stats.ile(0.25));
            old_text_ord_proportional = iqr_centre_to_centre * 2 > iqr_all_gap_stats;
            /* .......For debug only */

            // The median of the gaps is used as an estimate of the NON-SPACE gap width.
            // This RELIES on the assumption that there are more gaps WITHIN words than
            // BETWEEN words in a block
            //
            // Now try to estimate the width of a real space for all real spaces in the
            // block. Do this by using a crude threshold to ignore "narrow" gaps, then
            // find the median of the "wide" gaps and use this.
            block_non_space_gap_width = (short)Math.Floor(all_gap_stats.median());
            // median gap

            row_it.SetToList(block.get_rows());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                row = row_it.Data();
                if (!row.blob_list().Empty() &&
                    (!tosp_only_use_prop_rows.Value || (row.pitch_decision == PITCH_TYPE.PITCH_DEF_PROP) ||
                     (row.pitch_decision == PITCH_TYPE.PITCH_CORR_PROP)))
                {
                    real_space_threshold = (float)Math.Max(tosp_init_guess_kn_mult.Value * block_non_space_gap_width,
                                                           tosp_init_guess_xht_mult.Value * row.xheight);
                    blob_it = new BLOBNBOX_IT(row.blob_list());
                    blob_it.MarkCyclePt();
                    end_of_row = blob_it.DataRelative(-1).bounding_box().right();
                    if (tosp_use_pre_chopping.Value)
                    {
                        blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                    }
                    else if (tosp_stats_use_xht_gaps.Value)
                    {
                        blob_box = reduced_box_next(row, blob_it);
                    }
                    else
                    {
                        blob_box = BlobBoxFunctions.box_next(blob_it);
                    }
                    row_length = blob_box.left() - end_of_row;
                    prev_blob_box = blob_box;
                    while (!blob_it.CycledList())
                    {
                        if (tosp_use_pre_chopping.Value)
                        {
                            blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                        }
                        else if (tosp_stats_use_xht_gaps.Value)
                        {
                            blob_box = reduced_box_next(row, blob_it);
                        }
                        else
                        {
                            blob_box = BlobBoxFunctions.box_next(blob_it);
                        }
                        short left = prev_blob_box.right();
                        short right = blob_box.left();
                        gap_width = (short)(right - left);
                        if ((gap_width > real_space_threshold) &&
                            !ignore_big_gap(row, row_length, gapmap, left, right))
                        {
                            // If tosp_use_cert_spaces is enabled, the estimate of the space gap is
                            // restricted to obvious spaces - those wider than half the xht or
                            // those with wide blobs on both sides - i.e not things that are
                            // suspect 1's or punctuation that is sometimes widely spaced.
                            if (!tosp_block_use_cert_spaces.Value ||
                                (gap_width > tosp_fuzzy_space_factor2.Value * row.xheight) ||
                                ((gap_width > tosp_fuzzy_space_factor1.Value * row.xheight) &&
                                 (!tosp_narrow_blobs_not_cert.Value ||
                                  (!narrow_blob(row, prev_blob_box) && !narrow_blob(row, blob_box)))) ||
                                (wide_blob(row, prev_blob_box) && wide_blob(row, blob_box)))
                            {
                                space_gap_stats.add(gap_width, 1);
                            }
                        }
                        prev_blob_box = blob_box;
                    }
                }
            }
            // Inadequate samples
            if (space_gap_stats.get_total() <= 2)
            {
                block_space_gap_width = -1; // No est. space width
            }
            else
            {
                block_space_gap_width = Math.Max((short)Math.Floor(space_gap_stats.median()),
                                                 (short)(3 * block_non_space_gap_width));
            }
        }
    }

    // tospace.cpp: Textord::row_spacing_stats.
    // Set values for min_space, max_non_space based on row stats only
    // If failure - return 0 values.
    internal void row_spacing_stats(TO_ROW row, GAPMAP gapmap, short block_idx, short row_idx,
                                    short block_space_gap_width,    // estimate for block
                                    short block_non_space_gap_width) // estimate for block
    {
        // iterator
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        STATS all_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS cert_space_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS all_space_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS small_gap_stats = new STATS(0, MAXSPACING - 1);
        TBOX blob_box;
        TBOX prev_blob_box;
        short gap_width;
        short real_space_threshold = 0;
        short max = 0;
        short large_gap_count = 0;
        bool suspected_table;
        bool good_block_space_estimate = block_space_gap_width > 0;
        int end_of_row;
        int row_length = 0;
        float sane_space;
        int sane_threshold;

        /* Collect first pass stats for row */

        if (!good_block_space_estimate)
        {
            block_space_gap_width = (short)MathF.Floor(row.xheight / 2);
        }
        if (!row.blob_list().Empty())
        {
            if (tosp_threshold_bias1.Value > 0)
            {
                real_space_threshold =
                    (short)(block_non_space_gap_width +
                            (short)Math.Floor(0.5 + tosp_threshold_bias1.Value *
                                                        (block_space_gap_width - block_non_space_gap_width)));
            }
            else
            {
                real_space_threshold = // Old TO method
                    (short)((block_space_gap_width + block_non_space_gap_width) / 2);
            }
            blob_it.SetToList(row.blob_list());
            blob_it.MarkCyclePt();
            end_of_row = blob_it.DataRelative(-1).bounding_box().right();
            if (tosp_use_pre_chopping.Value)
            {
                blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
            }
            else if (tosp_stats_use_xht_gaps.Value)
            {
                blob_box = reduced_box_next(row, blob_it);
            }
            else
            {
                blob_box = BlobBoxFunctions.box_next(blob_it);
            }
            row_length = end_of_row - blob_box.left();
            prev_blob_box = blob_box;
            while (!blob_it.CycledList())
            {
                if (tosp_use_pre_chopping.Value)
                {
                    blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
                }
                else if (tosp_stats_use_xht_gaps.Value)
                {
                    blob_box = reduced_box_next(row, blob_it);
                }
                else
                {
                    blob_box = BlobBoxFunctions.box_next(blob_it);
                }
                short left = prev_blob_box.right();
                short right = blob_box.left();
                gap_width = (short)(right - left);
                if (ignore_big_gap(row, row_length, gapmap, left, right))
                {
                    large_gap_count++;
                }
                else
                {
                    if (gap_width >= real_space_threshold)
                    {
                        if (!tosp_row_use_cert_spaces.Value ||
                            (gap_width > tosp_fuzzy_space_factor2.Value * row.xheight) ||
                            ((gap_width > tosp_fuzzy_space_factor1.Value * row.xheight) &&
                             (!tosp_narrow_blobs_not_cert.Value ||
                              (!narrow_blob(row, prev_blob_box) && !narrow_blob(row, blob_box)))) ||
                            (wide_blob(row, prev_blob_box) && wide_blob(row, blob_box)))
                        {
                            cert_space_gap_stats.add(gap_width, 1);
                        }
                        all_space_gap_stats.add(gap_width, 1);
                    }
                    else
                    {
                        small_gap_stats.add(gap_width, 1);
                    }
                    all_gap_stats.add(gap_width, 1);
                }
                prev_blob_box = blob_box;
            }
        }
        suspected_table = (large_gap_count > 1) ||
                          ((large_gap_count > 0) && (all_gap_stats.get_total() <= tosp_few_samples.Value));

        /* Now determine row kern size, space size and threshold */

        if ((cert_space_gap_stats.get_total() >= tosp_enough_space_samples_for_median.Value) ||
            ((suspected_table || all_gap_stats.get_total() <= tosp_short_row.Value) &&
             cert_space_gap_stats.get_total() > 0))
        {
            old_to_method(row, all_gap_stats, cert_space_gap_stats, small_gap_stats, block_space_gap_width,
                          block_non_space_gap_width);
        }
        else
        {
            if (!tosp_recovery_isolated_row_stats.Value ||
                !isolated_row_stats(row, gapmap, all_gap_stats, suspected_table, block_idx, row_idx))
            {
                if (tosp_row_use_cert_spaces1.Value && good_block_space_estimate)
                {
                    // Use block default
                    row.space_size = block_space_gap_width;
                    if (all_gap_stats.get_total() > tosp_redo_kern_limit.Value)
                    {
                        row.kern_size = (float)all_gap_stats.median();
                    }
                    else
                    {
                        row.kern_size = block_non_space_gap_width;
                    }
                    row.space_threshold =
                        (int)Math.Floor((row.space_size + row.kern_size) / tosp_old_sp_kn_th_factor.Value);
                }
                else
                {
                    old_to_method(row, all_gap_stats, all_space_gap_stats, small_gap_stats, block_space_gap_width,
                                  block_non_space_gap_width);
                }
            }
        }

        if (tosp_improve_thresh.Value && !suspected_table)
        {
            improve_row_threshold(row, all_gap_stats);
        }

        /* Now lets try to be careful not to do anything silly with tables when we
are ignoring big gaps*/
        if (tosp_sanity_method.Value == 0)
        {
            if (suspected_table && (row.space_size < tosp_table_kn_sp_ratio.Value * row.kern_size))
            {
                row.space_threshold = (int)(tosp_table_kn_sp_ratio.Value * row.kern_size);
                row.space_size = Math.Max(row.space_threshold + 1.0f, row.xheight);
            }
        }
        else if (tosp_sanity_method.Value == 1)
        {
            sane_space = row.space_size;
            /* NEVER let space size get too close to kern size */
            if ((row.space_size < tosp_min_sane_kn_sp.Value * Math.Max(row.kern_size, 2.5f)) ||
                ((row.space_size - row.kern_size) < (tosp_silly_kn_sp_gap.Value * row.xheight)))
            {
                if (good_block_space_estimate &&
                    (block_space_gap_width >= tosp_min_sane_kn_sp.Value * row.kern_size))
                {
                    sane_space = block_space_gap_width;
                }
                else
                {
                    sane_space =
                        Math.Max((float)tosp_min_sane_kn_sp.Value * Math.Max(row.kern_size, 2.5f),
                                 row.xheight / 2.0f);
                }
                row.space_size = sane_space;
                row.space_threshold =
                    (int)Math.Floor((row.space_size + row.kern_size) / tosp_old_sp_kn_th_factor.Value);
            }
            /* NEVER let threshold get VERY far away from kern */
            sane_threshold = (int)Math.Floor(tosp_max_sane_kn_thresh.Value * Math.Max(row.kern_size, 2.5f));
            if (row.space_threshold > sane_threshold)
            {
                row.space_threshold = sane_threshold;
                if (row.space_size <= sane_threshold)
                {
                    row.space_size = row.space_threshold + 1.0f;
                }
            }
            /* Beware of tables - there may be NO spaces */
            if (suspected_table)
            {
                sane_space = (float)Math.Max(tosp_table_kn_sp_ratio.Value * row.kern_size,
                                             tosp_table_xht_sp_ratio.Value * row.xheight);
                sane_threshold = (int)MathF.Floor((sane_space + row.kern_size) / 2);

                if ((row.space_size < sane_space) || (row.space_threshold < sane_threshold))
                {
                    // the minimum sane value
                    row.space_threshold = (int)sane_space;
                    row.space_size = Math.Max(row.space_threshold + 1.0f, row.xheight);
                }
            }
        }

        /* Now lets try to put some error limits on the threshold */

        if (tosp_old_to_method.Value)
        {
            /* Old textord made a space if gap >= threshold */
            // NO FUZZY SPACES YET
            row.max_nonspace = row.space_threshold;
            // NO FUZZY SPACES       YET
            row.min_space = row.space_threshold + 1;
        }
        else
        {
            /* Any gap greater than 0.6 x-ht is bound to be a space (isn't it:-) */
            row.min_space =
                Math.Min((int)Math.Ceiling(tosp_fuzzy_space_factor.Value * row.xheight), (int)row.space_size);
            if (row.min_space <= row.space_threshold)
            {
                // Don't be silly
                row.min_space = row.space_threshold + 1;
            }
            // Lets try to guess the max certain kern gap by looking at the cluster of
            // kerns for the row. The row is proportional so the kerns should cluster
            // tightly at the bottom of the distribution. We also expect most gaps to be
            // kerns. Find the maximum of the kern piles between 0 and twice the kern
            // estimate. Piles before the first one with less than 1/10 the maximum
            // number of samples can be taken as certain kerns.
            //
            //   Of course, there are some cases where the kern peak and space peaks merge,
            //   so we will put an UPPER limit on the max certain kern gap of some fraction
            //   below the threshold.

            // upper bound
            int max_max_nonspace = (int)((row.space_threshold + row.kern_size) / 2);

            // default
            row.max_nonspace = max_max_nonspace;
            for (int index = 0; index <= max_max_nonspace; index++)
            {
                if (all_gap_stats.pile_count(index) > max)
                {
                    max = (short)all_gap_stats.pile_count(index);
                }
                if ((index > row.kern_size) && (all_gap_stats.pile_count(index) < 0.1 * max))
                {
                    row.max_nonspace = index;
                    break;
                }
            }
        }

        /* Yet another algorithm - simpler this time - just choose a fraction of the
threshold to space range */

        if ((tosp_fuzzy_sp_fraction.Value > 0) && (row.space_size > row.space_threshold))
        {
            row.min_space = Math.Max(
                row.min_space, (int)Math.Ceiling(row.space_threshold +
                                                 tosp_fuzzy_sp_fraction.Value *
                                                     (row.space_size - row.space_threshold)));
        }

        /* Ensure that ANY space less than some multiplier times the kern size is
fuzzy.  In tables there is a risk of erroneously setting a small space size
when there are no real spaces. Sometimes tables have text squashed into
columns so that the kn->sp ratio is small anyway - this means that we can't
use this to force a wider separation - hence we rely on context to join any
dubious breaks. */

        if ((tosp_table_fuzzy_kn_sp_ratio.Value > 0) && (suspected_table || tosp_fuzzy_limit_all.Value))
        {
            row.min_space = Math.Max(
                row.min_space, (int)Math.Ceiling(tosp_table_fuzzy_kn_sp_ratio.Value * row.kern_size));
        }

        if ((tosp_fuzzy_kn_fraction.Value > 0) && (row.kern_size < row.space_threshold))
        {
            row.max_nonspace = (int)Math.Floor(
                0.5 + row.kern_size + tosp_fuzzy_kn_fraction.Value * (row.space_threshold - row.kern_size));
        }
        if (row.max_nonspace > row.space_threshold)
        {
            // Don't be silly
            row.max_nonspace = row.space_threshold;
        }
    }

    // tospace.cpp: Textord::old_to_method.
    internal void old_to_method(TO_ROW row, STATS all_gap_stats, STATS space_gap_stats, STATS small_gap_stats,
                                short block_space_gap_width,    // estimate for block
                                short block_non_space_gap_width) // estimate for block
    {
        /* First, estimate row space size */
        /* Old to condition was > 2 */
        if (space_gap_stats.get_total() >= tosp_enough_space_samples_for_median.Value)
        {
            // Adequate samples
            /* Set space size to median of spaces BUT limits it if it seems wildly out
             */
            row.space_size = (float)space_gap_stats.median();
            if (row.space_size > block_space_gap_width * 1.5)
            {
                if (tosp_old_to_bug_fix.Value)
                {
                    row.space_size = (float)(block_space_gap_width * 1.5);
                }
                else
                {
                    // BUG??? should be *1.5
                    row.space_size = block_space_gap_width;
                }
            }
            if (row.space_size < (block_non_space_gap_width * 2) + 1)
            {
                row.space_size = (block_non_space_gap_width * 2) + 1;
            }
        }
        // Only 1 or 2 samples
        else if (space_gap_stats.get_total() >= 1)
        {
            // hence mean not median
            row.space_size = (float)space_gap_stats.mean();
            if (row.space_size > block_space_gap_width * 1.5)
            {
                if (tosp_old_to_bug_fix.Value)
                {
                    row.space_size = (float)(block_space_gap_width * 1.5);
                }
                else
                {
                    // BUG??? should be *1.5
                    row.space_size = block_space_gap_width;
                }
            }
            if (row.space_size < (block_non_space_gap_width * 3) + 1)
            {
                row.space_size = (block_non_space_gap_width * 3) + 1;
            }
        }
        else
        {
            // Use block default
            row.space_size = block_space_gap_width;
        }

        /* Next, estimate row kern size */
        if ((tosp_only_small_gaps_for_kern.Value) && (small_gap_stats.get_total() > tosp_redo_kern_limit.Value))
        {
            row.kern_size = (float)small_gap_stats.median();
        }
        else if (all_gap_stats.get_total() > tosp_redo_kern_limit.Value)
        {
            row.kern_size = (float)all_gap_stats.median();
        }
        else
        {
            // old TO -SAME FOR ALL ROWS
            row.kern_size = block_non_space_gap_width;
        }

        /* Finally, estimate row space threshold */
        if (tosp_threshold_bias2.Value > 0)
        {
            row.space_threshold = (int)Math.Floor(
                0.5 + row.kern_size + tosp_threshold_bias2.Value * (row.space_size - row.kern_size));
        }
        else
        {
            // NOTE old text ord uses (space_size + kern_size + 1)/2  as the threshold
            // and holds this in a float. The use is with a >= test
            // NEW textord uses an integer threshold and a > test
            // It comes to the same thing.
            //   (Though there is a difference in that old textor has integer space_size
            //   and kern_size.)
            row.space_threshold = (int)MathF.Floor((row.space_size + row.kern_size) / 2);
        }

        // Apply the same logic and ratios as in row_spacing_stats to
        // restrict relative values of the row's space_size, kern_size, and
        // space_threshold
        if (tosp_old_to_constrain_sp_kn.Value && tosp_sanity_method.Value == 1 &&
            ((row.space_size < tosp_min_sane_kn_sp.Value * Math.Max(row.kern_size, 2.5f)) ||
             ((row.space_size - row.kern_size) < tosp_silly_kn_sp_gap.Value * row.xheight)))
        {
            if (row.kern_size > 2.5)
            {
                row.kern_size = (float)(row.space_size / tosp_min_sane_kn_sp.Value);
            }
            row.space_threshold =
                (int)Math.Floor((row.space_size + row.kern_size) / tosp_old_sp_kn_th_factor.Value);
        }
    }

    // tospace.cpp: Textord::isolated_row_stats.
    // Set values for min_space, max_non_space based on row stats only
    internal bool isolated_row_stats(TO_ROW row, GAPMAP gapmap, STATS all_gap_stats, bool suspected_table,
                                     short block_idx, short row_idx)
    {
        float kern_estimate;
        float crude_threshold_estimate;
        short small_gaps_count;
        short total;
        // iterator
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        STATS cert_space_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS all_space_gap_stats = new STATS(0, MAXSPACING - 1);
        STATS small_gap_stats = new STATS(0, MAXSPACING - 1);
        TBOX blob_box;
        TBOX prev_blob_box;
        short gap_width;
        int end_of_row;
        int row_length;

        kern_estimate = (float)all_gap_stats.median();
        crude_threshold_estimate =
            (float)Math.Max(tosp_init_guess_kn_mult.Value * kern_estimate, tosp_init_guess_xht_mult.Value * row.xheight);
        small_gaps_count =
            stats_count_under(all_gap_stats, (short)MathF.Ceiling(crude_threshold_estimate));
        total = (short)all_gap_stats.get_total();

        if ((total <= tosp_redo_kern_limit.Value) ||
            ((small_gaps_count / (float)total) < tosp_enough_small_gaps.Value) ||
            (total - small_gaps_count < 1))
        {
            return false;
        }
        blob_it.SetToList(row.blob_list());
        blob_it.MarkCyclePt();
        end_of_row = blob_it.DataRelative(-1).bounding_box().right();
        if (tosp_use_pre_chopping.Value)
        {
            blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
        }
        else if (tosp_stats_use_xht_gaps.Value)
        {
            blob_box = reduced_box_next(row, blob_it);
        }
        else
        {
            blob_box = BlobBoxFunctions.box_next(blob_it);
        }
        row_length = end_of_row - blob_box.left();
        prev_blob_box = blob_box;
        while (!blob_it.CycledList())
        {
            if (tosp_use_pre_chopping.Value)
            {
                blob_box = BlobBoxFunctions.box_next_pre_chopped(blob_it);
            }
            else if (tosp_stats_use_xht_gaps.Value)
            {
                blob_box = reduced_box_next(row, blob_it);
            }
            else
            {
                blob_box = BlobBoxFunctions.box_next(blob_it);
            }
            short left = prev_blob_box.right();
            short right = blob_box.left();
            gap_width = (short)(right - left);
            if (!ignore_big_gap(row, row_length, gapmap, left, right) &&
                (gap_width > crude_threshold_estimate))
            {
                if ((gap_width > tosp_fuzzy_space_factor2.Value * row.xheight) ||
                    ((gap_width > tosp_fuzzy_space_factor1.Value * row.xheight) &&
                     (!tosp_narrow_blobs_not_cert.Value ||
                      (!narrow_blob(row, prev_blob_box) && !narrow_blob(row, blob_box)))) ||
                    (wide_blob(row, prev_blob_box) && wide_blob(row, blob_box)))
                {
                    cert_space_gap_stats.add(gap_width, 1);
                }
                all_space_gap_stats.add(gap_width, 1);
            }
            if (gap_width < crude_threshold_estimate)
            {
                small_gap_stats.add(gap_width, 1);
            }

            prev_blob_box = blob_box;
        }
        if (cert_space_gap_stats.get_total() >= tosp_enough_space_samples_for_median.Value)
        {
            // median
            row.space_size = (float)cert_space_gap_stats.median();
        }
        else if (suspected_table && (cert_space_gap_stats.get_total() > 0))
        {
            // to avoid spaced
            row.space_size = (float)cert_space_gap_stats.mean();
            //      1's in tables
        }
        else if (all_space_gap_stats.get_total() >= tosp_enough_space_samples_for_median.Value)
        {
            // median
            row.space_size = (float)all_space_gap_stats.median();
        }
        else
        {
            row.space_size = (float)all_space_gap_stats.mean();
        }

        if (tosp_only_small_gaps_for_kern.Value)
        {
            row.kern_size = (float)small_gap_stats.median();
        }
        else
        {
            row.kern_size = (float)all_gap_stats.median();
        }
        row.space_threshold = (int)MathF.Floor((row.space_size + row.kern_size) / 2);
        /* Sanity check */
        if ((row.kern_size >= row.space_threshold) || (row.space_threshold >= row.space_size) ||
            (row.space_threshold <= 0))
        {
            row.kern_size = 0.0f;
            row.space_threshold = 0;
            row.space_size = 0.0f;
            return false;
        }

        return true;
    }

    // tospace.cpp: Textord::stats_count_under.
    internal short stats_count_under(STATS stats, short threshold)
    {
        short index;
        short total = 0;

        for (index = 0; index < threshold; index++)
        {
            total = (short)(total + stats.pile_count(index));
        }
        return total;
    }

    // tospace.cpp: Textord::improve_row_threshold.
    // Try to recognise a "normal line" -
    //        > 25 gaps
    //  &&    space > 3 * kn  && space > 10
    //           (I.e. reasonably large space and kn:sp ratio)
    //  &&    > 3/4 # gaps < kn + (sp - kn)/3
    //           (I.e. most gaps are well away from space estimate)
    //  &&    a gap of max(3, (sp - kn) / 3) empty histogram positions is found
    //        somewhere in the histogram between kn and sp
    //  THEN set the threshold and fuzzy limits to this gap - ie NO fuzzies
    //       NO!!!!! the bristol line has "11" with a gap of 12 between the
    // 1's!!! try moving the default threshold to within this band but leave the
    //       fuzzy limit calculation as at present.
    internal void improve_row_threshold(TO_ROW row, STATS all_gap_stats)
    {
        float sp = row.space_size;
        float kn = row.kern_size;
        short reqd_zero_width = 0;
        short zero_width = 0;
        short zero_start = 0;
        short index = 0;

        if ((all_gap_stats.get_total() <= 25) || (sp <= 10) || (sp <= 3 * kn) ||
            (stats_count_under(all_gap_stats, (short)Math.Ceiling(kn + (sp - kn) / 3 + 0.5)) <
             (0.75 * all_gap_stats.get_total())))
        {
            return;
        }
        // Look for the first region of all 0's in the histogram which is wider than
        // max(3, (sp - kn) / 3) and starts between kn and sp. If found, and current
        // threshold is not within it, move the threshold so that is just inside it.
        reqd_zero_width = (short)Math.Floor((sp - kn) / 3 + 0.5);
        if (reqd_zero_width < 3)
        {
            reqd_zero_width = 3;
        }

        for (index = (short)MathF.Ceiling(kn); index < (short)MathF.Floor(sp); index++)
        {
            if (all_gap_stats.pile_count(index) == 0)
            {
                if (zero_width == 0)
                {
                    zero_start = index;
                }
                zero_width++;
            }
            else
            {
                if (zero_width >= reqd_zero_width)
                {
                    break;
                }
                else
                {
                    zero_width = 0;
                }
            }
        }
        index--;
        if ((zero_width < reqd_zero_width) ||
            ((row.space_threshold >= zero_start) && (row.space_threshold <= index)))
        {
            return;
        }
        if (row.space_threshold < zero_start)
        {
            row.space_threshold = zero_start;
        }
        if (row.space_threshold > index)
        {
            row.space_threshold = index;
        }
    }

    // tospace.cpp: Textord::make_prop_words.
    // Convert a TO_ROW to a ROW.
    internal ROW? make_prop_words(TO_ROW row)
    {
        bool bol; // start of line
        // prev_ values are for start of word being built. non prev_ values are for
        // the gap between the word being built and the next one.
        bool prev_fuzzy_sp;     // probably space
        bool prev_fuzzy_non;    // probably not
        byte prev_blanks;       // in front of word
        bool fuzzy_sp = false;  // probably space
        bool fuzzy_non = false; // probably not
        byte blanks = 0;        // in front of word
        bool prev_gap_was_a_space = false;
        bool break_at_next_gap = false;
        ROW real_row; // output row
        C_OUTLINE_IT cout_it = new C_OUTLINE_IT();
        C_BLOB_LIST cblobs = new C_BLOB_LIST();
        C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs);
        WERD_LIST words = new WERD_LIST();
        WERD word; // new word
        int next_rep_char_word_right = int.MaxValue;
        float repetition_spacing; // gap between repetitions
        int[] xstarts = new int[2]; // row ends
        int prev_x;               // end of prev blob
        BLOBNBOX_IT box_it;       // iterator
        TBOX prev_blob_box = new TBOX();
        TBOX next_blob_box = new TBOX();
        short prev_gap = short.MaxValue;
        short current_gap = short.MaxValue;
        short next_gap = short.MaxValue;
        short prev_within_xht_gap = short.MaxValue;
        short current_within_xht_gap = short.MaxValue;
        short next_within_xht_gap = short.MaxValue;
        short word_count = 0;
        // Degenerate rows may have space_size 0, so guard against division by zero.
        // A fallback larger than any int16_t gap yields floor(gap / space_size) == 0,
        // so the blank count is raised to 1 by the checks below.
        float space_size = row.space_size > 0.0f
                               ? row.space_size
                               : (float)short.MaxValue + 1.0f;

        // repeated char words
        WERD_IT rep_char_it = new WERD_IT(row.rep_words);
        if (!rep_char_it.Empty())
        {
            next_rep_char_word_right = rep_char_it.Data().bounding_box().right();
        }

        prev_x = -short.MaxValue;
        cblob_it.SetToList(cblobs);
        box_it = new BLOBNBOX_IT(row.blob_list());
        // new words
        WERD_IT word_it = new WERD_IT(words);
        bol = true;
        prev_blanks = 0;
        prev_fuzzy_sp = false;
        prev_fuzzy_non = false;
        if (!box_it.Empty())
        {
            xstarts[0] = box_it.Data().bounding_box().left();
            if (xstarts[0] > next_rep_char_word_right)
            {
                /* We need to insert a repeated char word at the start of the row */
                word = rep_char_it.Extract()!;
                word_it.AddAfterThenMove(word);
                /* Set spaces before repeated char word */
                word.set_flag(WERD_FLAGS.W_BOL, true);
                bol = false;
                word.set_blanks(0);
                // NO uncertainty
                word.set_flag(WERD_FLAGS.W_FUZZY_SP, false);
                word.set_flag(WERD_FLAGS.W_FUZZY_NON, false);
                xstarts[0] = word.bounding_box().left();
                /* Set spaces after repeated char word (and leave current word set) */
                repetition_spacing = find_mean_blob_spacing(word);
                current_gap = (short)(box_it.Data().bounding_box().left() - next_rep_char_word_right);
                current_within_xht_gap = current_gap;
                if (current_gap > tosp_rep_space.Value * repetition_spacing)
                {
                    prev_blanks = (byte)(int)MathF.Floor(current_gap / space_size);
                    if (prev_blanks < 1)
                    {
                        prev_blanks = 1;
                    }
                }
                else
                {
                    prev_blanks = 0;
                }
                prev_fuzzy_sp = false;
                prev_fuzzy_non = false;
                if (rep_char_it.Empty())
                {
                    next_rep_char_word_right = int.MaxValue;
                }
                else
                {
                    rep_char_it.Forward();
                    next_rep_char_word_right = rep_char_it.Data().bounding_box().right();
                }
            }

            peek_at_next_gap(row, box_it, out next_blob_box, out next_gap, out next_within_xht_gap);
            do
            {
                BLOBNBOX bblob = box_it.Data();
                TBOX blob_box = bblob.bounding_box();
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
                    C_BLOB? cblob = bblob.cblob();
                    if (cblob != null)
                    {
                        bblob.set_owns_cblob(false);
                        cblob_it.AddAfterThenMove(cblob);
                    }
                    prev_x = blob_box.right();
                }
                box_it.Forward(); // next one
                bblob = box_it.Data();
                blob_box = bblob.bounding_box();

                if (!bblob.joined_to_prev() && bblob.cblob() != null)
                {
                    /* Real Blob - not multiple outlines or pre-chopped */
                    prev_gap = current_gap;
                    prev_within_xht_gap = current_within_xht_gap;
                    prev_blob_box = next_blob_box;
                    current_gap = next_gap;
                    current_within_xht_gap = next_within_xht_gap;
                    peek_at_next_gap(row, box_it, out next_blob_box, out next_gap, out next_within_xht_gap);

                    short prev_gap_arg = prev_gap;
                    short next_gap_arg = next_gap;
                    if (tosp_only_use_xht_gaps.Value)
                    {
                        prev_gap_arg = prev_within_xht_gap;
                        next_gap_arg = next_within_xht_gap;
                    }
                    // Decide if a word-break should be inserted
                    if (blob_box.left() > next_rep_char_word_right ||
                        make_a_word_break(row, blob_box, prev_gap_arg, prev_blob_box, current_gap,
                                          current_within_xht_gap, next_blob_box, next_gap_arg, ref blanks,
                                          ref fuzzy_sp, ref fuzzy_non, ref prev_gap_was_a_space,
                                          ref break_at_next_gap) ||
                        box_it.AtFirst())
                    {
                        /* Form a new word out of the blobs collected */
                        word = new WERD(cblobs, prev_blanks, null);
                        word_count++;
                        word_it.AddAfterThenMove(word);
                        if (bol)
                        {
                            word.set_flag(WERD_FLAGS.W_BOL, true);
                            bol = false;
                        }
                        if (prev_fuzzy_sp)
                        {
                            // probably space
                            word.set_flag(WERD_FLAGS.W_FUZZY_SP, true);
                        }
                        else if (prev_fuzzy_non)
                        {
                            word.set_flag(WERD_FLAGS.W_FUZZY_NON, true);
                        }
                        // probably not

                        if (blob_box.left() > next_rep_char_word_right)
                        {
                            /* We need to insert a repeated char word */
                            word = rep_char_it.Extract()!;
                            word_it.AddAfterThenMove(word);

                            /* Set spaces before repeated char word */
                            repetition_spacing = find_mean_blob_spacing(word);
                            current_gap = (short)(word.bounding_box().left() - prev_x);
                            current_within_xht_gap = current_gap;
                            if (current_gap > tosp_rep_space.Value * repetition_spacing)
                            {
                                blanks = (byte)(int)MathF.Floor(current_gap / space_size);
                                if (blanks < 1)
                                {
                                    blanks = 1;
                                }
                            }
                            else
                            {
                                blanks = 0;
                            }
                            word.set_blanks(blanks);
                            // NO uncertainty
                            word.set_flag(WERD_FLAGS.W_FUZZY_SP, false);
                            word.set_flag(WERD_FLAGS.W_FUZZY_NON, false);

                            /* Set spaces after repeated char word (and leave current word set)
                             */
                            current_gap = (short)(blob_box.left() - next_rep_char_word_right);
                            if (current_gap > tosp_rep_space.Value * repetition_spacing)
                            {
                                blanks = (byte)(int)(current_gap / space_size);
                                if (blanks < 1)
                                {
                                    blanks = 1;
                                }
                            }
                            else
                            {
                                blanks = 0;
                            }
                            fuzzy_sp = false;
                            fuzzy_non = false;

                            if (rep_char_it.Empty())
                            {
                                next_rep_char_word_right = int.MaxValue;
                            }
                            else
                            {
                                rep_char_it.Forward();
                                next_rep_char_word_right = rep_char_it.Data().bounding_box().right();
                            }
                        }

                        if (box_it.AtFirst() && rep_char_it.Empty())
                        {
                            // at end of line
                            word.set_flag(WERD_FLAGS.W_EOL, true);
                            xstarts[1] = prev_x;
                        }
                        else
                        {
                            prev_blanks = blanks;
                            prev_fuzzy_sp = fuzzy_sp;
                            prev_fuzzy_non = fuzzy_non;
                        }
                    }
                }
            }
            while (!box_it.AtFirst()); // until back at start

            /* Insert any further repeated char words */
            while (!rep_char_it.Empty())
            {
                word = rep_char_it.Extract()!;
                word_it.AddAfterThenMove(word);

                /* Set spaces before repeated char word */
                repetition_spacing = find_mean_blob_spacing(word);
                current_gap = (short)(word.bounding_box().left() - prev_x);
                if (current_gap > tosp_rep_space.Value * repetition_spacing)
                {
                    blanks = (byte)(int)MathF.Floor(current_gap / space_size);
                    if (blanks < 1)
                    {
                        blanks = 1;
                    }
                }
                else
                {
                    blanks = 0;
                }
                word.set_blanks(blanks);
                // NO uncertainty
                word.set_flag(WERD_FLAGS.W_FUZZY_SP, false);
                word.set_flag(WERD_FLAGS.W_FUZZY_NON, false);
                prev_x = word.bounding_box().right();
                if (rep_char_it.Empty())
                {
                    // at end of line
                    word.set_flag(WERD_FLAGS.W_EOL, true);
                    xstarts[1] = prev_x;
                }
                else
                {
                    rep_char_it.Forward();
                }
            }
            real_row = new ROW(row, (short)row.kern_size, (short)row.space_size);
            word_it.SetToList(real_row.word_list());
            // put words in row
            word_it.AddListAfter(words);
            real_row.recalc_bounding_box();

            return real_row;
        }
        return null;
    }

    // tospace.cpp: Textord::make_blob_words.
    // Converts words into blobs so that each blob is a single character.
    // Used for chopper test.
    internal ROW? make_blob_words(TO_ROW row)
    {
        bool bol;      // start of line
        ROW real_row;  // output row
        C_OUTLINE_IT cout_it = new C_OUTLINE_IT();
        C_BLOB_LIST cblobs = new C_BLOB_LIST();
        C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs);
        WERD_LIST words = new WERD_LIST();
        WERD word;          // new word
        BLOBNBOX_IT box_it; // iterator
        short word_count = 0;

        cblob_it.SetToList(cblobs);
        box_it = new BLOBNBOX_IT(row.blob_list());
        // new words
        WERD_IT word_it = new WERD_IT(words);
        bol = true;
        if (!box_it.Empty())
        {
            do
            {
                BLOBNBOX bblob = box_it.Data();
                TBOX blob_box = bblob.bounding_box();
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
                    C_BLOB? cblob = bblob.cblob();
                    if (cblob != null)
                    {
                        bblob.set_owns_cblob(false);
                        cblob_it.AddAfterThenMove(cblob);
                    }
                }
                box_it.Forward(); // next one
                bblob = box_it.Data();
                blob_box = bblob.bounding_box();

                if (!bblob.joined_to_prev() && !cblobs.Empty())
                {
                    word = new WERD(cblobs, 1, null);
                    word_count++;
                    word_it.AddAfterThenMove(word);
                    if (bol)
                    {
                        word.set_flag(WERD_FLAGS.W_BOL, true);
                        bol = false;
                    }
                    if (box_it.AtFirst())
                    {
                        // at end of line
                        word.set_flag(WERD_FLAGS.W_EOL, true);
                    }
                }
            }
            while (!box_it.AtFirst()); // until back at start
            /* Setup the row with created words. */
            real_row = new ROW(row, (short)row.kern_size, (short)row.space_size);
            word_it.SetToList(real_row.word_list());
            // put words in row
            word_it.AddListAfter(words);
            real_row.recalc_bounding_box();
            return real_row;
        }
        return null;
    }

    // tospace.cpp: Textord::make_a_word_break.
    internal bool make_a_word_break(TO_ROW row,   // row being made
                                    TBOX blob_box, // for next_blob // how many blanks?
                                    short prev_gap, TBOX prev_blob_box, short real_current_gap,
                                    short within_xht_current_gap, TBOX next_blob_box, short next_gap,
                                    ref byte blanks, ref bool fuzzy_sp, ref bool fuzzy_non,
                                    ref bool prev_gap_was_a_space, ref bool break_at_next_gap)
    {
        bool space;
        short current_gap;
        float fuzzy_sp_to_kn_limit;

        if (break_at_next_gap)
        {
            break_at_next_gap = false;
            return true;
        }
        // Inhibit using the reduced gap if
        // The kerning is large - chars are not kerned and reducing "f"s can cause
        // erroneous blanks
        // OR  The real gap is less than 0
        // OR  The real gap is less than the kerning estimate
        if ((row.kern_size > tosp_large_kerning.Value * row.xheight) ||
            ((tosp_dont_fool_with_small_kerns.Value >= 0) &&
             (real_current_gap < tosp_dont_fool_with_small_kerns.Value * row.kern_size)))
        {
            // Ignore the difference
            within_xht_current_gap = real_current_gap;
        }

        if (tosp_use_xht_gaps.Value && tosp_only_use_xht_gaps.Value)
        {
            current_gap = within_xht_current_gap;
        }
        else
        {
            current_gap = real_current_gap;
        }

        if (tosp_old_to_method.Value)
        {
            // Boring old method
            space = current_gap > row.max_nonspace;
            if (space && (current_gap < short.MaxValue))
            {
                if (current_gap < row.min_space)
                {
                    if (current_gap > row.space_threshold)
                    {
                        blanks = 1;
                        fuzzy_sp = true;
                        fuzzy_non = false;
                    }
                    else
                    {
                        blanks = 0;
                        fuzzy_sp = false;
                        fuzzy_non = true;
                    }
                }
                else
                {
                    if (row.space_size == 0.0f)
                    {
                        // Avoid FP division by 0.
                        blanks = 1;
                    }
                    else
                    {
                        blanks = (byte)(int)(current_gap / row.space_size);
                        if (blanks < 1)
                        {
                            blanks = 1;
                        }
                    }
                    fuzzy_sp = false;
                    fuzzy_non = false;
                }
            }
            return space;
        }
        else
        {
            /* New exciting heuristic method */
            if (prev_blob_box.null_box())
            {
                // Beginning of row
                prev_gap_was_a_space = true;
            }

            // Default as old TO
            space = current_gap > row.space_threshold;

            // Set defaults for the word break in case we find one.  Currently there are
            // no fuzzy spaces. Depending on the reliability of the different heuristics
            // we may need to set PARTICULAR spaces to fuzzy or not. The values will ONLY
            // be used if the function returns true - ie the word is to be broken.
            int num_blanks = current_gap;
            if (row.space_size > 1.0f)
            {
                num_blanks = Helpers.IntCastRounded(current_gap / row.space_size);
            }
            blanks = (byte)Helpers.ClipToRange<int>(num_blanks, 1, byte.MaxValue);
            fuzzy_sp = false;
            fuzzy_non = false;
            // If xht measure causes gap to flip one of the 3 thresholds act accordingly -
            // despite any other heuristics - the MINIMUM action is to pass a fuzzy kern to
            // context.
            if (tosp_use_xht_gaps.Value && (real_current_gap <= row.max_nonspace) &&
                (within_xht_current_gap > row.max_nonspace))
            {
                space = true;
                fuzzy_non = true;
            }
            else if (tosp_use_xht_gaps.Value && (real_current_gap <= row.space_threshold) &&
                     (within_xht_current_gap > row.space_threshold))
            {
                space = true;
                if (tosp_flip_fuzz_kn_to_sp.Value)
                {
                    fuzzy_sp = true;
                }
                else
                {
                    fuzzy_non = true;
                }
            }
            else if (tosp_use_xht_gaps.Value && (real_current_gap < row.min_space) &&
                     (within_xht_current_gap >= row.min_space))
            {
                space = true;
            }
            else if (tosp_force_wordbreak_on_punct.Value && !suspected_punct_blob(row, prev_blob_box) &&
                     suspected_punct_blob(row, blob_box))
            {
                break_at_next_gap = true;
            }
            /* Now continue with normal heuristics */
            else if ((current_gap < row.min_space) && (current_gap > row.space_threshold))
            {
                /* Heuristics to turn dubious spaces to kerns */
                if (tosp_pass_wide_fuzz_sp_to_context.Value > 0)
                {
                    fuzzy_sp_to_kn_limit =
                        (float)(row.kern_size +
                                tosp_pass_wide_fuzz_sp_to_context.Value * (row.space_size - row.kern_size));
                }
                else
                {
                    fuzzy_sp_to_kn_limit = 99999.0f;
                }

                /* If current gap is significantly smaller than the previous space the
other side of a narrow blob then this gap is a kern. */
                if ((prev_blob_box.width() > 0) && narrow_blob(row, prev_blob_box) && prev_gap_was_a_space &&
                    (current_gap <= tosp_gap_factor.Value * prev_gap))
                {
                    if ((tosp_all_flips_fuzzy.Value) || (current_gap > fuzzy_sp_to_kn_limit))
                    {
                        if (tosp_flip_fuzz_sp_to_kn.Value)
                        {
                            fuzzy_non = true;
                        }
                        else
                        {
                            fuzzy_sp = true;
                        }
                    }
                    else
                    {
                        space = false;
                    }
                }
                /* If current gap not much bigger than the previous kern the other side of
a narrow blob then this gap is a kern as well */
                else if ((prev_blob_box.width() > 0) && narrow_blob(row, prev_blob_box) &&
                         !prev_gap_was_a_space && (current_gap * tosp_gap_factor.Value <= prev_gap))
                {
                    if ((tosp_all_flips_fuzzy.Value) || (current_gap > fuzzy_sp_to_kn_limit))
                    {
                        if (tosp_flip_fuzz_sp_to_kn.Value)
                        {
                            fuzzy_non = true;
                        }
                        else
                        {
                            fuzzy_sp = true;
                        }
                    }
                    else
                    {
                        space = false;
                    }
                }
                else if ((next_blob_box.width() > 0) && narrow_blob(row, next_blob_box) &&
                         (next_gap > row.space_threshold) && (current_gap <= tosp_gap_factor.Value * next_gap))
                {
                    if ((tosp_all_flips_fuzzy.Value) || (current_gap > fuzzy_sp_to_kn_limit))
                    {
                        if (tosp_flip_fuzz_sp_to_kn.Value)
                        {
                            fuzzy_non = true;
                        }
                        else
                        {
                            fuzzy_sp = true;
                        }
                    }
                    else
                    {
                        space = false;
                    }
                }
                else if ((next_blob_box.width() > 0) && narrow_blob(row, next_blob_box) &&
                         (next_gap <= row.space_threshold) &&
                         (current_gap * tosp_gap_factor.Value <= next_gap))
                {
                    if ((tosp_all_flips_fuzzy.Value) || (current_gap > fuzzy_sp_to_kn_limit))
                    {
                        if (tosp_flip_fuzz_sp_to_kn.Value)
                        {
                            fuzzy_non = true;
                        }
                        else
                        {
                            fuzzy_sp = true;
                        }
                    }
                    else
                    {
                        space = false;
                    }
                }
                else if ((((next_blob_box.width() > 0) && narrow_blob(row, next_blob_box)) ||
                          ((prev_blob_box.width() > 0) && narrow_blob(row, prev_blob_box))))
                {
                    fuzzy_sp = true;
                }
            }
            else if ((current_gap > row.max_nonspace) && (current_gap <= row.space_threshold))
            {
                /* Heuristics to turn dubious kerns to spaces */
                if ((prev_blob_box.width() > 0) && (next_blob_box.width() > 0) &&
                    (current_gap >= tosp_kern_gap_factor1.Value * Math.Max(prev_gap, next_gap)) &&
                    wide_blob(row, prev_blob_box) && wide_blob(row, next_blob_box))
                {
                    space = true;
                    // tosp_flip_caution is an attempt to stop the default changing in cases
                    // where there is a large difference between the kern and space estimates.
                    //   See problem in 'chiefs' where "have" gets split in the quotation.
                    if ((tosp_flip_fuzz_kn_to_sp.Value) &&
                        ((tosp_flip_caution.Value <= 0) ||
                         (tosp_flip_caution.Value * row.kern_size > row.space_size)))
                    {
                        fuzzy_sp = true;
                    }
                    else
                    {
                        fuzzy_non = true;
                    }
                }
                else if (prev_blob_box.width() > 0 && next_blob_box.width() > 0 &&
                         current_gap > 5 && // Rule 9 handles small gap, big ratio.
                         current_gap >= tosp_kern_gap_factor2.Value * Math.Max(prev_gap, next_gap) &&
                         !(narrow_blob(row, prev_blob_box) || suspected_punct_blob(row, prev_blob_box)) &&
                         !(narrow_blob(row, next_blob_box) || suspected_punct_blob(row, next_blob_box)))
                {
                    space = true;
                    fuzzy_non = true;
                }
                else if ((tosp_kern_gap_factor3.Value > 0) && (prev_blob_box.width() > 0) &&
                         (next_blob_box.width() > 0) &&
                         (current_gap >= tosp_kern_gap_factor3.Value * Math.Max(prev_gap, next_gap)) &&
                         (!tosp_rule_9_test_punct.Value || (!suspected_punct_blob(row, prev_blob_box) &&
                                                            !suspected_punct_blob(row, next_blob_box))))
                {
                    space = true;
                    fuzzy_non = true;
                }
            }
            prev_gap_was_a_space = space && !(fuzzy_non);
            return space;
        }
    }

    // tospace.cpp: Textord::narrow_blob.
    internal bool narrow_blob(TO_ROW row, TBOX blob_box)
    {
        bool result;
        result =
            ((blob_box.width() <= tosp_narrow_fraction.Value * row.xheight) ||
             (((float)blob_box.width() / blob_box.height()) <= tosp_narrow_aspect_ratio.Value));
        return result;
    }

    // tospace.cpp: Textord::wide_blob.
    internal bool wide_blob(TO_ROW row, TBOX blob_box)
    {
        bool result;
        if (tosp_wide_fraction.Value > 0)
        {
            if (tosp_wide_aspect_ratio.Value > 0)
            {
                result =
                    ((blob_box.width() >= tosp_wide_fraction.Value * row.xheight) &&
                     (((float)blob_box.width() / blob_box.height()) > tosp_wide_aspect_ratio.Value));
            }
            else
            {
                result = (blob_box.width() >= tosp_wide_fraction.Value * row.xheight);
            }
        }
        else
        {
            result = !narrow_blob(row, blob_box);
        }
        return result;
    }

    // tospace.cpp: Textord::suspected_punct_blob.
    internal bool suspected_punct_blob(TO_ROW row, TBOX box)
    {
        bool result;
        float baseline;
        float blob_x_centre;
        /* Find baseline of centre of blob */
        blob_x_centre = (float)((box.right() + box.left()) / 2.0);
        baseline = (float)row.baseline.y(blob_x_centre);

        result = (box.height() <= 0.66 * row.xheight) || (box.top() < baseline + row.xheight / 2.0) ||
                 (box.bottom() > baseline + row.xheight / 2.0);
        return result;
    }

    // tospace.cpp: Textord::peek_at_next_gap.
    // The iterator is passed by value upstream: it is copied here.
    internal void peek_at_next_gap(TO_ROW row, BLOBNBOX_IT box_it_in, out TBOX next_blob_box,
                                   out short next_gap, out short next_within_xht_gap)
    {
        TBOX next_reduced_blob_box;
        TBOX bit_beyond;
        BLOBNBOX_IT box_it = box_it_in.Clone();
        BLOBNBOX_IT reduced_box_it = box_it.Clone();

        next_blob_box = BlobBoxFunctions.box_next(box_it);
        next_reduced_blob_box = reduced_box_next(row, reduced_box_it);
        if (box_it.AtFirst())
        {
            next_gap = short.MaxValue;
            next_within_xht_gap = short.MaxValue;
        }
        else
        {
            bit_beyond = box_it.Data().bounding_box();
            next_gap = (short)(bit_beyond.left() - next_blob_box.right());
            bit_beyond = reduced_box_next(row, reduced_box_it);
            next_within_xht_gap = (short)(bit_beyond.left() - next_reduced_blob_box.right());
        }
    }

    // tospace.cpp: Textord::find_mean_blob_spacing.
    internal float find_mean_blob_spacing(WERD word)
    {
        C_BLOB_IT cblob_it;
        TBOX blob_box;
        int gap_sum = 0;
        short gap_count = 0;
        short prev_right;

        cblob_it = new C_BLOB_IT(word.cblob_list());
        if (!cblob_it.Empty())
        {
            cblob_it.MarkCyclePt();
            prev_right = cblob_it.Data().bounding_box().right();
            // first blob
            cblob_it.Forward();
            for (; !cblob_it.CycledList(); cblob_it.Forward())
            {
                blob_box = cblob_it.Data().bounding_box();
                gap_sum += blob_box.left() - prev_right;
                gap_count++;
                prev_right = blob_box.right();
            }
        }
        if (gap_count > 0)
        {
            return (gap_sum / (float)gap_count);
        }
        else
        {
            return 0.0f;
        }
    }

    // tospace.cpp: Textord::ignore_big_gap.
    internal bool ignore_big_gap(TO_ROW row, int row_length, GAPMAP gapmap, short left, short right)
    {
        short gap = (short)(right - left + 1);

        if (tosp_ignore_big_gaps.Value > 999)
        {
            return false; // Don't ignore
        }
        if (tosp_ignore_big_gaps.Value > 0)
        {
            return (gap > tosp_ignore_big_gaps.Value * row.xheight);
        }
        if (gap > tosp_ignore_very_big_gaps.Value * row.xheight)
        {
            return true;
        }
        if (tosp_ignore_big_gaps.Value == 0)
        {
            if ((gap > 2.1 * row.xheight) && (row_length > 20 * row.xheight))
            {
                return true;
            }
            if ((gap > 1.75 * row.xheight) &&
                ((row_length > 35 * row.xheight) || gapmap.table_gap(left, right)))
            {
                return true;
            }
        }
        else
        {
            /* ONLY time gaps < 3.0 * xht are ignored is when they are part of a table
             */
            if ((gap > gapmap_big_gaps.Value * row.xheight) && gapmap.table_gap(left, right))
            {
                return true;
            }
        }
        return false;
    }

    // tospace.cpp: Textord::reduced_box_next.
    // Compute the bounding box of this blob with merging of x overlaps
    // but no pre-chopping.
    // Then move the iterator on to the start of the next blob.
    // DON'T reduce the box for small things - eg punctuation.
    internal TBOX reduced_box_next(TO_ROW row,   // current row
                                   BLOBNBOX_IT it) // iterator to blobds
    {
        BLOBNBOX blob;           // current blob
        BLOBNBOX head_blob;      // place to store box
        TBOX full_box;           // full blob boundg box
        TBOX reduced_box;        // box of significant part
        short left_above_xht;    // ABOVE xht left limit
        short new_left_above_xht; // ABOVE xht left limit

        blob = it.Data();
        if (blob.red_box_set())
        {
            reduced_box = blob.reduced_box();
            do
            {
                it.Forward();
                blob = it.Data();
            }
            while (blob.cblob() == null || blob.joined_to_prev());
            return reduced_box;
        }
        head_blob = blob;
        full_box = blob.bounding_box();
        reduced_box = reduced_box_for_blob(blob, row, out left_above_xht);
        do
        {
            it.Forward();
            blob = it.Data();
            if (blob.cblob() == null)
            {
                // was pre-chopped
                full_box += blob.bounding_box();
            }
            else if (blob.joined_to_prev())
            {
                reduced_box += reduced_box_for_blob(blob, row, out new_left_above_xht);
                left_above_xht = Math.Min(left_above_xht, new_left_above_xht);
            }
        }
        // until next real blob
        while (blob.cblob() == null || blob.joined_to_prev());

        if ((reduced_box.width() > 0) &&
            ((reduced_box.left() + tosp_near_lh_edge.Value * reduced_box.width()) < left_above_xht) &&
            (reduced_box.height() > 0.7 * row.xheight))
        {
            // The reduced box is kept (the plot of it, with textord_show_initial_words, is not ported).
        }
        else
        {
            reduced_box = full_box;
        }
        head_blob.set_reduced_box(reduced_box);
        return reduced_box;
    }

    // tospace.cpp: Textord::reduced_box_for_blob.
    // Find box for blob which is the same height and y position as the whole blob,
    // but whose left limit is the left most position of the blob ABOVE the
    // baseline and whose right limit is the right most position of the blob BELOW
    // the xheight.
    //
    // !!!!!!! WON'T WORK WITH LARGE UPPER CASE CHARS - T F V W - look at examples on
    //         "home".  Perhaps we need something which say if the width ABOVE the
    //         xht alone includes the whole of the reduced width, then use the full
    //         blob box - Might still fail on italic F
    //
    //         Alternatively we could be a little less severe and only reduce the
    //         left and right edges by half the difference between the full box and
    //         the reduced box.
    //
    // NOTE that we need to rotate all the coordinates as
    // find_blob_limits finds the y min and max within a specified x band
    internal TBOX reduced_box_for_blob(BLOBNBOX blob, TO_ROW row, out short left_above_xht)
    {
        float baseline;
        float blob_x_centre;
        float left_limit;
        float right_limit;
        float junk;
        TBOX blob_box;

        /* Find baseline of centre of blob */

        blob_box = blob.bounding_box();
        blob_x_centre = (float)((blob_box.left() + blob_box.right()) / 2.0);
        baseline = (float)row.baseline.y(blob_x_centre);

        // Find LH limit of blob ABOVE the xht. This is so that we can detect certain
        // caps ht chars which should NOT have their box reduced: T, Y, V, W etc
        left_limit = (float)int.MaxValue;
        junk = (float)-int.MaxValue;
        BlobBoxFunctions.find_cblob_hlimits(blob.cblob()!, (float)(baseline + 1.1 * row.xheight),
                                            (float)short.MaxValue, out left_limit, out junk);
        if (left_limit > junk)
        {
            left_above_xht = short.MaxValue; // No area above xht
        }
        else
        {
            left_above_xht = (short)MathF.Floor(left_limit);
        }
        // Find reduced LH limit of blob - the left extent of the region ABOVE the
        // baseline.
        left_limit = (float)int.MaxValue;
        junk = (float)-int.MaxValue;
        BlobBoxFunctions.find_cblob_hlimits(blob.cblob()!, baseline, (float)short.MaxValue, out left_limit,
                                            out junk);

        if (left_limit > junk)
        {
            return new TBOX(); // no area within xht so return empty box
        }
        // Find reduced RH limit of blob - the right extent of the region BELOW the xht.
        junk = (float)int.MaxValue;
        right_limit = (float)-int.MaxValue;
        BlobBoxFunctions.find_cblob_hlimits(blob.cblob()!, (float)-short.MaxValue, baseline + row.xheight,
                                            out junk, out right_limit);
        if (junk > right_limit)
        {
            return new TBOX(); // no area within xht so return empty box
        }

        return new TBOX(new ICOORD((short)MathF.Floor(left_limit), blob_box.bottom()),
                        new ICOORD((short)MathF.Ceiling(right_limit), blob_box.top()));
    }
}
