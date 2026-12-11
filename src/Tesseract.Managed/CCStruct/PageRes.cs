// Port of Tesseract 5.5.5 src/ccstruct/pageres.h and src/ccstruct/pageres.cpp: PAGE_RES,
// BLOCK_RES, ROW_RES, WERD_RES (the results of recognition of a word) and PAGE_RES_IT (the word
// iterator over the results of a page).
//
// Not ported, and why:
// - WERD_RES::DebugWordChoices, WERD_RES::DebugTopChoice and WERD_RES::PrintBestChoices: debug
//   printing only. The debug_level parameter of FilterWordChoices and the debug parameter of
//   LogNewCookedChoice are accepted and ignored for the same reason (the tprintf calls).
// - The destructors and the delete calls: the managed objects are collected (Clear only drops the
//   references, and the "combination owns its word" rule is kept by the flag).
// - MATRIX::delete_matrix_pointers (ClearRatings, ConsumeWordResults): the lists of the matrix
//   are collected with the matrix.
// - The Tesseract class (ccmain) is not ported: WERD_RES::tesseract and the tess argument of
//   SetupForRecognition are object references that are only stored. FontInfo (ccstruct/fontinfo.h)
//   is not ported either: fontinfo and fontinfo2 are object references that stay null (the LSTM
//   build never sets them).
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - ELISTIZEH(X) lists are IntrusiveForwardList<X>; WERD_LIST (of WERD) is an ELIST2:
//   IntrusiveList<WERD>. C++ copies of iterators are explicit Clone() calls, in PAGE_RES_IT and
//   where an iterator is passed by value.
// - WERD_RES::operator= is operator_assign, the copy constructor is the constructor from a
//   WERD_RES: both reset the link of the element like ELIST_LINK.
// - OcrEngineMode is an int (norm_mode); OEM_LSTM_ONLY is 1 as in publictypes.h.
// - std::pair<const char *, float> is a (byte[], float) tuple: the first is the UTF-8 text.
// - std::function arguments are Func delegates (null for an empty std::function).
// - WERD_CHOICE **prev_word_best_choice (a pointer to a pointer owned by the caller) is a
//   StrongBox<WERD_CHOICE?>.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using BLOCK_RES_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK_RES>.Iterator;
using BLOCK_RES_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK_RES>;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using ROW_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>.Iterator;
using ROW_RES_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW_RES>.Iterator;
using ROW_RES_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW_RES>;
using WERD_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.WERD_CHOICE>.Iterator;
using WERD_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.WERD_CHOICE>;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;
using WERD_RES_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.WERD_RES>.Iterator;
using WERD_RES_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.WERD_RES>;

namespace Tesseract.CCStruct;

/// <summary>pageres.h: CRUNCH_MODE.</summary>
internal enum CRUNCH_MODE
{
    CR_NONE,
    CR_KEEP_SPACE,
    CR_LOOSE_SPACE,
    CR_DELETE,
}

/// <summary>Constants and helpers of pageres.cpp.</summary>
internal static class PageResConstants
{
    // pageres.cpp: kStopperAmbiguityThresholdGain. Gain factor for computing thresholds that
    // determine the ambiguity of a word.
    internal const double kStopperAmbiguityThresholdGain = 8.0;

    // pageres.cpp: kStopperAmbiguityThresholdOffset. Constant offset for computing thresholds that
    // determine the ambiguity of a word.
    internal const double kStopperAmbiguityThresholdOffset = 1.5;

    // pageres.cpp: kWordrecMaxNumJoinChunks. Max number of broken pieces to associate.
    internal const int kWordrecMaxNumJoinChunks = 4;

    // pageres.cpp: kMaxWordSizeRatio. Max ratio of word box height to line size to allow it to be
    // processed as a line with other words.
    internal const double kMaxWordSizeRatio = 1.25;

    // pageres.cpp: kMaxLineSizeRatio. Max ratio of line box height to line size to allow a new
    // word to be added.
    internal const double kMaxLineSizeRatio = 1.25;

    // pageres.cpp: kMaxWordGapRatio. Max ratio of word gap to line size to allow a new word to be
    // added.
    internal const double kMaxWordGapRatio = 2.0;

    // pageres.cpp: StopperAmbigThreshold. Computes and returns a threshold of certainty difference
    // used to determine which words to keep, based on the adjustment factors of the two words.
    // TODO(rays) This is horrible. Replace with an enhance params training model.
    internal static double StopperAmbigThreshold(double f1, double f2)
    {
        return (f2 - f1) * kStopperAmbiguityThresholdGain - kStopperAmbiguityThresholdOffset;
    }

    // errcode.h: ASSERT_HOST.
    internal static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("PAGE_RES: ASSERT_HOST(" + text + ") failed.");
        }
    }
}

/// <summary>Page results (pageres.h: PAGE_RES).</summary>
internal sealed class PAGE_RES
{
    internal int char_count;
    internal int rej_count;
    internal BLOCK_RES_LIST block_res_list = new BLOCK_RES_LIST();
    internal bool rejected;
    // Updated every time PAGE_RES_IT iterating on this PAGE_RES moves to the next word. This
    // pointer is not owned by PAGE_RES class.
    internal StrongBox<WERD_CHOICE?>? prev_word_best_choice;
    // Sums of blame reasons computed by the blamer.
    internal List<int> blame_reasons = new List<int>();
    // Debug information about all the misadaptions on this page. Each BlamerBundle contains an
    // index into this vector, so that words that caused misadaption could be marked. However,
    // since words could be deleted/split/merged, the log is stored on the PAGE_RES level. (The
    // strings have one char per byte, see BlamerBundle.)
    internal List<string> misadaption_log = new List<string>();

    // pageres.h: PAGE_RES::Init.
    internal void Init()
    {
        char_count = 0;
        rej_count = 0;
        rejected = false;
        prev_word_best_choice = null;
        blame_reasons.Clear();
        for (int i = 0; i < (int)IncorrectResultReason.IRR_NUM_REASONS; ++i)
        {
            blame_reasons.Add(0);
        }
    }

    // pageres.h: PAGE_RES::PAGE_RES(). Empty constructor.
    internal PAGE_RES()
    {
        Init();
    }

    // pageres.cpp: PAGE_RES::PAGE_RES(bool, BLOCK_LIST *, WERD_CHOICE **). Constructor for page
    // results.
    internal PAGE_RES(bool merge_similar_words, BLOCK_LIST the_block_list,
                      StrongBox<WERD_CHOICE?>? prev_word_best_choice_ptr)
    {
        Init();
        var block_it = new BLOCK_IT(the_block_list);
        var block_res_it = new BLOCK_RES_IT(block_res_list);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block_res_it.AddToEnd(new BLOCK_RES(merge_similar_words, block_it.Data()));
        }
        prev_word_best_choice = prev_word_best_choice_ptr;
    }
}

/// <summary>Block results (pageres.h: BLOCK_RES).</summary>
internal sealed class BLOCK_RES : IntrusiveForwardList<BLOCK_RES>.Link
{
    internal BLOCK? block;     // real block
    internal int char_count;   // chars in block
    internal int rej_count;    // rejected chars
    internal short font_class; //
    internal short row_count;
    internal float x_height;
    internal bool font_assigned; // block already processed

    internal ROW_RES_LIST row_res_list = new ROW_RES_LIST();

    // pageres.h: BLOCK_RES::BLOCK_RES() = default.
    internal BLOCK_RES()
    {
    }

    // pageres.cpp: BLOCK_RES::BLOCK_RES(bool, BLOCK *). Constructor for BLOCK results.
    internal BLOCK_RES(bool merge_similar_words, BLOCK the_block)
    {
        var row_it = new ROW_IT(the_block.row_list());
        var row_res_it = new ROW_RES_IT(row_res_list);

        char_count = 0;
        rej_count = 0;
        font_class = -1; // not assigned
        x_height = -1.0f;
        font_assigned = false;
        row_count = 0;

        block = the_block;

        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row_res_it.AddToEnd(new ROW_RES(merge_similar_words, row_it.Data()));
        }
    }
}

/// <summary>Row results (pageres.h: ROW_RES).</summary>
internal sealed class ROW_RES : IntrusiveForwardList<ROW_RES>.Link
{
    internal ROW? row;                      // real row
    internal int char_count;                // chars in block
    internal int rej_count;                 // rejected chars
    internal int whole_word_rej_count;      // rejs in total rej wds
    internal WERD_RES_LIST word_res_list = new WERD_RES_LIST();

    // pageres.h: ROW_RES::ROW_RES() = default.
    internal ROW_RES()
    {
    }

    // pageres.cpp: ROW_RES::ROW_RES(bool, ROW *). Constructor for ROW results.
    internal ROW_RES(bool merge_similar_words, ROW the_row)
    {
        var word_it = new WERD_IT(the_row.word_list());
        var word_res_it = new WERD_RES_IT(word_res_list);
        WERD_RES? combo = null; // current combination of fuzzies
        WERD copy_word;

        char_count = 0;
        rej_count = 0;
        whole_word_rej_count = 0;

        row = the_row;
        bool add_next_word = false;
        var union_box = new TBOX();
        float line_height = the_row.x_height() + the_row.ascenders() - the_row.descenders();
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            var word_res = new WERD_RES(word_it.Data());
            word_res.x_height = the_row.x_height();
            if (add_next_word)
            {
                PageResConstants.AssertHost(combo != null, "combo != nullptr");
                // We are adding this word to the combination.
                word_res.part_of_combo = true;
                combo!.copy_on(word_res);
            }
            else if (merge_similar_words)
            {
                union_box = word_res.word!.bounding_box();
                add_next_word = !word_res.word.flag(WERD_FLAGS.W_REP_CHAR) &&
                                union_box.height() <= line_height * PageResConstants.kMaxWordSizeRatio;
                word_res.odd_size = !add_next_word;
            }
            WERD next_word = word_it.DataRelative(1);
            if (merge_similar_words)
            {
                if (add_next_word && !next_word.flag(WERD_FLAGS.W_REP_CHAR))
                {
                    // Next word will be added on if all of the following are true:
                    // Not a rep char.
                    // Box height small enough.
                    // Union box height small enough.
                    // Horizontal gap small enough.
                    TBOX next_box = next_word.bounding_box();
                    int prev_right = union_box.right();
                    union_box += next_box;
                    if (next_box.height() > line_height * PageResConstants.kMaxWordSizeRatio ||
                        union_box.height() > line_height * PageResConstants.kMaxLineSizeRatio ||
                        next_box.left() > prev_right + line_height * PageResConstants.kMaxWordGapRatio)
                    {
                        add_next_word = false;
                    }
                }
                next_word.set_flag(WERD_FLAGS.W_FUZZY_NON, add_next_word);
            }
            else
            {
                add_next_word = next_word.flag(WERD_FLAGS.W_FUZZY_NON);
            }
            if (add_next_word)
            {
                if (combo == null)
                {
                    copy_word = new WERD();
                    copy_word.operator_assign(word_it.Data()); // deep copy
                    combo = new WERD_RES(copy_word);
                    combo.x_height = the_row.x_height();
                    combo.combination = true;
                    word_res_it.AddToEnd(combo);
                }
                word_res.part_of_combo = true;
            }
            else
            {
                combo = null;
            }
            word_res_it.AddToEnd(word_res);
        }
    }
}

/// <summary>Word results: the information gathered about a word (pageres.h: WERD_RES).</summary>
internal sealed class WERD_RES : IntrusiveForwardList<WERD_RES>.Link
{
    // include/tesseract/publictypes.h: OEM_LSTM_ONLY of OcrEngineMode.
    private const int OEM_LSTM_ONLY = 1;

    // Which word is which?
    // There are 3 coordinate spaces in use here: a possibly rotated pixel space, the original
    // image coordinate space, and the BLN space in which the baseline of a word is at
    // kBlnBaselineOffset, the xheight is kBlnXHeight, and the x-middle of the word is at 0. In
    // the rotated pixel space, coordinates correspond to the input image, but may be rotated
    // about the origin by a multiple of 90 degrees, and may therefore be negative. In any case a
    // rotation by denorm.block()->re_rotation() will take them back to the original image. The
    // other differences between words all represent different stages of processing during
    // recognition.

    // ---------------------------INPUT-------------------------------------

