// Port of Tesseract 5.5.5 src/ccstruct/blamer.h and src/ccstruct/blamer.cpp: IncorrectResultReason
// and BlamerBundle (the truth of a word and the blame for an incorrect result).
//
// Not ported, and why:
// - BlamerBundle::InitForSegSearch, params_training_bundle_, params_training_bundle() and
//   AddHypothesis, and the StartHypothesisList call of SetupCorrectSegmentation: they sit inside
//   #ifndef DISABLED_LEGACY_ENGINE (LMPainPoints and ParamsTrainingBundle are legacy only).
// - The tprintf calls of the debug parameter (SetBlame, InitForSegSearch, LastChanceBlame,
//   SetMisAdaptionDebug): debug printing only. The debug parameter is accepted and ignored. The
//   debug strings kept in the bundle are ported: the result iterator reads them.
// - The destructor: the managed arrays are collected.
//
// Notes on fidelity:
// - std::string values that hold UTF-8 text (truth_text_, debug_, misadaption_debug_) are byte
//   arrays or, for the debug strings, strings with one char per byte (Latin-1), so that every byte
//   survives like in C++. debug() and misadaption_debug() return that form.
// - truth_str arguments are C strings: they end at the first NUL byte.
// - std::to_string(float) is "%f" of the value as a double: StdToString does the exact rounding of
//   glibc (round half to even on the exact binary value).
// - SetWordTruth keeps the upstream expression uch.resize(lengths[i] - total_length) (the lengths
//   are not cumulative, so for a later character it truncates, pads with NUL bytes or, when the
//   difference is negative, fails like std::string::resize with a huge size: TessErrorException).
// - TBOX::print_to_str (rect.cpp) is a private helper here: the TBOX port does not have it.
// - The class has no operator= like upstream (it is deleted there).
// - The data members and SetBlame are private upstream; they are internal here so that the tests can
//   read them.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.CCStruct;

/// <summary>Enum for expressing the source of error (blamer.h: IncorrectResultReason).</summary>
internal enum IncorrectResultReason
{
    // The text recorded in best choice == truth text
    IRR_CORRECT,
    // Either: Top choice is incorrect and is a dictionary word (language model is unlikely to help
    // correct such errors, so blame the classifier). Or: the correct unichar was not included in
    // shortlist produced by the classifier at all.
    IRR_CLASSIFIER,
    // Chopper have not found one or more splits that correspond to the correct character bounding
    // boxes recorded in BlamerBundle::truth_word.
    IRR_CHOPPER,
    // Classifier did include correct unichars for each blob in the correct segmentation, however
    // its rating could have been too bad to allow the language model to pull out the correct
    // choice. On the other hand the strength of the language model might have been too weak to
    // favor the correct answer, this we call this case a classifier-language model tradeoff error.
    IRR_CLASS_LM_TRADEOFF,
    // Page layout failed to produce the correct bounding box. Blame page layout if the truth was
    // not found for the word, which implies that the bounding box of the word was incorrect (no
    // truth word had a similar bounding box).
    IRR_PAGE_LAYOUT,
    // SegSearch heuristic prevented one or more blobs from the correct segmentation state to be
    // classified (e.g. the blob was too wide).
    IRR_SEGSEARCH_HEUR,
    // The correct segmentaiton state was not explored because of poor SegSearch pain point
    // prioritization. We blame SegSearch pain point prioritization if the best rating of a choice
    // constructed from correct segmentation is better than that of the best choice (i.e. if we got
    // to explore the correct segmentation state, language model would have picked the correct
    // choice).
    IRR_SEGSEARCH_PP,
    // Same as IRR_CLASS_LM_TRADEOFF, but used when we only run chopper on a word, and thus use the
    // old language model (permuters).
    IRR_CLASS_OLD_LM_TRADEOFF,
    // If there is an incorrect adaptive template match with a better score than a correct one
    // (either pre-trained or adapted), mark this as adaption error.
    IRR_ADAPTION,
    // split_and_recog_word() failed to find a suitable split in truth.
    IRR_NO_TRUTH_SPLIT,
    // Truth is not available for this word (e.g. when words in corrected content file are turned
    // into ~~~~ because an appropriate alignment was not found.
    IRR_NO_TRUTH,
    // The text recorded in best choice != truth text, but none of the above reasons are set.
    IRR_UNKNOWN,

    IRR_NUM_REASONS
}

/// <summary>Blamer-related information to determine the source of errors (blamer.h: BlamerBundle).</summary>
internal sealed class BlamerBundle
{
    // blamer.h: kBlamerBoxTolerance.
    internal const short kBlamerBoxTolerance = 5;

    // blamer.cpp: kIncorrectResultReasonNames (kBlameCorrect ... kBlameUnknown). Keep in sync.
    private static readonly string[] kIncorrectResultReasonNames =
    {
        "corr", "cl", "chop", "cl/LM", "pglt", "ss_heur", "ss_pp", "cl/old_LM", "adapt", "no_tr_spl",
        "no_tr", "unkn",
    };

