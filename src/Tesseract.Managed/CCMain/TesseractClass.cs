// Port of Tesseract 5.5.5 src/ccmain/tesseractclass.h and tesseractclass.cpp, as far as the LSTM build
// (DISABLED_LEGACY_ENGINE) and the recognition of pass 1 use them: the members, the constructor, the
// accessors, Clear, SetBlackAndWhitelist, PrepareForPageseg and PrepareForTessOCR, WordData and
// TesseractStats. The page segmentation members are in PageSegMain.cs, the initialization in TessEdit.cs,
// the recognition passes in Control.cs, the line recognition in LineRec.cs.
//
// Not ported yet, and why:
// - The members under #ifndef DISABLED_LEGACY_ENGINE: the equation detector (SetEquationDetect,
//   equ_detect_), ResetAdaptiveClassifier and all that the legacy classifier owns, the fonts table and
//   SetupUniversalFontIds. The LSTM build of upstream has none of them.
// - The debug images (DebugPixa, pixa_debug_, the debug PDF that Clear writes), the equation detector, the
//   training members (train_line_page_num_, applybox members, TrainLineRecognizer) and the interactive
//   display members (pgeditor, ScrollView): not part of the LSTM recognition path.
// - The member parameters that no ported code reads: LstmParams creates all of them with the names and
//   defaults of upstream; only the ones that ported code uses are fields.
//
// Notes on fidelity:
// - Upstream Tesseract derives from Wordrec, Classify, CCStruct and CCUtil; the port has one class.
//   The CCUtil members that the LSTM path uses (lang, datadir,
//   language_data_path_prefix, imagebasename, imagefile, unicharset) are fields of this class.
// - Pixa/Image ownership: Image.Clone shares the pix, as Image::clone does; Destroy releases the reference.
// - The OpenMP and thread hooks of upstream are not part of the port.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Tesseract.Lstm;
using Tesseract.Textord;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using CCStructBase = Tesseract.CCStruct.CCStruct;
using DictClass = Tesseract.Dict.Dict;
using Image = Tesseract.CCStruct.Image;
using TextordClass = Tesseract.Textord.Textord;

namespace Tesseract.CCMain;

/// <summary>A collection of various variables for statistics and debugging (tesseractclass.h: TesseractStats).</summary>
internal sealed class TesseractStats
{
    // tesseractclass.h: TesseractStats::TesseractStats and its members.
    internal int adaption_word_number;
    internal short doc_blob_quality;
    internal short doc_outline_errs;
    internal short doc_char_quality;
    internal short good_char_count;
    internal short doc_good_char_quality;
    internal int word_count;  // count of word in the document
    internal int dict_words;  // number of dicitionary words in the document
    internal string dump_words_str = string.Empty; // accumulator used by dump_words()

    // Flags used by write_results()
    internal bool tilde_crunch_written;
    internal bool last_char_was_newline = true;
    internal bool last_char_was_tilde;
    internal bool write_results_empty_block = true;
}

/// <summary>Struct to hold all the pointers to relevant data for processing a word (tesseractclass.h: WordData).</summary>
internal sealed class WordData
{
    internal WERD_RES? word;
    internal ROW? row;
    internal BLOCK? block;
    internal WordData? prev_word;
    internal PointerVector<WERD_RES> lang_words = new PointerVector<WERD_RES>();

    // Not in upstream: the jobs of the line recognition on worker threads, one per language (ParallelLines.cs); null when
    // the lines run one after the other.
    internal LstmLineJob?[]? lstm_jobs;

    // tesseractclass.h: WordData::WordData().
    internal WordData()
    {
        word = null;
        row = null;
        block = null;
        prev_word = null;
    }

    // tesseractclass.h: WordData::WordData(const PAGE_RES_IT &page_res_it).
    internal WordData(PAGE_RES_IT page_res_it)
    {
        word = page_res_it.word();
        row = page_res_it.row()!.row;
        block = page_res_it.block()!.block;
        prev_word = null;
    }