    // The word is the input C_BLOBs in the rotated pixel space. word is NOT owned by the WERD_RES
    // unless combination is true. All the other word pointers ARE owned by the WERD_RES.
    internal WERD? word = null; // Input C_BLOB word.

    // -------------SETUP BY SetupFor*Recognition---READONLY-INPUT------------

    // The bln_boxes contains the bounding boxes (only) of the input word, in the BLN space. The
    // lengths of word and bln_boxes match as they are both before any chopping.
    internal BoxWord? bln_boxes = null; // BLN input bounding boxes.
    // The ROW that this word sits in. NOT owned by the WERD_RES.
    internal ROW? blob_row = null;
    // The denorm provides the transformation to get back to the rotated image coords from the
    // chopped_word/rebuild_word BLN coords, but each blob also has its own denorm.
    internal DENORM denorm = new DENORM(); // For use on chopped_word.
    // Unicharset used by the classifier output in best_choice and raw_choice.
    internal UNICHARSET? uch_set = null; // For converting back to utf8.

    // ----Initialized by SetupFor*Recognition---BUT OUTPUT FROM RECOGNITION----
    // ----Setup to a (different!) state expected by the various classifiers----

    // The chopped_word is also in BLN space, and represents the fully chopped character fragments
    // that make up the word. The length of chopped_word matches length of seam_array + 1 (if set).
    internal TWERD? chopped_word = null; // BLN chopped fragments output.
    // Vector of SEAM* holding chopping points matching chopped_word.
    internal List<SEAM> seam_array = new List<SEAM>();
    // Widths of blobs in chopped_word.
    internal List<int> blob_widths = new List<int>();
    // Gaps between blobs in chopped_word. blob_gaps[i] is the gap between blob i and blob i+1.
    internal List<int> blob_gaps = new List<int>();
    // Stores the lstm choices of every timestep.
    internal List<List<(byte[] first, float second)>> timesteps = new List<List<(byte[] first, float second)>>();
    // Stores the lstm choices of every timestep segmented by character.
    internal List<List<List<(byte[] first, float second)>>> segmented_timesteps =
        new List<List<List<(byte[] first, float second)>>>();
    // Symbolchoices acquired during CTC.
    internal List<List<(byte[] first, float second)>> CTC_symbol_choices = new List<List<(byte[] first, float second)>>();
    // Stores if the timestep vector starts with a space.
    internal bool leading_space = false;
    // Stores value when the word ends.
    internal int end = 0;
    // Ratings matrix contains classifier choices for each classified combination of blobs. The
    // dimension is the same as the number of blobs in chopped_word and the leading diagonal
    // corresponds to classifier results of the blobs in chopped_word. The state_ members of
    // best_choice, raw_choice and best_choices all correspond to this ratings matrix and allow
    // extraction of the blob choices for any given WERD_CHOICE.
    internal MATRIX? ratings = null; // Owned pointer.
    // Pointer to the first WERD_CHOICE in best_choices. This is the result that will be output
    // from Tesseract. Note that this is now a borrowed pointer and should NOT be deleted.
    internal WERD_CHOICE? best_choice = null; // Borrowed pointer.
    // The best raw_choice found during segmentation search. Differs from the best_choice by being
    // the best result according to just the character classifier, not taking any language model
    // information into account. Unlike best_choice, the pointer IS owned by this WERD_RES.
    internal WERD_CHOICE? raw_choice = null; // Owned pointer.
    // Alternative results found during chopping/segmentation search stages. Note that being an
    // ELIST, best_choices owns the WERD_CHOICEs.
    internal WERD_CHOICE_LIST best_choices = new WERD_CHOICE_LIST();

    // Truth bounding boxes, text and incorrect choice reason.
    internal BlamerBundle? blamer_bundle = null;

    // --------------OUTPUT FROM RECOGNITION-------------------------------
    // --------------Not all fields are necessarily set.-------------------
    // ---best_choice, raw_choice *must* end up set, with a box_word-------
    // ---In complete output, the number of blobs in rebuild_word matches---
    // ---the number of boxes in box_word, the number of unichar_ids in---
    // ---best_choice, the number of ints in best_state, and the number---
    // ---of strings in correct_text--------------------------------------
    // ---SetupFake Sets everything to appropriate values if the word is---
    // ---known to be bad before recognition.------------------------------

    // The rebuild_word is also in BLN space, but represents the final best segmentation of the
    // word. Its length is therefore the same as box_word.
    internal TWERD? rebuild_word = null; // BLN best segmented word.
    // The box_word is in the original image coordinate space. It is the bounding boxes of the
    // rebuild_word, after denormalization. The length of box_word matches rebuild_word,
    // best_state (if set) and correct_text (if set), as well as best_choice and represents the
    // number of classified units in the output.
    internal BoxWord? box_word = null; // Denormalized output boxes.
    // The Tesseract that was used to recognize this word. Just a borrowed pointer. The Tesseract
    // class is not ported yet (see the header): the reference is only stored.
    internal object? tesseract = null;
    // The best_state stores the relationship between chopped_word and rebuild_word. Each blob[i]
    // in rebuild_word is composed of best_state[i] adjacent blobs in chopped_word. The seams in
    // seam_array are hidden within a rebuild_word blob and revealed between them.
    internal List<int> best_state = new List<int>(); // Number of blobs in each best blob.
    // The correct_text is used during training and adaption to carry the text to the training
    // system without the need for a unicharset. There is one entry in the vector for each blob in
    // rebuild_word and box_word. (UTF-8 bytes.)
    internal List<byte[]> correct_text = new List<byte[]>();

    // Less-well documented members.
    internal WERD_CHOICE? ep_choice = null; // ep text TODO(rays) delete this.
    internal REJMAP reject_map = new REJMAP(); // best_choice rejects
    internal bool tess_failed = false;
    // If tess_failed is true, one of the following tests failed when Tess returned:
    // - The outword blob list was not the same length as the best_choice string;
    // - The best_choice string contained ALL blanks;
    // - The best_choice string was zero length
    internal bool tess_accepted = false;    // Tess thinks its ok?
    internal bool tess_would_adapt = false; // Tess would adapt?
    internal bool done = false;             // ready for output?
    internal bool small_caps = false;       // word appears to be small caps
    internal bool underlined = false;       // word has a line below its baseline
    internal bool odd_size = false;         // word is bigger than line or leader dots.
    // The result is a fake because the blob classification budget of the language was used up
    // (see Wordrec::ClassificationBudgetExhausted()).
    internal bool budget_skipped = false;
    // The fontinfos are pointers to data owned by the classifier (FontInfo is not ported).
    internal object? fontinfo = null;
    internal object? fontinfo2 = null;
    internal sbyte fontinfo_id_count = 0;  // number of votes
    internal sbyte fontinfo_id2_count = 0; // number of votes
    internal bool guessed_x_ht = true;
    internal bool guessed_caps_ht = true;
    internal CRUNCH_MODE unlv_crunch_mode = CRUNCH_MODE.CR_NONE;
    internal float x_height = 0.0f;       // post match estimate
    internal float caps_height = 0.0f;    // post match estimate
    internal float baseline_shift = 0.0f; // post match estimate.
    // Certainty score for the spaces either side of this word (LSTM mode). MIN this value with
    // the actual word certainty.
    internal float space_certainty = 0.0f;

    // To deal with fuzzy spaces we need to be able to combine "words" to form combinations when
    // we suspect that the gap is a non-space. The (new) text ord code generates separate words
    // for EVERY fuzzy gap - flags in the word indicate whether the gap is below the threshold
    // (fuzzy kern) and is thus NOT a real word break by default, or above the threshold (fuzzy
    // space) and this is a real word break by default.
    //
    // The WERD_RES list contains all these words PLUS "combination" words built out of (copies
    // of) the words split by fuzzy kerns. The separate parts have their "part_of_combo" flag set
    // true and should be IGNORED on a default reading of the list.
    //
    // Combination words are FOLLOWED by the sequence of part_of_combo words which they combine.
    internal bool combination = false;   // of two fuzzy gap wds
    internal bool part_of_combo = false; // part of a combo
    internal bool reject_spaces = false; // Reject spacing?

    // pageres.h: WERD_RES::WERD_RES() = default.
    internal WERD_RES()
    {
    }

    // pageres.h: WERD_RES::WERD_RES(WERD *the_word).
    internal WERD_RES(WERD? the_word)
    {
        word = the_word;
    }

    // pageres.h: WERD_RES::WERD_RES(const WERD_RES &source). Deep copies everything except the
    // ratings MATRIX. To get that use deep_copy below.
    internal WERD_RES(WERD_RES source)
    {
        // combination is used in function Clear which is called from operator=.
        combination = false;
        operator_assign(source); // see operator=
    }

    // pageres.h: WERD_RES::BestUTF8. Returns the UTF-8 string for the given blob index in the
    // best_choice word, given that we know whether we are in a right-to-left reading context.
    // This matters for mirrorable characters such as parentheses. We recognize characters purely
    // based on their shape on the page, and by default produce the corresponding unicode for a
    // left-to-right context.
    internal byte[]? BestUTF8(uint blob_index, bool in_rtl_context)
    {
        if (best_choice == null || blob_index >= best_choice.length())
        {
            return null;
        }
        int id = best_choice.unichar_id(blob_index);
        if ((uint)id >= (uint)uch_set!.size())
        {
            return null;
        }
        int mirrored = uch_set.get_mirror(id);
        if (in_rtl_context && mirrored > 0)
        {
            id = mirrored;
        }
        return uch_set.id_to_unichar_ext(id);
    }

    // pageres.h: WERD_RES::RawUTF8. Returns the UTF-8 string for the given blob index in the
    // raw_choice word.
    internal byte[]? RawUTF8(uint blob_index)
    {
        if (blob_index >= raw_choice!.length())
        {
            return null;
        }
        int id = raw_choice.unichar_id(blob_index);
        if ((uint)id >= (uint)uch_set!.size())
        {
            return null;
        }
        return uch_set.id_to_unichar(id);
    }

    // pageres.h: WERD_RES::SymbolDirection.
    internal UNICHARSET.Direction SymbolDirection(uint blob_index)
    {
        if (best_choice == null || blob_index >= best_choice.length())
        {
            return UNICHARSET.Direction.U_OTHER_NEUTRAL;
        }
        return uch_set!.get_direction(best_choice.unichar_id(blob_index));
    }

    // pageres.h: WERD_RES::AnyRtlCharsInWord.
    internal bool AnyRtlCharsInWord()
    {
        if (uch_set == null || best_choice == null || best_choice.length() < 1)
        {
            return false;
        }
        for (uint id = 0; id < best_choice.length(); id++)
        {
            uint unichar_id = (uint)best_choice.unichar_id(id);
            if (unichar_id >= (uint)uch_set.size())
            {
                continue; // Ignore illegal chars.
            }
            UNICHARSET.Direction dir = uch_set.get_direction((int)unichar_id);
            if (dir == UNICHARSET.Direction.U_RIGHT_TO_LEFT ||
                dir == UNICHARSET.Direction.U_RIGHT_TO_LEFT_ARABIC)
            {
                return true;
            }
        }
        return false;
    }

    // pageres.h: WERD_RES::AnyLtrCharsInWord.
    internal bool AnyLtrCharsInWord()
    {
        if (uch_set == null || best_choice == null || best_choice.length() < 1)
        {
            return false;
        }
        for (uint id = 0; id < best_choice.length(); id++)
        {
            uint unichar_id = (uint)best_choice.unichar_id(id);
            if (unichar_id >= (uint)uch_set.size())
            {
                continue; // Ignore illegal chars.
            }
            UNICHARSET.Direction dir = uch_set.get_direction((int)unichar_id);
            if (dir == UNICHARSET.Direction.U_LEFT_TO_RIGHT ||
                dir == UNICHARSET.Direction.U_ARABIC_NUMBER)
            {
                return true;
            }
        }
        return false;
    }

    // pageres.h: WERD_RES::UnicharsInReadingOrder. Return whether the blobs in this WERD_RES 0,
    // 1,... come from an engine that gave us the unichars in reading order (as opposed to strict
    // left to right).
    internal bool UnicharsInReadingOrder()
    {
        return best_choice!.unichars_in_script_order();
    }