    // Set to true when bounding boxes for individual unichars are recorded.
    internal bool truth_has_char_boxes_;
    // Variables used by the segmentation search when looking for the blame. Set to true while
    // segmentation search is continued after the usual termination condition in order to look for
    // the blame.
    internal bool segsearch_is_looking_for_blame_;
    // Set to true if best choice is a dictionary word and classifier's top choice.
    internal bool best_choice_is_dict_and_top_choice_;
    // Tolerance for bounding box comparisons in normalized space.
    internal int norm_box_tolerance_;
    // The true_word (in the original image coordinate space) contains ground truth bounding boxes
    // for this WERD_RES.
    internal readonly BoxWord truth_word_ = new BoxWord();
    // Same as above, but in normalized coordinates (filled in by WERD_RES::SetupForRecognition()).
    internal readonly BoxWord norm_truth_word_ = new BoxWord();
    // Contains ground truth unichar for each of the bounding boxes in truth_word.
    internal readonly List<byte[]> truth_text_ = new List<byte[]>();
    // The reason for incorrect OCR result.
    internal IncorrectResultReason incorrect_result_reason_;
    // Debug text associated with the blame.
    internal string debug_ = "";
    // Misadaption debug information (filled in if this word was misadapted to).
    internal string misadaption_debug_ = "";
    // Vectors populated by SegSearch to indicate column and row indices that correspond to blobs
    // with correct bounding boxes.
    internal readonly List<int> correct_segmentation_cols_ = new List<int>();
    internal readonly List<int> correct_segmentation_rows_ = new List<int>();
    // Best rating for correctly segmented path (set and used by SegSearch when looking for blame).
    internal float best_correctly_segmented_rating_;
    internal int lattice_size_; // size of lattice_data in bytes
    // Serialized segmentation search lattice.
    internal byte[]? lattice_data_;

    // blamer.cpp: BlamerBundle::IncorrectReasonName.
    internal static string IncorrectReasonName(IncorrectResultReason irr)
    {
        return kIncorrectResultReasonNames[(int)irr];
    }

    // blamer.h: BlamerBundle::BlamerBundle().
    internal BlamerBundle()
    {
        truth_has_char_boxes_ = false;
        incorrect_result_reason_ = IncorrectResultReason.IRR_CORRECT;
        lattice_data_ = null;
        ClearResults();
    }

    // blamer.h: BlamerBundle::BlamerBundle(const BlamerBundle &other).
    internal BlamerBundle(BlamerBundle other)
    {
        CopyTruth(other);
        CopyResults(other);
    }

    // blamer.h: BlamerBundle::TruthString. The UTF-8 bytes of the concatenated truth text.
    internal byte[] TruthString()
    {
        var truth_str = new List<byte>();
        foreach (byte[] text in truth_text_)
        {
            truth_str.AddRange(text);
        }
        return truth_str.ToArray();
    }

    // blamer.h: BlamerBundle::incorrect_result_reason.
    internal IncorrectResultReason incorrect_result_reason()
    {
        return incorrect_result_reason_;
    }

    // blamer.h: BlamerBundle::NoTruth.
    internal bool NoTruth()
    {
        return incorrect_result_reason_ == IncorrectResultReason.IRR_NO_TRUTH ||
               incorrect_result_reason_ == IncorrectResultReason.IRR_PAGE_LAYOUT;
    }

    // blamer.h: BlamerBundle::HasDebugInfo.
    internal bool HasDebugInfo()
    {
        return debug_.Length > 0 || misadaption_debug_.Length > 0;
    }

    // blamer.h: BlamerBundle::debug. One char per byte of the upstream string.
    internal string debug()
    {
        return debug_;
    }

    // blamer.h: BlamerBundle::misadaption_debug. One char per byte of the upstream string.
    internal string misadaption_debug()
    {
        return misadaption_debug_;
    }

    // blamer.h: BlamerBundle::UpdateBestRating.
    internal void UpdateBestRating(float rating)
    {
        if (rating < best_correctly_segmented_rating_)
        {
            best_correctly_segmented_rating_ = rating;
        }
    }

    // blamer.h: BlamerBundle::correct_segmentation_length.
    internal int correct_segmentation_length()
    {
        return correct_segmentation_cols_.Count;
    }

    // blamer.h: BlamerBundle::MatrixPositionCorrect. Returns true if the given ratings matrix
    // col,row position is included in the correct segmentation path at the given index.
    internal bool MatrixPositionCorrect(int index, MATRIX_COORD coord)
    {
        return correct_segmentation_cols_[index] == coord.col &&
               correct_segmentation_rows_[index] == coord.row;
    }

    // blamer.h: BlamerBundle::set_best_choice_is_dict_and_top_choice.
    internal void set_best_choice_is_dict_and_top_choice(bool value)
    {
        best_choice_is_dict_and_top_choice_ = value;
    }

    // blamer.h: BlamerBundle::lattice_data. The first lattice_size() bytes are the data.
    internal byte[]? lattice_data()
    {
        return lattice_data_;
    }

    // blamer.h: BlamerBundle::lattice_size. Size of lattice_data in bytes.
    internal int lattice_size()
    {
        return lattice_size_;
    }

    // blamer.h: BlamerBundle::set_lattice_data.
    internal void set_lattice_data(ReadOnlySpan<byte> data, int size)
    {
        lattice_size_ = size;
        lattice_data_ = new byte[lattice_size_];
        data.Slice(0, lattice_size_).CopyTo(lattice_data_);
    }

