// Port of Tesseract 5.5.5 src/textord/cjkpitch.h and src/textord/cjkpitch.cpp (Hiroshi Takenaka, Google,
// Apache License 2.0): the fixed-pitch test and the character pitch of CJK text (compute_fixed_pitch_cjk), with
// its classes SimpleStats, LocalCorrelation, FPChar, FPRow and FPAnalyzer.
//
// Also here: find_repeated_chars of src/textord/topitch.cpp. Its only caller in this port is FPAnalyzer, which
// calls it for every block of the page, so it lives in this file as an internal helper. The other caller of
// upstream, compute_fixed_pitch in topitch.cpp, is not ported yet (M3.11) and TopPitch.cs is not changed here.
//
// Not ported, and why:
// - The debug output: FPRow::DebugOutputResult, FPAnalyzer::DebugOutputResult, the tprintf calls of
//   compute_fixed_pitch_cjk under textord_debug_pitch_test (that parameter is not read), the diagnostic dump
//   of find_repeated_chars before its ASSERT_HOST, and the box prints of the debug output. None of them changes
//   the result.
// - The parameter textord_debug_pitch_test (topitch.cpp): it controls the debug output above only.
// - num_empty_rows_ of FPAnalyzer: upstream counts the rows with at most one character and never reads the count.
// - The parameter textord_space_size_is_variable (cjkpitch.cpp) is ported: the caller passes its value.
//
// Notes on fidelity:
// - upstream page_tr is stored by FPAnalyzer and never read. The port takes the parameter and does not store it.
// - std::sort is replaced by StdAlgorithms.Sort, which has the element order of the native sort (the sorts of
//   SimpleStats and LocalCorrelation are not stable, so the order of equal keys matters).
// - The size_t values of upstream are int here. Every index and count is far below int.MaxValue, and the
//   unsigned arithmetic of upstream (for example i - j with j = -1) gives the same values as the signed one.
// - float and double are used where upstream uses them, with the same order of the operations.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;

namespace Tesseract.Textord;

/// <summary>Function to test the fixed-pitchness of CJK text (cjkpitch.h: compute_fixed_pitch_cjk).</summary>
internal static class CjkPitch
{
    // cjkpitch.cpp: kFPTolerance. Allow +/-10% error for character pitch / body size.
    private const float kFPTolerance = 0.1f;

    // cjkpitch.cpp: kFixedPitchThreshold. Minimum ratio of "good" character pitch for a row to be considered to be
    // fixed-pitch.
    private const float kFixedPitchThreshold = 0.35f;

    // cjkpitch.cpp: the number of good pitches of a row that makes its own estimation enough (the literal 5 of
    // FPAnalyzer::EstimatePitch).
    private const int kEnoughGoodPitches = 5;

    // cjkpitch.cpp: ToTDimension. Convert a float coordinate to TDimension, clamping out-of-range values so that
    // the conversion is well-defined even for corrupt or unusual input.
    internal static short ToTDimension(float value)
    {
        return (short)Math.Clamp((double)value, (double)short.MinValue, (double)short.MaxValue);
    }

    // cjkpitch.cpp: compute_fixed_pitch_cjk. This function assumes that a fixed-pitch CJK text has following
    // characteristics: most glyphs fit within the same sized square (imaginary body), the text is not space-delimited,
    // and a character may consist of multiple unconnected blobs. It works in two passes: pass 1 finds the good blobs
    // of every row and estimates the character pitch of the row from them; pass 2 fits the blobs into fixed-pitch
    // character cells, iteratively. The result is written to the attributes of the TO_ROWs.
    // (If a row is considered to be proportional, pitch_decision for the row is set to PITCH_CORR_PROP and the
    // later phase (i.e. Textord::to_spacing()) should determine its spacing parameters.)
    // This function doesn't provide all information required by fixed_pitch_words() and the rows need to be
    // processed with make_prop_words() even if they are fixed pitched.
    internal static void compute_fixed_pitch_cjk(ICOORD page_tr,              // top right, not used
                                                 TO_BLOCK_LIST port_blocks,   // input list
                                                 bool textord_space_size_is_variable)
    {
        FPAnalyzer analyzer = new FPAnalyzer(port_blocks, textord_space_size_is_variable);
        if (analyzer.num_rows() == 0)
        {
            return;
        }
        analyzer.Pass1Analyze();
        analyzer.EstimatePitch(true);
        // Perform pass1 analysis again with the initial estimation of row pitches, for better estimation.
        analyzer.Pass1Analyze();
        analyzer.EstimatePitch(true);

        // Early exit if the page doesn't seem to contain fixed pitch rows.
        if (!analyzer.maybe_fixed_pitch())
        {
            return;
        }

        uint iteration = 0;
        do
        {
            analyzer.MergeFragments();
            analyzer.FinalizeLargeChars();
            analyzer.EstimatePitch(false);
            iteration++;
        }
        while (analyzer.Pass2Analyze() && iteration < analyzer.max_iteration());

        analyzer.OutputEstimations();
    }

