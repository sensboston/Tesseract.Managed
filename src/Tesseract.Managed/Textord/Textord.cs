// Port of Tesseract 5.5.5 src/textord/textord.h and textord.cpp, and of the global parameters of
// src/textord/tovars.cpp and tovars.h. The tordmain.cpp members of the Textord class are in
// TordMain.cs (partial class).
//
// Not ported yet, and why:
// - The stages TextordPage calls after the rows are made that are ported in later tasks throw
//   NotImplementedException naming the milestone from their call sites (make_old_baselines of
//   BaselineDetect: oldbasel, M3.9; compute_fixed_pitch of make_words: topitch, M3.11).
//   BaselineDetect (baselinedetect, BaselineDetect.cs), make_words and make_single_word are ported.
//   make_rows and make_single_row (makerow, Makerow.cs) are ported. Everything TextordPage does on its own
//   (find_components, the edge offsets, the vertical text rotation, cleanup_blocks,
//   TransferDiacriticsToBlockGroups, the row margins) is ported and runs before or after them.
// - The Textord members and methods of the tospace.cpp, makerow.cpp and oldbasel.cpp parts of
//   textord.h (to_spacing, make_prop_words, compute_block_xheight, ... and their private helpers)
//   belong to those files' tasks; only their parameters are here, because textord.cpp owns them.
// - to_win, close_to_win and the drawing in TextordPage: ScrollView, compiled out with
//   GRAPHICS_DISABLED.
// - tovars.cpp: its global parameters are in Tovars.cs.
//
// Notes on fidelity:
// - The member parameters (textord_*, tosp_*) are created by LstmParams (CCUtil/Params.cs) in the
//   native registration order; the Textord constructor finds them by name, like the Dict
//   constructor. The file-scope parameters of makerow.cpp that this port reads
//   (textord_test_x, textord_test_y, textord_test_landscape, textord_min_linesize,
//   textord_excess_blobsize, textord_width_limit, textord_heavy_nr, textord_show_final_rows) are
//   found in the global registry.
// - WordGrid and WordSearch are BBGrid / GridSearch of WordWithBox; CLISTIZEH(WordWithBox) is
//   ConsList<WordWithBox>.

using System;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using CCStructBase = Tesseract.CCStruct.CCStruct;
using Image = Tesseract.CCStruct.Image;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;

namespace Tesseract.Textord;

/// <summary>
/// A simple class that can be used by BBGrid to hold a word and an expanded bounding box that
/// makes it easy to find words to put diacritics (textord.h: WordWithBox).
/// </summary>
internal sealed class WordWithBox : IBBox
{
    // Borrowed pointer to a real word somewhere that must outlive this class.
    private readonly WERD? word_;

    // Cached expanded bounding box of the word, padded all round by its height.
    private TBOX bounding_box_;

    // textord.h: WordWithBox::WordWithBox().
    internal WordWithBox()
    {
        word_ = null;
    }

    // textord.h: WordWithBox::WordWithBox(WERD *word).
    internal WordWithBox(WERD word)
    {
        word_ = word;
        bounding_box_ = word.bounding_box();
        int height = bounding_box_.height();
        bounding_box_.pad(height, height);
    }

    // textord.h: WordWithBox::bounding_box.
    public TBOX bounding_box()
    {
        return bounding_box_;
    }

    // textord.h: WordWithBox::true_bounding_box.
    // Returns the bounding box of only the good blobs.
    internal TBOX true_bounding_box()
    {
        return word_!.true_bounding_box();
    }

    // textord.h: WordWithBox::RejBlobs.
    internal C_BLOB_LIST RejBlobs()
    {
        return word_!.rej_cblob_list();
    }

    // textord.h: WordWithBox::word.
    internal WERD word()
    {
        return word_!;
    }
}

/// <summary>The text line and word finder of a page (textord.h: Textord).</summary>
internal sealed partial class Textord
{
    // For underlying memory management and other utilities.
    private readonly CCStructBase ccstruct_;

    // The size of the input image.
    private ICOORD page_tr_;

    private bool use_cjk_fp_model_;

    // The edges_* parameters of edgblob.cpp.
    private readonly EdgBlob edgblob_;