    // blamer.cpp: BlamerBundle::SetWordTruth. Whole word string, whole word bounding box.
    internal void SetWordTruth(UNICHARSET unicharset, ReadOnlySpan<byte> truth_str, TBOX word_box)
    {
        truth_word_.InsertBox(0, word_box);
        truth_has_char_boxes_ = false;
        byte[] truth = CString(truth_str);
        // Encode the string as UNICHAR_IDs.
        var encoding = new List<int>();
        var lengths = new List<byte>();
        unicharset.encode_string(truth, false, encoding, lengths, out _);
        int total_length = 0;
        for (int i = 0; i < encoding.Count; total_length += (sbyte)lengths[i++])
        {
            // std::string uch(truth_str + total_length); uch.resize(lengths[i] - total_length);
            int new_size = (sbyte)lengths[i] - total_length;
            if (new_size < 0)
            {
                throw new TessErrorException("BlamerBundle.SetWordTruth: std::string::resize with a negative size.");
            }
            var uch = new byte[new_size];
            int available = truth.Length - total_length;
            if (available < 0)
            {
                available = 0;
            }
            Array.Copy(truth, total_length, uch, 0, Math.Min(available, new_size));
            int id = encoding[i];
            if (id != UNICHAR.INVALID_UNICHAR_ID)
            {
                uch = unicharset.get_normed_unichar(id);
            }
            truth_text_.Add(uch);
        }
    }

    // Managed convenience for SetWordTruth with a string (its UTF-8 bytes).
    internal void SetWordTruth(UNICHARSET unicharset, string truth_str, TBOX word_box)
    {
        SetWordTruth(unicharset, Encoding.UTF8.GetBytes(truth_str), word_box);
    }

    // blamer.cpp: BlamerBundle::SetSymbolTruth. Single "character" string, "character" bounding
    // box. May be called multiple times to indicate the characters in a word.
    internal void SetSymbolTruth(UNICHARSET unicharset, ReadOnlySpan<byte> char_str, TBOX char_box)
    {
        byte[] symbol_str = CString(char_str);
        int id = unicharset.unichar_to_id(symbol_str.AsSpan());
        if (id != UNICHAR.INVALID_UNICHAR_ID)
        {
            byte[] normed_uch = unicharset.get_normed_unichar(id);
            if (CStringLength(normed_uch) > 0)
            {
                symbol_str = CString(normed_uch);
            }
        }
        int length = (int)truth_word_.length();
        truth_text_.Add(symbol_str);
        truth_word_.InsertBox((uint)length, char_box);
        if (length == 0)
        {
            truth_has_char_boxes_ = true;
        }
        else if (truth_word_.BlobBox((uint)(length - 1)) == char_box)
        {
            truth_has_char_boxes_ = false;
        }
    }

    // Managed convenience for SetSymbolTruth with a string (its UTF-8 bytes).
    internal void SetSymbolTruth(UNICHARSET unicharset, string char_str, TBOX char_box)
    {
        SetSymbolTruth(unicharset, Encoding.UTF8.GetBytes(char_str), char_box);
    }

    // blamer.cpp: BlamerBundle::SetRejectedTruth. Marks that there is something wrong with the
    // truth text, like it contains reject characters.
    internal void SetRejectedTruth()
    {
        incorrect_result_reason_ = IncorrectResultReason.IRR_NO_TRUTH;
        truth_has_char_boxes_ = false;
    }

    // blamer.cpp: BlamerBundle::ChoiceIsCorrect. Returns true if the provided word_choice is
    // correct.
    internal bool ChoiceIsCorrect(WERD_CHOICE? word_choice)
    {
        if (word_choice == null)
        {
            return false;
        }
        UNICHARSET uni_set = word_choice.unicharset();
        var normed_choice_str = new List<byte>();
        for (uint i = 0; i < word_choice.length(); ++i)
        {
            normed_choice_str.AddRange(CString(uni_set.get_normed_unichar(word_choice.unichar_id(i))));
        }
        byte[] truth_str = TruthString();
        return truth_str.AsSpan().SequenceEqual(normed_choice_str.ToArray());
    }

    // blamer.h: BlamerBundle::ClearResults.
    internal void ClearResults()
    {
        norm_truth_word_.DeleteAllBoxes();
        norm_box_tolerance_ = 0;
        if (!NoTruth())
        {
            incorrect_result_reason_ = IncorrectResultReason.IRR_CORRECT;
        }
        debug_ = "";
        segsearch_is_looking_for_blame_ = false;
        best_correctly_segmented_rating_ = WERD_CHOICE.kBadRating;
        correct_segmentation_cols_.Clear();
        correct_segmentation_rows_.Clear();
        best_choice_is_dict_and_top_choice_ = false;
        lattice_data_ = null;
        lattice_size_ = 0;
    }

    // blamer.h: BlamerBundle::CopyTruth.
    internal void CopyTruth(BlamerBundle other)
    {
        truth_has_char_boxes_ = other.truth_has_char_boxes_;
        truth_word_.operator_assign(other.truth_word_);
        truth_text_.Clear();
        foreach (byte[] text in other.truth_text_)
        {
            truth_text_.Add((byte[])text.Clone());
        }
        incorrect_result_reason_ = other.NoTruth() ? other.incorrect_result_reason_
                                                   : IncorrectResultReason.IRR_CORRECT;
    }

