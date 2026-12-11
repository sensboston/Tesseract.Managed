// Port of Tesseract 5.5.5 src/dict/dict.h and src/dict/dict.cpp (class Dict), src/dict/context.cpp
// (case_ok, absolute_garbage), src/dict/hyphen.cpp (reset_hyphen_vars, set_hyphen_word) and the part of
// src/dict/stopper.cpp that the LSTM build compiles (AcceptableChoice, AcceptableResult,
// SetupStopperPass1/2, ReplaceAmbig, LengthOfShortestAlphaRun, UniformCertainties). Dict is the
// dictionary of the recognizer: the dawgs, the successor lists, the hyphen state and the word tests.
//
// Not ported, with the reason:
//   - dict/permdawg.cpp (dawg_permute_and_select, go_deeper_dawg_fxn, permute_choices, append_choices,
//     fragment_state_okay, go_deeper_fxn_, CHAR_FRAGMENT_INFO, update_best_choice): the file says it is
//     only used by NoDangerousAmbig(), which is compiled only without DISABLED_LEGACY_ENGINE.
//   - NoDangerousAmbig, EndDangerousAmbigs, dang_ambigs_table_, replace_ambigs_table_, getUnicharAmbigs
//     and the UnicharAmbigs include: legacy engine only. ReplaceAmbig is compiled in the LSTM build
//     (it is not under #if) and is ported, although only NoDangerousAmbig calls it.
//   - Debug printing: the dawg_debug_level >= 2 / 3 messages of def_letter_is_okay, ProcessPatternEdges,
//     init_active_dawgs and default_dawgs, the stopper_debug_level messages of AcceptableChoice,
//     AcceptableResult, UniformCertainties and ReplaceAmbig, the hyphen_debug_level messages, the
//     debug output of adjust_word (the parameter debug is accepted and has no effect), DebugWordChoices
//     (declared, never defined upstream) and WERD_CHOICE::print calls. Only the debug text of the
//     DawgPositionVector::add_unique call is kept, because that function prints it itself.
//   - Dict::GlobalDawgCache: a process-wide singleton upstream. Engine state is per instance in this
//     port, so SetupForLoad takes the cache of the engine or null for a private one.
//   - good_choice and the DOC dictionary use through the Tesseract class are declared but have no
//     definition upstream (good_choice) or belong to ccmain.
//   - output_ambig_words_file_ (FILE*, only written by NoDangerousAmbig) and the open of it.
//   - The inline getters getCCUtil / getUnicharAmbigs: the Dict holds the unicharset, the parameters
//     and the few CCUtil strings that it reads (lang, language_data_path_prefix, imagefile).
// Differences forced by managed code:
//   - Upstream Dict registers its parameters in the params vector of CCUtil in its constructor. Here the
//     parameters are created by LstmParams (CCUtil/Params.cs) in the same order; the constructor finds
//     the ones that belong to Dict by name in the member parameters.
//   - void *void_dawg_args is a DawgArgs, and the member function pointers letter_is_okay_ and
//     probability_in_context_ are delegates.
//   - AcceptableResult(WERD_RES *word) takes the two things it reads from the WERD_RES (best_choice and
//     best_choices.singleton()); the WERD_RES class is ported in M2.8.
//   - The DawgPositionVector pair that valid_word walks with pointer arithmetic is swapped.
//   - delete of dawgs, tries and the hyphen word is left to the garbage collector; End() releases the
//     dawgs of the cache.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.Dict;

/// <summary>
/// Enum for describing whether the x-height for the word is consistent (dict.h: XHeightConsistencyEnum):
/// 0 - everything is good; 1 - there are one or two secondary (but consistent) baselines, or there is an
/// oversized first character; 2 - the word is inconsistent.
/// </summary>
internal enum XHeightConsistencyEnum
{
    XH_GOOD,
    XH_SUBNORMAL,
    XH_INCONSISTENT
}

/// <summary>The arguments of letter_is_okay (dict.h: struct DawgArgs).</summary>
internal sealed class DawgArgs
{
    internal DawgPositionVector active_dawgs;
    internal DawgPositionVector updated_dawgs;
    internal PermuterType permuter;

    // True if the current position is a valid word end.
    internal bool valid_end;

    // dict.h: DawgArgs::DawgArgs.
    internal DawgArgs(DawgPositionVector d, DawgPositionVector up, PermuterType p)
    {
        active_dawgs = d;
        updated_dawgs = up;
        permuter = p;
        valid_end = false;
    }
}

/// <summary>The function that decides if a letter is okay (dict.h: Dict::letter_is_okay_).</summary>
internal delegate int LetterIsOkayFunction(DawgArgs dawgArgs, UNICHARSET unicharset, int unicharId, bool wordEnd);

/// <summary>The probability in context function (dict.h: Dict::probability_in_context_).</summary>
internal delegate double ProbabilityInContextFunction(string lang, ReadOnlySpan<byte> context, int contextBytes,
    ReadOnlySpan<byte> character, int characterBytes);

/// <summary>The dictionary used by recognition (dict.h: class Dict).</summary>
internal sealed class Dict : IDisposable
{
    // dict.h: CHARS_PER_LINE, MAX_WERD_LENGTH, NO_RATING.
    internal const int CHARS_PER_LINE = 500;
    internal const long MAX_WERD_LENGTH = 128;
    internal const int NO_RATING = -1;

    // dict.h: kRatingPad, kDictMaxWildcards.
    internal const int kRatingPad = 4;
    internal const int kDictMaxWildcards = 2;

    // dict.h: kHyphenSymbol, kSlashSymbol, kQuestionSymbol, kApostropheSymbol.
    internal const string kHyphenSymbol = "-";
    internal const string kSlashSymbol = "/";
    internal const string kQuestionSymbol = "?";
    internal const string kApostropheSymbol = "'";

    // dict.h: kSimCertaintyScale, kSimCertaintyOffset, kSimilarityFloor, kDocDictMaxRepChars.
    internal const float kSimCertaintyScale = -10.0f;
    internal const float kSimCertaintyOffset = -10.0f;
    internal const float kSimilarityFloor = 100.0f;
    internal const int kDocDictMaxRepChars = 4;

    // dawg.h: kDawgSuccessors. Which dawg types can follow which: [from, to].
    internal static readonly bool[,] kDawgSuccessors =
    {
        { false, true, true, false }, // for DAWG_TYPE_PUNCTUATION
        { true, false, false, false }, // for DAWG_TYPE_WORD
        { true, false, false, false }, // for DAWG_TYPE_NUMBER
        { false, false, false, false }, // for DAWG_TYPE_PATTERN
    };

    // context.cpp: kMinAbsoluteGarbageWordLength, kMinAbsoluteGarbageAlphanumFrac.
    private const int kMinAbsoluteGarbageWordLength = 10;
    private const float kMinAbsoluteGarbageAlphanumFrac = 0.5f;

    // context.cpp: case_state_table.
    private static readonly int[,] case_state_table =
    {
        // 0. Beginning of word: P U L D (-1. Error on case)
        { 0, 1, 5, 4 },
        // 1. After initial capital
        { 0, 3, 2, 4 },
        // 2. After lower case
        { 0, -1, 2, -1 },
        // 3. After upper case
        { 0, 3, -1, 4 },
        // 4. After a digit
        { 0, -1, -1, 4 },
        // 5. After initial lower case
        { 5, -1, 2, -1 },
    };

    // dict.h: the data that Dict reads from CCUtil.
    private readonly UNICHARSET unicharset_;

    /// <summary>The language (CCUtil::lang).</summary>
    internal string Lang { get; set; }

    /// <summary>The path prefix of the language data (CCUtil::language_data_path_prefix).</summary>
    internal string LanguageDataPathPrefix { get; set; } = string.Empty;

    /// <summary>The image file name (CCUtil::imagefile).</summary>
    internal string ImageFile { get; set; } = string.Empty;

    // Additional certainty padding allowed before a word is rejected.
    private float reject_offset_;

    // Cached UNICHAR_IDs.
    private int wildcard_unichar_id_; // kDictWildcard.
    private int apostrophe_unichar_id_; // kApostropheSymbol.
    private int question_unichar_id_; // kQuestionSymbol.
    private int slash_unichar_id_; // kSlashSymbol.
    private int hyphen_unichar_id_; // kHyphenSymbol.

    // Hyphen-related variables.
    // (internal, not private, so that the tests can dump the state)
    internal WERD_CHOICE? hyphen_word_;
    internal readonly DawgPositionVector hyphen_active_dawgs_ = new DawgPositionVector();
    internal bool last_word_on_line_;

    // Dawg Cache reference - this is who we ask to allocate/deallocate dawgs.
    private DawgCache? dawg_cache_;
    // The first dawgs_ entries came from a DictModelData; they belong to the model and are not freed here.
    private int shared_dawg_count_;
    private bool dawg_cache_is_ours_; // we should delete our own dawg_cache_