    // pageres.h: WERD_RES::operator=. Deep copies everything except the ratings MATRIX. To get
    // that use deep_copy below.
    // pageres.cpp: WERD_RES::operator=.
    internal WERD_RES operator_assign(WERD_RES source)
    {
        ResetLink(); // this->ELIST<WERD_RES>::LINK::operator=(source);
        Clear();
        if (source.combination)
        {
            word = new WERD();
            word.operator_assign(source.word!); // deep copy
        }
        else
        {
            word = source.word; // pt to same word
        }
        if (source.bln_boxes != null)
        {
            bln_boxes = new BoxWord(source.bln_boxes);
        }
        if (source.chopped_word != null)
        {
            chopped_word = new TWERD(source.chopped_word);
        }
        if (source.rebuild_word != null)
        {
            rebuild_word = new TWERD(source.rebuild_word);
        }
        // TODO(rays) Do we ever need to copy the seam_array?
        blob_row = source.blob_row;
        denorm.operator_assign(source.denorm);
        if (source.box_word != null)
        {
            box_word = new BoxWord(source.box_word);
        }
        best_state = new List<int>(source.best_state);
        correct_text = new List<byte[]>(source.correct_text);
        blob_widths = new List<int>(source.blob_widths);
        blob_gaps = new List<int>(source.blob_gaps);
        // None of the uses of operator= require the ratings matrix to be copied, so don't as it
        // would be really slow.

        // Copy the cooked choices.
        var wc_it = new WERD_CHOICE_IT(source.best_choices);
        var wc_dest_it = new WERD_CHOICE_IT(best_choices);
        for (wc_it.MarkCyclePt(); !wc_it.CycledList(); wc_it.Forward())
        {
            WERD_CHOICE choice = wc_it.Data();
            wc_dest_it.AddAfterThenMove(new WERD_CHOICE(choice));
        }
        if (!wc_dest_it.Empty())
        {
            wc_dest_it.MoveToFirst();
            best_choice = wc_dest_it.Data();
        }
        else
        {
            best_choice = null;
        }

        if (source.raw_choice != null)
        {
            raw_choice = new WERD_CHOICE(source.raw_choice);
        }
        else
        {
            raw_choice = null;
        }
        if (source.ep_choice != null)
        {
            ep_choice = new WERD_CHOICE(source.ep_choice);
        }
        else
        {
            ep_choice = null;
        }
        reject_map.operator_assign(source.reject_map);
        combination = source.combination;
        part_of_combo = source.part_of_combo;
        CopySimpleFields(source);
        if (source.blamer_bundle != null)
        {
            blamer_bundle = new BlamerBundle(source.blamer_bundle);
        }
        return this;
    }

    // pageres.cpp: WERD_RES::CopySimpleFields. Copies basic fields that don't involve pointers
    // that might be useful to copy when making one WERD_RES from another.
    internal void CopySimpleFields(WERD_RES source)
    {
        tess_failed = source.tess_failed;
        tess_accepted = source.tess_accepted;
        tess_would_adapt = source.tess_would_adapt;
        done = source.done;
        unlv_crunch_mode = source.unlv_crunch_mode;
        small_caps = source.small_caps;
        underlined = source.underlined;
        odd_size = source.odd_size;
        budget_skipped = source.budget_skipped;
        fontinfo = source.fontinfo;
        fontinfo2 = source.fontinfo2;
        fontinfo_id_count = source.fontinfo_id_count;
        fontinfo_id2_count = source.fontinfo_id2_count;
        x_height = source.x_height;
        caps_height = source.caps_height;
        baseline_shift = source.baseline_shift;
        guessed_x_ht = source.guessed_x_ht;
        guessed_caps_ht = source.guessed_caps_ht;
        reject_spaces = source.reject_spaces;
        uch_set = source.uch_set;
        tesseract = source.tesseract;
    }

    // pageres.cpp: WERD_RES::InitForRetryRecognition. Initializes a blank (default constructed)
    // WERD_RES from one that has already been recognized. Use SetupFor*Recognition afterwards to
    // complete the setup and make it ready for a retry recognition.
    internal void InitForRetryRecognition(WERD_RES source)
    {
        word = source.word;
        CopySimpleFields(source);
        if (source.blamer_bundle != null)
        {
            blamer_bundle = new BlamerBundle();
            blamer_bundle.CopyTruth(source.blamer_bundle);
        }
    }

    // pageres.cpp: WERD_RES::SetupForRecognition. Sets up the members used in recognition:
    // bln_boxes, chopped_word, seam_array, denorm. Returns false if the word is empty and sets up
    // fake results. If use_body_size is true and row->body_size is set, then body_size will be
    // used for blob normalization instead of xheight + ascrise. This flag is for those languages
    // that are using CJK pitch model and thus it has to be true if and only if
    // tesseract->textord_use_cjk_fp_model is true. If allow_detailed_fx is true, the feature
    // extractor will receive fine precision outline information, allowing smoother features and
    // better features on low resolution images. The norm_mode_hint sets the default mode for
    // normalization in absence of any of the above flags. norm_box is used to override the word
    // bounding box to determine the normalization scale and offset. Returns false if the word is
    // empty and sets up fake results.
    internal bool SetupForRecognition(UNICHARSET unicharset_in, object? tess, Image? pix,
                                      int norm_mode, TBOX? norm_box, bool numeric_mode,
                                      bool use_body_size, bool allow_detailed_fx, ROW? row,
                                      BLOCK? block)
    {
        int norm_mode_hint = norm_mode;
        tesseract = tess;
        POLY_BLOCK? pb = block != null ? block.pdblk.poly_block() : null;
        if ((norm_mode_hint != OEM_LSTM_ONLY && word!.cblob_list().Empty()) ||
            (pb != null && !pb.IsText()))
        {
            // Empty words occur when all the blobs have been moved to the rej_blobs list, which
            // seems to occur frequently in junk.
            SetupFake(unicharset_in);
            word!.set_flag(WERD_FLAGS.W_REP_CHAR, false);
            return false;
        }
        ClearResults();
        SetupWordScript(unicharset_in);
        chopped_word = TWERD.PolygonalCopy(allow_detailed_fx, word!);
        float word_xheight = use_body_size && row != null && row.body_size() > 0.0f
                                 ? row.body_size()
                                 : x_height;
        chopped_word.BLNormalize(block, row, pix, word!.flag(WERD_FLAGS.W_INVERSE), word_xheight,
                                 baseline_shift, numeric_mode, norm_box, denorm);
        blob_row = row;
        SetupBasicsFromChoppedWord();
        SetupBlamerBundle();
        int num_blobs = (int)chopped_word.NumBlobs();
        ratings = new MATRIX(num_blobs, PageResConstants.kWordrecMaxNumJoinChunks);
        tess_failed = false;
        return true;
    }

    // pageres.cpp: WERD_RES::SetupBasicsFromChoppedWord. Set up the seam array, bln_boxes,
    // best_choice, and raw_choice to empty accumulators from a made chopped word. We presume the
    // fields are already empty.
    internal void SetupBasicsFromChoppedWord()
    {
        bln_boxes = BoxWord.CopyFromNormalized(chopped_word!);
        SeamFunctions.start_seam_list(chopped_word!, seam_array);
        SetupBlobWidthsAndGaps();
        ClearWordChoices();
    }

    // pageres.cpp: WERD_RES::SetupFake. Sets up the members used in recognition for an empty
    // recognition result: bln_boxes, chopped_word, seam_array, denorm, best_choice, raw_choice.
    internal void SetupFake(UNICHARSET unicharset_in)
    {
        ClearResults();
        SetupWordScript(unicharset_in);
        chopped_word = new TWERD();
        rebuild_word = new TWERD();
        bln_boxes = new BoxWord();
        box_word = new BoxWord();
        int blob_count = word!.cblob_list().Length();
        if (blob_count > 0)
        {
            var fake_choices = new BLOB_CHOICE[blob_count];
            // For non-text blocks, just pass any blobs through to the box_word and call the word
            // failed with a fake classification.
            var b_it = new C_BLOB_IT(word.cblob_list());
            int blob_id = 0;
            for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
            {
                TBOX box = b_it.Data().bounding_box();
                box_word.InsertBox(box_word.length(), box);
                fake_choices[blob_id++] = new BLOB_CHOICE();
            }
            FakeClassifyWord((uint)blob_count, fake_choices);
        }
        else
        {
            var fake_word = new WERD_CHOICE(unicharset_in);
            fake_word.make_bad();
            LogNewRawChoice(fake_word);
            // Ownership of word is taken by *this WERD_RES in LogNewCookedChoice.
            LogNewCookedChoice(1, false, fake_word);
        }
        tess_failed = true;
        done = true;
    }

    // pageres.cpp: WERD_RES::SetupWordScript. Set the word as having the script of the input
    // unicharset.
    internal void SetupWordScript(UNICHARSET uch)
    {
        uch_set = uch;
        int script = uch.default_sid();
        word!.set_script_id(script);
        word.set_flag(WERD_FLAGS.W_SCRIPT_HAS_XHEIGHT, uch.script_has_xheight());
        word.set_flag(WERD_FLAGS.W_SCRIPT_IS_LATIN, script == uch.latin_sid());
    }

    // pageres.cpp: WERD_RES::SetupBlamerBundle. Sets up the blamer_bundle if it is not null,
    // using the initialized denorm.
    internal void SetupBlamerBundle()
    {
        if (blamer_bundle != null)
        {
            blamer_bundle.SetupNormTruthWord(denorm);
        }
    }

    // pageres.cpp: WERD_RES::SetupBlobWidthsAndGaps. Computes the blob_widths and blob_gaps from
    // the chopped_word.
    internal void SetupBlobWidthsAndGaps()
    {
        blob_widths.Clear();
        blob_gaps.Clear();
        int num_blobs = (int)chopped_word!.NumBlobs();
        for (int b = 0; b < num_blobs; ++b)
        {
            TBLOB blob = chopped_word.blobs[b]!;
            TBOX box = blob.bounding_box();
            blob_widths.Add(box.width());
            if (b + 1 < num_blobs)
            {
                blob_gaps.Add(chopped_word.blobs[b + 1]!.bounding_box().left() - box.right());
            }
        }
    }

    // pageres.cpp: WERD_RES::InsertSeam. Updates internal data to account for a new SEAM (chop)
    // at the given blob_number. Fixes the ratings matrix and states in the choices, as well as
    // the blob widths and gaps.
    internal void InsertSeam(int blob_number, SEAM seam)
    {
        // Insert the seam into the SEAMS array.
        seam.PrepareToInsertSeam(seam_array, chopped_word!.blobs, blob_number, true);
        seam_array.Insert(blob_number, seam);
        if (ratings != null)
        {
            // Expand the ratings matrix.
            ratings = ratings.ConsumeAndMakeBigger(blob_number);
            // Fix all the segmentation states.
            if (raw_choice != null)
            {
                raw_choice.UpdateStateForSplit(blob_number);
            }
            var wc_it = new WERD_CHOICE_IT(best_choices);
            for (wc_it.MarkCyclePt(); !wc_it.CycledList(); wc_it.Forward())
            {
                WERD_CHOICE choice = wc_it.Data();
                choice.UpdateStateForSplit(blob_number);
            }
            SetupBlobWidthsAndGaps();
        }
    }

    // pageres.cpp: WERD_RES::AlternativeChoiceAdjustmentsWorseThan. Returns true if all the word
    // choices except the first have adjust_factors worse than the given threshold.
    internal bool AlternativeChoiceAdjustmentsWorseThan(float threshold)
    {
        // The choices are not changed by this iteration.
        var wc_it = new WERD_CHOICE_IT(best_choices);
        for (wc_it.Forward(); !wc_it.AtFirst(); wc_it.Forward())
        {
            WERD_CHOICE choice = wc_it.Data();
            if (choice.adjust_factor() <= threshold)
            {
                return false;
            }
        }
        return true;
    }

    // pageres.cpp: WERD_RES::IsAmbiguous. Returns true if the current word is ambiguous (by
    // number of answers or by dangerous ambigs.)
    internal bool IsAmbiguous()
    {
        return !best_choices.Singleton() || best_choice!.dangerous_ambig_found();
    }