    // blamer.h: BlamerBundle::CopyResults.
    internal void CopyResults(BlamerBundle other)
    {
        norm_truth_word_.operator_assign(other.norm_truth_word_);
        norm_box_tolerance_ = other.norm_box_tolerance_;
        incorrect_result_reason_ = other.incorrect_result_reason_;
        segsearch_is_looking_for_blame_ = other.segsearch_is_looking_for_blame_;
        best_correctly_segmented_rating_ = other.best_correctly_segmented_rating_;
        correct_segmentation_cols_.Clear();
        correct_segmentation_cols_.AddRange(other.correct_segmentation_cols_);
        correct_segmentation_rows_.Clear();
        correct_segmentation_rows_.AddRange(other.correct_segmentation_rows_);
        best_choice_is_dict_and_top_choice_ = other.best_choice_is_dict_and_top_choice_;
        if (other.lattice_data_ != null)
        {
            lattice_data_ = new byte[other.lattice_size_];
            Array.Copy(other.lattice_data_, lattice_data_, other.lattice_size_);
            lattice_size_ = other.lattice_size_;
        }
        else
        {
            lattice_data_ = null;
            lattice_size_ = 0;
        }
    }

    // blamer.cpp: BlamerBundle::IncorrectReason.
    internal string IncorrectReason()
    {
        return kIncorrectResultReasonNames[(int)incorrect_result_reason_];
    }

    // blamer.cpp: BlamerBundle::FillDebugString. Appends choice and truth details to the given
    // debug string.
    internal void FillDebugString(string msg, WERD_CHOICE? choice, ref string debug)
    {
        var text = new StringBuilder(debug);
        text.Append("Truth ");
        foreach (byte[] truth_text in truth_text_)
        {
            text.Append(Latin1(truth_text));
        }
        if (!truth_has_char_boxes_)
        {
            text.Append(" (no char boxes)");
        }
        if (choice != null)
        {
            text.Append(" Choice ");
            byte[] choice_str = choice.string_and_lengths(null);
            text.Append(Latin1(choice_str));
        }
        if (msg.Length > 0)
        {
            text.Append('\n');
            text.Append(msg);
        }
        text.Append('\n');
        debug = text.ToString();
    }

    // blamer.cpp: BlamerBundle::SetupNormTruthWord. Sets up the norm_truth_word from truth_word
    // using the given DENORM.
    internal void SetupNormTruthWord(DENORM denorm)
    {
        // TODO(rays) Is this the last use of denorm in WERD_RES and can it go?
        norm_box_tolerance_ = (int)(kBlamerBoxTolerance * denorm.x_scale());
        var topleft = new TPOINT();
        var botright = new TPOINT();
        for (uint b = 0; b < truth_word_.length(); ++b)
        {
            TBOX box = truth_word_.BlobBox(b);
            topleft.x = box.left();
            topleft.y = box.top();
            botright.x = box.right();
            botright.y = box.bottom();
            denorm.NormTransform(null, topleft, out TPOINT norm_topleft);
            denorm.NormTransform(null, botright, out TPOINT norm_botright);
            var norm_box = new TBOX(norm_topleft.x, norm_botright.y, norm_botright.x, norm_topleft.y);
            norm_truth_word_.InsertBox(b, norm_box);
        }
    }

    // blamer.cpp: BlamerBundle::SplitBundle. Splits *this into two pieces in bundle1 and bundle2
    // (preallocated, empty bundles) where the right edge/ of the left-hand word is word1_right,
    // and the left edge of the right-hand word is word2_left.
    internal void SplitBundle(int word1_right, int word2_left, bool debug, BlamerBundle bundle1,
                              BlamerBundle bundle2)
    {
        string debug_str = "";
        // Find truth boxes that correspond to the split in the blobs.
        uint begin2_truth_index = 0;
        if (incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH && truth_has_char_boxes_)
        {
            debug_str = "Looking for truth split at";
            debug_str += " end1_x " + ToString(word1_right);
            debug_str += " begin2_x " + ToString(word2_left);
            debug_str += "\nnorm_truth_word boxes:\n";
            if (norm_truth_word_.length() > 1)
            {
                PrintToStr(norm_truth_word_.BlobBox(0), ref debug_str);
                for (uint b = 1; b < norm_truth_word_.length(); ++b)
                {
                    PrintToStr(norm_truth_word_.BlobBox(b), ref debug_str);
                    if (Math.Abs(word1_right - norm_truth_word_.BlobBox(b - 1).right()) < norm_box_tolerance_ &&
                        Math.Abs(word2_left - norm_truth_word_.BlobBox(b).left()) < norm_box_tolerance_)
                    {
                        begin2_truth_index = b;
                        debug_str += "Split found";
                        break;
                    }
                }
                debug_str += '\n';
            }
        }
        // Populate truth information in word and word2 with the first and second part of the
        // original truth.
        if (begin2_truth_index > 0)
        {
            bundle1.truth_has_char_boxes_ = true;
            bundle1.norm_box_tolerance_ = norm_box_tolerance_;
            bundle2.truth_has_char_boxes_ = true;
            bundle2.norm_box_tolerance_ = norm_box_tolerance_;
            BlamerBundle curr_bb = bundle1;
            for (uint b = 0; b < norm_truth_word_.length(); ++b)
            {
                if (b == begin2_truth_index)
                {
                    curr_bb = bundle2;
                }
                curr_bb.norm_truth_word_.InsertBox(b, norm_truth_word_.BlobBox(b));
                curr_bb.truth_word_.InsertBox(b, truth_word_.BlobBox(b));
                curr_bb.truth_text_.Add(truth_text_[(int)b]);
            }
        }
        else if (incorrect_result_reason_ == IncorrectResultReason.IRR_NO_TRUTH)
        {
            bundle1.incorrect_result_reason_ = IncorrectResultReason.IRR_NO_TRUTH;
            bundle2.incorrect_result_reason_ = IncorrectResultReason.IRR_NO_TRUTH;
        }
        else
        {
            debug_str += "Truth split not found";
            debug_str += truth_has_char_boxes_ ? "\n" : " (no truth char boxes)\n";
            bundle1.SetBlame(IncorrectResultReason.IRR_NO_TRUTH_SPLIT, debug_str, null, debug);
            bundle2.SetBlame(IncorrectResultReason.IRR_NO_TRUTH_SPLIT, debug_str, null, debug);
        }
    }