    // The functions and the file-scope parameters of makerow.cpp.
    internal readonly Makerow makerow;

    // The file-scope parameters of makerow.cpp that textord.cpp and tordmain.cpp read.
    internal readonly IntParam textord_test_x;
    internal readonly IntParam textord_test_y;
    internal readonly BoolParam textord_test_landscape;
    internal readonly DoubleParam textord_min_linesize;
    internal readonly DoubleParam textord_excess_blobsize;
    internal readonly DoubleParam textord_width_limit;
    internal readonly BoolParam textord_heavy_nr;
    internal readonly BoolParam textord_show_final_rows;

    // makerow.cpp ///////////////////////////////////////////
    internal readonly BoolParam textord_single_height_mode;

    // tospace.cpp ///////////////////////////////////////////
    internal readonly BoolParam tosp_old_to_method;
    internal readonly BoolParam tosp_old_to_constrain_sp_kn;
    internal readonly BoolParam tosp_only_use_prop_rows;
    internal readonly BoolParam tosp_force_wordbreak_on_punct;
    internal readonly BoolParam tosp_use_pre_chopping;
    internal readonly BoolParam tosp_old_to_bug_fix;
    internal readonly BoolParam tosp_block_use_cert_spaces;
    internal readonly BoolParam tosp_row_use_cert_spaces;
    internal readonly BoolParam tosp_narrow_blobs_not_cert;
    internal readonly BoolParam tosp_row_use_cert_spaces1;
    internal readonly BoolParam tosp_recovery_isolated_row_stats;
    internal readonly BoolParam tosp_only_small_gaps_for_kern;
    internal readonly BoolParam tosp_all_flips_fuzzy;
    internal readonly BoolParam tosp_fuzzy_limit_all;
    internal readonly BoolParam tosp_stats_use_xht_gaps;
    internal readonly BoolParam tosp_use_xht_gaps;
    internal readonly BoolParam tosp_only_use_xht_gaps;
    internal readonly BoolParam tosp_rule_9_test_punct;
    internal readonly BoolParam tosp_flip_fuzz_kn_to_sp;
    internal readonly BoolParam tosp_flip_fuzz_sp_to_kn;
    internal readonly BoolParam tosp_improve_thresh;
    internal readonly IntParam tosp_debug_level;
    internal readonly IntParam tosp_enough_space_samples_for_median;
    internal readonly IntParam tosp_redo_kern_limit;
    internal readonly IntParam tosp_few_samples;
    internal readonly IntParam tosp_short_row;
    internal readonly IntParam tosp_sanity_method;
    internal readonly DoubleParam tosp_old_sp_kn_th_factor;
    internal readonly DoubleParam tosp_threshold_bias1;
    internal readonly DoubleParam tosp_threshold_bias2;
    internal readonly DoubleParam tosp_narrow_fraction;
    internal readonly DoubleParam tosp_narrow_aspect_ratio;
    internal readonly DoubleParam tosp_wide_fraction;
    internal readonly DoubleParam tosp_wide_aspect_ratio;
    internal readonly DoubleParam tosp_fuzzy_space_factor;
    internal readonly DoubleParam tosp_fuzzy_space_factor1;
    internal readonly DoubleParam tosp_fuzzy_space_factor2;
    internal readonly DoubleParam tosp_gap_factor;
    internal readonly DoubleParam tosp_kern_gap_factor1;
    internal readonly DoubleParam tosp_kern_gap_factor2;
    internal readonly DoubleParam tosp_kern_gap_factor3;
    internal readonly DoubleParam tosp_ignore_big_gaps;
    internal readonly DoubleParam tosp_ignore_very_big_gaps;
    internal readonly DoubleParam tosp_rep_space;
    internal readonly DoubleParam tosp_enough_small_gaps;
    internal readonly DoubleParam tosp_table_kn_sp_ratio;
    internal readonly DoubleParam tosp_table_xht_sp_ratio;
    internal readonly DoubleParam tosp_table_fuzzy_kn_sp_ratio;
    internal readonly DoubleParam tosp_fuzzy_kn_fraction;
    internal readonly DoubleParam tosp_fuzzy_sp_fraction;
    internal readonly DoubleParam tosp_min_sane_kn_sp;
    internal readonly DoubleParam tosp_init_guess_kn_mult;
    internal readonly DoubleParam tosp_init_guess_xht_mult;
    internal readonly DoubleParam tosp_max_sane_kn_thresh;
    internal readonly DoubleParam tosp_flip_caution;
    internal readonly DoubleParam tosp_large_kerning;
    internal readonly DoubleParam tosp_dont_fool_with_small_kerns;
    internal readonly DoubleParam tosp_near_lh_edge;
    internal readonly DoubleParam tosp_silly_kn_sp_gap;
    internal readonly DoubleParam tosp_pass_wide_fuzz_sp_to_context;