    // pageres.cpp: WERD_RES::StatesAllValid. Returns true if the ratings matrix size matches the
    // sum of each of the segmentation states.
    internal bool StatesAllValid()
    {
        uint ratings_dim = (uint)ratings!.dimension();
        if (raw_choice!.TotalOfStates() != ratings_dim)
        {
            TessLog.TPrintf("raw_choice has total of states = " + raw_choice.TotalOfStates() +
                            " vs ratings dim of " + ratings_dim + "\n");
            return false;
        }
        var it = new WERD_CHOICE_IT(best_choices);
        uint index = 0;
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward(), ++index)
        {
            WERD_CHOICE choice = it.Data();
            if (choice.TotalOfStates() != ratings_dim)
            {
                TessLog.TPrintf("Cooked #" + index + " has total of states = " + choice.TotalOfStates() +
                                " vs ratings dim of " + ratings_dim + "\n");
                return false;
            }
        }
        return true;
    }

    // pageres.cpp: WERD_RES::FilterWordChoices. Removes from best_choices all choices which are
    // not within a reasonable range of the best choice. TODO(rays) incorporate the information
    // used here into the params training re-ranker, in place of this heuristic that is based on
    // the previous adjustment factor.
    internal void FilterWordChoices(int debug_level)
    {
        if (best_choice == null || best_choices.Singleton())
        {
            return;
        }

        var it = new WERD_CHOICE_IT(best_choices);
        int index = 0;
        for (it.Forward(); !it.AtFirst(); it.Forward(), ++index)
        {
            WERD_CHOICE choice = it.Data();
            float threshold = (float)PageResConstants.StopperAmbigThreshold(best_choice.adjust_factor(),
                                                                            choice.adjust_factor());
            // i, j index the blob choice in choice, best_choice.
            // chunk is an index into the chopped_word blobs (AKA chunks).
            // Since the two words may use different segmentations of the chunks, we iterate over
            // the chunks to find out whether a comparable blob classification is much worse than
            // the best result.
            uint i = 0, j = 0, chunk = 0;
            // Each iteration of the while deals with 1 chunk. On entry choice_chunk and
            // best_chunk are the indices of the first chunk in the NEXT blob, i.e. we don't have
            // to increment i, j while chunk < choice_chunk and best_chunk respectively.
            uint choice_chunk = choice.state(0), best_chunk = best_choice.state(0);
            while (i < choice.length() && j < best_choice.length())
            {
                if (choice.unichar_id(i) != best_choice.unichar_id(j) &&
                    choice.certainty(i) - best_choice.certainty(j) < threshold)
                {
                    it.Extract();
                    break;
                }
                ++chunk;
                // If needed, advance choice_chunk to keep up with chunk.
                while (choice_chunk < chunk && ++i < choice.length())
                {
                    choice_chunk += choice.state(i);
                }
                // If needed, advance best_chunk to keep up with chunk.
                while (best_chunk < chunk && ++j < best_choice.length())
                {
                    best_chunk += best_choice.state(j);
                }
            }
        }
    }

    // pageres.cpp: WERD_RES::ComputeAdaptionThresholds. Computes a set of distance thresholds
    // used to control adaption. Compares the best choice for the current word to the best raw
    // choice to determine which characters were classified incorrectly by the classifier. Then
    // places a separate threshold into thresholds for each character in the word. If the
    // classifier was correct, max_rating is placed into thresholds. If the classifier was
    // incorrect, the mean match rating (error percentage) of the classifier's incorrect choice
    // minus some margin is placed into thresholds. This can then be used by the caller to try to
    // create a new template for the desired class that will classify the character with a rating
    // better than the threshold value. The match rating placed into thresholds is never allowed
    // to be below min_rating in order to prevent trying to make overly tight templates.
    // min_rating limits how tight to make a template. max_rating limits how loose to make a
    // template. rating_margin denotes the amount of margin to put in template.
    internal void ComputeAdaptionThresholds(float certainty_scale, float min_rating,
                                            float max_rating, float rating_margin,
                                            Span<float> thresholds)
    {
        int chunk = 0;
        int end_chunk = (int)best_choice!.state(0);
        int end_raw_chunk = (int)raw_choice!.state(0);
        int raw_blob = 0;
        for (uint i = 0; i < best_choice.length(); i++)
        {
            float avg_rating = 0.0f;
            int num_error_chunks = 0;

            // For each chunk in best choice blob i, count non-matching raw results.
            while (chunk < end_chunk)
            {
                if (chunk >= end_raw_chunk)
                {
                    ++raw_blob;
                    end_raw_chunk += (int)raw_choice.state((uint)raw_blob);
                }
                if (best_choice.unichar_id(i) != raw_choice.unichar_id((uint)raw_blob))
                {
                    avg_rating += raw_choice.certainty((uint)raw_blob);
                    ++num_error_chunks;
                }
                ++chunk;
            }

            if (num_error_chunks > 0)
            {
                avg_rating /= num_error_chunks;
                thresholds[(int)i] = (float)((avg_rating / -certainty_scale) * (1.0 - rating_margin));
            }
            else
            {
                thresholds[(int)i] = max_rating;
            }

            if (thresholds[(int)i] > max_rating)
            {
                thresholds[(int)i] = max_rating;
            }
            if (thresholds[(int)i] < min_rating)
            {
                thresholds[(int)i] = min_rating;
            }
        }
    }

    // pageres.cpp: WERD_RES::LogNewRawChoice. Saves a copy of the word_choice if it has the best
    // unadjusted rating. Returns true if the word_choice was the new best.
    internal bool LogNewRawChoice(WERD_CHOICE word_choice)
    {
        if (raw_choice == null || word_choice.rating() < raw_choice.rating())
        {
            raw_choice = new WERD_CHOICE(word_choice);
            raw_choice.set_permuter((byte)PermuterType.TOP_CHOICE_PERM);
            return true;
        }
        return false;
    }

    // pageres.cpp: WERD_RES::LogNewCookedChoice. Consumes word_choice by adding it to
    // best_choices, (taking ownership) if the certainty for word_choice is some distance of the
    // best choice in best_choices, or by deleting the word_choice and returning false. The
    // best_choices list is kept in sorted order by rating. Duplicates are removed, and the list is
    // kept no longer than max_num_choices in length. Returns true if the word_choice is still a
    // valid pointer.
    internal bool LogNewCookedChoice(int max_num_choices, bool debug, WERD_CHOICE word_choice)
    {
        if (best_choice != null)
        {
            // Throw out obviously bad choices to save some work.
            // TODO(rays) Get rid of this! This piece of code produces different results according
            // to the order in which words are found, which is an undesirable behavior. It would
            // be better to keep all the choices and prune them later when more information is
            // available.
            float max_certainty_delta = (float)PageResConstants.StopperAmbigThreshold(
                best_choice.adjust_factor(), word_choice.adjust_factor());
            if (max_certainty_delta > -PageResConstants.kStopperAmbiguityThresholdOffset)
            {
                max_certainty_delta = (float)-PageResConstants.kStopperAmbiguityThresholdOffset;
            }
            if (word_choice.certainty() - best_choice.certainty() < max_certainty_delta)
            {
                return false;
            }
        }

        // Insert in the list in order of increasing rating, but knock out worse string
        // duplicates.
        var it = new WERD_CHOICE_IT(best_choices);
        byte[] new_str = word_choice.unichar_string();
        bool inserted = false;
        int num_choices = 0;
        if (!it.Empty())
        {
            do
            {
                WERD_CHOICE choice = it.Data();
                if (choice.rating() > word_choice.rating() && !inserted)
                {
                    // Time to insert.
                    it.AddBeforeStayPut(word_choice);
                    inserted = true;
                    if (num_choices == 0)
                    {
                        best_choice = word_choice; // This is the new best.
                    }
                    ++num_choices;
                }
                if (choice.unichar_string().AsSpan().SequenceEqual(new_str))
                {
                    if (inserted)
                    {
                        // New is better.
                        it.Extract();
                    }
                    else
                    {
                        // Old is better.
                        return false;
                    }
                }
                else
                {
                    ++num_choices;
                    if (num_choices > max_num_choices)
                    {
                        it.Extract();
                    }
                }
                it.Forward();
            } while (!it.AtFirst());
        }
        if (!inserted && num_choices < max_num_choices)
        {
            it.AddToEnd(word_choice);
            inserted = true;
            if (num_choices == 0)
            {
                best_choice = word_choice; // This is the new best.
            }
        }
        if (!inserted)
        {
            return false;
        }
        return true;
    }

    // pageres.cpp: WERD_RES::GetBlobsWidth. Returns the sum of the widths of the blob between
    // start_blob and last_blob inclusive.
    internal int GetBlobsWidth(int start_blob, int last_blob)
    {
        int result = 0;
        for (int b = start_blob; b <= last_blob; ++b)
        {
            result += blob_widths[b];
            if (b < last_blob)
            {
                result += blob_gaps[b];
            }
        }
        return result;
    }

    // pageres.cpp: WERD_RES::GetBlobsGap. Returns the width of a gap between the specified blob
    // and the next one.
    internal int GetBlobsGap(uint blob_index)
    {
        if (blob_index >= (uint)blob_gaps.Count)
        {
            return 0;
        }
        return blob_gaps[(int)blob_index];
    }

    // pageres.cpp: WERD_RES::GetBlobChoice. Returns the BLOB_CHOICE corresponding to the given
    // index in the best choice word taken from the appropriate cell in the ratings MATRIX.
    // Borrowed pointer, so do not delete. May return nullptr if there is no BLOB_CHOICE matching
    // the unichar_id at the given index.
    internal BLOB_CHOICE? GetBlobChoice(uint index)
    {
        if (index >= best_choice!.length())
        {
            return null;
        }
        BLOB_CHOICE_LIST choices = GetBlobChoices((int)index);
        return Ratngs.FindMatchingChoice(best_choice.unichar_id(index), choices);
    }

    // pageres.cpp: WERD_RES::GetBlobChoices. Returns the BLOB_CHOICE_LIST corresponding to the
    // given index in the best choice word taken from the appropriate cell in the ratings MATRIX.
    // Borrowed pointer, so do not delete.
    internal BLOB_CHOICE_LIST GetBlobChoices(int index)
    {
        return best_choice!.blob_choices((uint)index, ratings!);
    }

    // pageres.cpp: WERD_RES::ConsumeWordResults. Moves the results fields from word to this.
    // This takes ownership of all the data, so src can be destructed.
    //   word1.ConsumeWordResult(word);
    //   delete word;
    // is simpler and faster than:
    //   word1 = *word;
    //   delete word;
    // as it doesn't need to copy and reallocate anything.
    internal void ConsumeWordResults(WERD_RES source)
    {
        denorm.operator_assign(source.denorm);
        blob_row = source.blob_row;
        MovePointerData(ref chopped_word, ref source.chopped_word);
        MovePointerData(ref rebuild_word, ref source.rebuild_word);
        MovePointerData(ref box_word, ref source.box_word);
        seam_array = source.seam_array;
        source.seam_array = new List<SEAM>();
        // TODO: optimize moves.
        best_state = source.best_state;
        source.best_state = new List<int>();
        correct_text = source.correct_text;
        source.correct_text = new List<byte[]>();
        blob_widths = source.blob_widths;
        source.blob_widths = new List<int>();
        blob_gaps = source.blob_gaps;
        source.blob_gaps = new List<int>();
        MovePointerData(ref ratings, ref source.ratings);
        best_choice = source.best_choice;
        MovePointerData(ref raw_choice, ref source.raw_choice);
        best_choices.Clear();
        var wc_it = new WERD_CHOICE_IT(best_choices);
        wc_it.AddListAfter(source.best_choices);
        reject_map.operator_assign(source.reject_map);
        if (source.blamer_bundle != null)
        {
            PageResConstants.AssertHost(blamer_bundle != null, "blamer_bundle != nullptr");
            blamer_bundle!.CopyResults(source.blamer_bundle);
        }
        CopySimpleFields(source);
    }

    // pageres.cpp: MovePointerData. Simple helper moves the ownership of the pointer data from
    // src to dest, first deleting anything in dest, and nulling out src afterwards.
    private static void MovePointerData<T>(ref T? dest, ref T? src)
        where T : class
    {
        dest = src;
        src = null;
    }

    // pageres.cpp: WERD_RES::ReplaceBestChoice. Replace the best choice and rebuild box word.
    // choice must be from the current best_choices list.
    internal void ReplaceBestChoice(WERD_CHOICE choice)
    {
        best_choice = choice;
        RebuildBestState();
        SetupBoxWord();
        // Make up a fake reject map of the right length to keep the rejection pass happy.
        reject_map.initialise((uint)best_state.Count);
        done = tess_accepted = tess_would_adapt = true;
        SetScriptPositions();
    }

    // pageres.cpp: WERD_RES::RebuildBestState. Builds the rebuild_word and sets the best_state
    // from the chopped_word and the best_choice->state.
    internal void RebuildBestState()
    {
        PageResConstants.AssertHost(best_choice != null, "best_choice != nullptr");
        rebuild_word = new TWERD();
        if (seam_array.Count == 0)
        {
            SeamFunctions.start_seam_list(chopped_word!, seam_array);
        }
        best_state.Clear();
        int start = 0;
        for (uint i = 0; i < best_choice!.length(); ++i)
        {
            int length = (int)best_choice.state(i);
            best_state.Add(length);
            if (length > 1)
            {
                SEAM.JoinPieces(seam_array, chopped_word!.blobs, start, start + length - 1);
            }
            TBLOB blob = chopped_word!.blobs[start]!;
            rebuild_word.blobs.Add(new TBLOB(blob));
            if (length > 1)
            {
                SEAM.BreakPieces(seam_array, chopped_word.blobs, start, start + length - 1);
            }
            start += length;
        }
    }

    // pageres.cpp: WERD_RES::CloneChoppedToRebuild. Copies the chopped_word to the rebuild_word,
    // faking a best_state as well. Also sets up the output box_word.
    internal void CloneChoppedToRebuild()
    {
        rebuild_word = new TWERD(chopped_word!);
        SetupBoxWord();
        uint word_len = box_word!.length();
        best_state.Capacity = Math.Max(best_state.Capacity, (int)word_len);
        correct_text.Capacity = Math.Max(correct_text.Capacity, (int)word_len);
        for (uint i = 0; i < word_len; ++i)
        {
            best_state.Add(1);
            correct_text.Add(Array.Empty<byte>());
        }
    }

    // pageres.cpp: WERD_RES::SetupBoxWord. Sets/replaces the box_word with one made from the
    // rebuild_word.
    internal void SetupBoxWord()
    {
        rebuild_word!.ComputeBoundingBoxes();
        box_word = BoxWord.CopyFromNormalized(rebuild_word);
        box_word.ClipToOriginalWord(denorm.block(), word!);
    }

    // pageres.cpp: WERD_RES::SetScriptPositions. Sets up the script positions in the output
    // best_choice using the best_choice to get the unichars, and the unicharset to get the target
    // positions.
    internal void SetScriptPositions()
    {
        best_choice!.SetScriptPositions(small_caps, chopped_word!);
    }

    // pageres.cpp: WERD_RES::SetAllScriptPositions. Sets all the blobs in all the words (raw
    // choice and best choices) to be the given position. (When a sub/superscript is recognized as
    // a separate word, it falls victim to the rule that a whole word cannot be sub or superscript,
    // so this function overrides that problem.)
    internal void SetAllScriptPositions(ScriptPos position)
    {
        raw_choice!.SetAllScriptPositions(position);
        var wc_it = new WERD_CHOICE_IT(best_choices);
        for (wc_it.MarkCyclePt(); !wc_it.CycledList(); wc_it.Forward())
        {
            wc_it.Data().SetAllScriptPositions(position);
        }
    }

    // pageres.cpp: WERD_RES::FakeClassifyWord. Classifies the word with some already-calculated
    // BLOB_CHOICEs. The choices are an array of blob_count pointers to BLOB_CHOICE, providing a
    // single classifier result for each blob. The BLOB_CHOICEs are consumed and the word takes
    // ownership. The number of blobs in the box_word must match blob_count.
    internal void FakeClassifyWord(uint blob_count, BLOB_CHOICE[] choices)
    {
        // Setup the WERD_RES.
        PageResConstants.AssertHost(box_word != null, "box_word != nullptr");
        PageResConstants.AssertHost(blob_count == box_word!.length(), "blob_count == box_word->length()");
        ClearWordChoices();
        ClearRatings();
        ratings = new MATRIX((int)blob_count, 1);
        for (uint c = 0; c < blob_count; ++c)
        {
            var choice_list = new BLOB_CHOICE_LIST();
            var choice_it = new BLOB_CHOICE_IT(choice_list);
            choice_it.AddAfterThenMove(choices[c]);
            ratings.put((int)c, (int)c, choice_list);
        }
        FakeWordFromRatings(PermuterType.TOP_CHOICE_PERM);
        reject_map.initialise(blob_count);
        best_state.Clear();
        for (uint i = 0; i < blob_count; ++i)
        {
            best_state.Add(1);
        }
        done = true;
    }

    // pageres.cpp: WERD_RES::FakeWordFromRatings. Creates a WERD_CHOICE for the word using the top
    // choices from the leading diagonal of the ratings matrix.
    internal void FakeWordFromRatings(PermuterType permuter)
    {
        int num_blobs = ratings!.dimension();
        var word_choice = new WERD_CHOICE(uch_set!, num_blobs);
        word_choice.set_permuter((byte)permuter);
        for (int b = 0; b < num_blobs; ++b)
        {
            int unichar_id = (int)SpecialUnicharCodes.UNICHAR_SPACE;
            // Initialize rating and certainty like in WERD_CHOICE::make_bad().
            float rating = WERD_CHOICE.kBadRating;
            float certainty = WERD_CHOICE.kBadCertainty;
            BLOB_CHOICE_LIST? choices = ratings.get(b, b);
            if (choices != null && !choices.Empty())
            {
                var bc_it = new BLOB_CHOICE_IT(choices);
                BLOB_CHOICE choice = bc_it.Data();
                unichar_id = choice.unichar_id();
                rating = choice.rating();
                certainty = choice.certainty();
            }
            word_choice.append_unichar_id_space_allocated(unichar_id, 1, rating, certainty);
        }
        LogNewRawChoice(word_choice);
        // Ownership of word_choice taken by word here.
        LogNewCookedChoice(1, false, word_choice);
    }

    // pageres.cpp: WERD_RES::BestChoiceToCorrectText. Copies the best_choice strings to the
    // correct_text for adaption/training.
    internal void BestChoiceToCorrectText()
    {
        correct_text.Clear();
        PageResConstants.AssertHost(best_choice != null, "best_choice != nullptr");
        for (uint i = 0; i < best_choice!.length(); ++i)
        {
            int choice_id = best_choice.unichar_id(i);
            byte[] blob_choice = uch_set!.id_to_unichar(choice_id);
            correct_text.Add(CString(blob_choice));
        }
    }

    // pageres.cpp: WERD_RES::ConditionalBlobMerge. Merges 2 adjacent blobs in the result if the
    // callback class_cb returns other than INVALID_UNICHAR_ID, AND the callback box_cb is nullptr
    // or returns true, setting the merged blob result to the class returned from class_cb.
    // Returns true if anything was merged.
    internal bool ConditionalBlobMerge(Func<int, int, int> class_cb, Func<TBOX, TBOX, bool>? box_cb)
    {
        PageResConstants.AssertHost(best_choice!.empty() || ratings != null,
                                    "best_choice->empty() || ratings != nullptr");
        bool modified = false;
        for (uint i = 0; i + 1 < best_choice.length(); ++i)
        {
            int new_id = class_cb(best_choice.unichar_id(i), best_choice.unichar_id(i + 1));
            if (new_id != UNICHAR.INVALID_UNICHAR_ID &&
                (box_cb == null || box_cb(box_word!.BlobBox(i), box_word.BlobBox(i + 1))))
            {
                // Raw choice should not be fixed.
                best_choice.set_unichar_id(new_id, i);
                modified = true;
                MergeAdjacentBlobs(i);
                BLOB_CHOICE_LIST blob_choices = GetBlobChoices((int)i);
                if (Ratngs.FindMatchingChoice(new_id, blob_choices) == null)
                {
                    // Insert a fake result.
                    var blob_choice = new BLOB_CHOICE();
                    blob_choice.set_unichar_id(new_id);
                    var bc_it = new BLOB_CHOICE_IT(blob_choices);
                    bc_it.AddBeforeThenMove(blob_choice);
                }
            }
        }
        return modified;
    }

    // pageres.cpp: WERD_RES::MergeAdjacentBlobs. Merges 2 adjacent blobs in the result (index and
    // index+1) and corrects all the data to account for the change.
    internal void MergeAdjacentBlobs(uint index)
    {
        if (reject_map.length() == best_choice!.length())
        {
            reject_map.remove_pos(index);
        }
        best_choice.remove_unichar_id(index + 1);
        if (rebuild_word != null)
        {
            // Words from the LSTM recognizer have no rebuild_word.
            rebuild_word.MergeBlobs(index, index + 2);
        }
        box_word!.MergeBoxes(index, index + 2);
        if (index + 1 < (uint)best_state.Count)
        {
            best_state[(int)index] += best_state[(int)index + 1];
            best_state.RemoveAt((int)index + 1);
        }
        if (ratings != null)
        {
            // The merged blob may need a wider band in the ratings matrix.
            MATRIX_COORD coord = best_choice.MatrixCoord(index);
            if (!coord.Valid(ratings))
            {
                ratings.IncreaseBandSize(coord.row + 1 - coord.col);
            }
        }
    }

    // pageres.cpp: is_simple_quote. Utility function for fix_quotes. Return true if the next
    // character in the string (given the UTF8 length in bytes) is a quote character.
    private static bool is_simple_quote(byte[] str)
    {
        // Standard 1 byte quotes.
        if (str.Length == 1 && (str[0] == (byte)'\'' || str[0] == (byte)'`'))
        {
            return true;
        }
        // UTF-8 3 bytes curved quotes.
        if (str.Length == 3 && str[0] == 0xe2 && str[1] == 0x80 && (str[2] == 0x98 || str[2] == 0x99))
        {
            return true;
        }
        return false;
    }

    // pageres.cpp: WERD_RES::BothQuotes. Callback helper for fix_quotes returns a double quote if
    // both arguments are quote, otherwise INVALID_UNICHAR_ID.
    internal int BothQuotes(int id1, int id2)
    {
        byte[] ch = CString(uch_set!.id_to_unichar(id1));
        byte[] next_ch = CString(uch_set.id_to_unichar(id2));
        if (is_simple_quote(ch) && is_simple_quote(next_ch))
        {
            return uch_set.unichar_to_id("\"");
        }
        return UNICHAR.INVALID_UNICHAR_ID;
    }

    // pageres.cpp: WERD_RES::fix_quotes. Change pairs of quotes to double quotes.
    internal void fix_quotes()
    {
        if (!uch_set!.contains_unichar("\"") || !uch_set.get_enabled(uch_set.unichar_to_id("\"")))
        {
            return; // Don't create it if it is disallowed.
        }

        ConditionalBlobMerge(BothQuotes, null);
    }

    // pageres.cpp: WERD_RES::BothHyphens. Callback helper for fix_hyphens returns UNICHAR_ID of -
    // if both arguments are hyphen, otherwise INVALID_UNICHAR_ID.
    internal int BothHyphens(int id1, int id2)
    {
        byte[] ch = CString(uch_set!.id_to_unichar(id1));
        byte[] next_ch = CString(uch_set.id_to_unichar(id2));
        if (ch.Length == 1 && next_ch.Length == 1 && (ch[0] == (byte)'-' || ch[0] == (byte)'~') &&
            (next_ch[0] == (byte)'-' || next_ch[0] == (byte)'~'))
        {
            return uch_set.unichar_to_id("-");
        }
        return UNICHAR.INVALID_UNICHAR_ID;
    }

    // pageres.cpp: WERD_RES::HyphenBoxesOverlap. Callback helper for fix_hyphens returns true if
    // box1 and box2 overlap (assuming both on the same textline, are in order and a chopped em
    // dash.)
    internal bool HyphenBoxesOverlap(TBOX box1, TBOX box2)
    {
        return box1.right() >= box2.left();
    }

    // pageres.cpp: WERD_RES::fix_hyphens. Change pairs of hyphens to a single hyphen if the
    // bounding boxes touch. Typically a long dash which has been segmented.
    internal void fix_hyphens()
    {
        if (!uch_set!.contains_unichar("-") || !uch_set.get_enabled(uch_set.unichar_to_id("-")))
        {
            return; // Don't create it if it is disallowed.
        }

        ConditionalBlobMerge(BothHyphens, HyphenBoxesOverlap);
    }

    // pageres.cpp: WERD_RES::BothSpaces. Callback helper for merge_tess_fails returns a space if
    // both arguments are space, otherwise INVALID_UNICHAR_ID.
    internal int BothSpaces(int id1, int id2)
    {
        if (id1 == id2 && id1 == uch_set!.unichar_to_id(" "))
        {
            return id1;
        }
        else
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
    }

    // pageres.cpp: WERD_RES::merge_tess_fails. Change pairs of tess failures to a single one.
    internal void merge_tess_fails()
    {
        if (ConditionalBlobMerge(BothSpaces, null))
        {
            uint len = best_choice!.length();
            PageResConstants.AssertHost(reject_map.length() == len, "reject_map.length() == len");
            PageResConstants.AssertHost(box_word!.length() == len, "box_word->length() == len");
        }
    }

    // pageres.h: WERD_RES::deep_copy. Returns a really deep copy of *src, including the ratings
    // MATRIX.
    internal static WERD_RES deep_copy(WERD_RES src)
    {
        var result = new WERD_RES(src);
        // That didn't copy the ratings, but we want a copy if there is one to begin with.
        if (src.ratings != null)
        {
            result.ratings = src.ratings.DeepCopy();
        }
        return result;
    }

    // pageres.h: WERD_RES::copy_on. Copy blobs from word_res onto this word (eliminating spaces
    // between). Since this may be called bidirectionally OR both the BOL and EOL flags.
    internal void copy_on(WERD_RES word_res)
    {
        word!.set_flag(WERD_FLAGS.W_BOL,
                       word.flag(WERD_FLAGS.W_BOL) || word_res.word!.flag(WERD_FLAGS.W_BOL));
        word.set_flag(WERD_FLAGS.W_EOL,
                      word.flag(WERD_FLAGS.W_EOL) || word_res.word!.flag(WERD_FLAGS.W_EOL));
        word.copy_on(word_res.word!);
    }

    // pageres.cpp: WERD_RES::PiecesAllNatural. Returns true if the collection of count pieces,
    // starting at start, are all natural connected components, ie there are no real chops
    // involved.
    internal bool PiecesAllNatural(int start, int count)
    {
        // all seams must have no splits.
        for (int index = start; index < start + count - 1; ++index)
        {
            if (index >= 0 && (ulong)index < (ulong)seam_array.Count)
            {
                SEAM seam = seam_array[index];
                if (seam != null && seam.HasAnySplits())
                {
                    return false;
                }
            }
        }
        return true;
    }

    // pageres.cpp: WERD_RES::Clear.
    internal void Clear()
    {
        word = null;
        blamer_bundle = null;
        ClearResults();
    }

    // pageres.cpp: WERD_RES::ClearResults.
    internal void ClearResults()
    {
        done = false;
        budget_skipped = false;
        fontinfo = null;
        fontinfo2 = null;
        fontinfo_id_count = 0;
        fontinfo_id2_count = 0;
        bln_boxes = null;
        blob_row = null;
        chopped_word = null;
        rebuild_word = null;
        box_word = null;
        best_state.Clear();
        correct_text.Clear();
        seam_array.Clear();
        blob_widths.Clear();
        blob_gaps.Clear();
        ClearRatings();
        ClearWordChoices();
        if (blamer_bundle != null)
        {
            blamer_bundle.ClearResults();
        }
    }

    // pageres.cpp: WERD_RES::ClearWordChoices.
    internal void ClearWordChoices()
    {
        best_choice = null;
        raw_choice = null;
        best_choices.Clear();
        ep_choice = null;
    }

    // pageres.cpp: WERD_RES::ClearRatings.
    internal void ClearRatings()
    {
        ratings = null;
    }

    // The bytes of a C string: everything before the first NUL byte.
    private static byte[] CString(byte[] text)
    {
        int length = Array.IndexOf(text, (byte)0);
        if (length < 0)
        {
            return text;
        }
        var result = new byte[length];
        Array.Copy(text, result, length);
        return result;
    }
}