    // Dawgs.
    private readonly List<Dawg?> dawgs_ = new List<Dawg?>();
    internal readonly List<List<int>> successors_ = new List<List<int>>();
    internal Trie? pending_words_;

    // The following pointers are only cached for convenience.
    internal Dawg? bigram_dawg_;
    internal Dawg? freq_dawg_;
    internal Dawg? unambig_dawg_;
    internal Dawg? punc_dawg_;
    internal Trie? document_words_;

    // Current segmentation cost adjust factor for word rating. See comments in incorporate_segcost.
    private float wordseg_rating_adjust_factor_;

    // dict.h: letter_is_okay_ and probability_in_context_.
    internal LetterIsOkayFunction letter_is_okay_;
    internal ProbabilityInContextFunction probability_in_context_;

    // Variable members (dict.cpp constructor; created by LstmParams, found by name).
    internal readonly StringParam user_words_file;
    internal readonly StringParam user_words_suffix;
    internal readonly StringParam user_patterns_file;
    internal readonly StringParam user_patterns_suffix;
    internal readonly BoolParam load_system_dawg;
    internal readonly BoolParam load_freq_dawg;
    internal readonly BoolParam load_unambig_dawg;
    internal readonly BoolParam load_punc_dawg;
    internal readonly BoolParam load_number_dawg;
    internal readonly BoolParam load_bigram_dawg;
    internal readonly DoubleParam xheight_penalty_subscripts;
    internal readonly DoubleParam xheight_penalty_inconsistent;
    internal readonly DoubleParam segment_penalty_dict_frequent_word;
    internal readonly DoubleParam segment_penalty_dict_case_ok;
    internal readonly DoubleParam segment_penalty_dict_case_bad;
    internal readonly DoubleParam segment_penalty_dict_nonword;
    internal readonly DoubleParam segment_penalty_garbage;
    internal readonly StringParam output_ambig_words_file;
    internal readonly IntParam dawg_debug_level;
    internal readonly IntParam hyphen_debug_level;
    internal readonly BoolParam use_only_first_uft8_step;
    internal readonly DoubleParam certainty_scale;
    internal readonly DoubleParam stopper_nondict_certainty_base;
    internal readonly DoubleParam stopper_phase2_certainty_rejection_offset;
    internal readonly IntParam stopper_smallword_size;
    internal readonly DoubleParam stopper_certainty_per_char;
    internal readonly DoubleParam stopper_allowable_character_badness;
    internal readonly IntParam stopper_debug_level;
    internal readonly BoolParam stopper_no_acceptable_choices;
    internal readonly IntParam tessedit_truncate_wordchoice_log;
    internal readonly StringParam word_to_debug;
    internal readonly BoolParam segment_nonalphabetic_script;
    internal readonly BoolParam save_doc_words;
    internal readonly DoubleParam doc_dict_pending_threshold;
    internal readonly DoubleParam doc_dict_certainty_threshold;
    internal readonly IntParam max_permuter_attempts;

    // dict.cpp: Dict::Dict. memberParams holds the member parameters of the engine (the ones that
    // CCUtil::params() holds upstream); the parameters of Dict are found there by name.
    internal Dict(UNICHARSET unicharset, ParamsVectors memberParams, string lang)
    {
        ArgumentNullException.ThrowIfNull(unicharset);
        ArgumentNullException.ThrowIfNull(memberParams);
        ArgumentNullException.ThrowIfNull(lang);
        unicharset_ = unicharset;
        Lang = lang;
        letter_is_okay_ = def_letter_is_okay;
        probability_in_context_ = def_probability_in_context;
        wildcard_unichar_id_ = UNICHAR.INVALID_UNICHAR_ID;
        apostrophe_unichar_id_ = UNICHAR.INVALID_UNICHAR_ID;
        question_unichar_id_ = UNICHAR.INVALID_UNICHAR_ID;
        slash_unichar_id_ = UNICHAR.INVALID_UNICHAR_ID;
        hyphen_unichar_id_ = UNICHAR.INVALID_UNICHAR_ID;
        user_words_file = FindString(memberParams, "user_words_file");
        user_words_suffix = FindString(memberParams, "user_words_suffix");
        user_patterns_file = FindString(memberParams, "user_patterns_file");
        user_patterns_suffix = FindString(memberParams, "user_patterns_suffix");
        load_system_dawg = FindBool(memberParams, "load_system_dawg");
        load_freq_dawg = FindBool(memberParams, "load_freq_dawg");
        load_unambig_dawg = FindBool(memberParams, "load_unambig_dawg");
        load_punc_dawg = FindBool(memberParams, "load_punc_dawg");
        load_number_dawg = FindBool(memberParams, "load_number_dawg");
        load_bigram_dawg = FindBool(memberParams, "load_bigram_dawg");
        xheight_penalty_subscripts = FindDouble(memberParams, "xheight_penalty_subscripts");
        xheight_penalty_inconsistent = FindDouble(memberParams, "xheight_penalty_inconsistent");
        segment_penalty_dict_frequent_word = FindDouble(memberParams, "segment_penalty_dict_frequent_word");
        segment_penalty_dict_case_ok = FindDouble(memberParams, "segment_penalty_dict_case_ok");
        segment_penalty_dict_case_bad = FindDouble(memberParams, "segment_penalty_dict_case_bad");
        segment_penalty_dict_nonword = FindDouble(memberParams, "segment_penalty_dict_nonword");
        segment_penalty_garbage = FindDouble(memberParams, "segment_penalty_garbage");
        output_ambig_words_file = FindString(memberParams, "output_ambig_words_file");
        dawg_debug_level = FindInt(memberParams, "dawg_debug_level");
        hyphen_debug_level = FindInt(memberParams, "hyphen_debug_level");
        use_only_first_uft8_step = FindBool(memberParams, "use_only_first_uft8_step");
        certainty_scale = FindDouble(memberParams, "certainty_scale");
        stopper_nondict_certainty_base = FindDouble(memberParams, "stopper_nondict_certainty_base");
        stopper_phase2_certainty_rejection_offset = FindDouble(memberParams, "stopper_phase2_certainty_rejection_offset");
        stopper_smallword_size = FindInt(memberParams, "stopper_smallword_size");
        stopper_certainty_per_char = FindDouble(memberParams, "stopper_certainty_per_char");
        stopper_allowable_character_badness = FindDouble(memberParams, "stopper_allowable_character_badness");
        stopper_debug_level = FindInt(memberParams, "stopper_debug_level");
        stopper_no_acceptable_choices = FindBool(memberParams, "stopper_no_acceptable_choices");
        tessedit_truncate_wordchoice_log = FindInt(memberParams, "tessedit_truncate_wordchoice_log");
        word_to_debug = FindString(memberParams, "word_to_debug");
        segment_nonalphabetic_script = FindBool(memberParams, "segment_nonalphabetic_script");
        save_doc_words = FindBool(memberParams, "save_doc_words");
        doc_dict_pending_threshold = FindDouble(memberParams, "doc_dict_pending_threshold");
        doc_dict_certainty_threshold = FindDouble(memberParams, "doc_dict_certainty_threshold");
        max_permuter_attempts = FindInt(memberParams, "max_permuter_attempts");
        reject_offset_ = 0.0f;
        hyphen_word_ = null;
        last_word_on_line_ = false;
        document_words_ = null;
        dawg_cache_ = null;
        dawg_cache_is_ours_ = false;
        pending_words_ = null;
        bigram_dawg_ = null;
        freq_dawg_ = null;
        punc_dawg_ = null;
        unambig_dawg_ = null;
        wordseg_rating_adjust_factor_ = -1.0f;
    }

    // dict.cpp: Dict::~Dict.
    public void Dispose()
    {
        End();
        hyphen_word_ = null;
    }

    private static IntParam FindInt(ParamsVectors vec, string name)
    {
        foreach (var p in vec.IntParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }
        throw new TessErrorException("Dict: parameter " + name + " is not registered.");
    }

    private static BoolParam FindBool(ParamsVectors vec, string name)
    {
        foreach (var p in vec.BoolParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }
        throw new TessErrorException("Dict: parameter " + name + " is not registered.");
    }

    private static StringParam FindString(ParamsVectors vec, string name)
    {
        foreach (var p in vec.StringParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }
        throw new TessErrorException("Dict: parameter " + name + " is not registered.");
    }