    // tordmain.cpp ///////////////////////////////////////////
    internal readonly BoolParam textord_no_rejects;
    internal readonly BoolParam textord_show_blobs;
    internal readonly BoolParam textord_show_boxes;
    internal readonly IntParam textord_max_noise_size;
    internal readonly IntParam textord_baseline_debug;
    internal readonly DoubleParam textord_noise_area_ratio;
    internal readonly DoubleParam textord_initialx_ile;
    internal readonly DoubleParam textord_initialasc_ile;
    internal readonly IntParam textord_noise_sizefraction;
    internal readonly DoubleParam textord_noise_sizelimit;
    internal readonly IntParam textord_noise_translimit;
    internal readonly DoubleParam textord_noise_normratio;
    internal readonly BoolParam textord_noise_rejwords;
    internal readonly BoolParam textord_noise_rejrows;
    internal readonly DoubleParam textord_noise_syfract;
    internal readonly DoubleParam textord_noise_sxfract;
    internal readonly DoubleParam textord_noise_hfract;
    internal readonly IntParam textord_noise_sncount;
    internal readonly DoubleParam textord_noise_rowratio;
    internal readonly BoolParam textord_noise_debug;
    internal readonly DoubleParam textord_blshift_maxshift;
    internal readonly DoubleParam textord_blshift_xfraction;