/// <summary>The word iterator over the results of a page (pageres.h: PAGE_RES_IT).</summary>
internal sealed class PAGE_RES_IT
{
    internal PAGE_RES? page_res = null; // page being iterated

    private WERD_RES? prev_word_res = null;   // previous word
    private ROW_RES? prev_row_res = null;     // row of prev word
    private BLOCK_RES? prev_block_res = null; // block of prev word

    private WERD_RES? word_res = null;   // current word
    private ROW_RES? row_res = null;     // row of current word
    private BLOCK_RES? block_res = null; // block of cur. word

    private WERD_RES? next_word_res = null;   // next word
    private ROW_RES? next_row_res = null;     // row of next word
    private BLOCK_RES? next_block_res = null; // block of next word

    private BLOCK_RES_IT block_res_it = new BLOCK_RES_IT(); // iterators
    private ROW_RES_IT row_res_it = new ROW_RES_IT();
    private WERD_RES_IT word_res_it = new WERD_RES_IT();
    // Iterators used to get the state of word_res_it for the current word. Since word_res_it is 2
    // words further on, this is otherwise hard to do.
    private WERD_RES_IT wr_it_of_current_word = new WERD_RES_IT();
    private WERD_RES_IT wr_it_of_next_word = new WERD_RES_IT();
    // The same for block_res_it, which may already be on a later block.
    private BLOCK_RES_IT bl_it_of_current_word = new BLOCK_RES_IT();
    private BLOCK_RES_IT bl_it_of_next_word = new BLOCK_RES_IT();