    // topitch.cpp: find_repeated_chars. Extract marked leader blobs and put them into words in advance of fixed
    // pitch checking and word generation.
    internal static void find_repeated_chars(TO_BLOCK block)
    {
        if (block.block == null)
        {
            throw new TessErrorException("find_repeated_chars: ASSERT_HOST(block->block) failed.");
        }
        POLY_BLOCK? pb = block.block.pdblk.poly_block();
        if (pb != null && !pb.IsText())
        {
            return; // Don't find repeated chars in non-text blocks.
        }
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        if (row_it.Empty())
        {
            return; // empty block
        }
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            TO_ROW row = row_it.Data();
            BLOBNBOX_IT box_it = new BLOBNBOX_IT(row.blob_list());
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
                    int blobcount = 1;
                    int repeated_set = box_it.Data().repeated_set();
                    BLOBNBOX_IT search_it = new BLOBNBOX_IT(box_it); // forward search
                    search_it.Forward();
                    while (!search_it.AtFirst() && search_it.Data().repeated_set() == repeated_set)
                    {
                        blobcount++;
                        search_it.Forward();
                    }

                    // After the call to make_real_word() all the blobs from this repeated set will be removed from
                    // the blob list. box_it will be set to point to the blob after the end of the extracted sequence.
                    WERD word = Wordseg.make_real_word(box_it, blobcount, box_it.AtFirst(), 1);
                    if (!(box_it.Empty() || !box_it.Data().joined_to_prev()))
                    {
                        throw new TessErrorException("find_repeated_chars: ASSERT_HOST(box_it.empty() || !box_it.data()->joined_to_prev()) failed.");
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

    // cjkpitch.cpp: SimpleStats. Rank statistics for a small collection of float values.
    private sealed class SimpleStats
    {
        private bool finalized_ = false;
        private readonly List<float> values_ = new List<float>();

        // cjkpitch.cpp: SimpleStats::Clear.
        internal void Clear()
        {
            values_.Clear();
            finalized_ = false;
        }

        // cjkpitch.cpp: SimpleStats::Add.
        internal void Add(float value)
        {
            values_.Add(value);
            finalized_ = false;
        }

        // cjkpitch.cpp: SimpleStats::Finish.
        internal void Finish()
        {
            StdAlgorithms.Sort<float>(CollectionsMarshal.AsSpan(values_), (a, b) => a < b);
            finalized_ = true;
        }

        // cjkpitch.cpp: SimpleStats::ile.
        internal float ile(double frac)
        {
            if (!finalized_)
            {
                Finish();
            }
            if (values_.Count == 0)
            {
                return 0.0f;
            }
            if (frac >= 1.0)
            {
                return values_[values_.Count - 1];
            }
            if (frac <= 0.0 || values_.Count == 1)
            {
                return values_[0];
            }
            int index = (int)((values_.Count - 1) * frac);
            float reminder = (float)((values_.Count - 1) * frac - index);
            return values_[index] * (1.0f - reminder) + values_[index + 1] * reminder;
        }

        // cjkpitch.cpp: SimpleStats::median.
        internal float median()
        {
            return ile(0.5);
        }

        // cjkpitch.cpp: SimpleStats::minimum.
        internal float minimum()
        {
            if (!finalized_)
            {
                Finish();
            }
            if (values_.Count == 0)
            {
                return 0.0f;
            }
            return values_[0];
        }

        // cjkpitch.cpp: SimpleStats::empty.
        internal bool empty()
        {
            return values_.Count == 0;
        }

        // cjkpitch.cpp: SimpleStats::size.
        internal int size()
        {
            return values_.Count;
        }
    }

    // cjkpitch.cpp: float_pair. A sample of the statistics of LocalCorrelation.
    private struct float_pair
    {
        internal float x;
        internal float y;
        internal int vote;
    }

    // cjkpitch.cpp: LocalCorrelation. Statistics for a small collection of float pairs (x, y).
    // EstimateYFor(x, r) returns the estimated y at x, based on existing samples between x*(1-r) ~ x*(1+r).
    private sealed class LocalCorrelation
    {
        private bool finalized_;
        private readonly List<float_pair> values_ = new List<float_pair>();

        // cjkpitch.cpp: LocalCorrelation::LocalCorrelation.
        internal LocalCorrelation()
        {
            finalized_ = false;
        }

        // cjkpitch.cpp: LocalCorrelation::Finish. The sort is by x only, as upstream.
        internal void Finish()
        {
            StdAlgorithms.Sort<float_pair>(CollectionsMarshal.AsSpan(values_), (a, b) => a.x < b.x);
            finalized_ = true;
        }

        // cjkpitch.cpp: LocalCorrelation::Clear.
        internal void Clear()
        {
            finalized_ = false;
        }

        // cjkpitch.cpp: LocalCorrelation::Add.
        internal void Add(float x, float y, int v)
        {
            float_pair value = new float_pair();
            value.x = x;
            value.y = y;
            value.vote = v;
            values_.Add(value);
            finalized_ = false;
        }

        // cjkpitch.cpp: LocalCorrelation::EstimateYFor.
        internal float EstimateYFor(float x, float r)
        {
            if (!finalized_)
            {
                throw new TessErrorException("LocalCorrelation::EstimateYFor: ASSERT_HOST(finalized_) failed.");
            }
            int start = 0;
            int end = values_.Count;

            // Because the number of samples (used_) is assumed to be small, just use linear search to find values
            // within the range.
            while (start < values_.Count && values_[start].x < x * (1 - r))
            {
                start++;
            }
            while (end > 0 && values_[end - 1].x > x * (1 + r))
            {
                end--;
            }

            // Fall back to the global average if there are no data within r of x.
            if (start >= end)
            {
                start = 0;
                end = values_.Count;
            }

            // Compute weighted average of the values.
            float rc = 0;
            int vote = 0;
            for (int i = start; i < end; i++)
            {
                rc += values_[i].vote * x * values_[i].y / values_[i].x;
                vote += values_[i].vote;
            }
            return vote == 0 ? 0.0f : rc / vote;
        }
    }

    // cjkpitch.cpp: FPChar. Class to represent a character on a fixed pitch row. A FPChar may consist of multiple
    // blobs (BLOBNBOX's).
    private sealed class FPChar
    {
        // cjkpitch.cpp: FPChar::Alignment.
        internal enum Alignment
        {
            ALIGN_UNKNOWN,
            ALIGN_GOOD,
            ALIGN_BAD,
        }

        // Rectangle region considered to be occupied by this character. It could be bigger than the bounding box.
        private TBOX box_ = new TBOX();

        // Real bounding box of this character.
        private TBOX real_body_ = new TBOX();

        // The last blob of this character. The first blob (from_ upstream) is not read by the upstream code.
        private BLOBNBOX? to_;

        // Number of blobs that belong to this character.
        private int num_blobs_;

        // Maximum x gap between the blobs.
        private int max_gap_;

        // True if alignment/fragmentation decision for this character is finalized.
        private bool final_;

        // Alignment status.
        private Alignment alignment_;

        // True if this is a fragmented blob that needs to be merged to the previous character.
        private bool merge_to_prev_;

        // True if this character is merged to another one and needs to be deleted.
        private bool delete_flag_;

        // cjkpitch.cpp: FPChar::FPChar.
        internal FPChar()
        {
            box_ = new TBOX();
            real_body_ = new TBOX();
            to_ = null;
            num_blobs_ = 0;
            max_gap_ = 0;
            final_ = false;
            alignment_ = Alignment.ALIGN_UNKNOWN;
            merge_to_prev_ = false;
            delete_flag_ = false;
        }

        // cjkpitch.cpp: FPChar::Init. Initialize from blob.
        internal void Init(BLOBNBOX blob)
        {
            box_ = blob.bounding_box();
            real_body_ = box_;
            to_ = blob;
            num_blobs_ = 1;
        }

        // cjkpitch.cpp: FPChar::Merge. Merge this character with "next". The "next" character should consist of
        // succeeding blobs on the same row.
        internal void Merge(FPChar next)
        {
            int gap = real_body_.x_gap(next.real_body_);
            if (gap > max_gap_)
            {
                max_gap_ = gap;
            }
            box_ = box_ + next.box_;
            real_body_ = real_body_ + next.real_body_;
            to_ = next.to_;
            num_blobs_ += next.num_blobs_;
        }

        // cjkpitch.cpp: FPChar::box.
        internal TBOX box()
        {
            return box_;
        }

        // cjkpitch.cpp: FPChar::set_box.
        internal void set_box(TBOX box)
        {
            box_ = box;
        }

        // cjkpitch.cpp: FPChar::real_body.
        internal TBOX real_body()
        {
            return real_body_;
        }

        // cjkpitch.cpp: FPChar::is_final.
        internal bool is_final()
        {
            return final_;
        }

        // cjkpitch.cpp: FPChar::set_final.
        internal void set_final(bool flag)
        {
            final_ = flag;
        }

        // cjkpitch.cpp: FPChar::alignment.
        internal Alignment alignment()
        {
            return alignment_;
        }

        // cjkpitch.cpp: FPChar::set_alignment.
        internal void set_alignment(Alignment alignment)
        {
            alignment_ = alignment;
        }

        // cjkpitch.cpp: FPChar::merge_to_prev.
        internal bool merge_to_prev()
        {
            return merge_to_prev_;
        }

        // cjkpitch.cpp: FPChar::set_merge_to_prev.
        internal void set_merge_to_prev(bool flag)
        {
            merge_to_prev_ = flag;
        }

        // cjkpitch.cpp: FPChar::delete_flag.
        internal bool delete_flag()
        {
            return delete_flag_;
        }

        // cjkpitch.cpp: FPChar::set_delete_flag.
        internal void set_delete_flag(bool flag)
        {
            delete_flag_ = flag;
        }

        // cjkpitch.cpp: FPChar::max_gap.
        internal int max_gap()
        {
            return max_gap_;
        }

        // cjkpitch.cpp: FPChar::num_blobs.
        internal int num_blobs()
        {
            return num_blobs_;
        }
    }

    // cjkpitch.cpp: FPRow. Class to represent a fixed pitch row, as a linear collection of FPChar's.
    private sealed class FPRow
    {
        // Whether a space is allowed to have a variable width (textord_space_size_is_variable).
        private readonly bool textord_space_size_is_variable;

        private float pitch_ = 0.0f;           // Character pitch.
        private float estimated_pitch_ = 0.0f; // equal to pitch_ if pitch_ is considered to be good enough.
        private float height_ = 0.0f;          // Character height.
        private float gap_ = 0.0f;             // Minimum gap between characters.

        // Pitches between any two successive characters.
        private readonly SimpleStats all_pitches_ = new SimpleStats();

        // Gaps between any two successive characters.
        private readonly SimpleStats all_gaps_ = new SimpleStats();

        // Pitches between any two successive characters that are consistent with the fixed pitch model.
        private readonly SimpleStats good_pitches_ = new SimpleStats();

        // Gaps between any two successive characters that are consistent with the fixed pitch model.
        private readonly SimpleStats good_gaps_ = new SimpleStats();
        private readonly SimpleStats heights_ = new SimpleStats();
        private readonly List<FPChar> characters_ = new List<FPChar>();
        private TO_ROW? real_row_ = null; // Underlying TD_ROW for this row.

        // cjkpitch.cpp: FPRow::FPRow.
        internal FPRow(bool space_size_is_variable)
        {
            textord_space_size_is_variable = space_size_is_variable;
        }

        // cjkpitch.cpp: FPRow::Init. Initialize from TD_ROW.
        internal void Init(TO_ROW row)
        {
            if (row.xheight <= 0)
            {
                throw new TessErrorException("FPRow::Init: ASSERT_HOST(row->xheight > 0) failed.");
            }
            real_row_ = row;
            real_row_.pitch_decision = PITCH_TYPE.PITCH_CORR_PROP; // Default decision.
            BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());

            // Initialize characters_ and compute the initial estimation of character height.
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                if (is_interesting_blob(blob_it.Data()))
                {
                    FPChar fp_char = new FPChar();
                    fp_char.Init(blob_it.Data());

                    // Merge unconditionally if two blobs overlap.
                    if (characters_.Count > 0 && significant_overlap(fp_char.box(), characters_[characters_.Count - 1].box()))
                    {
                        characters_[characters_.Count - 1].Merge(fp_char);
                    }
                    else
                    {
                        characters_.Add(fp_char);
                    }
                    TBOX bound = blob_it.Data().bounding_box();
                    if (bound.height() * 3.0 > bound.width())
                    {
                        heights_.Add(bound.height());
                    }
                }
            }
            heights_.Finish();
            height_ = heights_.ile(0.875);
        }

        // cjkpitch.cpp: FPRow::OutputEstimations. Output pitch estimation results to attributes of TO_ROW.
        internal void OutputEstimations()
        {
            TO_ROW real_row = real_row_!;
            if (good_pitches_.empty())
            {
                pitch_ = 0.0f;
                real_row.pitch_decision = PITCH_TYPE.PITCH_CORR_PROP;
                return;
            }
            pitch_ = good_pitches_.median();
            real_row.fixed_pitch = pitch_;

            // good_gaps_.ile(0.125) can be large if most characters on the row are skinny. Use pitch_ - height_
            // instead if it's smaller, but positive.
            float kern = Math.Min(good_gaps_.ile(0.125), Math.Max(pitch_ - height_, 0.0f));
            real_row.kern_size = kern;
            real_row.pr_nonsp = kern;
            real_row.body_size = pitch_ - real_row.kern_size;
            if (good_pitches_.size() < all_pitches_.size() * kFixedPitchThreshold)
            {
                // If more than half of the characters of a line don't fit to the fixed pitch model, consider the line
                // to be proportional. 50% seems to be a good threshold in practice as well.
                // Anyway we store estimated values (fixed_pitch, kern_size, etc.) in real_row_ as a partial estimation
                // result and try to use them in the normalization process.
                real_row.pitch_decision = PITCH_TYPE.PITCH_CORR_PROP;
                return;
            }
            else if (good_pitches_.size() > all_pitches_.size() * 0.75)
            {
                real_row.pitch_decision = PITCH_TYPE.PITCH_DEF_FIXED;
            }
            else
            {
                real_row.pitch_decision = PITCH_TYPE.PITCH_CORR_FIXED;
            }
            real_row.space_size = pitch_;
            real_row.pr_space = pitch_;

            // Set min_space to 50% of character pitch so that we can break CJK text at a half-width space after
            // punctuation.
            real_row.min_space = (int)((pitch_ + good_gaps_.minimum()) * 0.5);

            // Don't consider a quarter space as a real space, because it's used for line justification in
            // traditional Japanese books.
            real_row.max_nonspace = (int)Math.Max(pitch_ * 0.25 + good_gaps_.minimum(), (double)good_gaps_.ile(0.875));
            int space_threshold = Math.Min((real_row.max_nonspace + real_row.min_space) / 2, (int)real_row.xheight);

            // Make max_nonspace larger than any intra-character gap so that make_prop_words() won't break a row at
            // the middle of a character.
            for (int i = 0; i < num_chars(); ++i)
            {
                if (characters_[i].max_gap() > real_row.max_nonspace)
                {
                    real_row.max_nonspace = characters_[i].max_gap();
                }
            }
            real_row.space_threshold = Math.Min((real_row.max_nonspace + real_row.min_space) / 2, (int)real_row.xheight);
            real_row.used_dm_model = false;

            // Setup char_cells.
            ICOORDELT_LIST char_cells = real_row.char_cells;
            ICOORDELT_IT cell_it = new ICOORDELT_IT(char_cells);
            ICOORDELT cell = new ICOORDELT(real_body(0).left(), 0);
            cell_it.AddAfterThenMove(cell);
            int right = real_body(0).right();
            for (int i = 1; i < num_chars(); ++i)
            {
                // Put a word break if gap between two characters is bigger than space_threshold. Don't break if none
                // of two characters couldn't be "finalized", because maybe they need to be merged to one character.
                if ((is_final(i - 1) || is_final(i)) && real_body(i - 1).x_gap(real_body(i)) > space_threshold)
                {
                    cell = new ICOORDELT((short)(right + 1), 0);
                    cell_it.AddAfterThenMove(cell);
                    while (right + pitch_ < box(i).left())
                    {
                        right = (int)(right + pitch_);
                        cell = new ICOORDELT((short)(right + 1), 0);
                        cell_it.AddAfterThenMove(cell);
                    }
                    right = box(i).left();
                }
                cell = new ICOORDELT((short)((right + real_body(i).left()) / 2), 0);
                cell_it.AddAfterThenMove(cell);
                right = real_body(i).right();
            }
            cell = new ICOORDELT((short)(right + 1), 0);
            cell_it.AddAfterThenMove(cell);

            // TODO(takenaka): add code to store alignment/fragmentation information to blobs so that it can be reused
            // later, e.g. in recognition phase.
        }

        // cjkpitch.cpp: FPRow::EstimatePitch. Estimate character pitch of this row, based on current alignment status
        // of underlying FPChar's. The argument pass1 can be set to true if the function is called after
        // Pass1Analyze(), to eliminate some redundant computation.
        internal void EstimatePitch(bool pass1)
        {
            good_pitches_.Clear();
            all_pitches_.Clear();
            good_gaps_.Clear();
            all_gaps_.Clear();
            heights_.Clear();
            if (num_chars() == 0)
            {
                return;
            }
            int cx0;
            int cx1;
            bool prev_was_good = is_good(0);
            cx0 = (int)center_x(0);
            heights_.Add(box(0).height());
            for (int i = 1; i < num_chars(); i++)
            {
                cx1 = (int)center_x(i);
                int pitch = cx1 - cx0;
                int gap = Math.Max(0, real_body(i - 1).x_gap(real_body(i)));
                heights_.Add(box(i).height());

                // Ignore if the pitch is too close. But don't ignore wide pitch may be the result of large tracking.
                if (pitch > height_ * 0.5)
                {
                    all_pitches_.Add(pitch);
                    all_gaps_.Add(gap);
                    if (is_good(i))
                    {
                        // In pass1 (after Pass1Analyze()), all characters marked as "good" have a good consistent pitch
                        // with their previous characters. However, it's not true in pass2 and a good character may have
                        // a good pitch only between its successor. So we collect only pitch values between two good
                        // characters. and within tolerance in pass2.
                        if (pass1 || (prev_was_good && Math.Abs(estimated_pitch_ - pitch) < kFPTolerance * estimated_pitch_))
                        {
                            good_pitches_.Add(pitch);
                            if (!is_box_modified(i - 1) && !is_box_modified(i))
                            {
                                good_gaps_.Add(gap);
                            }
                        }
                        prev_was_good = true;
                    }
                    else
                    {
                        prev_was_good = false;
                    }
                }
                cx0 = cx1;
            }
            good_pitches_.Finish();
            all_pitches_.Finish();
            good_gaps_.Finish();
            all_gaps_.Finish();
            heights_.Finish();
            height_ = heights_.ile(0.875);
            if (all_pitches_.empty())
            {
                pitch_ = 0.0f;
                gap_ = 0.0f;
            }
            else if (good_pitches_.size() < 2)
            {
                // We don't have enough data to estimate the pitch of this row yet. Use median of all pitches as the
                // initial guess.
                pitch_ = all_pitches_.median();
                if (!(pitch_ > 0.0f))
                {
                    throw new TessErrorException("FPRow::EstimatePitch: ASSERT_HOST(pitch_ > 0.0f) failed.");
                }
                gap_ = all_gaps_.ile(0.125);
            }
            else
            {
                pitch_ = good_pitches_.median();
                if (!(pitch_ > 0.0f))
                {
                    throw new TessErrorException("FPRow::EstimatePitch: ASSERT_HOST(pitch_ > 0.0f) failed.");
                }
                gap_ = good_gaps_.ile(0.125);
            }
        }

        // cjkpitch.cpp: FPRow::Pass1Analyze. Check each character if it has good character pitches between its
        // predecessor and its successor and set its alignment status. If we already calculated the estimated pitch for
        // this row, the value is used. If we didn't, a character is considered to be good, if the pitches between its
        // predecessor and its successor are almost equal.
        internal void Pass1Analyze()
        {
            if (num_chars() < 2)
            {
                return;
            }
            if (estimated_pitch_ > 0.0f)
            {
                for (int i = 2; i < num_chars(); i++)
                {
                    if (is_good_pitch(estimated_pitch_, box(i - 2), box(i - 1)) && is_good_pitch(estimated_pitch_, box(i - 1), box(i)))
                    {
                        mark_good(i - 1);
                    }
                }
            }
            else
            {
                for (int i = 2; i < num_chars(); i++)
                {
                    if (is_good_pitch(box_pitch(box(i - 2), box(i - 1)), box(i - 1), box(i)))
                    {
                        mark_good(i - 1);
                    }
                }
            }
            characters_[0].set_alignment(characters_[1].alignment());
            characters_[num_chars() - 1].set_alignment(characters_[num_chars() - 2].alignment());
        }

        // cjkpitch.cpp: FPRow::Pass2Analyze. Find characters that fit nicely into one imaginary body next to a
        // character which is already finalized. Then mark them as character fragments.
        internal bool Pass2Analyze()
        {
            bool changed = false;
            if (num_chars() <= 1 || estimated_pitch_ == 0.0f)
            {
                return false;
            }
            for (int i = 0; i < num_chars(); i++)
            {
                if (is_final(i))
                {
                    continue;
                }
                FPChar.Alignment alignment = characters_[i].alignment();
                bool intersecting = false;
                bool not_intersecting = false;
                if (i < num_chars() - 1 && is_final(i + 1))
                {
                    // Next character is already finalized. Estimate the imaginary body including this character based
                    // on the character. Skip whitespace if necessary.
                    bool skipped_whitespaces = false;
                    float c1 = (float)(center_x(i + 1) - 1.5 * estimated_pitch_);
                    while (c1 > box(i).right())
                    {
                        skipped_whitespaces = true;
                        c1 -= estimated_pitch_;
                    }
                    TBOX ibody = new TBOX(ToTDimension(c1), box(i).bottom(), ToTDimension(c1 + estimated_pitch_), box(i).top());

                    // Collect all characters that mostly fit in the region. Also, their union height shouldn't be too big.
                    int j = i;
                    TBOX merged = new TBOX();
                    while (j >= 0 && !is_final(j) && mostly_overlap(ibody, box(j))
                           && merged.bounding_union(box(j)).height() < estimated_pitch_ * (1 + kFPTolerance))
                    {
                        merged = merged + box(j);
                        j--;
                    }
                    if (j >= 0 && significant_overlap(ibody, box(j)))
                    {
                        // character(j) lies on the character boundary and doesn't fit well into the imaginary body.
                        if (!is_final(j))
                        {
                            intersecting = true;
                        }
                    }
                    else
                    {
                        not_intersecting = true;
                        if (i - j > 0)
                        {
                            // Merge character(j+1) ... character(i) because they fit into the body nicely.
                            if (i - j == 1)
                            {
                                // Only one char in the imaginary body.
                                if (!skipped_whitespaces)
                                {
                                    mark_good(i);
                                }

                                // set ibody as bounding box of this character to get better pitch analysis result for
                                // halfwidth glyphs followed by a halfwidth space.
                                if (box(i).width() <= estimated_pitch_ * 0.5)
                                {
                                    ibody = ibody + box(i);
                                    characters_[i].set_box(ibody);
                                }
                                characters_[i].set_merge_to_prev(false);
                                finalize(i);
                            }
                            else
                            {
                                for (int k = i; k > j + 1; k--)
                                {
                                    characters_[k].set_merge_to_prev(true);
                                }
                            }
                        }
                    }
                }
                if (i > 0 && is_final(i - 1))
                {
                    // Now we repeat everything from the opposite side. Previous character is already finalized. Estimate
                    // the imaginary body including this character based on the character.
                    bool skipped_whitespaces = false;
                    float c1 = (float)(center_x(i - 1) + 1.5 * estimated_pitch_);
                    while (c1 < box(i).left())
                    {
                        skipped_whitespaces = true;
                        c1 += estimated_pitch_;
                    }
                    TBOX ibody = new TBOX(ToTDimension(c1 - estimated_pitch_), box(i).bottom(), ToTDimension(c1), box(i).top());
                    int j = i;
                    TBOX merged = new TBOX();
                    while (j < num_chars() && !is_final(j) && mostly_overlap(ibody, box(j))
                           && merged.bounding_union(box(j)).height() < estimated_pitch_ * (1 + kFPTolerance))
                    {
                        merged = merged + box(j);
                        j++;
                    }
                    if (j < num_chars() && significant_overlap(ibody, box(j)))
                    {
                        if (!is_final(j))
                        {
                            intersecting = true;
                        }
                    }
                    else
                    {
                        not_intersecting = true;
                        if (j - i > 0)
                        {
                            if (j - i == 1)
                            {
                                if (!skipped_whitespaces)
                                {
                                    mark_good(i);
                                }
                                if (box(i).width() <= estimated_pitch_ * 0.5)
                                {
                                    ibody = ibody + box(i);
                                    characters_[i].set_box(ibody);
                                }
                                characters_[i].set_merge_to_prev(false);
                                finalize(i);
                            }
                            else
                            {
                                for (int k = i + 1; k < j; k++)
                                {
                                    characters_[k].set_merge_to_prev(true);
                                }
                            }
                        }
                    }
                }

                // This character doesn't fit well into the estimated imaginary bodies. Mark it as bad.
                if (intersecting && !not_intersecting)
                {
                    mark_bad(i);
                }
                if (characters_[i].alignment() != alignment || characters_[i].merge_to_prev())
                {
                    changed = true;
                }
            }
            return changed;
        }

        // cjkpitch.cpp: FPRow::MergeFragments. Merge FPChars marked as character fragments into one.
        internal void MergeFragments()
        {
            int last_char = 0;
            for (int j = 0; j < num_chars(); ++j)
            {
                if (characters_[j].merge_to_prev())
                {
                    characters_[last_char].Merge(characters_[j]);
                    characters_[j].set_delete_flag(true);
                    clear_alignment(last_char);
                    characters_[j - 1].set_merge_to_prev(false);
                }
                else
                {
                    last_char = j;
                }
            }
            DeleteChars();
        }

        // cjkpitch.cpp: FPRow::FinalizeLargeChars. Finalize characters that are already large enough and cannot be
        // merged with others any more.
        internal void FinalizeLargeChars()
        {
            float row_pitch = estimated_pitch();
            for (int i = 0; i < num_chars(); i++)
            {
                if (is_final(i))
                {
                    continue;
                }

                // Finalize if both neighbors are finalized. We have no other choice.
                if (i > 0 && is_final(i - 1) && i < num_chars() - 1 && is_final(i + 1))
                {
                    finalize(i);
                    continue;
                }
                float cx = center_x(i);
                TBOX ibody = new TBOX(
                    (short)(cx - 0.5 * row_pitch),
                    0,
                    (short)(cx + 0.5 * row_pitch),
                    1);
                if (i > 0)
                {
                    // The preceding character significantly intersects with the imaginary body of this character. Let
                    // Pass2Analyze() handle this case.
                    if (x_overlap_fraction(ibody, box(i - 1)) > 0.1)
                    {
                        continue;
                    }
                    if (!is_final(i - 1))
                    {
                        TBOX merged = box(i);
                        merged = merged + box(i - 1);
                        if (merged.width() < row_pitch)
                        {
                            continue;
                        }

                        // This character cannot be finalized yet because it can be merged with the previous one. Again,
                        // let Pass2Analyze() handle this case.
                    }
                }
                if (i < num_chars() - 1)
                {
                    if (x_overlap_fraction(ibody, box(i + 1)) > 0.1)
                    {
                        continue;
                    }
                    if (!is_final(i + 1))
                    {
                        TBOX merged = box(i);
                        merged = merged + box(i + 1);
                        if (merged.width() < row_pitch)
                        {
                            continue;
                        }
                    }
                }
                finalize(i);
            }

            // Update alignment decision. We only consider finalized characters in pass2. E.g. if a finalized character C
            // has another finalized character L on its left and a not-finalized character R on its right, we mark C as
            // good if the pitch between C and L is good, regardless of the pitch between C and R.
            for (int i = 0; i < num_chars(); i++)
            {
                if (!is_final(i))
                {
                    continue;
                }
                bool good_pitch = false;
                bool bad_pitch = false;
                if (i > 0 && is_final(i - 1))
                {
                    if (is_good_pitch(row_pitch, box(i - 1), box(i)))
                    {
                        good_pitch = true;
                    }
                    else
                    {
                        bad_pitch = true;
                    }
                }
                if (i < num_chars() - 1 && is_final(i + 1))
                {
                    if (is_good_pitch(row_pitch, box(i), box(i + 1)))
                    {
                        good_pitch = true;
                    }
                    else
                    {
                        bad_pitch = true;
                    }
                }
                if (good_pitch && !bad_pitch)
                {
                    mark_good(i);
                }
                else if (!good_pitch && bad_pitch)
                {
                    mark_bad(i);
                }
            }
        }

        // cjkpitch.cpp: FPRow::good_pitches.
        internal int good_pitches()
        {
            return good_pitches_.size();
        }

        // cjkpitch.cpp: FPRow::pitch.
        internal float pitch()
        {
            return pitch_;
        }

        // cjkpitch.cpp: FPRow::estimated_pitch.
        internal float estimated_pitch()
        {
            return estimated_pitch_;
        }

        // cjkpitch.cpp: FPRow::set_estimated_pitch.
        internal void set_estimated_pitch(float v)
        {
            estimated_pitch_ = v;
        }

        // cjkpitch.cpp: FPRow::height.
        internal float height()
        {
            return height_;
        }

        // cjkpitch.cpp: FPRow::height_pitch_ratio.
        internal float height_pitch_ratio()
        {
            if (good_pitches_.size() < 2)
            {
                return -1.0f;
            }
            return height_ / good_pitches_.median();
        }

        // cjkpitch.cpp: FPRow::gap.
        internal float gap()
        {
            return gap_;
        }

        // cjkpitch.cpp: FPRow::num_chars.
        internal int num_chars()
        {
            return characters_.Count;
        }

        // cjkpitch.cpp: FPRow::character.
        internal FPChar character(int i)
        {
            return characters_[i];
        }

        // cjkpitch.cpp: FPRow::box.
        internal TBOX box(int i)
        {
            return characters_[i].box();
        }

        // cjkpitch.cpp: FPRow::real_body.
        internal TBOX real_body(int i)
        {
            return characters_[i].real_body();
        }

        // cjkpitch.cpp: FPRow::is_box_modified.
        internal bool is_box_modified(int i)
        {
            return !(characters_[i].box() == characters_[i].real_body());
        }

        // cjkpitch.cpp: FPRow::center_x.
        internal float center_x(int i)
        {
            return (float)((characters_[i].box().left() + characters_[i].box().right()) / 2.0);
        }

        // cjkpitch.cpp: FPRow::is_final.
        internal bool is_final(int i)
        {
            return characters_[i].is_final();
        }

        // cjkpitch.cpp: FPRow::finalize.
        internal void finalize(int i)
        {
            characters_[i].set_final(true);
        }

        // cjkpitch.cpp: FPRow::is_good.
        internal bool is_good(int i)
        {
            return characters_[i].alignment() == FPChar.Alignment.ALIGN_GOOD;
        }

        // cjkpitch.cpp: FPRow::mark_good.
        internal void mark_good(int i)
        {
            characters_[i].set_alignment(FPChar.Alignment.ALIGN_GOOD);
        }

        // cjkpitch.cpp: FPRow::mark_bad.
        internal void mark_bad(int i)
        {
            characters_[i].set_alignment(FPChar.Alignment.ALIGN_BAD);
        }

        // cjkpitch.cpp: FPRow::clear_alignment.
        internal void clear_alignment(int i)
        {
            characters_[i].set_alignment(FPChar.Alignment.ALIGN_UNKNOWN);
        }

        // cjkpitch.cpp: FPRow::x_overlap_fraction.
        private static float x_overlap_fraction(TBOX box1, TBOX box2)
        {
            if (Math.Min(box1.width(), box2.width()) == 0)
            {
                return 0.0f;
            }
            return -box1.x_gap(box2) / (float)Math.Min(box1.width(), box2.width());
        }

        // cjkpitch.cpp: FPRow::mostly_overlap.
        private static bool mostly_overlap(TBOX box1, TBOX box2)
        {
            return x_overlap_fraction(box1, box2) > 0.9;
        }

        // cjkpitch.cpp: FPRow::significant_overlap.
        private static bool significant_overlap(TBOX box1, TBOX box2)
        {
            if (Math.Min(box1.width(), box2.width()) == 0)
            {
                return false;
            }
            int overlap = -box1.x_gap(box2);
            return overlap > 1 || x_overlap_fraction(box1, box2) > 0.1;
        }

        // cjkpitch.cpp: FPRow::box_pitch. The parameter ref of upstream is ref_box here.
        private static float box_pitch(TBOX ref_box, TBOX box)
        {
            return (float)(Math.Abs(ref_box.left() + ref_box.right() - box.left() - box.right()) / 2.0);
        }

        // cjkpitch.cpp: FPRow::is_good_pitch. Check if two neighboring characters satisfy the fixed pitch model.
        private bool is_good_pitch(float pitch, TBOX box1, TBOX box2)
        {
            // Character box shouldn't exceed pitch.
            if (box1.width() >= pitch * (1.0 + kFPTolerance) ||
                box2.width() >= pitch * (1.0 + kFPTolerance) ||
                box1.height() >= pitch * (1.0 + kFPTolerance) ||
                box2.height() >= pitch * (1.0 + kFPTolerance))
            {
                return false;
            }
            float real_pitch = box_pitch(box1, box2);
            if (Math.Abs(real_pitch - pitch) < pitch * kFPTolerance)
            {
                return true;
            }
            if (textord_space_size_is_variable)
            {
                // Hangul characters usually have fixed pitch, but words are delimited by space which can be narrower
                // than characters.
                if (real_pitch > pitch && real_pitch < pitch * 2.0 && real_pitch - box1.x_gap(box2) < pitch)
                {
                    return true;
                }
            }
            return false;
        }

        // cjkpitch.cpp: FPRow::is_interesting_blob.
        private static bool is_interesting_blob(BLOBNBOX blob)
        {
            return !blob.joined_to_prev() && blob.flow() != BlobTextFlowType.BTFT_LEADER;
        }

        // cjkpitch.cpp: FPRow::DeleteChars. Cleanup chars that are already merged to others.
        private void DeleteChars()
        {
            int index = 0;
            for (int i = 0; i < characters_.Count; ++i)
            {
                if (!characters_[i].delete_flag())
                {
                    if (index != i)
                    {
                        characters_[index] = characters_[i];
                    }
                    index++;
                }
            }
            characters_.RemoveRange(index, characters_.Count - index);
        }
    }