    // textord.cpp: Textord::Textord.
    // The member parameters are registered by LstmParams in the native order; the constructor of
    // upstream creates them with *_MEMBER, this one finds them (same names, types and defaults).
    internal Textord(CCStructBase ccstruct)
    {
        ccstruct_ = ccstruct;
        use_cjk_fp_model_ = false;
        ParamsVectors g = ccstruct.Params.GlobalParams;
        ParamsVectors m = ccstruct.params_();
        edgblob_ = new EdgBlob(g);
        makerow = new Makerow(g);

        textord_test_x = ParamsLookup.FindInt(g, "textord_test_x");
        textord_test_y = ParamsLookup.FindInt(g, "textord_test_y");
        textord_test_landscape = ParamsLookup.FindBool(g, "textord_test_landscape");
        textord_min_linesize = ParamsLookup.FindDouble(g, "textord_min_linesize");
        textord_excess_blobsize = ParamsLookup.FindDouble(g, "textord_excess_blobsize");
        textord_width_limit = ParamsLookup.FindDouble(g, "textord_width_limit");
        textord_heavy_nr = ParamsLookup.FindBool(g, "textord_heavy_nr");
        textord_show_final_rows = ParamsLookup.FindBool(g, "textord_show_final_rows");

        // makerow.cpp ///////////////////////////////////////////
        textord_single_height_mode = ParamsLookup.FindBool(m, "textord_single_height_mode");

        // tospace.cpp ///////////////////////////////////////////
        tosp_old_to_method = ParamsLookup.FindBool(m, "tosp_old_to_method");
        tosp_old_to_constrain_sp_kn = ParamsLookup.FindBool(m, "tosp_old_to_constrain_sp_kn");
        tosp_only_use_prop_rows = ParamsLookup.FindBool(m, "tosp_only_use_prop_rows");
        tosp_force_wordbreak_on_punct = ParamsLookup.FindBool(m, "tosp_force_wordbreak_on_punct");
        tosp_use_pre_chopping = ParamsLookup.FindBool(m, "tosp_use_pre_chopping");
        tosp_old_to_bug_fix = ParamsLookup.FindBool(m, "tosp_old_to_bug_fix");
        tosp_block_use_cert_spaces = ParamsLookup.FindBool(m, "tosp_block_use_cert_spaces");
        tosp_row_use_cert_spaces = ParamsLookup.FindBool(m, "tosp_row_use_cert_spaces");
        tosp_narrow_blobs_not_cert = ParamsLookup.FindBool(m, "tosp_narrow_blobs_not_cert");
        tosp_row_use_cert_spaces1 = ParamsLookup.FindBool(m, "tosp_row_use_cert_spaces1");
        tosp_recovery_isolated_row_stats = ParamsLookup.FindBool(m, "tosp_recovery_isolated_row_stats");
        tosp_only_small_gaps_for_kern = ParamsLookup.FindBool(m, "tosp_only_small_gaps_for_kern");
        tosp_all_flips_fuzzy = ParamsLookup.FindBool(m, "tosp_all_flips_fuzzy");
        tosp_fuzzy_limit_all = ParamsLookup.FindBool(m, "tosp_fuzzy_limit_all");
        tosp_stats_use_xht_gaps = ParamsLookup.FindBool(m, "tosp_stats_use_xht_gaps");
        tosp_use_xht_gaps = ParamsLookup.FindBool(m, "tosp_use_xht_gaps");
        tosp_only_use_xht_gaps = ParamsLookup.FindBool(m, "tosp_only_use_xht_gaps");
        tosp_rule_9_test_punct = ParamsLookup.FindBool(m, "tosp_rule_9_test_punct");
        tosp_flip_fuzz_kn_to_sp = ParamsLookup.FindBool(m, "tosp_flip_fuzz_kn_to_sp");
        tosp_flip_fuzz_sp_to_kn = ParamsLookup.FindBool(m, "tosp_flip_fuzz_sp_to_kn");
        tosp_improve_thresh = ParamsLookup.FindBool(m, "tosp_improve_thresh");
        tosp_debug_level = ParamsLookup.FindInt(m, "tosp_debug_level");
        tosp_enough_space_samples_for_median = ParamsLookup.FindInt(m, "tosp_enough_space_samples_for_median");
        tosp_redo_kern_limit = ParamsLookup.FindInt(m, "tosp_redo_kern_limit");
        tosp_few_samples = ParamsLookup.FindInt(m, "tosp_few_samples");
        tosp_short_row = ParamsLookup.FindInt(m, "tosp_short_row");
        tosp_sanity_method = ParamsLookup.FindInt(m, "tosp_sanity_method");
        tosp_old_sp_kn_th_factor = ParamsLookup.FindDouble(m, "tosp_old_sp_kn_th_factor");
        tosp_threshold_bias1 = ParamsLookup.FindDouble(m, "tosp_threshold_bias1");
        tosp_threshold_bias2 = ParamsLookup.FindDouble(m, "tosp_threshold_bias2");
        tosp_narrow_fraction = ParamsLookup.FindDouble(m, "tosp_narrow_fraction");
        tosp_narrow_aspect_ratio = ParamsLookup.FindDouble(m, "tosp_narrow_aspect_ratio");
        tosp_wide_fraction = ParamsLookup.FindDouble(m, "tosp_wide_fraction");
        tosp_wide_aspect_ratio = ParamsLookup.FindDouble(m, "tosp_wide_aspect_ratio");
        tosp_fuzzy_space_factor = ParamsLookup.FindDouble(m, "tosp_fuzzy_space_factor");
        tosp_fuzzy_space_factor1 = ParamsLookup.FindDouble(m, "tosp_fuzzy_space_factor1");
        tosp_fuzzy_space_factor2 = ParamsLookup.FindDouble(m, "tosp_fuzzy_space_factor2");
        tosp_gap_factor = ParamsLookup.FindDouble(m, "tosp_gap_factor");
        tosp_kern_gap_factor1 = ParamsLookup.FindDouble(m, "tosp_kern_gap_factor1");
        tosp_kern_gap_factor2 = ParamsLookup.FindDouble(m, "tosp_kern_gap_factor2");
        tosp_kern_gap_factor3 = ParamsLookup.FindDouble(m, "tosp_kern_gap_factor3");
        tosp_ignore_big_gaps = ParamsLookup.FindDouble(m, "tosp_ignore_big_gaps");
        tosp_ignore_very_big_gaps = ParamsLookup.FindDouble(m, "tosp_ignore_very_big_gaps");
        tosp_rep_space = ParamsLookup.FindDouble(m, "tosp_rep_space");
        tosp_enough_small_gaps = ParamsLookup.FindDouble(m, "tosp_enough_small_gaps");
        tosp_table_kn_sp_ratio = ParamsLookup.FindDouble(m, "tosp_table_kn_sp_ratio");
        tosp_table_xht_sp_ratio = ParamsLookup.FindDouble(m, "tosp_table_xht_sp_ratio");
        tosp_table_fuzzy_kn_sp_ratio = ParamsLookup.FindDouble(m, "tosp_table_fuzzy_kn_sp_ratio");
        tosp_fuzzy_kn_fraction = ParamsLookup.FindDouble(m, "tosp_fuzzy_kn_fraction");
        tosp_fuzzy_sp_fraction = ParamsLookup.FindDouble(m, "tosp_fuzzy_sp_fraction");
        tosp_min_sane_kn_sp = ParamsLookup.FindDouble(m, "tosp_min_sane_kn_sp");
        tosp_init_guess_kn_mult = ParamsLookup.FindDouble(m, "tosp_init_guess_kn_mult");
        tosp_init_guess_xht_mult = ParamsLookup.FindDouble(m, "tosp_init_guess_xht_mult");
        tosp_max_sane_kn_thresh = ParamsLookup.FindDouble(m, "tosp_max_sane_kn_thresh");
        tosp_flip_caution = ParamsLookup.FindDouble(m, "tosp_flip_caution");
        tosp_large_kerning = ParamsLookup.FindDouble(m, "tosp_large_kerning");
        tosp_dont_fool_with_small_kerns = ParamsLookup.FindDouble(m, "tosp_dont_fool_with_small_kerns");
        tosp_near_lh_edge = ParamsLookup.FindDouble(m, "tosp_near_lh_edge");
        tosp_silly_kn_sp_gap = ParamsLookup.FindDouble(m, "tosp_silly_kn_sp_gap");
        tosp_pass_wide_fuzz_sp_to_context = ParamsLookup.FindDouble(m, "tosp_pass_wide_fuzz_sp_to_context");

        // tordmain.cpp ///////////////////////////////////////////
        textord_no_rejects = ParamsLookup.FindBool(m, "textord_no_rejects");
        textord_show_blobs = ParamsLookup.FindBool(m, "textord_show_blobs");
        textord_show_boxes = ParamsLookup.FindBool(m, "textord_show_boxes");
        textord_max_noise_size = ParamsLookup.FindInt(m, "textord_max_noise_size");
        textord_baseline_debug = ParamsLookup.FindInt(m, "textord_baseline_debug");
        textord_noise_area_ratio = ParamsLookup.FindDouble(m, "textord_noise_area_ratio");
        textord_initialx_ile = ParamsLookup.FindDouble(m, "textord_initialx_ile");
        textord_initialasc_ile = ParamsLookup.FindDouble(m, "textord_initialasc_ile");
        textord_noise_sizefraction = ParamsLookup.FindInt(m, "textord_noise_sizefraction");
        textord_noise_sizelimit = ParamsLookup.FindDouble(m, "textord_noise_sizelimit");
        textord_noise_translimit = ParamsLookup.FindInt(m, "textord_noise_translimit");
        textord_noise_normratio = ParamsLookup.FindDouble(m, "textord_noise_normratio");
        textord_noise_rejwords = ParamsLookup.FindBool(m, "textord_noise_rejwords");
        textord_noise_rejrows = ParamsLookup.FindBool(m, "textord_noise_rejrows");
        textord_noise_syfract = ParamsLookup.FindDouble(m, "textord_noise_syfract");
        textord_noise_sxfract = ParamsLookup.FindDouble(m, "textord_noise_sxfract");
        textord_noise_hfract = ParamsLookup.FindDouble(m, "textord_noise_hfract");
        textord_noise_sncount = ParamsLookup.FindInt(m, "textord_noise_sncount");
        textord_noise_rowratio = ParamsLookup.FindDouble(m, "textord_noise_rowratio");
        textord_noise_debug = ParamsLookup.FindBool(m, "textord_noise_debug");
        textord_blshift_maxshift = ParamsLookup.FindDouble(m, "textord_blshift_maxshift");
        textord_blshift_xfraction = ParamsLookup.FindDouble(m, "textord_blshift_xfraction");
    }