    // pageres.h: PAGE_RES_IT::PAGE_RES_IT() = default.
    internal PAGE_RES_IT()
    {
    }

    // pageres.h: PAGE_RES_IT::PAGE_RES_IT(PAGE_RES *the_page_res).
    internal PAGE_RES_IT(PAGE_RES the_page_res)
    {
        page_res = the_page_res;
        restart_page(); // ready to scan
    }

    // The default C++ copy constructor: every member is copied, the iterators by value.
    internal PAGE_RES_IT(PAGE_RES_IT other)
    {
        page_res = other.page_res;
        prev_word_res = other.prev_word_res;
        prev_row_res = other.prev_row_res;
        prev_block_res = other.prev_block_res;
        word_res = other.word_res;
        row_res = other.row_res;
        block_res = other.block_res;
        next_word_res = other.next_word_res;
        next_row_res = other.next_row_res;
        next_block_res = other.next_block_res;
        block_res_it.CopyFrom(other.block_res_it);
        row_res_it.CopyFrom(other.row_res_it);
        word_res_it.CopyFrom(other.word_res_it);
        wr_it_of_current_word.CopyFrom(other.wr_it_of_current_word);
        wr_it_of_next_word.CopyFrom(other.wr_it_of_next_word);
        bl_it_of_current_word.CopyFrom(other.bl_it_of_current_word);
        bl_it_of_next_word.CopyFrom(other.bl_it_of_next_word);
    }

    // pageres.h: PAGE_RES_IT::operator==. Do two PAGE_RES_ITs point at the same word? This is
    // much cheaper than cmp().
    internal bool operator_eq(PAGE_RES_IT other)
    {
        return word_res == other.word_res && row_res == other.row_res &&
               block_res == other.block_res;
    }

    // pageres.h: PAGE_RES_IT::operator!=.
    internal bool operator_ne(PAGE_RES_IT other)
    {
        return !operator_eq(other);
    }

    // pageres.cpp: PAGE_RES_IT::cmp. Given another PAGE_RES_IT to the same page,
    //  this before other:     -1
    //  this equal to other:    0
    //  this later than other:  1
    internal int cmp(PAGE_RES_IT other)
    {
        PageResConstants.AssertHost(page_res == other.page_res, "page_res == other.page_res");
        if (other.block_res == null)
        {
            // other points to the end of the page.
            if (block_res == null)
            {
                return 0;
            }
            return -1;
        }
        if (block_res == null)
        {
            return 1; // we point to the end of the page.
        }
        if (block_res == other.block_res)
        {
            if (other.row_res == null || row_res == null)
            {
                // this should only happen if we hit an image block.
                return 0;
            }
            if (row_res == other.row_res)
            {
                // we point to the same block and row.
                PageResConstants.AssertHost(other.word_res != null && word_res != null,
                                            "other.word_res != nullptr && word_res != nullptr");
                if (word_res == other.word_res)
                {
                    // we point to the same word!
                    return 0;
                }

                var word_res_it = new WERD_RES_IT(row_res.word_res_list);
                for (word_res_it.MarkCyclePt(); !word_res_it.CycledList(); word_res_it.Forward())
                {
                    if (word_res_it.Data() == word_res)
                    {
                        return -1;
                    }
                    else if (word_res_it.Data() == other.word_res)
                    {
                        return 1;
                    }
                }
                PageResConstants.AssertHost(false, "\"Error: Incomparable PAGE_RES_ITs\" == nullptr");
            }

            // we both point to the same block, but different rows.
            var row_res_it = new ROW_RES_IT(block_res.row_res_list);
            for (row_res_it.MarkCyclePt(); !row_res_it.CycledList(); row_res_it.Forward())
            {
                if (row_res_it.Data() == row_res)
                {
                    return -1;
                }
                else if (row_res_it.Data() == other.row_res)
                {
                    return 1;
                }
            }
            PageResConstants.AssertHost(false, "\"Error: Incomparable PAGE_RES_ITs\" == nullptr");
        }

        // We point to different blocks.
        var block_res_it = new BLOCK_RES_IT(page_res!.block_res_list);
        for (block_res_it.MarkCyclePt(); !block_res_it.CycledList(); block_res_it.Forward())
        {
            if (block_res_it.Data() == block_res)
            {
                return -1;
            }
            else if (block_res_it.Data() == other.block_res)
            {
                return 1;
            }
        }
        // Shouldn't happen...
        PageResConstants.AssertHost(false, "\"Error: Incomparable PAGE_RES_ITs\" == nullptr");
        return 0;
    }

    // pageres.h: PAGE_RES_IT::restart_page.
    internal WERD_RES? restart_page()
    {
        return start_page(false); // Skip empty blocks.
    }

    // pageres.h: PAGE_RES_IT::restart_page_with_empties.
    internal WERD_RES? restart_page_with_empties()
    {
        return start_page(true); // Allow empty blocks.
    }

    // pageres.cpp: PAGE_RES_IT::start_page. Set things up at the start of the page.
    internal WERD_RES? start_page(bool empty_ok)
    {
        block_res_it.SetToList(page_res!.block_res_list);
        block_res_it.MarkCyclePt();
        return start_at_block_res_it(empty_ok);
    }

    // pageres.cpp: PAGE_RES_IT::start_block. Move to the first word of the current block, as
    // start_page() does for the first block.
    internal WERD_RES? start_block(bool empty_ok)
    {
        PageResConstants.AssertHost(block_res != null, "block_res != nullptr");
        block_res_it.CopyFrom(bl_it_of_current_word);
        return start_at_block_res_it(empty_ok);
    }

    // pageres.cpp: PAGE_RES_IT::start_at_block_res_it.
    private WERD_RES? start_at_block_res_it(bool empty_ok)
    {
        prev_block_res = null;
        prev_row_res = null;
        prev_word_res = null;
        block_res = null;
        row_res = null;
        word_res = null;
        next_block_res = null;
        next_row_res = null;
        next_word_res = null;
        internal_forward(true, empty_ok);
        return internal_forward(false, empty_ok);
    }

    // pageres.cpp: PAGE_RES_IT::restart_row(). Move to the beginning (leftmost word) of the
    // current row. As with forward_with_empties(), a following empty block is not skipped.
    internal WERD_RES? restart_row()
    {
        ROW_RES? row_ = this.row();
        if (row_ == null)
        {
            return null;
        }
        start_block(true);
        SkipRowsBeforeTarget(row_);
        for (; this.row() != row_; forward_with_empties())
        {
            // pass
        }
        return word();
    }