    // cjkpitch.cpp: FPAnalyzer. The rows of the page and the state of the estimation.
    private sealed class FPAnalyzer
    {
        private readonly bool textord_space_size_is_variable;
        private readonly List<FPRow> rows_ = new List<FPRow>();
        private int num_tall_rows_;
        private int num_bad_rows_;
        private int max_chars_per_row_;

        // cjkpitch.cpp: FPAnalyzer::FPAnalyzer.
        internal FPAnalyzer(TO_BLOCK_LIST port_blocks, bool space_size_is_variable)
        {
            textord_space_size_is_variable = space_size_is_variable;
            num_tall_rows_ = 0;
            num_bad_rows_ = 0;
            max_chars_per_row_ = 0;
            TO_BLOCK_IT block_it = new TO_BLOCK_IT(port_blocks);
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                TO_BLOCK block = block_it.Data();
                if (!block.get_rows().Empty())
                {
                    if (block.xheight <= 0)
                    {
                        throw new TessErrorException("FPAnalyzer: ASSERT_HOST(block->xheight > 0) failed.");
                    }
                    find_repeated_chars(block);
                }
            }
            for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
            {
                TO_ROW_IT row_it = new TO_ROW_IT(block_it.Data().get_rows());
                for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
                {
                    FPRow row = new FPRow(textord_space_size_is_variable);
                    row.Init(row_it.Data());
                    rows_.Add(row);
                    // num_empty_rows_ of upstream is incremented for rows with at most one character and never read; it
                    // is not kept here.
                    int num_chars = rows_[rows_.Count - 1].num_chars();
                    if (num_chars > max_chars_per_row_)
                    {
                        max_chars_per_row_ = num_chars;
                    }
                }
            }
        }