    // textord.h: Textord::use_cjk_fp_model.
    internal bool use_cjk_fp_model()
    {
        return use_cjk_fp_model_;
    }

    // textord.h: Textord::set_use_cjk_fp_model.
    internal void set_use_cjk_fp_model(bool flag)
    {
        use_cjk_fp_model_ = flag;
    }

    // edgblob.cpp: extract_edges (a free function upstream). The port keeps the EdgBlob object of this
    // class, which holds the parameters, so the call goes through it. Used by Tesseract::PrepareForTessOCR.
    internal void extract_edges(Image pix, BLOCK block)
    {
        edgblob_.extract_edges(pix, block);
    }

    // A call site of a stage that is ported by a later task: it always throws. The method is not
    // marked as throwing for the compiler, so the code after the call is still compiled and kept
    // for the day the stage exists.
    private static void NotYetPorted(string stage)
    {
        throw new NotImplementedException(stage);
    }

    // textord.cpp: Textord::CleanupSingleRowResult.
    // If we were supposed to return only a single textline, and there is more
    // than one, clean up and leave only the best.
    internal void CleanupSingleRowResult(PageSegMode pageseg_mode, PAGE_RES page_res)
    {
        if (PageSegModes.PSM_LINE_FIND_ENABLED(pageseg_mode) || PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            return; // No cleanup required.
        }
        PAGE_RES_IT it = new PAGE_RES_IT(page_res);
        // Find the best row, being the greatest mean word conf.
        float row_total_conf = 0.0f;
        int row_word_count = 0;
        ROW_RES? best_row = null;
        float best_conf = 0.0f;
        for (it.restart_page(); it.word() != null; it.forward())
        {
            WERD_RES word = it.word()!;
            row_total_conf += word.best_choice!.certainty();
            ++row_word_count;
            if (!ReferenceEquals(it.next_row(), it.row()))
            {
                row_total_conf /= row_word_count;
                if (best_row == null || best_conf < row_total_conf)
                {
                    best_row = it.row();
                    best_conf = row_total_conf;
                }
                row_total_conf = 0.0f;
                row_word_count = 0;
            }
        }
        // Now eliminate any word not in the best row.
        for (it.restart_page(); it.word() != null; it.forward())
        {
            if (!ReferenceEquals(it.row(), best_row))
            {
                it.DeleteCurrentWord();
            }
        }
    }