    // blamer.cpp: BlamerBundle::JoinBlames. "Joins" the blames from bundle1 and bundle2 into
    // *this.
    internal void JoinBlames(BlamerBundle bundle1, BlamerBundle bundle2, bool debug)
    {
        string debug_str = "";
        IncorrectResultReason irr = incorrect_result_reason_;
        if (irr != IncorrectResultReason.IRR_NO_TRUTH_SPLIT)
        {
            debug_str = "";
        }
        if (bundle1.incorrect_result_reason_ != IncorrectResultReason.IRR_CORRECT &&
            bundle1.incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH &&
            bundle1.incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH_SPLIT)
        {
            debug_str += "Blame from part 1: ";
            debug_str += bundle1.debug_;
            irr = bundle1.incorrect_result_reason_;
        }
        if (bundle2.incorrect_result_reason_ != IncorrectResultReason.IRR_CORRECT &&
            bundle2.incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH &&
            bundle2.incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH_SPLIT)
        {
            debug_str += "Blame from part 2: ";
            debug_str += bundle2.debug_;
            if (irr == IncorrectResultReason.IRR_CORRECT)
            {
                irr = bundle2.incorrect_result_reason_;
            }
            else if (irr != bundle2.incorrect_result_reason_)
            {
                irr = IncorrectResultReason.IRR_UNKNOWN;
            }
        }
        incorrect_result_reason_ = irr;
        if (irr != IncorrectResultReason.IRR_CORRECT && irr != IncorrectResultReason.IRR_NO_TRUTH)
        {
            SetBlame(irr, debug_str, null, debug);
        }
    }

    // blamer.cpp: BlamerBundle::BlameClassifier. If a blob with the same bounding box as one of
    // the truth character bounding boxes is not classified as the corresponding truth character
    // blames character classifier for incorrect answer.
    internal void BlameClassifier(UNICHARSET unicharset, TBOX blob_box, BLOB_CHOICE_LIST choices,
                                  bool debug)
    {
        if (!truth_has_char_boxes_ || incorrect_result_reason_ != IncorrectResultReason.IRR_CORRECT)
        {
            return; // Nothing to do here.
        }

        for (uint b = 0; b < norm_truth_word_.length(); ++b)
        {
            TBOX truth_box = norm_truth_word_.BlobBox(b);
            // Note that we are more strict on the bounding box boundaries here than in other
            // places (chopper, segmentation search), since we do not have the ability to check
            // the previous and next bounding box.
            if (blob_box.x_almost_equal(truth_box, norm_box_tolerance_ / 2))
            {
                bool found = false;
                bool incorrect_adapted = false;
                int incorrect_adapted_id = UNICHAR.INVALID_UNICHAR_ID;
                byte[] truth_str = CString(truth_text_[(int)b]);
                // We promise not to modify the list or its contents.
                var choices_it = new BLOB_CHOICE_IT(choices);
                for (choices_it.MarkCyclePt(); !choices_it.CycledList(); choices_it.Forward())
                {
                    BLOB_CHOICE choice = choices_it.Data();
                    if (truth_str.AsSpan().SequenceEqual(CString(unicharset.get_normed_unichar(choice.unichar_id()))))
                    {
                        found = true;
                        break;
                    }
                    else if (choice.IsAdapted())
                    {
                        incorrect_adapted = true;
                        incorrect_adapted_id = choice.unichar_id();
                    }
                } // end choices_it for loop
                if (!found)
                {
                    string debug_str = "unichar ";
                    debug_str += Latin1(truth_str);
                    debug_str += " not found in classification list";
                    SetBlame(IncorrectResultReason.IRR_CLASSIFIER, debug_str, null, debug);
                }
                else if (incorrect_adapted)
                {
                    string debug_str = "better rating for adapted ";
                    debug_str += Latin1(CString(unicharset.id_to_unichar(incorrect_adapted_id)));
                    debug_str += " than for correct ";
                    debug_str += Latin1(truth_str);
                    SetBlame(IncorrectResultReason.IRR_ADAPTION, debug_str, null, debug);
                }
                break;
            }
        } // end iterating over blamer_bundle->norm_truth_word
    }