    // Speed-up of the loop of PAGE_RES_IT::restart_row. The loop steps over every word of the block that
    // precedes the row; the state it ends in depends only on the last two steps and on the positions of the
    // iterators, which are the results of SetToList / MarkCyclePt / Forward calls. This puts the iterators in
    // the state that the loop has just before it steps to the first word of the row that precedes the target
    // row (the nearest one with a word that is not part_of_combo), with the same calls the loop would have
    // made, and takes that step. The words of the rows in between are not visited. Called with the iterator
    // on the first word of the block, as start_block(true) leaves it.
    private void SkipRowsBeforeTarget(ROW_RES target)
    {
        if (row_res == target || block_res == null)
        {
            return;
        }
        ROW_RES? last_row = null;
        int last_index = 0;
        int target_index = -1;
        int index = 0;
        var scan = new ROW_RES_IT(block_res.row_res_list);
        for (scan.MarkCyclePt(); !scan.CycledList(); scan.Forward())
        {
            ROW_RES scan_row = scan.Data();
            if (scan_row == target)
            {
                target_index = index;
                break;
            }
            WERD_RES? first_word = scan_row.word_res_list.First();
            if (first_word != null && !first_word.part_of_combo)
            {
                last_row = scan_row;
                last_index = index;
            }
            else if (first_word != null)
            {
                var word_scan = new WERD_RES_IT(scan_row.word_res_list);
                for (word_scan.MarkCyclePt(); !word_scan.CycledList(); word_scan.Forward())
                {
                    if (!word_scan.Data().part_of_combo)
                    {
                        last_row = scan_row;
                        last_index = index;
                        break;
                    }
                }
            }
            index++;
        }
        if (target_index < 0 || last_row == null || last_row == row_res)
        {
            return;
        }
        // The state of the iterators after the loop found the first word of last_row as the next word.
        row_res_it.SetToList(block_res.row_res_list);
        row_res_it.MarkCyclePt();
        for (int i = 0; i < last_index; ++i)
        {
            row_res_it.Forward();
        }
        word_res_it.SetToList(last_row.word_res_list);
        word_res_it.MarkCyclePt();
        while (!word_res_it.CycledList() && word_res_it.Data().part_of_combo)
        {
            word_res_it.Forward();
        }
        next_block_res = block_res;
        next_row_res = last_row;
        next_word_res = word_res_it.Data();
        wr_it_of_next_word = word_res_it.Clone();
        word_res_it.Forward();
        forward_with_empties();
    }

    // pageres.cpp: PAGE_RES_IT::InsertSimpleCloneWord. Inserts the new_word as a combination
    // owned by a corresponding WERD_RES before the current position. The simple fields of the
    // WERD_RES are copied from clone_res and the resulting WERD_RES is returned for further setup
    // with best_choice etc.
    internal WERD_RES InsertSimpleCloneWord(WERD_RES clone_res, WERD new_word)
    {
        // Make a WERD_RES for the new_word.
        var new_res = new WERD_RES(new_word);
        new_res.CopySimpleFields(clone_res);
        new_res.combination = true;
        // Insert into the appropriate place in the ROW_RES.
        var wr_it = new WERD_RES_IT(row()!.word_res_list);
        for (wr_it.MarkCyclePt(); !wr_it.CycledList(); wr_it.Forward())
        {
            WERD_RES word_ = wr_it.Data();
            if (word_ == word_res)
            {
                break;
            }
        }
        PageResConstants.AssertHost(!wr_it.CycledList(), "!wr_it.cycled_list()");
        wr_it.AddBeforeThenMove(new_res);
        if (wr_it.AtFirst())
        {
            // This is the new first word, so reset the member iterator so it detects the
            // cycled_list state correctly.
            ResetWordIterator();
        }
        return new_res;
    }

    // pageres.cpp: ComputeBlobEnds. Helper computes the boundaries between blobs in the word. The
    // blob bounds are likely very poor, if they come from LSTM, where it only outputs the
    // character at one pixel within it, so we find the midpoints between them.
    private static void ComputeBlobEnds(WERD_RES word, TBOX clip_box, C_BLOB_LIST? next_word_blobs,
                                        List<int> blob_ends)
    {
        var blob_it = new C_BLOB_IT(word.word!.cblob_list());
        foreach (int length in word.best_state)
        {
            // Get the bounding box of the fake blobs
            TBOX blob_box = blob_it.Data().bounding_box();
            blob_it.Forward();
            for (int b = 1; b < length; ++b)
            {
                blob_box += blob_it.Data().bounding_box();
                blob_it.Forward();
            }
            // This blob_box is crap, so for now we are only looking for the boundaries between
            // them.
            int blob_end = int.MaxValue;
            if (!blob_it.AtFirst() || next_word_blobs != null)
            {
                if (blob_it.AtFirst())
                {
                    blob_it.SetToList(next_word_blobs!);
                }
                blob_end = (blob_box.right() + blob_it.Data().bounding_box().left()) / 2;
            }
            blob_end = Helpers.ClipToRange<int>(blob_end, clip_box.left(), clip_box.right());
            blob_ends.Add(blob_end);
        }
        if (blob_ends.Count == 0)
        {
            throw new TessErrorException("PAGE_RES_IT.ComputeBlobEnds: blob_ends->back() of an empty vector.");
        }
        blob_ends[blob_ends.Count - 1] = clip_box.right();
    }

    // pageres.cpp: ComputeWordBounds. Helper computes the bounds of a word by restricting it to
    // existing words that significantly overlap.
    private static TBOX ComputeWordBounds(PointerVector<WERD_RES> words, int w_index, TBOX prev_box,
                                          WERD_RES_IT w_it)
    {
        const int kSignificantOverlapFraction = 4;
        var clipped_box = new TBOX();
        TBOX current_box = words[w_index]!.word!.bounding_box();
        var next_box = new TBOX();
        if ((ulong)(w_index + 1) < (ulong)words.size() && words[w_index + 1] != null &&
            words[w_index + 1]!.word != null)
        {
            next_box = words[w_index + 1]!.word!.bounding_box();
        }
        for (w_it.Forward(); !w_it.AtFirst() && w_it.Data().part_of_combo; w_it.Forward())
        {
            if (w_it.Data() == null || w_it.Data().word == null)
            {
                continue;
            }
            TBOX w_box = w_it.Data().word!.bounding_box();
            int height_limit = Math.Min((int)w_box.height(), w_box.width() / 2);
            int width_limit = w_box.width() / kSignificantOverlapFraction;
            int min_significant_overlap = Math.Max(height_limit, width_limit);
            int overlap = w_box.intersection(current_box).width();
            int prev_overlap = w_box.intersection(prev_box).width();
            int next_overlap = w_box.intersection(next_box).width();
            if (overlap > min_significant_overlap)
            {
                if (prev_overlap > min_significant_overlap)
                {
                    // We have no choice but to use the LSTM word edge.
                    clipped_box.set_left(current_box.left());
                }
                else if (next_overlap > min_significant_overlap)
                {
                    // We have no choice but to use the LSTM word edge.
                    clipped_box.set_right(current_box.right());
                }
                else
                {
                    clipped_box += w_box;
                }
            }
        }
        if (clipped_box.height() <= 0)
        {
            clipped_box.set_top(current_box.top());
            clipped_box.set_bottom(current_box.bottom());
        }
        if (clipped_box.width() <= 0)
        {
            clipped_box = current_box;
        }
        return clipped_box;
    }

    // pageres.cpp: MoveAndClipBlob. Helper moves the blob from src to dest. If it isn't contained
    // by clip_box, the blob is replaced by a fake that is contained.
    private static TBOX MoveAndClipBlob(C_BLOB_IT src_it, C_BLOB_IT dest_it, TBOX clip_box)
    {
        C_BLOB src_blob = src_it.Extract()!;
        TBOX box = src_blob.bounding_box();
        if (!clip_box.contains(box))
        {
            int left = Helpers.ClipToRange<int>(box.left(), clip_box.left(), clip_box.right() - 1);
            int right = Helpers.ClipToRange<int>(box.right(), clip_box.left() + 1, clip_box.right());
            int top = Helpers.ClipToRange<int>(box.top(), clip_box.bottom() + 1, clip_box.top());
            int bottom = Helpers.ClipToRange<int>(box.bottom(), clip_box.bottom(), clip_box.top() - 1);
            box = new TBOX(unchecked((short)left), unchecked((short)bottom), unchecked((short)right),
                           unchecked((short)top));
            src_blob = C_BLOB.FakeBlob(box);
        }
        dest_it.AddAfterThenMove(src_blob);
        return box;
    }

    // pageres.cpp: PAGE_RES_IT::ReplaceCurrentWord. Replaces the current WERD/WERD_RES with the
    // given words. The given words contain fake blobs that indicate the position of the
    // characters. These are replaced with real blobs from the current word as much as possible.
    internal void ReplaceCurrentWord(PointerVector<WERD_RES> words)
    {
        if (words.empty())
        {
            DeleteCurrentWord();
            return;
        }
        WERD_RES input_word = word()!;
        // With several languages, a language whose recognizer returns no words passes back its
        // copy of the input word (made by WERD_RES::InitForRetryRecognition), which shares the
        // input WERD. That WERD is deleted below, so give such a word a WERD of its own, with a
        // fake blob at each blob of the input word, like the words from LSTM.
        for (int w = 0; w < words.size(); ++w)
        {
            WERD_RES word_w = words[w]!;
            if (word_w.word == input_word.word)
            {
                WERD new_word = input_word.word!.shallow_copy();
                new_word.set_flag(WERD_FLAGS.W_BOL, false);
                new_word.set_flag(WERD_FLAGS.W_EOL, false);
                var src_it = new C_BLOB_IT(input_word.word.cblob_list());
                var dest_it = new C_BLOB_IT(new_word.cblob_list());
                for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
                {
                    dest_it.AddAfterThenMove(C_BLOB.FakeBlob(src_it.Data().bounding_box()));
                }
                word_w.word = new_word;
                word_w.combination = true; // It owns its word.
            }
        }
        // Set the BOL/EOL flags on the words from the input word.
        if (input_word.word!.flag(WERD_FLAGS.W_BOL))
        {
            words[0]!.word!.set_flag(WERD_FLAGS.W_BOL, true);
        }
        else
        {
            words[0]!.word!.set_blanks(input_word.word.space());
        }
        words.back()!.word!.set_flag(WERD_FLAGS.W_EOL, input_word.word.flag(WERD_FLAGS.W_EOL));

        // Move the blobs from the input word to the new set of words. If the input word_res is a
        // combination, then the replacements will also be combinations, and will own their own
        // words. If the input word_res is not a combination, then the final replacements will not
        // be either, (although it is allowed for the input words to be combinations) and their
        // words will get put on the row list. This maintains the ownership rules.
        var w_it = new WERD_IT(row()!.row!.word_list());
        if (!input_word.combination)
        {
            for (w_it.MarkCyclePt(); !w_it.CycledList(); w_it.Forward())
            {
                WERD word_ = w_it.Data();
                if (word_ == input_word.word)
                {
                    break;
                }
            }
            // w_it is now set to the input_word's word.
            PageResConstants.AssertHost(!w_it.CycledList(), "!w_it.cycled_list()");
        }
        // Insert into the appropriate place in the ROW_RES.
        var wr_it = new WERD_RES_IT(row()!.word_res_list);
        for (wr_it.MarkCyclePt(); !wr_it.CycledList(); wr_it.Forward())
        {
            WERD_RES word_ = wr_it.Data();
            if (word_ == input_word)
            {
                break;
            }
        }
        PageResConstants.AssertHost(!wr_it.CycledList(), "!wr_it.cycled_list()");
        // Since we only have an estimate of the bounds between blobs, use the blob x-middle as
        // the determiner of where to put the blobs
        var src_b_it = new C_BLOB_IT(input_word.word.cblob_list());
        src_b_it.Sort(C_BLOB.SortByXMiddle);
        var rej_b_it = new C_BLOB_IT(input_word.word.rej_cblob_list());
        rej_b_it.Sort(C_BLOB.SortByXMiddle);
        var clip_box = new TBOX();
        for (int w = 0; w < words.size(); ++w)
        {
            WERD_RES word_w = words[w]!;
            clip_box = ComputeWordBounds(words, w, clip_box, wr_it_of_current_word.Clone());
            // Compute blob boundaries.
            var blob_ends = new List<int>();
            C_BLOB_LIST? next_word_blobs = w + 1 < words.size() ? words[w + 1]!.word!.cblob_list() : null;
            ComputeBlobEnds(word_w, clip_box, next_word_blobs, blob_ends);
            // Remove the fake blobs on the current word, but keep safe for back-up if no blob can
            // be found.
            var fake_blobs = new C_BLOB_LIST();
            var fake_b_it = new C_BLOB_IT(fake_blobs);
            fake_b_it.AddListAfter(word_w.word!.cblob_list());
            fake_b_it.MoveToFirst();
            word_w.word.cblob_list().Clear();
            var dest_it = new C_BLOB_IT(word_w.word.cblob_list());
            // Build the box word as we move the blobs.
            var box_word = new BoxWord();
            for (int i = 0; i < blob_ends.Count; ++i, fake_b_it.Forward())
            {
                int end_x = blob_ends[i];
                var blob_box = new TBOX();
                // Add the blobs up to end_x.
                while (!src_b_it.Empty() && src_b_it.Data().bounding_box().x_middle() < end_x)
                {
                    blob_box += MoveAndClipBlob(src_b_it, dest_it, clip_box);
                    src_b_it.Forward();
                }
                while (!rej_b_it.Empty() && rej_b_it.Data().bounding_box().x_middle() < end_x)
                {
                    blob_box += MoveAndClipBlob(rej_b_it, dest_it, clip_box);
                    rej_b_it.Forward();
                }
                if (blob_box.null_box())
                {
                    // Use the original box as a back-up.
                    blob_box = MoveAndClipBlob(fake_b_it, dest_it, clip_box);
                }
                box_word.InsertBox((uint)i, blob_box);
            }
            word_w.box_word = box_word;
            if (!input_word.combination)
            {
                // Insert word_w->word into the ROW. It doesn't own its word, so the ROW needs to
                // own it.
                w_it.AddBeforeStayPut(word_w.word);
                word_w.combination = false;
            }
            words[w] = null; // We are taking ownership.
            wr_it.AddBeforeStayPut(word_w);
        }
        // We have taken ownership of the words.
        words.clear();
        // Delete the current word, which has been replaced. We could just call DeleteCurrentWord,
        // but that would iterate both lists again, and we know we are already in the right place.
        if (!input_word.combination)
        {
            w_it.Extract();
        }
        wr_it.Extract();
        ResetWordIterator();
    }