    // textord.cpp: Textord::TextordPage.
    // Make the textlines and words inside each block.
    // binary_pix is mandatory and is the binarized input after line removal.
    // grey_pix is optional, but if present must match the binary_pix in size,
    // and must be a *real* grey image instead of binary_pix * 255.
    // thresholds_pix is expected to be present iff grey_pix is present and
    // can be an integer factor reduction of the grey_pix. It represents the
    // thresholds that were used to create the binary_pix from the grey_pix.
    // diacritic_blobs contain small confusing components that should be added
    // to the appropriate word(s) in case they are really diacritics.
    internal void TextordPage(PageSegMode pageseg_mode, FCOORD reskew, int width, int height,
                              Image binary_pix, Image? thresholds_pix, Image? grey_pix,
                              bool use_box_bottoms, BLOBNBOX_LIST diacritic_blobs,
                              BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks, ref float gradient)
    {
        page_tr_.set_x((short)width);
        page_tr_.set_y((short)height);
        if (to_blocks.Empty())
        {
            // AutoPageSeg was not used, so we need to find_components first.
            find_components(binary_pix, blocks, to_blocks);
            TO_BLOCK_IT it = new TO_BLOCK_IT(to_blocks);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                TO_BLOCK to_block = it.Data();
                // Compute the edge offsets whether or not there is a grey_pix.
                // We have by-passed auto page seg, so we have to run it here.
                // By page segmentation mode there is no non-text to avoid running on.
                to_block.ComputeEdgeOffsets(thresholds_pix, grey_pix);
            }
        }
        else if (!PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            // AutoPageSeg does not need to find_components as it did that already.
            // Filter_blobs sets up the TO_BLOCKs the same as find_components does.
            filter_blobs(page_tr_, to_blocks, true);
        }