    // tesseractclass.h: WordData::WordData(BLOCK *block_in, ROW *row_in, WERD_RES *word_res).
    internal WordData(BLOCK block_in, ROW row_in, WERD_RES word_res)
    {
        word = word_res;
        row = row_in;
        block = block_in;
        prev_word = null;
    }
}

/// <summary>The engine class (ccmain/tesseractclass.h: Tesseract).</summary>
internal sealed partial class Tesseract
{
    // ---- CCUtil members (ccutil.h) ----

    // ccutil.h: CCUtil::lang, datadir, language_data_path_prefix, imagebasename, imagefile.
    internal string lang = string.Empty;
    internal string datadir = string.Empty;
    internal string language_data_path_prefix = string.Empty;
    internal string imagebasename = string.Empty;
    internal string imagefile = string.Empty;

    // ccutil.h: CCUtil::unicharset.
    internal readonly UNICHARSET unicharset = new UNICHARSET();

    // ---- member parameters that ported code reads (the others are in LstmParams) ----

    internal IntParam tessedit_ocr_engine_mode = null!;
    internal StringParam tessedit_load_sublangs = null!;
    internal BoolParam lstm_use_matrix = null!;
    internal StringParam tessedit_char_blacklist = null!;
    internal StringParam tessedit_char_whitelist = null!;
    internal StringParam tessedit_char_unblacklist = null!;
    internal BoolParam tessedit_minimal_rej_pass1 = null!;
    internal BoolParam tessedit_test_adaption = null!;
    internal BoolParam tessedit_minimal_rejection = null!;
    internal BoolParam tessedit_dump_choices = null!;
    internal IntParam debug_noise_removal = null!;
    internal BoolParam tessedit_timing_debug = null!;
    internal BoolParam tessedit_do_invert = null!;
    internal DoubleParam invert_threshold = null!;
    internal IntParam lstm_choice_mode = null!;
    internal IntParam lstm_choice_iterations = null!;

    // Not in upstream (this port only): the number of threads that recognize the lines of one page, see ParallelLines.cs.
    internal IntParam lstm_parallel_lines = null!;
    internal DoubleParam lstm_rating_coefficient = null!;
    internal BoolParam lstm_font_attributes = null!;
    internal BoolParam tessedit_init_config_only = null!;
    internal StringParam tessedit_write_params_to_file = null!;
    internal BoolParam tessedit_train_line_recognizer = null!;
    internal IntParam multilang_debug_level = null!;
    internal BoolParam poly_allow_detailed_fx = null!;
    internal DoubleParam min_orientation_margin = null!;
    internal IntParam ocr_devanagari_split_strategy = null!;

    // ---- other members ----

    // tesseractclass.h: Tesseract::pix_original_, source_resolution_, auto_columns_used_.
    private Image? pix_original_;
    private int source_resolution_;
    private int auto_columns_used_;

    // tesseractclass.h: Tesseract::sub_langs_. Vector of sub-languages (those loaded by name from
    // tessedit_load_sublangs or the + syntax).
    internal readonly List<Tesseract> sub_langs_ = new List<Tesseract>();

    // tesseractclass.h: Tesseract::most_recently_used_. The language that recognized the previous word.
    internal Tesseract most_recently_used_;

    // tesseractclass.h: Tesseract::lstm_recognizer_.
    internal LSTMRecognizer? lstm_recognizer_;

    // tesseractclass.h: Tesseract::stats_.
    internal readonly TesseractStats stats_ = new TesseractStats();

    // tesseractclass.h: Tesseract::splitter_.
    private readonly ShiroRekhaSplitter splitter_ = new ShiroRekhaSplitter();