    // pageres.cpp: PAGE_RES_IT::DeleteCurrentWord. Deletes the current WERD_RES and its
    // underlying WERD.
    internal void DeleteCurrentWord()
    {
        // Check that this word is as we expect. part_of_combos are NEVER iterated by the normal
        // iterator, so we should never be trying to delete them.
        PageResConstants.AssertHost(!word_res!.part_of_combo, "!word_res->part_of_combo");
        if (!word_res.combination)
        {
            // Combinations own their own word, so we won't find the word on the row's word_list,
            // but it is legitimate to try to delete them. Delete word from the ROW when not a
            // combination.
            var w_it = new WERD_IT(row()!.row!.word_list());
            for (w_it.MarkCyclePt(); !w_it.CycledList(); w_it.Forward())
            {
                if (w_it.Data() == word_res.word)
                {
                    break;
                }
            }
            PageResConstants.AssertHost(!w_it.CycledList(), "!w_it.cycled_list()");
            w_it.Extract();
        }
        // Remove the WERD_RES for the new_word. Remove the WORD_RES from the ROW_RES.
        var wr_it = new WERD_RES_IT(row()!.word_res_list);
        for (wr_it.MarkCyclePt(); !wr_it.CycledList(); wr_it.Forward())
        {
            if (wr_it.Data() == word_res)
            {
                word_res = null;
                break;
            }
        }
        PageResConstants.AssertHost(!wr_it.CycledList(), "!wr_it.cycled_list()");
        wr_it.Extract();
        ResetWordIterator();
    }

    // pageres.cpp: PAGE_RES_IT::MakeCurrentWordFuzzy. Makes the current word a fuzzy space if not
    // already fuzzy. Updates corresponding part of combo if required.
    internal void MakeCurrentWordFuzzy()
    {
        WERD real_word = word_res!.word!;
        if (!real_word.flag(WERD_FLAGS.W_FUZZY_SP) && !real_word.flag(WERD_FLAGS.W_FUZZY_NON))
        {
            real_word.set_flag(WERD_FLAGS.W_FUZZY_SP, true);
            if (word_res.combination)
            {
                // The next word should be the corresponding part of combo, but we have already
                // stepped past it, so find it by search.
                var wr_it = new WERD_RES_IT(row()!.word_res_list);
                for (wr_it.MarkCyclePt(); !wr_it.CycledList() && wr_it.Data() != word_res;
                     wr_it.Forward())
                {
                }
                wr_it.Forward();
                PageResConstants.AssertHost(wr_it.Data().part_of_combo, "wr_it.data()->part_of_combo");
                real_word = wr_it.Data().word!;
                PageResConstants.AssertHost(
                    !real_word.flag(WERD_FLAGS.W_FUZZY_SP) && !real_word.flag(WERD_FLAGS.W_FUZZY_NON),
                    "!real_word->flag(W_FUZZY_SP) && !real_word->flag(W_FUZZY_NON)");
                real_word.set_flag(WERD_FLAGS.W_FUZZY_SP, true);
            }
        }
    }

    // pageres.h: PAGE_RES_IT::forward. Get next word.
    internal WERD_RES? forward()
    {
        return internal_forward(false, false);
    }

    // pageres.h: PAGE_RES_IT::forward_with_empties. Move forward, but allow empty blocks to show
    // as single nullptr words.
    internal WERD_RES? forward_with_empties()
    {
        return internal_forward(false, true);
    }

    // pageres.h: PAGE_RES_IT::prev_word. Previous word.
    internal WERD_RES? prev_word()
    {
        return prev_word_res;
    }

    // pageres.h: PAGE_RES_IT::prev_row. Row of prev word.
    internal ROW_RES? prev_row()
    {
        return prev_row_res;
    }

    // pageres.h: PAGE_RES_IT::prev_block. Block of prev word.
    internal BLOCK_RES? prev_block()
    {
        return prev_block_res;
    }

    // pageres.h: PAGE_RES_IT::word. Current word.
    internal WERD_RES? word()
    {
        return word_res;
    }

    // pageres.h: PAGE_RES_IT::row. Row of current word.
    internal ROW_RES? row()
    {
        return row_res;
    }

    // pageres.h: PAGE_RES_IT::block. Block of cur. word.
    internal BLOCK_RES? block()
    {
        return block_res;
    }

    // pageres.h: PAGE_RES_IT::next_word. Next word.
    internal WERD_RES? next_word()
    {
        return next_word_res;
    }

    // pageres.h: PAGE_RES_IT::next_row. Row of next word.
    internal ROW_RES? next_row()
    {
        return next_row_res;
    }

    // pageres.h: PAGE_RES_IT::next_block. Block of next word.
    internal BLOCK_RES? next_block()
    {
        return next_block_res;
    }

    // pageres.cpp: PAGE_RES_IT::ResetWordIterator. Recovers from operations on the current word,
    // such as in InsertCloneWord and DeleteCurrentWord. Resets the word_res_it so that it is one
    // past the next_word_res, as it should be after internal_forward. If next_row_res !=
    // row_res, then the next_word_res is in the next row, so there is no need to do anything to
    // word_res_it, but it is still a good idea to reset the pointers word_res and prev_word_res,
    // which are still in the current row.
    internal void ResetWordIterator()
    {
        if (row_res == next_row_res)
        {
            // Reset the member iterator so it can move forward and detect the cycled_list state
            // correctly.
            word_res_it.MoveToFirst();
            for (word_res_it.MarkCyclePt();
                 !word_res_it.CycledList() && word_res_it.Data() != next_word_res;
                 word_res_it.Forward())
            {
                if (!word_res_it.Data().part_of_combo)
                {
                    if (prev_row_res == row_res)
                    {
                        prev_word_res = word_res;
                    }
                    word_res = word_res_it.Data();
                }
            }
            PageResConstants.AssertHost(!word_res_it.CycledList(), "!word_res_it.cycled_list()");
            wr_it_of_next_word.CopyFrom(word_res_it);
            word_res_it.Forward();
        }
        else
        {
            // word_res_it is OK, but reset word_res and prev_word_res if needed.
            var wr_it = new WERD_RES_IT(row_res!.word_res_list);
            for (wr_it.MarkCyclePt(); !wr_it.CycledList(); wr_it.Forward())
            {
                if (!wr_it.Data().part_of_combo)
                {
                    if (prev_row_res == row_res)
                    {
                        prev_word_res = word_res;
                    }
                    word_res = wr_it.Data();
                }
            }
        }
    }

    // pageres.cpp: PAGE_RES_IT::internal_forward. Find the next word on the page. If empty_ok is
    // true, then non-text blocks and text blocks with no text are visited as if they contain a
    // single imaginary word in a single imaginary row. (word() and row() both return nullptr in
    // such a block and the return value is nullptr.) If empty_ok is false, the old behaviour is
    // maintained. Each real word is visited and empty and non-text blocks and rows are skipped.
    // new_block is used to initialize the iterators for a new block. The iterator maintains
    // pointers to block, row and word for the previous, current and next words. These are
    // correct, regardless of block/row boundaries. nullptr values denote start and end of the
    // page.
    private WERD_RES? internal_forward(bool new_block, bool empty_ok)
    {
        bool new_row = false;

        prev_block_res = block_res;
        prev_row_res = row_res;
        prev_word_res = word_res;
        block_res = next_block_res;
        row_res = next_row_res;
        word_res = next_word_res;
        wr_it_of_current_word.CopyFrom(wr_it_of_next_word);
        bl_it_of_current_word.CopyFrom(bl_it_of_next_word);
        next_block_res = null;
        next_row_res = null;
        next_word_res = null;

        while (!block_res_it.CycledList())
        {
            if (new_block)
            {
                row_res_it.SetToList(block_res_it.Data().row_res_list);
                row_res_it.MarkCyclePt();
                if (row_res_it.Empty() && empty_ok)
                {
                    next_block_res = block_res_it.Data();
                    bl_it_of_next_word.CopyFrom(block_res_it);
                    break;
                }
                new_row = true;
            }
            while (!row_res_it.CycledList())
            {
                if (new_row)
                {
                    new_row = false;
                    word_res_it.SetToList(row_res_it.Data().word_res_list);
                    word_res_it.MarkCyclePt();
                }
                // Skip any part_of_combo words.
                while (!word_res_it.CycledList() && word_res_it.Data().part_of_combo)
                {
                    word_res_it.Forward();
                }
                if (!word_res_it.CycledList())
                {
                    next_block_res = block_res_it.Data();
                    bl_it_of_next_word.CopyFrom(block_res_it);
                    next_row_res = row_res_it.Data();
                    next_word_res = word_res_it.Data();
                    wr_it_of_next_word.CopyFrom(word_res_it);
                    word_res_it.Forward();
                    goto foundword;
                }
                // end of row reached
                row_res_it.Forward();
                new_row = true;
            }
            // end of block reached
            block_res_it.Forward();
            new_block = true;
        }
    foundword:
        // Update prev_word_best_choice pointer.
        if (page_res != null && page_res.prev_word_best_choice != null)
        {
            page_res.prev_word_best_choice.Value = (new_block || prev_word_res == null)
                                                       ? null
                                                       : prev_word_res.best_choice;
        }
        return word_res;
    }

    // pageres.cpp: PAGE_RES_IT::forward_paragraph. Move to the beginning of the next paragraph,
    // allowing empty blocks.
    internal WERD_RES? forward_paragraph()
    {
        while (block_res == next_block_res &&
               (next_row_res != null && next_row_res.row != null &&
                row_res!.row!.para() == next_row_res.row.para()))
        {
            internal_forward(false, true);
        }
        return internal_forward(false, true);
    }

    // pageres.cpp: PAGE_RES_IT::forward_block. Move to the beginning of the next block, allowing
    // empty blocks.
    internal WERD_RES? forward_block()
    {
        while (block_res == next_block_res)
        {
            internal_forward(false, true);
        }
        return internal_forward(false, true);
    }

    // pageres.cpp: PAGE_RES_IT::rej_stat_word. For page/block/row.
    internal void rej_stat_word()
    {
        int chars_in_word;
        int rejects_in_word = 0;

        chars_in_word = (int)word_res!.reject_map.length();
        page_res!.char_count += chars_in_word;
        block_res!.char_count += chars_in_word;
        row_res!.char_count += chars_in_word;

        rejects_in_word = word_res.reject_map.reject_count();

        page_res.rej_count += rejects_in_word;
        block_res.rej_count += rejects_in_word;
        row_res.rej_count += rejects_in_word;
        if (chars_in_word == rejects_in_word)
        {
            row_res.whole_word_rej_count += rejects_in_word;
        }
    }
}