        if (to_blocks.Empty())
        {
            throw new TessErrorException("Textord.TextordPage: ASSERT_HOST(!to_blocks->empty()) failed.");
        }
        if (pageseg_mode == PageSegMode.PSM_SINGLE_BLOCK_VERT_TEXT)
        {
            FCOORD anticlockwise90 = new FCOORD(0.0f, 1.0f);
            FCOORD clockwise90 = new FCOORD(0.0f, -1.0f);
            TO_BLOCK_IT it = new TO_BLOCK_IT(to_blocks);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                TO_BLOCK to_block = it.Data();
                BLOCK block = to_block.block!;
                // Create a fake poly_block in block from its bounding box.
                block.pdblk.set_poly_block(new POLY_BLOCK(block.pdblk.bounding_box(), PolyBlockType.PT_VERTICAL_TEXT));
                // Rotate the to_block along with its contained block and blobnbox lists.
                to_block.rotate(anticlockwise90);
                // Set the block's rotation values to obey the convention followed in
                // layout analysis for vertical text.
                block.set_re_rotation(clockwise90);
                block.set_classify_rotation(clockwise90);
            }
        }

        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
        TO_BLOCK to_block0 = to_block_it.Data();
        // Make the rows in the block.
        // Do it the old fashioned way.
        if (PageSegModes.PSM_LINE_FIND_ENABLED(pageseg_mode))
        {
            gradient = makerow.make_rows(page_tr_, to_blocks);
        }
        else if (!PageSegModes.PSM_SPARSE(pageseg_mode))
        {
            // RAW_LINE, SINGLE_LINE, SINGLE_WORD and SINGLE_CHAR all need a single row.
            gradient = makerow.make_single_row(pageseg_mode != PageSegMode.PSM_RAW_LINE, to_block0, to_blocks);
        }
        else
        {
            gradient = 0.0f;
        }
        BaselineDetect baseline_detector = new BaselineDetect(textord_baseline_debug.Value, reskew, to_blocks,
                                                              ccstruct_.Params.GlobalParams);
        baseline_detector.ComputeStraightBaselines(use_box_bottoms);
        baseline_detector.ComputeBaselineSplinesAndXheights(page_tr_, pageseg_mode != PageSegMode.PSM_RAW_LINE,
                                                            textord_heavy_nr.Value, textord_show_final_rows.Value,
                                                            this);
        // Now make the words in the lines.
        if (PageSegModes.PSM_WORD_FIND_ENABLED(pageseg_mode))
        {
            // SINGLE_LINE uses the old word maker on the single line.
            wordseg.make_words(this, page_tr_, gradient, to_blocks);
        }
        else
        {
            // SINGLE_WORD and SINGLE_CHAR cram all the blobs into a
            // single word, and in SINGLE_CHAR mode, all the outlines
            // go in a single blob.
            Wordseg.make_single_word(pageseg_mode == PageSegMode.PSM_SINGLE_CHAR, to_block0.get_rows(),
                                     to_block0.block!.row_list());
        }
        // Remove empties.
        cleanup_blocks(PageSegModes.PSM_WORD_FIND_ENABLED(pageseg_mode), blocks);
        TransferDiacriticsToBlockGroups(diacritic_blobs, blocks);
        // Compute the margins for each row in the block, to be used later for
        // paragraph detection.
        BLOCK_IT b_it = new BLOCK_IT(blocks);
        for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
        {
            b_it.Data().compute_row_margins();
        }
    }
}