    // tesseractclass.cpp: Tesseract::Tesseract.
    // The parameters are made by LstmParams (in the native registration order); the constructor finds
    // the ones that ported code reads by name, as the Dict constructor does for its own.
    internal Tesseract(LstmParams parameters)
    {
        ccstruct_ = new CCStructBase(parameters);
        ParamsVectors m = parameters.MemberParams;
        tessedit_pageseg_mode = ParamsLookup.FindInt(m, "tessedit_pageseg_mode");
        enable_noise_removal = ParamsLookup.FindBool(m, "enable_noise_removal");
        pageseg_devanagari_split_strategy = ParamsLookup.FindInt(m, "pageseg_devanagari_split_strategy");
        textord_use_cjk_fp_model = ParamsLookup.FindBool(m, "textord_use_cjk_fp_model");
        pageseg_apply_music_mask = ParamsLookup.FindBool(m, "pageseg_apply_music_mask");
        textord_tabfind_force_vertical_text = ParamsLookup.FindBool(m, "textord_tabfind_force_vertical_text");
        textord_tabfind_vertical_text = ParamsLookup.FindBool(m, "textord_tabfind_vertical_text");
        textord_tabfind_vertical_text_ratio = ParamsLookup.FindDouble(m, "textord_tabfind_vertical_text_ratio");
        textord_tabfind_aligned_gap_fraction = ParamsLookup.FindDouble(m, "textord_tabfind_aligned_gap_fraction");
        tessedit_ocr_engine_mode = ParamsLookup.FindInt(m, "tessedit_ocr_engine_mode");
        tessedit_load_sublangs = FindString(m, "tessedit_load_sublangs");
        lstm_use_matrix = ParamsLookup.FindBool(m, "lstm_use_matrix");
        tessedit_char_blacklist = FindString(m, "tessedit_char_blacklist");
        tessedit_char_whitelist = FindString(m, "tessedit_char_whitelist");
        tessedit_char_unblacklist = FindString(m, "tessedit_char_unblacklist");
        tessedit_minimal_rej_pass1 = ParamsLookup.FindBool(m, "tessedit_minimal_rej_pass1");
        tessedit_test_adaption = ParamsLookup.FindBool(m, "tessedit_test_adaption");
        tessedit_minimal_rejection = ParamsLookup.FindBool(m, "tessedit_minimal_rejection");
        tessedit_dump_choices = ParamsLookup.FindBool(m, "tessedit_dump_choices");
        debug_noise_removal = ParamsLookup.FindInt(m, "debug_noise_removal");
        tessedit_timing_debug = ParamsLookup.FindBool(m, "tessedit_timing_debug");
        tessedit_do_invert = ParamsLookup.FindBool(m, "tessedit_do_invert");
        invert_threshold = ParamsLookup.FindDouble(m, "invert_threshold");
        lstm_choice_mode = ParamsLookup.FindInt(m, "lstm_choice_mode");
        lstm_choice_iterations = ParamsLookup.FindInt(m, "lstm_choice_iterations");
        lstm_parallel_lines = ParamsLookup.FindExtraInt(m, "lstm_parallel_lines")!;
        lstm_rating_coefficient = ParamsLookup.FindDouble(m, "lstm_rating_coefficient");
        lstm_font_attributes = ParamsLookup.FindBool(m, "lstm_font_attributes");
        unrecognised_char = FindString(m, "unrecognised_char");
        tessedit_init_config_only = ParamsLookup.FindBool(m, "tessedit_init_config_only");
        tessedit_write_params_to_file = FindString(m, "tessedit_write_params_to_file");
        tessedit_train_line_recognizer = ParamsLookup.FindBool(m, "tessedit_train_line_recognizer");
        multilang_debug_level = ParamsLookup.FindInt(m, "multilang_debug_level");
        poly_allow_detailed_fx = ParamsLookup.FindBool(m, "poly_allow_detailed_fx");
        min_orientation_margin = ParamsLookup.FindDouble(m, "min_orientation_margin");
        ocr_devanagari_split_strategy = ParamsLookup.FindInt(m, "ocr_devanagari_split_strategy");
        InitClassify(m);
        InitWordrec(m);
        textord_ = new TextordClass(ccstruct_);
        most_recently_used_ = this;
    }

    private static StringParam FindString(ParamsVectors vec, string name)
    {
        foreach (StringParam p in vec.StringParams)
        {
            if (string.Equals(p.NameStr(), name, StringComparison.Ordinal))
            {
                return p;
            }
        }
        throw new InvalidOperationException("String parameter not registered: " + name);
    }

    // The parameter registry of the engine (upstream: CCUtil::params() and the global parameters).
    internal LstmParams Params => ccstruct_.Params;