    // blamer.cpp: BlamerBundle::SetChopperBlame. Checks whether chops were made at all the
    // character bounding box boundaries in word->truth_word. If not - blames the chopper for an
    // incorrect answer.
    internal void SetChopperBlame(WERD_RES word, bool debug)
    {
        if (NoTruth() || !truth_has_char_boxes_ || word.chopped_word!.blobs.Count == 0)
        {
            return;
        }
        bool missing_chop = false;
        int num_blobs = word.chopped_word.blobs.Count;
        uint box_index = 0;
        int blob_index = 0;
        short truth_x = -1;
        while (box_index < truth_word_.length() && blob_index < num_blobs)
        {
            truth_x = norm_truth_word_.BlobBox(box_index).right();
            TBLOB curr_blob = word.chopped_word.blobs[blob_index]!;
            if (curr_blob.bounding_box().right() < truth_x - norm_box_tolerance_)
            {
                ++blob_index;
                continue; // encountered an extra chop, keep looking
            }
            else if (curr_blob.bounding_box().right() > truth_x + norm_box_tolerance_)
            {
                missing_chop = true;
                break;
            }
            else
            {
                ++blob_index;
            }
        }
        if (missing_chop || box_index < norm_truth_word_.length())
        {
            string debug_str = "";
            if (missing_chop)
            {
                debug_str += "Detected missing chop (tolerance=" + ToString(norm_box_tolerance_);
                debug_str += ") at Bounding Box=";
                TBLOB curr_blob = word.chopped_word.blobs[blob_index]!;
                PrintToStr(curr_blob.bounding_box(), ref debug_str);
                debug_str += "\nNo chop for truth at x=" + ToString(truth_x);
            }
            else
            {
                debug_str += "Missing chops for last " + ToString((int)(norm_truth_word_.length() - box_index));
                debug_str += " truth box(es)";
            }
            debug_str += "\nMaximally chopped word boxes:\n";
            for (blob_index = 0; blob_index < num_blobs; ++blob_index)
            {
                TBLOB curr_blob = word.chopped_word.blobs[blob_index]!;
                PrintToStr(curr_blob.bounding_box(), ref debug_str);
                debug_str += '\n';
            }
            debug_str += "Truth  bounding  boxes:\n";
            for (box_index = 0; box_index < norm_truth_word_.length(); ++box_index)
            {
                PrintToStr(norm_truth_word_.BlobBox(box_index), ref debug_str);
                debug_str += '\n';
            }
            SetBlame(IncorrectResultReason.IRR_CHOPPER, debug_str, word.best_choice, debug);
        }
    }

    // blamer.cpp: BlamerBundle::BlameClassifierOrLangModel. Blames the classifier or the language
    // model if, after running only the chopper, best_choice is incorrect and no blame has been
    // yet set. Blames the classifier if best_choice is classifier's top choice and is a
    // dictionary word (i.e. language model could not have helped). Otherwise, blames the language
    // model (formerly permuter word adjustment).
    internal void BlameClassifierOrLangModel(WERD_RES word, UNICHARSET unicharset,
                                             bool valid_permuter, bool debug)
    {
        if (valid_permuter)
        {
            // Find out whether best choice is a top choice.
            best_choice_is_dict_and_top_choice_ = true;
            for (uint i = 0; i < word.best_choice!.length(); ++i)
            {
                var blob_choice_it = new BLOB_CHOICE_IT(word.GetBlobChoices((int)i));
                if (blob_choice_it.Empty())
                {
                    throw new TessErrorException("BlamerBundle.BlameClassifierOrLangModel: ASSERT_HOST(!blob_choice_it.empty()) failed.");
                }
                BLOB_CHOICE? first_choice = null;
                for (blob_choice_it.MarkCyclePt(); !blob_choice_it.CycledList();
                     blob_choice_it.Forward())
                { // find first non-fragment choice
                    if (unicharset.get_fragment(blob_choice_it.Data().unichar_id()) == null)
                    {
                        first_choice = blob_choice_it.Data();
                        break;
                    }
                }
                if (first_choice == null)
                {
                    throw new TessErrorException("BlamerBundle.BlameClassifierOrLangModel: ASSERT_HOST(first_choice != nullptr) failed.");
                }
                if (first_choice.unichar_id() != word.best_choice.unichar_id(i))
                {
                    best_choice_is_dict_and_top_choice_ = false;
                    break;
                }
            }
        }
        string debug_str;
        if (best_choice_is_dict_and_top_choice_)
        {
            debug_str = "Best choice is: incorrect, top choice, dictionary word";
            debug_str += " with permuter ";
            debug_str += word.best_choice!.permuter_name();
        }
        else
        {
            debug_str = "Classifier/Old LM tradeoff is to blame";
        }
        SetBlame(best_choice_is_dict_and_top_choice_ ? IncorrectResultReason.IRR_CLASSIFIER
                                                     : IncorrectResultReason.IRR_CLASS_OLD_LM_TRADEOFF,
                 debug_str, word.best_choice, debug);
    }