        // cjkpitch.cpp: FPAnalyzer::Pass1Analyze.
        internal void Pass1Analyze()
        {
            foreach (FPRow row in rows_)
            {
                row.Pass1Analyze();
            }
        }

        // cjkpitch.cpp: FPAnalyzer::EstimatePitch. Estimate character pitch for each row. The argument pass1 can be
        // set to true if the function is called after Pass1Analyze(), to eliminate some redundant computation.
        internal void EstimatePitch(bool pass1)
        {
            LocalCorrelation pitch_height_stats = new LocalCorrelation();
            num_tall_rows_ = 0;
            num_bad_rows_ = 0;
            pitch_height_stats.Clear();
            foreach (FPRow row in rows_)
            {
                row.EstimatePitch(pass1);
                if (row.good_pitches() != 0)
                {
                    pitch_height_stats.Add(row.height() + row.gap(), row.pitch(), row.good_pitches());
                    if (row.height_pitch_ratio() > 1.1)
                    {
                        num_tall_rows_++;
                    }
                }
                else
                {
                    num_bad_rows_++;
                }
            }
            pitch_height_stats.Finish();
            foreach (FPRow row in rows_)
            {
                if (row.good_pitches() >= kEnoughGoodPitches)
                {
                    // We have enough evidences. Just use the pitch estimation from this row.
                    row.set_estimated_pitch(row.pitch());
                }
                else if (row.num_chars() > 1)
                {
                    float estimated_pitch = pitch_height_stats.EstimateYFor(row.height() + row.gap(), 0.1f);

                    // CJK characters are more likely to be fragmented than poorly chopped. So trust the page-level
                    // estimation of character pitch only if it's larger than row-level estimation or row-level
                    // estimation is too large (2x bigger than row height).
                    if (estimated_pitch > row.pitch() || row.pitch() > row.height() * 2.0)
                    {
                        row.set_estimated_pitch(estimated_pitch);
                    }
                    else
                    {
                        row.set_estimated_pitch(row.pitch());
                    }
                }
            }
        }