    // tesseractclass.cpp: Tesseract::~Tesseract. Cleans up what upstream deletes.
    internal void Dispose()
    {
        Clear();
        pix_original_ = null;
        end_tesseract();
        foreach (Tesseract sub_lang in sub_langs_)
        {
            sub_lang.Dispose();
        }
        lstm_recognizer_ = null;
        worker_sets_.Clear();
    }

    // tesseractclass.cpp: Tesseract::getDict. Return appropriate dictionary.
    internal DictClass getDict()
    {
        if (0 == ClassifyGetDict().NumDawgs() && AnyLSTMLang())
        {
            if (lstm_recognizer_ != null && lstm_recognizer_.GetDict() != null)
            {
                return lstm_recognizer_.GetDict()!;
            }
        }
        return ClassifyGetDict();
    }

    // tesseractclass.cpp: Tesseract::Clear.
    // Clear as much used memory as possible without resetting the adaptive classifier or losing any
    // other classifier data. (The debug PDF of pixa_debug_ is not written, see the header.)
    internal void Clear()
    {
        pix_binary_?.Destroy();
        pix_binary_ = null;
        pix_removed_lines_?.Destroy();
        pix_removed_lines_ = null;
        pix_grey_?.Destroy();
        pix_grey_ = null;
        pix_thresholds_?.Destroy();
        pix_thresholds_ = null;
        deskew_ = new FCOORD(1.0f, 0.0f);
        reskew_ = new FCOORD(1.0f, 0.0f);
        gradient_ = 0.0f;
        splitter_.Clear();
        foreach (Tesseract sub_lang in sub_langs_)
        {
            sub_lang.Clear();
        }
    }

    // tesseractclass.cpp: Tesseract::ResetDocumentDictionary.
    // Clear the document dictionary for this and all subclassifiers.
    internal void ResetDocumentDictionary()
    {
        getDict().ResetDocumentDictionary();
        foreach (Tesseract sub_lang in sub_langs_)
        {
            sub_lang.getDict().ResetDocumentDictionary();
        }
    }

    // tesseractclass.cpp: Tesseract::SetBlackAndWhitelist.
    internal void SetBlackAndWhitelist()
    {
        // Set the white and blacklists (if any)
        unicharset.set_black_and_whitelist(tessedit_char_blacklist.CStr(), tessedit_char_whitelist.CStr(),
                                           tessedit_char_unblacklist.CStr());
        if (lstm_recognizer_ != null)
        {
            UNICHARSET lstm_unicharset = lstm_recognizer_.GetUnicharset();
            lstm_unicharset.set_black_and_whitelist(tessedit_char_blacklist.CStr(), tessedit_char_whitelist.CStr(),
                                                    tessedit_char_unblacklist.CStr());
        }
        // Black and white lists should apply to all loaded classifiers.
        foreach (Tesseract sub_lang in sub_langs_)
        {
            sub_lang.unicharset.set_black_and_whitelist(tessedit_char_blacklist.CStr(),
                                                        tessedit_char_whitelist.CStr(),
                                                        tessedit_char_unblacklist.CStr());
            if (sub_lang.lstm_recognizer_ != null)
            {
                UNICHARSET lstm_unicharset = sub_lang.lstm_recognizer_.GetUnicharset();
                lstm_unicharset.set_black_and_whitelist(tessedit_char_blacklist.CStr(),
                                                        tessedit_char_whitelist.CStr(),
                                                        tessedit_char_unblacklist.CStr());
            }
        }
    }