    // blamer.cpp: BlamerBundle::SetupCorrectSegmentation. Sets up the correct_segmentation_* to
    // mark the correct bounding boxes.
    internal void SetupCorrectSegmentation(TWERD word, bool debug)
    {
        if (incorrect_result_reason_ != IncorrectResultReason.IRR_CORRECT || !truth_has_char_boxes_)
        {
            return; // Nothing to do here.
        }

        string debug_str = "Blamer computing correct_segmentation_cols\n";
        int curr_box_col = 0;
        int next_box_col = 0;
        int num_blobs = (int)word.NumBlobs();
        if (num_blobs == 0)
        {
            return; // No blobs to play with.
        }
        int blob_index = 0;
        short next_box_x = word.blobs[blob_index]!.bounding_box().right();
        for (uint truth_idx = 0; blob_index < num_blobs && truth_idx < norm_truth_word_.length();
             ++blob_index)
        {
            ++next_box_col;
            short curr_box_x = next_box_x;
            if (blob_index + 1 < num_blobs)
            {
                next_box_x = word.blobs[blob_index + 1]!.bounding_box().right();
            }
            short truth_x = norm_truth_word_.BlobBox(truth_idx).right();
            debug_str += "Box x coord vs. truth: " + ToString(curr_box_x);
            debug_str += " " + ToString(truth_x);
            debug_str += "\n";
            if (curr_box_x > (truth_x + norm_box_tolerance_))
            {
                break; // failed to find a matching box
            }
            else if (curr_box_x >= truth_x - norm_box_tolerance_ && // matched
                     (blob_index + 1 >= num_blobs ||                // next box can't be included
                      next_box_x > truth_x + norm_box_tolerance_))
            {
                correct_segmentation_cols_.Add(curr_box_col);
                correct_segmentation_rows_.Add(next_box_col - 1);
                ++truth_idx;
                debug_str += "col=" + ToString(curr_box_col);
                debug_str += " row=" + ToString(next_box_col - 1);
                debug_str += "\n";
                curr_box_col = next_box_col;
            }
        }
        if (blob_index < num_blobs || // trailing blobs
            correct_segmentation_cols_.Count != norm_truth_word_.length())
        {
            debug_str += "Blamer failed to find correct segmentation (tolerance=" +
                         ToString(norm_box_tolerance_);
            if (blob_index >= num_blobs)
            {
                debug_str += " blob == nullptr";
            }
            debug_str += ")\n";
            debug_str += " path length " + ToString(correct_segmentation_cols_.Count);
            debug_str += " vs. truth " + ToString((int)norm_truth_word_.length());
            debug_str += "\n";
            SetBlame(IncorrectResultReason.IRR_UNKNOWN, debug_str, null, debug);
            correct_segmentation_cols_.Clear();
            correct_segmentation_rows_.Clear();
        }
    }

    // blamer.cpp: BlamerBundle::GuidedSegsearchNeeded. Returns true if a guided segmentation
    // search is needed.
    internal bool GuidedSegsearchNeeded(WERD_CHOICE? best_choice)
    {
        return incorrect_result_reason_ == IncorrectResultReason.IRR_CORRECT &&
               !segsearch_is_looking_for_blame_ && truth_has_char_boxes_ &&
               !ChoiceIsCorrect(best_choice);
    }

    // blamer.cpp: BlamerBundle::GuidedSegsearchStillGoing. Returns true if the guided segsearch is
    // in progress.
    internal bool GuidedSegsearchStillGoing()
    {
        return segsearch_is_looking_for_blame_;
    }

    // blamer.cpp: BlamerBundle::FinishSegSearch. The segmentation search has ended. Sets the
    // blame appropriately.
    internal void FinishSegSearch(WERD_CHOICE best_choice, bool debug, ref string debug_str)
    {
        // If we are still looking for blame (i.e. best_choice is incorrect, but a path
        // representing the correct segmentation could be constructed), we can blame segmentation
        // search pain point prioritization if the rating of the path corresponding to the correct
        // segmentation is better than that of best_choice (i.e. language model would have done
        // the correct thing, but because of poor pain point prioritization the correct
        // segmentation was never explored). Otherwise we blame the tradeoff between the language
        // model and the classifier, since even after exploring the path corresponding to the
        // correct segmentation incorrect best_choice would have been chosen. One special case
        // when we blame the classifier instead is when best choice is incorrect, but it is a
        // dictionary word and it classifier's top choice.
        if (segsearch_is_looking_for_blame_)
        {
            segsearch_is_looking_for_blame_ = false;
            if (best_choice_is_dict_and_top_choice_)
            {
                debug_str = "Best choice is: incorrect, top choice, dictionary word";
                debug_str += " with permuter ";
                debug_str += best_choice.permuter_name();
                SetBlame(IncorrectResultReason.IRR_CLASSIFIER, debug_str, best_choice, debug);
            }
            else if (best_correctly_segmented_rating_ < best_choice.rating())
            {
                debug_str += "Correct segmentation state was not explored";
                SetBlame(IncorrectResultReason.IRR_SEGSEARCH_PP, debug_str, best_choice, debug);
            }
            else
            {
                if (best_correctly_segmented_rating_ >= WERD_CHOICE.kBadRating)
                {
                    debug_str += "Correct segmentation paths were pruned by LM\n";
                }
                else
                {
                    debug_str += "Best correct segmentation rating " +
                                 StdToString(best_correctly_segmented_rating_);
                    debug_str += " vs. best choice rating " + StdToString(best_choice.rating());
                }
                SetBlame(IncorrectResultReason.IRR_CLASS_LM_TRADEOFF, debug_str, best_choice, debug);
            }
        }
    }