    private static DoubleParam FindDouble(ParamsVectors vec, string name)
    {
        foreach (var p in vec.DoubleParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }
        throw new TessErrorException("Dict: parameter " + name + " is not registered.");
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("Dict: ASSERT_HOST(" + text + ") failed.");
        }
    }

    // dict.h: Dict::getUnicharset.
    internal UNICHARSET getUnicharset()
    {
        return unicharset_;
    }

    // dict.h: Dict::compound_marker. Returns true if unichar_id is a word compounding character like -
    // or /.
    internal bool compound_marker(int unichar_id)
    {
        var unicharset = getUnicharset();
        AssertHost(unicharset.contains_unichar_id(unichar_id), "unicharset.contains_unichar_id(unichar_id)");
        var normed_ids = unicharset.normed_ids(unichar_id);
        return normed_ids.Count == 1 && (normed_ids[0] == hyphen_unichar_id_ || normed_ids[0] == slash_unichar_id_);
    }

    // dict.h: Dict::is_apostrophe. Returns true if unichar_id is an apostrophe-like character that may
    // separate prefix/suffix words from a main body word.
    internal bool is_apostrophe(int unichar_id)
    {
        var unicharset = getUnicharset();
        AssertHost(unicharset.contains_unichar_id(unichar_id), "unicharset.contains_unichar_id(unichar_id)");
        var normed_ids = unicharset.normed_ids(unichar_id);
        return normed_ids.Count == 1 && normed_ids[0] == apostrophe_unichar_id_;
    }

    // ---- hyphen.cpp ------------------------------------------------------------------------------

    // dict.h: Dict::hyphenated. Returns true if we've recorded the beginning of a hyphenated word.
    internal bool hyphenated()
    {
        return !last_word_on_line_ && hyphen_word_ != null;
    }

    // dict.h: Dict::hyphen_base_size. Size of the base word (the part on the line before) of a
    // hyphenated word.
    internal int hyphen_base_size()
    {
        return hyphenated() ? (int)hyphen_word_!.length() : 0;
    }

    // dict.h: Dict::copy_hyphen_info. If this word is hyphenated copy the base word (the part on the
    // line before) of a hyphenated word into the given word.
    internal void copy_hyphen_info(WERD_CHOICE word)
    {
        if (hyphenated())
        {
            word.operator_assign(hyphen_word_!);
        }
    }

    // dict.h: Dict::has_hyphen_end(const UNICHARSET*, UNICHAR_ID, bool). Check whether the word has a
    // hyphen at the end.
    internal bool has_hyphen_end(UNICHARSET unicharset, int unichar_id, bool first_pos)
    {
        if (!last_word_on_line_ || first_pos)
        {
            return false;
        }
        AssertHost(unicharset.contains_unichar_id(unichar_id), "unicharset->contains_unichar_id(unichar_id)");
        var normed_ids = unicharset.normed_ids(unichar_id);
        return normed_ids.Count == 1 && normed_ids[0] == hyphen_unichar_id_;
    }

    // dict.h: Dict::has_hyphen_end(const WERD_CHOICE&). Same as above, but check the unichar at the end
    // of the word.
    internal bool has_hyphen_end(WERD_CHOICE word)
    {
        int word_index = (int)word.length() - 1;
        return has_hyphen_end(word.unicharset(), word.unichar_id((uint)word_index), word_index == 0);
    }

    // hyphen.cpp: Dict::reset_hyphen_vars. Unless the previous word was the last one on the line, and
    // the current one is not (thus it is the first one on the line), erase hyphen_word_, clear
    // hyphen_active_dawgs_, update last_word_on_line_.
    internal void reset_hyphen_vars(bool last_word_on_line)
    {
        if (!(last_word_on_line_ == true && last_word_on_line == false))
        {
            if (hyphen_word_ != null)
            {
                hyphen_word_ = null;
                hyphen_active_dawgs_.Clear();
            }
        }
        last_word_on_line_ = last_word_on_line;
    }

    // hyphen.cpp: Dict::set_hyphen_word. Update hyphen_word_, and copy the given DawgPositionVectors
    // into hyphen_active_dawgs_.
    internal void set_hyphen_word(WERD_CHOICE word, DawgPositionVector active_dawgs)
    {
        if (hyphen_word_ == null)
        {
            hyphen_word_ = new WERD_CHOICE(word.unicharset());
            hyphen_word_.make_bad();
        }
        if (hyphen_word_.rating() > word.rating())
        {
            hyphen_word_.operator_assign(word);
            // Remove the last unichar id as it is a hyphen, and remove any unichar_string/lengths that
            // are present.
            hyphen_word_.remove_last_unichar_id();
            hyphen_active_dawgs_.Clear();
            hyphen_active_dawgs_.AddRange(active_dawgs);
        }
    }

    // ---- dict.cpp: loading -----------------------------------------------------------------------

    // dict.cpp: Dict::SetupForLoad. Sets up ready for a Load or LoadLSTM. A null dawg_cache makes a
    // private one.
    internal void SetupForLoad(DawgCache? dawg_cache)
    {
        if (dawgs_.Count != 0)
        {
            End();
        }

        SetupUnicharIds();

        if (dawg_cache != null)
        {
            dawg_cache_ = dawg_cache;
            dawg_cache_is_ours_ = false;
        }
        else
        {
            dawg_cache_ = new DawgCache();
            dawg_cache_is_ours_ = true;
        }
    }

    private void SetupUnicharIds()
    {
        apostrophe_unichar_id_ = getUnicharset().unichar_to_id(kApostropheSymbol);
        question_unichar_id_ = getUnicharset().unichar_to_id(kQuestionSymbol);
        slash_unichar_id_ = getUnicharset().unichar_to_id(kSlashSymbol);
        hyphen_unichar_id_ = getUnicharset().unichar_to_id(kHyphenSymbol);
    }

    // The dawgs that LoadLSTM loaded, for sharing between the Dict objects of engines that use one model. Call after
    // LoadLSTM and before FinishLoad. The dawgs and the cache that owns them are not written afterwards.
    internal DictModelData ExportShared()
    {
        return new DictModelData(dawgs_.ToArray(), punc_dawg_, dawg_cache_!);
    }

    // Takes the dawgs of a model instead of calling SetupForLoad and LoadLSTM, then loads the user words and patterns
    // that the parameters of this Dict name (they are per engine). Call FinishLoad after. The shared dawgs are
    // read-only: End does not release them.
    internal void SetupFromShared(DictModelData shared)
    {
        if (dawgs_.Count != 0)
        {
            End();
        }
        SetupUnicharIds();
        dawg_cache_ = null;
        dawg_cache_is_ours_ = false;
        punc_dawg_ = shared.PuncDawg;
        dawgs_.AddRange(shared.Dawgs);
        shared_dawg_count_ = shared.Dawgs.Count;
        LoadUserDawgs(Lang);
    }

    // dict.cpp: Dict::Load. Loads the dawgs needed by Tesseract. Call FinishLoad() after.
    internal void Load(string lang, TessdataManager data_file)
    {
        // Load dawgs_.
        if (load_punc_dawg)
        {
            punc_dawg_ = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_PUNC_DAWG, dawg_debug_level, data_file);
            if (punc_dawg_ != null)
            {
                dawgs_.Add(punc_dawg_);
            }
        }
        if (load_system_dawg)
        {
            var system_dawg = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_SYSTEM_DAWG, dawg_debug_level, data_file);
            if (system_dawg != null)
            {
                dawgs_.Add(system_dawg);
            }
        }
        if (load_number_dawg)
        {
            var number_dawg = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_NUMBER_DAWG, dawg_debug_level, data_file);
            if (number_dawg != null)
            {
                dawgs_.Add(number_dawg);
            }
        }
        if (load_bigram_dawg)
        {
            bigram_dawg_ = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_BIGRAM_DAWG, dawg_debug_level, data_file);
            // The bigram_dawg_ is NOT used like the other dawgs! DO NOT add to the dawgs_!!
        }
        if (load_freq_dawg)
        {
            freq_dawg_ = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_FREQ_DAWG, dawg_debug_level, data_file);
            if (freq_dawg_ != null)
            {
                dawgs_.Add(freq_dawg_);
            }
        }
        if (load_unambig_dawg)
        {
            unambig_dawg_ = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_UNAMBIG_DAWG, dawg_debug_level, data_file);
            if (unambig_dawg_ != null)
            {
                dawgs_.Add(unambig_dawg_);
            }
        }

        LoadUserDawgs(lang);

        document_words_ = new Trie(DawgType.DAWG_TYPE_WORD, lang, PermuterType.DOC_DAWG_PERM, getUnicharset().size(), dawg_debug_level);
        dawgs_.Add(document_words_);

        // This dawg is temporary and should not be searched by letter_is_ok.
        pending_words_ = new Trie(DawgType.DAWG_TYPE_WORD, lang, PermuterType.NO_PERM, getUnicharset().size(), dawg_debug_level);
    }

    // dict.cpp: Dict::LoadLSTM. Loads the dawgs needed by the LSTM model. Call FinishLoad() after.
    internal void LoadLSTM(string lang, TessdataManager data_file)
    {
        // Load dawgs_.
        if (load_punc_dawg)
        {
            punc_dawg_ = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_LSTM_PUNC_DAWG, dawg_debug_level, data_file);
            if (punc_dawg_ != null)
            {
                dawgs_.Add(punc_dawg_);
            }
        }
        if (load_system_dawg)
        {
            var system_dawg = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_LSTM_SYSTEM_DAWG, dawg_debug_level, data_file);
            if (system_dawg != null)
            {
                dawgs_.Add(system_dawg);
            }
        }
        if (load_number_dawg)
        {
            var number_dawg = dawg_cache_!.GetSquishedDawg(lang, TessdataType.TESSDATA_LSTM_NUMBER_DAWG, dawg_debug_level, data_file);
            if (number_dawg != null)
            {
                dawgs_.Add(number_dawg);
            }
        }

        // stolen from Dict::Load (but needs params_ from Tesseract langdata/config/api):
        LoadUserDawgs(lang);
    }

    // dict.cpp: the user words and user patterns part that Dict::Load and Dict::LoadLSTM both have.
    private void LoadUserDawgs(string lang)
    {
        string name;
        if (user_words_suffix.Value.Length != 0 || user_words_file.Value.Length != 0)
        {
            var trie_ptr = new Trie(DawgType.DAWG_TYPE_WORD, lang, PermuterType.USER_DAWG_PERM, getUnicharset().size(), dawg_debug_level);
            if (user_words_file.Value.Length != 0)
            {
                name = user_words_file.Value;
            }
            else
            {
                name = LanguageDataPathPrefix;
                name += user_words_suffix.Value;
            }
            if (!trie_ptr.read_and_add_word_list(name, getUnicharset(), Trie.RTLReversePolicy.RRP_REVERSE_IF_HAS_RTL))
            {
                TessLog.TPrintf("Error: failed to load " + name + "\n");
            }
            else
            {
                dawgs_.Add(trie_ptr);
            }
        }

        if (user_patterns_suffix.Value.Length != 0 || user_patterns_file.Value.Length != 0)
        {
            var trie_ptr = new Trie(DawgType.DAWG_TYPE_PATTERN, lang, PermuterType.USER_PATTERN_PERM, getUnicharset().size(), dawg_debug_level);
            trie_ptr.initialize_patterns(getUnicharset());
            if (user_patterns_file.Value.Length != 0)
            {
                name = user_patterns_file.Value;
            }
            else
            {
                name = LanguageDataPathPrefix;
                name += user_patterns_suffix.Value;
            }
            if (!trie_ptr.read_pattern_list(name, getUnicharset()))
            {
                TessLog.TPrintf("Error: failed to load " + name + "\n");
            }
            else
            {
                dawgs_.Add(trie_ptr);
            }
        }
    }

    // dict.cpp: Dict::FinishLoad. Completes the loading process after Load() and/or LoadLSTM(). Returns
    // false if no dictionaries were loaded.
    internal bool FinishLoad()
    {
        if (dawgs_.Count == 0)
        {
            return false;
        }
        // Construct a list of corresponding successors for each dawg. Each entry, i, in the successors_
        // vector is a vector of integers that represent the indices into the dawgs_ vector of the
        // successors for dawg i.
        foreach (var dawg in dawgs_)
        {
            var lst = new List<int>();
            for (var j = 0; j < dawgs_.Count; ++j)
            {
                var other = dawgs_[j];
                if (dawg != null && other != null && string.Equals(dawg.lang(), other.lang(), StringComparison.Ordinal) &&
                    kDawgSuccessors[(int)dawg.type(), (int)other.type()])
                {
                    lst.Add(j);
                }
            }
            successors_.Add(lst);
        }
        return true;
    }

    // dict.cpp: Dict::End.
    internal void End()
    {
        if (dawgs_.Count == 0)
        {
            return; // Not safe to call twice.
        }
        for (var i = shared_dawg_count_; i < dawgs_.Count; ++i)
        {
            // A dawg that the cache does not know (a Trie) is simply dropped.
            dawg_cache_?.FreeDawg(dawgs_[i]);
        }
        if (shared_dawg_count_ == 0)
        {
            dawg_cache_?.FreeDawg(bigram_dawg_);
        }
        shared_dawg_count_ = 0;
        if (dawg_cache_is_ours_)
        {
            dawg_cache_ = null;
        }
        successors_.Clear();
        dawgs_.Clear();
        document_words_ = null;
        pending_words_ = null;
    }

    // dict.h: Dict::ResetDocumentDictionary. Resets the document dictionary analogous to
    // ResetAdaptiveClassifier.
    internal void ResetDocumentDictionary()
    {
        if (pending_words_ != null)
        {
            pending_words_.clear();
        }
        if (document_words_ != null)
        {
            document_words_.clear();
        }
    }

    // ---- dict.h: accessors -----------------------------------------------------------------------

    // dict.h: Dict::SetWildcardID.
    internal void SetWildcardID(int id)
    {
        wildcard_unichar_id_ = id;
    }

    // dict.h: Dict::WildcardID.
    internal int WildcardID()
    {
        return wildcard_unichar_id_;
    }

    // dict.h: Dict::NumDawgs. Return the number of dawgs in the dawgs_ vector.
    internal int NumDawgs()
    {
        return dawgs_.Count;
    }

    // dict.h: Dict::GetDawg. Return i-th dawg pointer recorded in the dawgs_ vector.
    internal Dawg? GetDawg(int index)
    {
        return dawgs_[index];
    }

    // dict.h: Dict::GetPuncDawg. Return the points to the punctuation dawg.
    internal Dawg? GetPuncDawg()
    {
        return punc_dawg_;
    }

    // dict.h: Dict::GetUnambigDawg. Return the points to the unambiguous words dawg.
    internal Dawg? GetUnambigDawg()
    {
        return unambig_dawg_;
    }

    // dict.h: Dict::GetStartingNode. Returns the appropriate next node given the EDGE_REF.
    internal static long GetStartingNode(Dawg dawg, long edge_ref)
    {
        if (edge_ref == Dawg.NO_EDGE)
        {
            return 0; // beginning to explore the dawg
        }
        var node = dawg.next_node(edge_ref);
        if (node == 0)
        {
            node = Dawg.NO_EDGE; // end of word
        }
        return node;
    }

    // dict.h: Dict::char_for_dawg. Given a unichar from a string and a given dawg, return the unichar we
    // should use to match in that dawg type (for example, in the number dawg, all numbers are
    // transformed to kPatternUnicharId).
    internal int char_for_dawg(UNICHARSET unicharset, int ch, Dawg? dawg)
    {
        if (dawg == null)
        {
            return ch;
        }
        switch (dawg.type())
        {
            case DawgType.DAWG_TYPE_NUMBER:
                return unicharset.get_isdigit(ch) ? Dawg.kPatternUnicharID : ch;
            default:
                return ch;
        }
    }

    // dict.h: Dict::valid_word_permuter. Check all the DAWGs to see if this word is in any of them.
    internal static bool valid_word_permuter(byte perm, bool numbers_ok)
    {
        return perm == (byte)PermuterType.SYSTEM_DAWG_PERM || perm == (byte)PermuterType.FREQ_DAWG_PERM ||
               perm == (byte)PermuterType.DOC_DAWG_PERM || perm == (byte)PermuterType.USER_DAWG_PERM ||
               perm == (byte)PermuterType.USER_PATTERN_PERM || perm == (byte)PermuterType.COMPOUND_PERM ||
               (numbers_ok && perm == (byte)PermuterType.NUMBER_PERM);
    }

    // dict.h: Dict::SetWordsegRatingAdjustFactor. Set wordseg_rating_adjust_factor_ to the given value.
    internal void SetWordsegRatingAdjustFactor(float f)
    {
        wordseg_rating_adjust_factor_ = f;
    }

    // dict.h: Dict::LetterIsOkay. Calls letter_is_okay_ member function.
    internal int LetterIsOkay(DawgArgs dawg_args, UNICHARSET unicharset, int unichar_id, bool word_end)
    {
        return letter_is_okay_(dawg_args, unicharset, unichar_id, word_end);
    }

    // dict.h: Dict::ProbabilityInContext. Probability in context function used by the ngram permuter.
    internal double ProbabilityInContext(ReadOnlySpan<byte> context, int context_bytes, ReadOnlySpan<byte> character,
        int character_bytes)
    {
        return probability_in_context_(Lang, context, context_bytes, character, character_bytes);
    }

    // dict.h: Dict::def_probability_in_context. Default (no-op) implementation of probability in context
    // function.
    internal double def_probability_in_context(string lang, ReadOnlySpan<byte> context, int context_bytes,
        ReadOnlySpan<byte> character, int character_bytes)
    {
        return 0.0;
    }

    // ---- dict.cpp: letter_is_okay ----------------------------------------------------------------

    // dict.cpp: Dict::def_letter_is_okay. Returns the maximal permuter code if in light of the current
    // state the letter is allowed according to at least one of the dawgs in dawgs_, otherwise NO_PERM.
    // The state is described by dawg_args: active_dawgs holds the positions of the dawgs after the
    // previous letter (at the first letter an entry for each dawg that may start a word, from
    // default_dawgs or init_active_dawgs), updated_dawgs is filled with the positions after this letter.
    internal int def_letter_is_okay(DawgArgs dawg_args, UNICHARSET unicharset, int unichar_id, bool word_end)
    {
        AssertHost(unicharset.contains_unichar_id(unichar_id), "unicharset.contains_unichar_id(unichar_id)");

        // Do not accept words that contain kPatternUnicharID. (otherwise pattern dawgs would not function
        // correctly). Do not accept words containing INVALID_UNICHAR_IDs.
        if (unichar_id == Dawg.kPatternUnicharID || unichar_id == UNICHAR.INVALID_UNICHAR_ID)
        {
            dawg_args.permuter = PermuterType.NO_PERM;
            return (int)PermuterType.NO_PERM;
        }

        // Initialization.
        var curr_perm = PermuterType.NO_PERM;
        dawg_args.updated_dawgs.Clear();
        dawg_args.valid_end = false;

        // Go over the active_dawgs vector and insert DawgPosition records with the updated ref (an edge
        // with the corresponding unichar id) into dawg_args->updated_pos.
        for (var a = 0; a < dawg_args.active_dawgs.Count; ++a)
        {
            var pos = dawg_args.active_dawgs[a];
            var punc_dawg = pos.punc_index >= 0 ? dawgs_[pos.punc_index] : null;
            var dawg = pos.dawg_index >= 0 ? dawgs_[pos.dawg_index] : null;

            if (dawg == null && punc_dawg == null)
            {
                // shouldn't happen.
                TessLog.TPrintf("Received DawgPosition with no dawg or punc_dawg.  wth?\n");
                continue;
            }
            if (dawg == null)
            {
                // We're in the punctuation dawg.  A core dawg has not been chosen.
                var punc_node = GetStartingNode(punc_dawg!, pos.punc_ref);
                var punc_transition_edge = punc_dawg!.edge_char_of(punc_node, Dawg.kPatternUnicharID, word_end);
                if (punc_transition_edge != Dawg.NO_EDGE)
                {
                    // Find all successors, and see which can transition.
                    var slist = successors_[pos.punc_index];
                    foreach (var sdawg_index in slist)
                    {
                        var sdawg = dawgs_[sdawg_index]!;
                        var ch = char_for_dawg(unicharset, unichar_id, sdawg);
                        var dawg_edge = sdawg.edge_char_of(0, ch, word_end);
                        if (dawg_edge != Dawg.NO_EDGE)
                        {
                            dawg_args.updated_dawgs.add_unique(
                                new DawgPosition(sdawg_index, dawg_edge, pos.punc_index, punc_transition_edge, false),
                                dawg_debug_level > 0, "Append transition from punc dawg to current dawgs: ");
                            if (sdawg.permuter() > curr_perm)
                            {
                                curr_perm = sdawg.permuter();
                            }
                            if (sdawg.end_of_word(dawg_edge) && punc_dawg.end_of_word(punc_transition_edge))
                            {
                                dawg_args.valid_end = true;
                            }
                        }
                    }
                }
                var punc_edge = punc_dawg.edge_char_of(punc_node, unichar_id, word_end);
                if (punc_edge != Dawg.NO_EDGE)
                {
                    dawg_args.updated_dawgs.add_unique(
                        new DawgPosition(-1, Dawg.NO_EDGE, pos.punc_index, punc_edge, false), dawg_debug_level > 0,
                        "Extend punctuation dawg: ");
                    if (PermuterType.PUNC_PERM > curr_perm)
                    {
                        curr_perm = PermuterType.PUNC_PERM;
                    }
                    if (punc_dawg.end_of_word(punc_edge))
                    {
                        dawg_args.valid_end = true;
                    }
                }
                continue;
            }

            if (punc_dawg != null && dawg.end_of_word(pos.dawg_ref))
            {
                // We can end the main word here. If we can continue on the punc ref, add that
                // possibility.
                var punc_node = GetStartingNode(punc_dawg, pos.punc_ref);
                var punc_edge = punc_node == Dawg.NO_EDGE ? Dawg.NO_EDGE : punc_dawg.edge_char_of(punc_node, unichar_id, word_end);
                if (punc_edge != Dawg.NO_EDGE)
                {
                    dawg_args.updated_dawgs.add_unique(
                        new DawgPosition(pos.dawg_index, pos.dawg_ref, pos.punc_index, punc_edge, true),
                        dawg_debug_level > 0, "Return to punctuation dawg: ");
                    if (dawg.permuter() > curr_perm)
                    {
                        curr_perm = dawg.permuter();
                    }
                    if (punc_dawg.end_of_word(punc_edge))
                    {
                        dawg_args.valid_end = true;
                    }
                }
            }

            if (pos.back_to_punc)
            {
                continue;
            }

            // If we are dealing with the pattern dawg, look up all the possible edges, not only for the
            // exact unichar_id, but also for all its character classes (alpha, digit, etc).
            if (dawg.type() == DawgType.DAWG_TYPE_PATTERN)
            {
                ProcessPatternEdges(dawg, pos, unichar_id, word_end, dawg_args, ref curr_perm);
                // There can't be any successors to dawg that is of type DAWG_TYPE_PATTERN, so we are
                // done examining this DawgPosition.
                continue;
            }

            // Find the edge out of the node for the unichar_id.
            var node = GetStartingNode(dawg, pos.dawg_ref);
            var edge = node == Dawg.NO_EDGE ? Dawg.NO_EDGE : dawg.edge_char_of(node, char_for_dawg(unicharset, unichar_id, dawg), word_end);

            if (edge != Dawg.NO_EDGE)
            {
                // the unichar was found in the current dawg
                if (word_end && punc_dawg != null && !punc_dawg.end_of_word(pos.punc_ref))
                {
                    continue;
                }
                if (dawg.permuter() > curr_perm)
                {
                    curr_perm = dawg.permuter();
                }
                if (dawg.end_of_word(edge) && (punc_dawg == null || punc_dawg.end_of_word(pos.punc_ref)))
                {
                    dawg_args.valid_end = true;
                }
                dawg_args.updated_dawgs.add_unique(
                    new DawgPosition(pos.dawg_index, edge, pos.punc_index, pos.punc_ref, false),
                    dawg_debug_level > 0, "Append current dawg to updated active dawgs: ");
            }
        } // end for
        // Update dawg_args->permuter if it used to be NO_PERM or became NO_PERM or if we found the
        // current letter in a non-punctuation dawg. This allows preserving information on which dawg the
        // "core" word came from. Keep the old value of dawg_args->permuter if it is COMPOUND_PERM.
        if (dawg_args.permuter == PermuterType.NO_PERM || curr_perm == PermuterType.NO_PERM ||
            (curr_perm != PermuterType.PUNC_PERM && dawg_args.permuter != PermuterType.COMPOUND_PERM))
        {
            dawg_args.permuter = curr_perm;
        }
        return (int)dawg_args.permuter;
    }

    // dict.cpp: Dict::ProcessPatternEdges. For each of the character classes of the given unichar_id (and
    // the unichar_id itself) finds the corresponding outgoing node or self-loop in the given dawg and
    // (after checking that it is valid) records it in dawg_args->updated_active_dawgs. Updates
    // current_permuter if any valid edges were found.
    internal void ProcessPatternEdges(Dawg dawg, DawgPosition pos, int unichar_id, bool word_end, DawgArgs dawg_args,
        ref PermuterType curr_perm)
    {
        var node = GetStartingNode(dawg, pos.dawg_ref);
        // Try to find the edge corresponding to the exact unichar_id and to all the edges corresponding
        // to the character class of unichar_id.
        var unichar_id_patterns = new List<int>();
        unichar_id_patterns.Add(unichar_id);
        dawg.unichar_id_to_patterns(unichar_id, getUnicharset(), unichar_id_patterns);
        foreach (var unichar_id_pattern in unichar_id_patterns)
        {
            // On the first iteration check all the outgoing edges. On the second iteration check all
            // self-loops.
            for (var k = 0; k < 2; ++k)
            {
                var edge = k == 0
                    ? dawg.edge_char_of(node, unichar_id_pattern, word_end)
                    : dawg.pattern_loop_edge(pos.dawg_ref, unichar_id_pattern, word_end);
                if (edge == Dawg.NO_EDGE)
                {
                    continue;
                }
                if (dawg.permuter() > curr_perm)
                {
                    curr_perm = dawg.permuter();
                }
                if (dawg.end_of_word(edge))
                {
                    dawg_args.valid_end = true;
                }
                dawg_args.updated_dawgs.add_unique(
                    new DawgPosition(pos.dawg_index, edge, pos.punc_index, pos.punc_ref, pos.back_to_punc),
                    dawg_debug_level > 0, "Append current dawg to updated active dawgs: ");
            }
        }
    }

    // dict.cpp: Dict::init_active_dawgs. Fill the given active_dawgs vector with dawgs that could contain
    // the beginning of the word. If hyphenated() returns true, copy the entries from
    // hyphen_active_dawgs_ instead.
    internal void init_active_dawgs(DawgPositionVector active_dawgs, bool ambigs_mode)
    {
        if (hyphenated())
        {
            active_dawgs.Clear();
            active_dawgs.AddRange(hyphen_active_dawgs_);
        }
        else
        {
            default_dawgs(active_dawgs, ambigs_mode);
        }
    }

    // dict.cpp: Dict::default_dawgs. Fill the given vector with the default collection of any-length
    // dawgs.
    internal void default_dawgs(DawgPositionVector dawg_pos_vec, bool suppress_patterns)
    {
        var punc_dawg_available = punc_dawg_ != null &&
                                  punc_dawg_.edge_char_of(0, Dawg.kPatternUnicharID, true) != Dawg.NO_EDGE;

        for (var i = 0; i < dawgs_.Count; i++)
        {
            if (dawgs_[i] != null && !(suppress_patterns && dawgs_[i]!.type() == DawgType.DAWG_TYPE_PATTERN))
            {
                var dawg_ty = (int)dawgs_[i]!.type();
                var subsumed_by_punc = kDawgSuccessors[(int)DawgType.DAWG_TYPE_PUNCTUATION, dawg_ty];
                if (dawg_ty == (int)DawgType.DAWG_TYPE_PUNCTUATION)
                {
                    dawg_pos_vec.Add(new DawgPosition(-1, Dawg.NO_EDGE, i, Dawg.NO_EDGE, false));
                }
                else if (!punc_dawg_available || !subsumed_by_punc)
                {
                    dawg_pos_vec.Add(new DawgPosition(i, Dawg.NO_EDGE, -1, Dawg.NO_EDGE, false));
                }
            }
        }
    }

    // ---- dict.cpp: words -------------------------------------------------------------------------

    // dict.cpp: Dict::add_document_word. Adds a word found on this document to the document specific
    // dictionary. Upstream dereferences pending_words_ and document_words_, which only Load() creates:
    // after LoadLSTM() alone a call that gets that far throws NullReferenceException (it crashes
    // upstream).
    internal void add_document_word(WERD_CHOICE best_choice)
    {
        // Do not add hyphenated word parts to the document dawg. hyphen_word_ will be non-nullptr after
        // the set_hyphen_word() is called when the first part of the hyphenated word is discovered and
        // while the second part of the word is recognized. hyphen_word_ is cleared in cc_recg() before
        // the next word on the line is recognized.
        if (hyphen_word_ != null)
        {
            return;
        }

        var stringlen = (int)best_choice.length();

        if (valid_word(best_choice) != 0 || stringlen < 2)
        {
            return;
        }

        // Discard words that contain >= kDocDictMaxRepChars repeating unichars.
        if (best_choice.length() >= kDocDictMaxRepChars)
        {
            var num_rep_chars = 1;
            var uch_id = best_choice.unichar_id(0);
            for (uint i = 1; i < best_choice.length(); ++i)
            {
                if (best_choice.unichar_id(i) != uch_id)
                {
                    num_rep_chars = 1;
                    uch_id = best_choice.unichar_id(i);
                }
                else
                {
                    ++num_rep_chars;
                    if (num_rep_chars == kDocDictMaxRepChars)
                    {
                        return;
                    }
                }
            }
        }

        if (best_choice.certainty() < doc_dict_certainty_threshold || stringlen == 2)
        {
            if (best_choice.certainty() < doc_dict_pending_threshold)
            {
                return;
            }

            if (!pending_words_!.word_in_dawg(best_choice))
            {
                if (stringlen > 2 ||
                    (stringlen == 2 && getUnicharset().get_isupper(best_choice.unichar_id(0)) &&
                     getUnicharset().get_isupper(best_choice.unichar_id(1))))
                {
                    pending_words_.add_word_to_dawg(best_choice);
                }
                return;
            }
        }

        if (save_doc_words)
        {
            var filename = ImageFile;
            filename += ".doc";
            try
            {
                using var doc_word_file = new FileStream(filename, FileMode.Append, FileAccess.Write);
                var line = Encoding.UTF8.GetBytes(best_choice.debug_string() + "\n");
                doc_word_file.Write(line, 0, line.Length);
            }
            catch (IOException)
            {
                TessLog.TPrintf("Error: Could not open file " + filename + "\n");
                throw new TessErrorException("Dict: ASSERT_HOST(doc_word_file) failed.");
            }
        }
        document_words_!.add_word_to_dawg(best_choice);
    }

    // dict.cpp: Dict::adjust_word. Adjusts the rating of the given word. The parameter debug has no
    // effect (debug printing is not ported).
    internal void adjust_word(WERD_CHOICE word, bool nonword, XHeightConsistencyEnum xheight_consistency,
        float additional_adjust, bool modify_rating, bool debug)
    {
        var is_han = getUnicharset().han_sid() != getUnicharset().null_sid() &&
                     word.GetTopScriptID() == getUnicharset().han_sid();
        var case_is_ok = is_han || case_ok(word) != 0;
        var punc_is_ok = is_han || !nonword || valid_punctuation(word);

        var adjust_factor = additional_adjust;
        var new_rating = word.rating();
        new_rating += kRatingPad;
        if (word.length() > 1)
        {
            // Calculate x-height and y-offset consistency penalties.
            switch (xheight_consistency)
            {
                case XHeightConsistencyEnum.XH_INCONSISTENT:
                    adjust_factor = (float)(adjust_factor + xheight_penalty_inconsistent.Value);
                    break;
                case XHeightConsistencyEnum.XH_SUBNORMAL:
                    adjust_factor = (float)(adjust_factor + xheight_penalty_subscripts.Value);
                    break;
                case XHeightConsistencyEnum.XH_GOOD:
                    // leave the factor alone - all good!
                    break;
            }
            // TODO(eger): if nonword is true, but there is a "core" that is a dict word, negate nonword
            // status.
        }

        if (nonword)
        {
            // non-dictionary word
            if (case_is_ok && punc_is_ok)
            {
                adjust_factor = (float)(adjust_factor + segment_penalty_dict_nonword.Value);
                new_rating *= adjust_factor;
            }
            else
            {
                adjust_factor = (float)(adjust_factor + segment_penalty_garbage.Value);
                new_rating *= adjust_factor;
            }
        }
        else
        {
            // dictionary word
            if (case_is_ok)
            {
                if (!is_han && freq_dawg_ != null && freq_dawg_.word_in_dawg(word))
                {
                    word.set_permuter((byte)PermuterType.FREQ_DAWG_PERM);
                    adjust_factor = (float)(adjust_factor + segment_penalty_dict_frequent_word.Value);
                    new_rating *= adjust_factor;
                }
                else
                {
                    adjust_factor = (float)(adjust_factor + segment_penalty_dict_case_ok.Value);
                    new_rating *= adjust_factor;
                }
            }
            else
            {
                adjust_factor = (float)(adjust_factor + segment_penalty_dict_case_bad.Value);
                new_rating *= adjust_factor;
            }
        }
        new_rating -= kRatingPad;
        if (modify_rating)
        {
            word.set_rating(new_rating);
        }
        word.set_adjust_factor(adjust_factor);
    }

    // dict.cpp: Dict::valid_word(const WERD_CHOICE&, bool). Check all the DAWGs to see if this word is
    // in any of them. Returns the permuter of the dawg that has it, or NO_PERM.
    internal int valid_word(WERD_CHOICE word, bool numbers_ok)
    {
        var word_ptr = word;
        var temp_word = new WERD_CHOICE(word.unicharset());
        if (hyphenated() && ReferenceEquals(hyphen_word_!.unicharset(), word.unicharset()))
        {
            copy_hyphen_info(temp_word);
            temp_word.operator_plus_assign(word);
            word_ptr = temp_word;
        }
        if (word_ptr.empty())
        {
            return (int)PermuterType.NO_PERM;
        }
        // Allocate vectors for holding current and updated active_dawgs and initialize them.
        var active_dawgs = new DawgPositionVector[] { new DawgPositionVector(), new DawgPositionVector() };
        init_active_dawgs(active_dawgs[0], false);
        var dawg_args = new DawgArgs(active_dawgs[0], active_dawgs[1], PermuterType.NO_PERM);
        var last_index = (int)word_ptr.length() - 1;
        // Call letter_is_okay for each letter in the word.
        for (var i = hyphen_base_size(); i <= last_index; ++i)
        {
            if (letter_is_okay_(dawg_args, word_ptr.unicharset(), word_ptr.unichar_id((uint)i), i == last_index) == 0)
            {
                break;
            }
            // Swap active_dawgs, constraints with the corresponding updated vector.
            if (ReferenceEquals(dawg_args.updated_dawgs, active_dawgs[1]))
            {
                dawg_args.updated_dawgs = active_dawgs[0];
                dawg_args.active_dawgs = active_dawgs[1];
            }
            else
            {
                dawg_args.updated_dawgs = active_dawgs[1];
                dawg_args.active_dawgs = active_dawgs[0];
            }
        }
        return valid_word_permuter((byte)dawg_args.permuter, numbers_ok) ? (int)dawg_args.permuter : (int)PermuterType.NO_PERM;
    }

    // dict.h: Dict::valid_word(const WERD_CHOICE&). Returns NO_PERM for words with digits.
    internal int valid_word(WERD_CHOICE word)
    {
        return valid_word(word, false);
    }

    // dict.h: Dict::valid_word_or_number. Returns NUMBER_PERM for valid numbers.
    internal int valid_word_or_number(WERD_CHOICE word)
    {
        return valid_word(word, true);
    }

    // dict.h: Dict::valid_word(const char*). Used by api/tesseract_cube_combiner.cpp upstream.
    internal int valid_word(ReadOnlySpan<byte> text)
    {
        var word = new WERD_CHOICE(text, getUnicharset());
        return valid_word(word);
    }

    // dict.h: Dict::valid_word(const char*), for a .NET string (converted to UTF-8).
    internal int valid_word(string text)
    {
        return valid_word(Encoding.UTF8.GetBytes(text));
    }

    // dict.cpp: Dict::valid_bigram. Do the two WERD_CHOICEs form a meaningful bigram?
    internal bool valid_bigram(WERD_CHOICE word1, WERD_CHOICE word2)
    {
        if (bigram_dawg_ == null)
        {
            return false;
        }

        // Extract the core word from the middle of each word with any digits replaced with question
        // marks.
        word1.punct_stripped(out var w1start, out var w1end);
        word2.punct_stripped(out var w2start, out var w2end);

        // We don't want to penalize a single guillemet, hyphen, etc. But our bigram list doesn't have any
        // information about punctuation.
        if (w1start >= w1end)
        {
            return word1.length() < 3;
        }
        if (w2start >= w2end)
        {
            return word2.length() < 3;
        }

        var uchset = getUnicharset();
        var bigram_string = new List<int>();
        for (var i = w1start; i < w1end; i++)
        {
            var normed_ids = getUnicharset().normed_ids(word1.unichar_id(i));
            if (normed_ids.Count == 1 && uchset.get_isdigit(normed_ids[0]))
            {
                bigram_string.Add(question_unichar_id_);
            }
            else
            {
                bigram_string.AddRange(normed_ids);
            }
        }
        bigram_string.Add((int)SpecialUnicharCodes.UNICHAR_SPACE);
        for (var i = w2start; i < w2end; i++)
        {
            var normed_ids = getUnicharset().normed_ids(word2.unichar_id(i));
            if (normed_ids.Count == 1 && uchset.get_isdigit(normed_ids[0]))
            {
                bigram_string.Add(question_unichar_id_);
            }
            else
            {
                bigram_string.AddRange(normed_ids);
            }
        }
        var normalized_word = new WERD_CHOICE(uchset, bigram_string.Count);
        foreach (var i in bigram_string)
        {
            normalized_word.append_unichar_id_space_allocated(i, 1, 0.0f, 0.0f);
        }
        return bigram_dawg_.word_in_dawg(normalized_word);
    }

    // dict.cpp: Dict::valid_punctuation. Returns true if the word contains a valid punctuation pattern.
    // Note: Since the domains of punctuation symbols and symbols used in numbers are not disjoint, a
    // valid number might contain an invalid punctuation pattern (e.g. .99).
    internal bool valid_punctuation(WERD_CHOICE word)
    {
        if (word.empty())
        {
            return false; // upstream: return NO_PERM
        }
        var new_word = new WERD_CHOICE(word.unicharset());
        var last_index = word.length() - 1;
        int new_len;
        for (uint i = 0; i <= last_index; ++i)
        {
            var unichar_id = word.unichar_id(i);
            if (getUnicharset().get_ispunctuation(unichar_id))
            {
                new_word.append_unichar_id(unichar_id, 1, 0.0f, 0.0f);
            }
            else if (!getUnicharset().get_isalpha(unichar_id) && !getUnicharset().get_isdigit(unichar_id))
            {
                return false; // neither punc, nor alpha, nor digit
            }
            else if ((new_len = (int)new_word.length()) == 0 ||
                     new_word.unichar_id((uint)(new_len - 1)) != Dawg.kPatternUnicharID)
            {
                new_word.append_unichar_id(Dawg.kPatternUnicharID, 1, 0.0f, 0.0f);
            }
        }
        foreach (var dawg in dawgs_)
        {
            if (dawg != null && dawg.type() == DawgType.DAWG_TYPE_PUNCTUATION && dawg.word_in_dawg(new_word))
            {
                return true;
            }
        }
        return false;
    }

    // dict.cpp: Dict::IsSpaceDelimitedLang. Returns true if the language is space-delimited (not CJ, or
    // T).
    internal bool IsSpaceDelimitedLang()
    {
        var u_set = getUnicharset();
        if (u_set.han_sid() > 0)
        {
            return false;
        }
        if (u_set.katakana_sid() > 0)
        {
            return false;
        }
        if (u_set.thai_sid() > 0)
        {
            return false;
        }
        return true;
    }

    // ---- context.cpp -----------------------------------------------------------------------------

    // context.cpp: Dict::case_ok. Check a string to see if it matches a set of lexical rules.
    internal int case_ok(WERD_CHOICE word)
    {
        var state = 0;
        var unicharset = word.unicharset();
        for (uint x = 0; x < word.length(); ++x)
        {
            var ch_id = word.unichar_id(x);
            if (unicharset.get_isupper(ch_id))
            {
                state = case_state_table[state, 1];
            }
            else if (unicharset.get_islower(ch_id))
            {
                state = case_state_table[state, 2];
            }
            else if (unicharset.get_isdigit(ch_id))
            {
                state = case_state_table[state, 3];
            }
            else
            {
                state = case_state_table[state, 0];
            }
            if (state == -1)
            {
                return 0;
            }
        }
        return state != 5 ? 1 : 0; // single lower is bad
    }

    // context.cpp: Dict::absolute_garbage. Returns true if the word looks like an absolute garbage (e.g.
    // image mistakenly recognized as text).
    internal bool absolute_garbage(WERD_CHOICE word, UNICHARSET unicharset)
    {
        if (word.length() < kMinAbsoluteGarbageWordLength)
        {
            return false;
        }
        var num_alphanum = 0;
        for (uint x = 0; x < word.length(); ++x)
        {
            num_alphanum += unicharset.get_isalpha(word.unichar_id(x)) || unicharset.get_isdigit(word.unichar_id(x)) ? 1 : 0;
        }
        return (float)num_alphanum / (float)word.length() < kMinAbsoluteGarbageAlphanumFrac;
    }

    // ---- stopper.cpp -----------------------------------------------------------------------------

    // stopper.cpp: Dict::AcceptableChoice. Returns true if the given best_choice is good enough to stop.
    internal bool AcceptableChoice(WERD_CHOICE best_choice, XHeightConsistencyEnum xheight_consistency)
    {
        var CertaintyThreshold = (float)stopper_nondict_certainty_base.Value;
        int WordSize;

        if (stopper_no_acceptable_choices)
        {
            return false;
        }

        if (best_choice.empty())
        {
            return false;
        }

        var no_dang_ambigs = !best_choice.dangerous_ambig_found();
        var is_valid_word = valid_word_permuter(best_choice.permuter(), false);
        var is_case_ok = case_ok(best_choice) != 0;

        // Do not accept invalid words in PASS1.
        if (reject_offset_ <= 0.0f && !is_valid_word)
        {
            return false;
        }
        if (is_valid_word && is_case_ok)
        {
            WordSize = LengthOfShortestAlphaRun(best_choice);
            WordSize -= stopper_smallword_size;
            if (WordSize < 0)
            {
                WordSize = 0;
            }
            CertaintyThreshold = (float)(CertaintyThreshold + WordSize * stopper_certainty_per_char.Value);
        }

        if (no_dang_ambigs && best_choice.certainty() > CertaintyThreshold &&
            xheight_consistency < XHeightConsistencyEnum.XH_INCONSISTENT && UniformCertainties(best_choice) != 0)
        {
            return true;
        }
        return false;
    }

    // stopper.cpp: Dict::AcceptableResult. Returns false if the best choice for the current word is
    // questionable and should be tried again on the second pass or should be flagged to the user.
    // best_choice is WERD_RES::best_choice and best_choices_singleton is
    // WERD_RES::best_choices.singleton().
    internal bool AcceptableResult(WERD_CHOICE? best_choice, bool best_choices_singleton)
    {
        if (best_choice == null)
        {
            return false;
        }
        var CertaintyThreshold = (float)(stopper_nondict_certainty_base.Value - reject_offset_);
        int WordSize;

        if (best_choice.empty() || !best_choices_singleton)
        {
            return false;
        }
        if (valid_word(best_choice) != 0 && case_ok(best_choice) != 0)
        {
            WordSize = LengthOfShortestAlphaRun(best_choice);
            WordSize -= stopper_smallword_size;
            if (WordSize < 0)
            {
                WordSize = 0;
            }
            CertaintyThreshold = (float)(CertaintyThreshold + WordSize * stopper_certainty_per_char.Value);
        }

        if (best_choice.certainty() > CertaintyThreshold && !stopper_no_acceptable_choices)
        {
            return true;
        }
        return false;
    }

    // stopper.cpp: Dict::SetupStopperPass1. Sets up stopper variables in preparation for the first pass.
    internal void SetupStopperPass1()
    {
        reject_offset_ = 0.0f;
    }

    // stopper.cpp: Dict::SetupStopperPass2. Sets up stopper variables in preparation for the second pass.
    internal void SetupStopperPass2()
    {
        reject_offset_ = (float)stopper_phase2_certainty_rejection_offset.Value;
    }

    // stopper.cpp: Dict::ReplaceAmbig. Replaces the corresponding wrong ngram in werd_choice with the
    // correct one. The whole correct n-gram is inserted into the ratings matrix and the werd_choice: no
    // more fragments!. Rating and certainty of new entries in matrix and werd_choice are the sum and mean
    // of the wrong ngram respectively. E.g. for werd_choice mystring'' and ambiguity ''->": werd_choice
    // becomes mystring", with a new entry in the ratings matrix for ".
    internal void ReplaceAmbig(int wrong_ngram_begin_index, int wrong_ngram_size, int correct_ngram_id,
        WERD_CHOICE werd_choice, MATRIX ratings)
    {
        var num_blobs_to_replace = 0;
        var begin_blob_index = 0;
        int i;
        // Rating and certainty for the new BLOB_CHOICE are derived from the replaced choices.
        var new_rating = 0.0f;
        var new_certainty = 0.0f;
        BLOB_CHOICE? old_choice = null;
        for (i = 0; i < wrong_ngram_begin_index + wrong_ngram_size; ++i)
        {
            if (i >= wrong_ngram_begin_index)
            {
                var num_blobs = (int)werd_choice.state((uint)i);
                var col = begin_blob_index + num_blobs_to_replace;
                var row = col + num_blobs - 1;
                var choices = ratings[col, row];
                AssertHost(choices != null, "choices != nullptr");
                old_choice = Ratngs.FindMatchingChoice(werd_choice.unichar_id((uint)i), choices!);
                AssertHost(old_choice != null, "old_choice != nullptr");
                new_rating += old_choice!.rating();
                new_certainty += old_choice.certainty();
                num_blobs_to_replace += num_blobs;
            }
            else
            {
                begin_blob_index += (int)werd_choice.state((uint)i);
            }
        }
        new_certainty /= wrong_ngram_size;
        // If there is no entry in the ratings matrix, add it.
        var coord = new MATRIX_COORD(begin_blob_index, begin_blob_index + num_blobs_to_replace - 1);
        if (!coord.Valid(ratings))
        {
            ratings.IncreaseBandSize(coord.row - coord.col + 1);
        }
        if (ratings[coord.col, coord.row] == null)
        {
            ratings[coord.col, coord.row] = new BLOB_CHOICE_LIST();
        }
        var new_choices = ratings[coord.col, coord.row]!;
        var choice = Ratngs.FindMatchingChoice(correct_ngram_id, new_choices);
        if (choice != null)
        {
            // Already there. Upgrade if new rating better.
            if (new_rating < choice.rating())
            {
                choice.set_rating(new_rating);
            }
            if (new_certainty < choice.certainty())
            {
                choice.set_certainty(new_certainty);
            }
            // DO NOT SORT!! It will mess up the iterator in LanguageModel::UpdateState.
        }
        else
        {
            // Need a new choice with the correct_ngram_id.
            choice = new BLOB_CHOICE(old_choice!);
            choice.set_unichar_id(correct_ngram_id);
            choice.set_rating(new_rating);
            choice.set_certainty(new_certainty);
            choice.set_classifier(BlobChoiceClassifier.BCC_AMBIG);
            choice.set_matrix_cell(coord.col, coord.row);
            var it = new BLOB_CHOICE_IT(new_choices);
            it.AddToEnd(choice);
        }
        // Remove current unichar from werd_choice. On the last iteration set the correct replacement
        // unichar instead of removing a unichar.
        for (var replaced_count = 0; replaced_count < wrong_ngram_size; ++replaced_count)
        {
            if (replaced_count + 1 == wrong_ngram_size)
            {
                werd_choice.set_blob_choice((uint)wrong_ngram_begin_index, num_blobs_to_replace, choice);
            }
            else
            {
                werd_choice.remove_unichar_id((uint)(wrong_ngram_begin_index + 1));
            }
        }
    }

    // stopper.cpp: Dict::LengthOfShortestAlphaRun. Returns the length of the shortest alpha run in
    // WordChoice.
    internal int LengthOfShortestAlphaRun(WERD_CHOICE WordChoice)
    {
        var shortest = int.MaxValue;
        var curr_len = 0;
        for (uint w = 0; w < WordChoice.length(); ++w)
        {
            if (WordChoice.unicharset().get_isalpha(WordChoice.unichar_id(w)))
            {
                curr_len++;
            }
            else if (curr_len > 0)
            {
                if (curr_len < shortest)
                {
                    shortest = curr_len;
                }
                curr_len = 0;
            }
        }
        if (curr_len > 0 && curr_len < shortest)
        {
            shortest = curr_len;
        }
        else if (shortest == int.MaxValue)
        {
            shortest = 0;
        }
        return shortest;
    }

    // stopper.cpp: Dict::UniformCertainties. Returns true if the certainty of the BestChoice word is
    // within a reasonable range of the average certainties for the best choices for each character in
    // the segmentation. This test is used to catch words in which one character is much worse than the
    // other characters in the word (i.e. false will be returned in that case). The algorithm computes the
    // mean and std deviation of the certainties in the word with the worst certainty thrown out.
    internal int UniformCertainties(WERD_CHOICE word)
    {
        float Certainty;
        var WorstCertainty = float.MaxValue;
        float CertaintyThreshold;
        double TotalCertainty;
        double TotalCertaintySquared;
        double Variance;
        float Mean, StdDev;
        var word_length = (int)word.length();

        if (word_length < 3)
        {
            return 1;
        }

        TotalCertainty = TotalCertaintySquared = 0.0;
        for (var i = 0; i < word_length; ++i)
        {
            Certainty = word.certainty((uint)i);
            TotalCertainty += Certainty;
            TotalCertaintySquared += (double)Certainty * Certainty;
            if (Certainty < WorstCertainty)
            {
                WorstCertainty = Certainty;
            }
        }

        // Subtract off worst certainty from statistics.
        word_length--;
        TotalCertainty -= WorstCertainty;
        TotalCertaintySquared -= (double)WorstCertainty * WorstCertainty;

        Mean = (float)(TotalCertainty / word_length);
        Variance = (word_length * TotalCertaintySquared - TotalCertainty * TotalCertainty) /
                   (double)(word_length * (word_length - 1));
        if (Variance < 0.0)
        {
            Variance = 0.0;
        }
        StdDev = (float)Math.Sqrt(Variance);

        CertaintyThreshold = (float)(Mean - stopper_allowable_character_badness.Value * StdDev);
        if (CertaintyThreshold > stopper_nondict_certainty_base.Value)
        {
            CertaintyThreshold = (float)stopper_nondict_certainty_base.Value;
        }

        if (word.certainty() < CertaintyThreshold)
        {
            return 0;
        }
        return 1;
    }
}

/// <summary>
/// The part of a loaded dictionary that never changes: the dawgs of the language and the cache that owns them. Engines
/// that share a model build their own Dict objects on top of it (Dict.SetupFromShared), so the state that recognition
/// writes (hyphen word, stopper offsets, wildcard, user tries) is never shared.
/// </summary>
internal sealed class DictModelData
{
    internal DictModelData(IReadOnlyList<Dawg?> dawgs, Dawg? puncDawg, DawgCache cache)
    {
        Dawgs = dawgs;
        PuncDawg = puncDawg;
        Cache = cache;
    }

    internal IReadOnlyList<Dawg?> Dawgs { get; }

    internal Dawg? PuncDawg { get; }

    // Keeps the dawgs alive and counted; engines never release them.
    internal DawgCache Cache { get; }
}