        // cjkpitch.cpp: FPAnalyzer::maybe_fixed_pitch.
        internal bool maybe_fixed_pitch()
        {
            if (rows_.Count == 0 || rows_.Count <= num_bad_rows_ + num_tall_rows_ + 1)
            {
                return false;
            }
            return true;
        }

        // cjkpitch.cpp: FPAnalyzer::MergeFragments.
        internal void MergeFragments()
        {
            foreach (FPRow row in rows_)
            {
                row.MergeFragments();
            }
        }

        // cjkpitch.cpp: FPAnalyzer::FinalizeLargeChars.
        internal void FinalizeLargeChars()
        {
            foreach (FPRow row in rows_)
            {
                row.FinalizeLargeChars();
            }
        }

        // cjkpitch.cpp: FPAnalyzer::Pass2Analyze.
        internal bool Pass2Analyze()
        {
            bool changed = false;
            foreach (FPRow row in rows_)
            {
                if (row.Pass2Analyze())
                {
                    changed = true;
                }
            }
            return changed;
        }

        // cjkpitch.cpp: FPAnalyzer::OutputEstimations.
        internal void OutputEstimations()
        {
            foreach (FPRow row in rows_)
            {
                row.OutputEstimations();
            }

            // Don't we need page-level estimation of gaps/spaces? (as upstream)
        }

        // cjkpitch.cpp: FPAnalyzer::num_rows.
        internal int num_rows()
        {
            return rows_.Count;
        }

        // cjkpitch.cpp: FPAnalyzer::max_iteration. Returns the upper limit for pass2 loop iteration. We're fixing at
        // least one character per iteration. So basically we shouldn't require more than max_chars_per_row_ iterations.
        internal uint max_iteration()
        {
            return (uint)(max_chars_per_row_ + 100);
        }
    }
}