    // tesseractclass.cpp: Tesseract::PrepareForPageseg.
    // Perform steps to prepare underlying binary image/other data structures for page segmentation.
    internal void PrepareForPageseg()
    {
        textord_.set_use_cjk_fp_model(textord_use_cjk_fp_model);
        // Find the max splitter strategy over all langs.
        int max_pageseg_strategy = pageseg_devanagari_split_strategy.Value;
        foreach (Tesseract sub_lang in sub_langs_)
        {
            int pageseg_strategy = sub_lang.pageseg_devanagari_split_strategy.Value;
            if (pageseg_strategy > max_pageseg_strategy)
            {
                max_pageseg_strategy = pageseg_strategy;
            }
            sub_lang.pix_binary_?.Destroy();
            sub_lang.pix_binary_ = pix_binary()?.Clone();
        }
        // Perform shiro-rekha (top-line) splitting and replace the current image by
        // the newly split image.
        splitter_.set_orig_pix(pix_binary());
        splitter_.set_pageseg_split_strategy((ShiroRekhaSplitter.SplitStrategy)max_pageseg_strategy);
        if (splitter_.Split(true))
        {
            Image? splitted = splitter_.splitted_image();
            if (splitted == null)
            {
                throw new TessErrorException("Tesseract.PrepareForPageseg: ASSERT_HOST(splitter_.splitted_image()) failed.");
            }
            pix_binary_?.Destroy();
            pix_binary_ = splitted.Clone();
        }
    }

    // tesseractclass.cpp: Tesseract::PrepareForTessOCR.
    // Perform steps to prepare underlying binary image/other data structures for OCR. The current
    // segmentation is required by this method. Note that this method resets pix_binary_ to the original
    // binarized image, which may be different from the image actually used for OCR depending on the value
    // of devanagari_ocr_split_strategy.
    internal void PrepareForTessOCR(BLOCK_LIST block_list)
    {
        // Find the max splitter strategy over all langs.
        int max_ocr_strategy = ocr_devanagari_split_strategy.Value;
        foreach (Tesseract sub_lang in sub_langs_)
        {
            int ocr_strategy = sub_lang.ocr_devanagari_split_strategy.Value;
            if (ocr_strategy > max_ocr_strategy)
            {
                max_ocr_strategy = ocr_strategy;
            }
        }
        // Utilize the segmentation information available.
        splitter_.set_segmentation_block_list(block_list);
        splitter_.set_ocr_split_strategy((ShiroRekhaSplitter.SplitStrategy)max_ocr_strategy);
        // Run the splitter for OCR
        bool split_for_ocr = splitter_.Split(false);
        // Restore pix_binary to the binarized original pix for future reference.
        Image? orig = splitter_.orig_pix();
        if (orig == null)
        {
            throw new TessErrorException("Tesseract.PrepareForTessOCR: ASSERT_HOST(splitter_.orig_pix()) failed.");
        }
        pix_binary_?.Destroy();
        pix_binary_ = orig.Clone();
        // If the pageseg and ocr strategies are different, refresh the block list
        // (from the last SegmentImage call) with blobs from the real image to be used
        // for OCR.
        if (splitter_.HasDifferentSplitStrategies())
        {
            var binary = pix_binary_!.Pix!;
            BLOCK block = new BLOCK("", true, 0, 0, 0, 0, (short)binary.Width, (short)binary.Height);
            Image? pix_for_ocr = split_for_ocr ? splitter_.splitted_image() : splitter_.orig_pix();
            if (pix_for_ocr == null)
            {
                throw new TessErrorException("Tesseract.PrepareForTessOCR: the image for OCR is missing.");
            }
            textord_.extract_edges(pix_for_ocr, block);
            splitter_.RefreshSegmentationWithNewBlobs(block.blob_list());
        }
        // The splitter isn't needed any more after this, so save memory by clearing.
        splitter_.Clear();
    }

    // ---- accessors (tesseractclass.h) ----

    // tesseractclass.h: Tesseract::reskew, gradient.
    internal FCOORD reskew()
    {
        return reskew_;
    }

    internal float gradient()
    {
        return gradient_;
    }

    // tesseractclass.h: Tesseract::mutable_pix_binary. In C++ it returns the address of the member after
    // destroying the old image; here it destroys the old image and the caller assigns pix_binary_.
    internal void ClearPixBinary()
    {
        pix_binary_?.Destroy();
        pix_binary_ = null;
        pix_removed_lines_?.Destroy();
        pix_removed_lines_ = null;
    }

    // tesseractclass.h: Tesseract::pix_binary.
    internal Image? pix_binary()
    {
        return pix_binary_;
    }