    // blamer.cpp: BlamerBundle::LastChanceBlame. If the bundle is null or still does not indicate
    // the correct result, fix it and use some backup reason for the blame.
    internal static void LastChanceBlame(bool debug, WERD_RES word)
    {
        if (word.blamer_bundle == null)
        {
            word.blamer_bundle = new BlamerBundle();
            word.blamer_bundle.SetBlame(IncorrectResultReason.IRR_PAGE_LAYOUT, "LastChanceBlame",
                                        word.best_choice, debug);
        }
        else if (word.blamer_bundle.incorrect_result_reason_ == IncorrectResultReason.IRR_NO_TRUTH)
        {
            word.blamer_bundle.SetBlame(IncorrectResultReason.IRR_NO_TRUTH, "Rejected truth",
                                        word.best_choice, debug);
        }
        else
        {
            bool correct = word.blamer_bundle.ChoiceIsCorrect(word.best_choice);
            IncorrectResultReason irr = word.blamer_bundle.incorrect_result_reason_;
            if (irr == IncorrectResultReason.IRR_CORRECT && !correct)
            {
                string debug_str = "Choice is incorrect after recognition";
                word.blamer_bundle.SetBlame(IncorrectResultReason.IRR_UNKNOWN, debug_str,
                                            word.best_choice, debug);
            }
            else if (irr != IncorrectResultReason.IRR_CORRECT && correct)
            {
                word.blamer_bundle.incorrect_result_reason_ = IncorrectResultReason.IRR_CORRECT;
                word.blamer_bundle.debug_ = "";
            }
        }
    }

    // blamer.cpp: BlamerBundle::SetMisAdaptionDebug. Sets the misadaption debug if this word is
    // incorrect, as this word is being adapted to.
    internal void SetMisAdaptionDebug(WERD_CHOICE best_choice, bool debug)
    {
        if (incorrect_result_reason_ != IncorrectResultReason.IRR_NO_TRUTH &&
            !ChoiceIsCorrect(best_choice))
        {
            misadaption_debug_ = "misadapt to word (";
            misadaption_debug_ += best_choice.permuter_name();
            misadaption_debug_ += "): ";
            FillDebugString("", best_choice, ref misadaption_debug_);
        }
    }

    // blamer.h: BlamerBundle::SetBlame.
    internal void SetBlame(IncorrectResultReason irr, string msg, WERD_CHOICE? choice, bool debug)
    {
        incorrect_result_reason_ = irr;
        debug_ = IncorrectReason();
        debug_ += " to blame: ";
        FillDebugString(msg, choice, ref debug_);
    }

    // The bytes of a C string: everything before the first NUL byte.
    private static byte[] CString(ReadOnlySpan<byte> text)
    {
        int length = text.IndexOf((byte)0);
        if (length < 0)
        {
            length = text.Length;
        }
        return text.Slice(0, length).ToArray();
    }

    // strlen.
    private static int CStringLength(byte[] text)
    {
        int length = Array.IndexOf(text, (byte)0);
        return length < 0 ? text.Length : length;
    }

    // A std::string of bytes as a string with one char per byte.
    private static string Latin1(byte[] bytes)
    {
        return Encoding.Latin1.GetString(bytes);
    }

    // std::to_string(int).
    private static string ToString(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // rect.cpp: TBOX::print_to_str. Appends the bounding box as (%d,%d)->(%d,%d) to a string.
    private static void PrintToStr(TBOX box, ref string str)
    {
        str += "(" + ToString(box.left());
        str += "," + ToString(box.bottom());
        str += ")->(" + ToString(box.right());
        str += "," + ToString(box.top());
        str += ')';
    }

    // std::to_string(float): "%f" of the float converted to double (6 decimals, exact value,
    // ties to even like glibc).
    internal static string StdToString(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        bool negative = bits < 0;
        int exponent_field = (bits >> 23) & 0xff;
        int fraction = bits & 0x7fffff;
        if (exponent_field == 0xff)
        {
            if (fraction != 0)
            {
                return negative ? "-nan" : "nan";
            }
            return negative ? "-inf" : "inf";
        }
        BigInteger mantissa;
        int exponent;
        if (exponent_field == 0)
        {
            mantissa = fraction;
            exponent = -149;
        }
        else
        {
            mantissa = fraction | 0x800000;
            exponent = exponent_field - 150;
        }
        // value = mantissa * 2^exponent; scaled = value * 10^6 rounded to an integer.
        BigInteger scaled;
        BigInteger million = 1000000;
        if (exponent >= 0)
        {
            scaled = (mantissa << exponent) * million;
        }
        else
        {
            BigInteger numerator = mantissa * million;
            BigInteger denominator = BigInteger.One << -exponent;
            scaled = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
            BigInteger twice = remainder * 2;
            int comparison = twice.CompareTo(denominator);
            if (comparison > 0 || (comparison == 0 && !scaled.IsEven))
            {
                scaled += 1;
            }
        }
        string digits = scaled.ToString(CultureInfo.InvariantCulture);
        if (digits.Length < 7)
        {
            digits = new string('0', 7 - digits.Length) + digits;
        }
        string text = digits.Substring(0, digits.Length - 6) + "." + digits.Substring(digits.Length - 6);
        return negative ? "-" + text : text;
    }
}