    // tesseractclass.h: Tesseract::pix_grey.
    internal Image? pix_grey()
    {
        return pix_grey_;
    }

    // tesseractclass.h: Tesseract::set_pix_grey.
    internal void set_pix_grey(Image? grey_pix)
    {
        pix_grey_?.Destroy();
        pix_grey_ = grey_pix;
    }

    // tesseractclass.h: Tesseract::pix_original.
    internal Image? pix_original()
    {
        return pix_original_;
    }

    // tesseractclass.h: Tesseract::set_pix_original.
    internal void set_pix_original(Image? original_pix)
    {
        pix_original_?.Destroy();
        pix_original_ = original_pix;
        pix_recognition_ = null;
        foreach (Tesseract lang_t in sub_langs_)
        {
            lang_t.set_pix_original(original_pix != null ? original_pix.Clone() : null);
        }
    }

    // Not in upstream (OcrOptions.CleanBackground): the image to take the line images from when the original image is
    // kept only for the outputs (the searchable PDF). Cleared by set_pix_original.
    private Image? pix_recognition_;

    internal void set_pix_recognition(Leptonica.Pix pix)
    {
        pix_recognition_ = new Image(pix);
        foreach (Tesseract lang_t in sub_langs_)
        {
            lang_t.set_pix_recognition(pix);
        }
    }

    // tesseractclass.h: Tesseract::BestPix.
    // The image that the recognizer takes the line images from: the original when it has the size of the
    // binary image, else the grey image, else the binary one. Not in upstream: before them pix_recognition_, when set.
    internal Image? BestPix()
    {
        if (pix_recognition_?.Pix != null && pix_recognition_.Pix.Width == ImageWidth())
        {
            return pix_recognition_;
        }
        if (pix_original_?.Pix != null && pix_original_.Pix.Width == ImageWidth())
        {
            return pix_original_;
        }
        else if (pix_grey_ != null)
        {
            return pix_grey_;
        }
        else
        {
            return pix_binary_;
        }
    }

    // tesseractclass.h: Tesseract::set_pix_thresholds.
    internal void set_pix_thresholds(Image? thresholds)
    {
        pix_thresholds_?.Destroy();
        pix_thresholds_ = thresholds;
    }

    // tesseractclass.h: Tesseract::source_resolution, set_source_resolution.
    internal int source_resolution()
    {
        return source_resolution_;
    }

    internal void set_source_resolution(int ppi)
    {
        source_resolution_ = ppi;
    }

    // tesseractclass.h: Tesseract::auto_columns_used, set_auto_columns_used.
    internal int auto_columns_used()
    {
        return auto_columns_used_;
    }

    internal void set_auto_columns_used(int columns)
    {
        auto_columns_used_ = columns;
    }

    // tesseractclass.h: Tesseract::ImageWidth, ImageHeight.
    internal int ImageWidth()
    {
        return pix_binary_!.Pix!.Width;
    }

    internal int ImageHeight()
    {
        return pix_binary_!.Pix!.Height;
    }

    // tesseractclass.h: Tesseract::textord, mutable_textord.
    internal TextordClass textord()
    {
        return textord_;
    }

    // tesseractclass.h: Tesseract::num_sub_langs, get_sub_lang.
    internal int num_sub_langs()
    {
        return sub_langs_.Count;
    }

    internal Tesseract get_sub_lang(int index)
    {
        return sub_langs_[index];
    }

    // tesseractclass.h: Tesseract::AnyTessLang.
    internal bool AnyTessLang()
    {
        if (tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_LSTM_ONLY)
        {
            return true;
        }
        foreach (Tesseract lang_t in sub_langs_)
        {
            if (lang_t.tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_LSTM_ONLY)
            {
                return true;
            }
        }
        return false;
    }

    // tesseractclass.h: Tesseract::AnyLSTMLang.
    internal bool AnyLSTMLang()
    {
        if (tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_TESSERACT_ONLY)
        {
            return true;
        }
        foreach (Tesseract lang_t in sub_langs_)
        {
            if (lang_t.tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_TESSERACT_ONLY)
            {
                return true;
            }
        }
        return false;
    }
}
