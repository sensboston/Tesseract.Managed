// Port of Tesseract 5.5.5 src/ccmain/ltrresultiterator.cpp and include/tesseract/ltrresultiterator.h:
// LTRResultIterator (the iterator over the recognition results of a page, in left-to-right order) and
// ChoiceIterator (the alternatives of a symbol).
//
// Not ported, and why:
// - GetParamsTrainingBundle: it exists only without DISABLED_LEGACY_ENGINE (the params training of the
//   legacy engine).
// - The destructors and the delete calls: the managed objects are collected. The text of upstream is a
//   char * to delete[]; here it is a byte[] (the UTF-8 bytes) or null.
// - TESS_API and the friend declarations (access rules only).
//
// Notes on fidelity:
// - The text is UTF-8 bytes (byte[]), as in the rest of the port; line_separator_ and paragraph_separator_ are
//   the bytes of the strings that SetLineSeparator and SetParagraphSeparator get.
// - The copy constructor is the C++ implicit copy constructor: PageIterator state, line_separator_ and
//   paragraph_separator_.
// - ChoiceIterator keeps a reference to the iterator it was made from where upstream keeps a pointer to its
//   blob_index_ (tstep_index_): Timesteps reads the current index of that iterator. The std::vector iterator
//   LSTM_choice_it_ is an index into LSTM_choices_ (Count is end()).
// - WordFontAttributes: WERD_RES::fontinfo is a FontInfo (only font_style_pass sets it in the LSTM build, see FontStyle.cs).
// - WordLattice returns the lattice bytes of the BlamerBundle.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.CCMain;

/// <summary>Iterator over the results of recognition in left-to-right order (ltrresultiterator.h: LTRResultIterator).</summary>
public class LTRResultIterator : PageIterator
{
    // ltrresultiterator.h: LTRResultIterator::line_separator_, paragraph_separator_.
    internal byte[] line_separator_;
    internal byte[] paragraph_separator_;

    // ltrresultiterator.cpp: LTRResultIterator::LTRResultIterator.
    // See argument descriptions in PageIterator().
    internal LTRResultIterator(PAGE_RES? page_res, Tesseract tesseract, int scale, int scaled_yres,
                               int rect_left, int rect_top, int rect_width, int rect_height)
        : base(page_res, tesseract, scale, scaled_yres, rect_left, rect_top, rect_width, rect_height)
    {
        line_separator_ = new byte[] { (byte)'\n' };
        paragraph_separator_ = new byte[] { (byte)'\n' };
    }

    /// <summary>The implicit copy constructor of C++.</summary>
    public LTRResultIterator(LTRResultIterator src) : base(src)
    {
        line_separator_ = src.line_separator_;
        paragraph_separator_ = src.paragraph_separator_;
    }

    /// <summary>Mirrors LTRResultIterator::GetUTF8Text. Returns the UTF-8 encoded text string for the current object at the given level, or null.</summary>
    public byte[]? GetUTF8Text(PageIteratorLevel level)
    {
        if (it_.word() == null)
        {
            return null; // Already at the end!
        }
        var text = new List<byte>();
        var res_it = new PAGE_RES_IT(it_);
        WERD_CHOICE? best_choice = res_it.word()!.best_choice;
        if ((level == PageIteratorLevel.RIL_WORD || level == PageIteratorLevel.RIL_SYMBOL) && best_choice == null)
        {
            return null; // No recognition results available
        }
        if (level == PageIteratorLevel.RIL_SYMBOL)
        {
            byte[]? utf8 = res_it.word()!.BestUTF8((uint)blob_index_, false);
            if (utf8 == null)
            {
                return null;
            }
            text.AddRange(utf8);
        }
        else if (level == PageIteratorLevel.RIL_WORD)
        {
            text.AddRange(best_choice!.unichar_string());
        }
        else
        {
            bool eol = false; // end of line?
            bool eop = false; // end of paragraph?
            do
            {
                // for each paragraph in a block
                do
                {
                    // for each text line in a paragraph
                    int line_start = text.Count;
                    do
                    {
                        // for each word in a text line
                        best_choice = res_it.word()!.best_choice;
                        if (best_choice == null)
                        {
                            res_it.forward();
                            eol = res_it.row() != res_it.prev_row();
                            continue; // Skip words without recognition results.
                        }
                        text.AddRange(best_choice.unichar_string());
                        text.Add((byte)' ');
                        res_it.forward();
                        eol = res_it.row() != res_it.prev_row();
                    } while (!eol);
                    if (text.Count > line_start)
                    {
                        // Remove the space after the last word of the text line.
                        text.RemoveAt(text.Count - 1);
                    }
                    text.AddRange(line_separator_);
                    eop = res_it.block() != res_it.prev_block() ||
                          res_it.row()!.row!.para() != res_it.prev_row()!.row!.para();
                } while (level != PageIteratorLevel.RIL_TEXTLINE && !eop);
                if (eop)
                {
                    text.AddRange(paragraph_separator_);
                }
            } while (level == PageIteratorLevel.RIL_BLOCK && res_it.block() == res_it.prev_block());
        }
        return text.ToArray();
    }

    /// <summary>Mirrors LTRResultIterator::SetLineSeparator. Set the string inserted at the end of each text line. "\n" by default.</summary>
    public void SetLineSeparator(string new_line)
    {
        line_separator_ = System.Text.Encoding.UTF8.GetBytes(new_line);
    }

    /// <summary>Mirrors LTRResultIterator::SetParagraphSeparator. Set the string inserted at the end of each paragraph. "\n" by default.</summary>
    public void SetParagraphSeparator(string new_para)
    {
        paragraph_separator_ = System.Text.Encoding.UTF8.GetBytes(new_para);
    }

    /// <summary>Mirrors LTRResultIterator::Confidence. Returns the mean confidence of the current object at the given level. The number should be interpreted as a percent probability. (0.0f-100.0f)</summary>
    public float Confidence(PageIteratorLevel level)
    {
        if (it_.word() == null)
        {
            return 0.0f; // Already at the end!
        }
        float mean_certainty = 0.0f;
        int certainty_count = 0;
        var res_it = new PAGE_RES_IT(it_);
        WERD_CHOICE? best_choice;
        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK:
                do
                {
                    best_choice = res_it.word()!.best_choice;
                    if (best_choice != null)
                    {
                        mean_certainty += best_choice.certainty();
                        ++certainty_count;
                    }
                    res_it.forward();
                } while (res_it.block() == res_it.prev_block());
                break;
            case PageIteratorLevel.RIL_PARA:
                do
                {
                    best_choice = res_it.word()!.best_choice;
                    if (best_choice != null)
                    {
                        mean_certainty += best_choice.certainty();
                        ++certainty_count;
                    }
                    res_it.forward();
                } while (res_it.block() == res_it.prev_block() &&
                         res_it.row()!.row!.para() == res_it.prev_row()!.row!.para());
                break;
            case PageIteratorLevel.RIL_TEXTLINE:
                do
                {
                    best_choice = res_it.word()!.best_choice;
                    if (best_choice != null)
                    {
                        mean_certainty += best_choice.certainty();
                        ++certainty_count;
                    }
                    res_it.forward();
                } while (res_it.row() == res_it.prev_row());
                break;
            case PageIteratorLevel.RIL_WORD:
                best_choice = res_it.word()!.best_choice;
                if (best_choice != null)
                {
                    mean_certainty = best_choice.certainty();
                    certainty_count = 1;
                }
                break;
            case PageIteratorLevel.RIL_SYMBOL:
                best_choice = res_it.word()!.best_choice;
                if (best_choice != null)
                {
                    mean_certainty = best_choice.certainty((uint)blob_index_);
                    certainty_count = 1;
                }
                break;
        }
        if (certainty_count > 0)
        {
            mean_certainty /= certainty_count;
            return Helpers.ClipToRange(100 + 5 * mean_certainty, 0.0f, 100.0f);
        }
        return 0.0f;
    }

    /// <summary>Mirrors LTRResultIterator::WordFontAttributes. Returns the font attributes of the current word. If iterating at a higher level object than words, eg textlines, then this will return the attributes of the first word in that textline. The return value is the font name; it is null if the font name is not known. The attributes can be set nevertheless: with the parameter lstm_font_attributes, bold, italic and underlined are estimated for words recognized by LSTM, which have no font name and the font_id -1. Other words are never underlined. Pointsize is returned in printers points (1/72 inch.)</summary>
    public string? WordFontAttributes(out bool is_bold, out bool is_italic, out bool is_underlined,
                                      out bool is_monospace, out bool is_serif, out bool is_smallcaps,
                                      out int pointsize, out int font_id)
    {
        string? result = null;
        FontInfo? font_info = null;
        is_bold = false;
        is_italic = false;
        is_underlined = false;
        is_monospace = false;
        is_serif = false;
        is_smallcaps = false;
        font_id = 0;

        if (it_.word() == null)
        {
            // Already at the end!
            pointsize = 0;
        }
        else
        {
            float row_height = it_.row()!.row!.x_height() + it_.row()!.row!.ascenders() -
                               it_.row()!.row!.descenders();
            // Convert from pixels to printers points.
            pointsize = scaled_yres_ > 0
                            ? (int)(row_height * PublicTypes.kPointsPerInch / scaled_yres_ + 0.5)
                            : 0;

            font_info = it_.word()!.fontinfo as FontInfo;
            if (font_info != null)
            {
                // Font information available. The font has no name if the attributes come from an estimation
                // instead of from a font classifier.
                font_id = font_info.universal_id;
                is_bold = font_info.is_bold();
                is_italic = font_info.is_italic();
                is_underlined = it_.word()!.underlined;
                is_monospace = font_info.is_fixed_pitch();
                is_serif = font_info.is_serif();
                result = font_info.name;
            }

            is_smallcaps = it_.word()!.small_caps;
        }

        if (font_info == null)
        {
            is_bold = false;
            is_italic = false;
            is_underlined = false;
            is_monospace = false;
            is_serif = false;
            is_smallcaps = false;
            font_id = -1;
        }

        return result;
    }

    /// <summary>Mirrors LTRResultIterator::WordRecognitionLanguage. Returns the name of the language used to recognize this word.</summary>
    public string? WordRecognitionLanguage()
    {
        if (it_.word() == null || it_.word()!.tesseract == null)
        {
            return null;
        }
        return ((Tesseract)it_.word()!.tesseract!).lang;
    }

    /// <summary>Mirrors LTRResultIterator::WordDirection. Return the overall directionality of this word.</summary>
    public StrongScriptDirection WordDirection()
    {
        if (it_.word() == null)
        {
            return StrongScriptDirection.DIR_NEUTRAL;
        }
        bool has_rtl = it_.word()!.AnyRtlCharsInWord();
        bool has_ltr = it_.word()!.AnyLtrCharsInWord();
        if (has_rtl && !has_ltr)
        {
            return StrongScriptDirection.DIR_RIGHT_TO_LEFT;
        }
        if (has_ltr && !has_rtl)
        {
            return StrongScriptDirection.DIR_LEFT_TO_RIGHT;
        }
        if (!has_ltr && !has_rtl)
        {
            return StrongScriptDirection.DIR_NEUTRAL;
        }
        return StrongScriptDirection.DIR_MIX;
    }

    /// <summary>Mirrors LTRResultIterator::WordIsFromDictionary. Returns true if the current word was found in a dictionary.</summary>
    public bool WordIsFromDictionary()
    {
        if (it_.word() == null || it_.word()!.best_choice == null)
        {
            return false; // Already at the end or no recognition results!
        }
        int permuter = it_.word()!.best_choice!.permuter();
        return permuter == (int)PermuterType.SYSTEM_DAWG_PERM || permuter == (int)PermuterType.FREQ_DAWG_PERM ||
               permuter == (int)PermuterType.USER_DAWG_PERM;
    }

    /// <summary>Mirrors LTRResultIterator::BlanksBeforeWord. Returns the number of blanks before the current word.</summary>
    public int BlanksBeforeWord()
    {
        if (it_.word() == null)
        {
            return 1;
        }
        return it_.word()!.word!.space();
    }

    /// <summary>Mirrors LTRResultIterator::WordIsNumeric. Returns true if the current word is numeric.</summary>
    public bool WordIsNumeric()
    {
        if (it_.word() == null || it_.word()!.best_choice == null)
        {
            return false; // Already at the end or no recognition results!
        }
        int permuter = it_.word()!.best_choice!.permuter();
        return permuter == (int)PermuterType.NUMBER_PERM;
    }

    /// <summary>Mirrors LTRResultIterator::HasBlamerInfo. Returns true if the word contains blamer information.</summary>
    public bool HasBlamerInfo()
    {
        return it_.word() != null && it_.word()!.blamer_bundle != null &&
               it_.word()!.blamer_bundle!.HasDebugInfo();
    }

    /// <summary>Mirrors LTRResultIterator::GetBlamerDebug. Returns the string with blamer information for this word. Assumes that the word's blamer_bundle is not null.</summary>
    public string GetBlamerDebug()
    {
        return it_.word()!.blamer_bundle!.debug();
    }

    /// <summary>Mirrors LTRResultIterator::GetBlamerMisadaptionDebug. Returns the string with misadaption information for this word. Assumes that the word's blamer_bundle is not null.</summary>
    public string GetBlamerMisadaptionDebug()
    {
        return it_.word()!.blamer_bundle!.misadaption_debug();
    }

    /// <summary>Mirrors LTRResultIterator::HasTruthString. Returns true if a truth string was recorded for the current word.</summary>
    public bool HasTruthString()
    {
        if (it_.word() == null)
        {
            return false; // Already at the end!
        }
        if (it_.word()!.blamer_bundle == null || it_.word()!.blamer_bundle!.NoTruth())
        {
            return false; // no truth information for this word
        }
        return true;
    }

    /// <summary>Mirrors LTRResultIterator::EquivalentToTruth. Returns true if the given string is equivalent to the truth string for the current word.</summary>
    public bool EquivalentToTruth(byte[] str)
    {
        if (!HasTruthString())
        {
            return false;
        }
        PageIterator.AssertHost(it_.word()!.uch_set != null, "it_->word()->uch_set != nullptr");
        var str_wd = new WERD_CHOICE(str, it_.word()!.uch_set!);
        return it_.word()!.blamer_bundle!.ChoiceIsCorrect(str_wd);
    }

    /// <summary>Mirrors LTRResultIterator::WordTruthUTF8Text. Returns the UTF-8 encoded truth string for the current word, or null.</summary>
    public byte[]? WordTruthUTF8Text()
    {
        if (!HasTruthString())
        {
            return null;
        }
        return (byte[])it_.word()!.blamer_bundle!.TruthString().Clone();
    }

    /// <summary>Mirrors LTRResultIterator::WordNormedUTF8Text. Returns the UTF-8 encoded normalized OCR string for the current word, or null.</summary>
    public byte[]? WordNormedUTF8Text()
    {
        if (it_.word() == null)
        {
            return null; // Already at the end!
        }
        WERD_CHOICE? best_choice = it_.word()!.best_choice;
        if (best_choice == null)
        {
            return null; // No recognition results available
        }
        var ocr_text = new List<byte>();
        UNICHARSET unicharset = it_.word()!.uch_set!;
        for (uint i = 0; i < best_choice.length(); ++i)
        {
            ocr_text.AddRange(unicharset.get_normed_unichar(best_choice.unichar_id(i)));
        }
        return ocr_text.ToArray();
    }

    /// <summary>Mirrors LTRResultIterator::WordLattice. Returns the serialized choice lattice; lattice_size gets the number of bytes in lattice data.</summary>
    public byte[]? WordLattice(out int lattice_size)
    {
        lattice_size = 0;
        if (it_.word() == null)
        {
            return null; // Already at the end!
        }
        if (it_.word()!.blamer_bundle == null)
        {
            return null;
        }
        lattice_size = it_.word()!.blamer_bundle!.lattice_size();
        return it_.word()!.blamer_bundle!.lattice_data();
    }

    /// <summary>Mirrors LTRResultIterator::SymbolIsSuperscript. Returns true if the current symbol is a superscript. If iterating at a higher level object than symbols, eg words, then this will return the attributes of the first symbol in that word.</summary>
    public bool SymbolIsSuperscript()
    {
        if (cblob_it_ == null && it_.word() != null && it_.word()!.best_choice != null)
        {
            return it_.word()!.best_choice!.BlobPosition((uint)blob_index_) == ScriptPos.SP_SUPERSCRIPT;
        }
        return false;
    }

    /// <summary>Mirrors LTRResultIterator::SymbolIsSubscript. Returns true if the current symbol is a subscript. If iterating at a higher level object than symbols, eg words, then this will return the attributes of the first symbol in that word.</summary>
    public bool SymbolIsSubscript()
    {
        if (cblob_it_ == null && it_.word() != null && it_.word()!.best_choice != null)
        {
            return it_.word()!.best_choice!.BlobPosition((uint)blob_index_) == ScriptPos.SP_SUBSCRIPT;
        }
        return false;
    }

    /// <summary>Mirrors LTRResultIterator::SymbolIsDropcap. Returns true if the current symbol is a dropcap. If iterating at a higher level object than symbols, eg words, then this will return the attributes of the first symbol in that word.</summary>
    public bool SymbolIsDropcap()
    {
        if (cblob_it_ == null && it_.word() != null && it_.word()!.best_choice != null)
        {
            return it_.word()!.best_choice!.BlobPosition((uint)blob_index_) == ScriptPos.SP_DROPCAP;
        }
        return false;
    }
}

/// <summary>Iterator over the alternatives of the current symbol (ltrresultiterator.h: ChoiceIterator).</summary>
public sealed class ChoiceIterator
{
    private readonly WERD_RES word_res_;
    private BLOB_CHOICE_IT? choice_it_;
    private List<(byte[] first, float second)>? LSTM_choices_ = null;
    private int LSTM_choice_it_; // The index into LSTM_choices_ (Count is end()).
    private readonly LTRResultIterator tstep_index_; // upstream: const int *tstep_index_ = &result_it.blob_index_
    private readonly double rating_coefficient_;
    private int blanks_before_word_;
    private readonly bool oemLSTM_;

    /// <summary>Mirrors ChoiceIterator::ChoiceIterator.</summary>
    public ChoiceIterator(LTRResultIterator result_it)
    {
        PageIterator.AssertHost(result_it.it_.word() != null, "result_it.it_->word() != nullptr");
        word_res_ = result_it.it_.word()!;
        var tesseract = (Tesseract)word_res_.tesseract!;
        oemLSTM_ = tesseract.AnyLSTMLang();
        // Is there legacy engine related trained data?
        bool oemLegacy = tesseract.AnyTessLang();
        // Is lstm_choice_mode activated?
        bool lstm_choice_mode = tesseract.lstm_choice_mode.Value != 0;
        rating_coefficient_ = tesseract.lstm_rating_coefficient.Value;
        blanks_before_word_ = result_it.BlanksBeforeWord();
        BLOB_CHOICE_LIST? choices = null;
        tstep_index_ = result_it;
        if (oemLSTM_ && word_res_.CTC_symbol_choices.Count != 0)
        {
            if (word_res_.CTC_symbol_choices[0].Count != 0 && !IsSpace(word_res_.CTC_symbol_choices[0][0].first))
            {
                blanks_before_word_ = 0;
            }
            uint index = (uint)tstep_index_.blob_index_;
            index += (uint)blanks_before_word_;
            if (index < word_res_.CTC_symbol_choices.Count)
            {
                LSTM_choices_ = word_res_.CTC_symbol_choices[(int)index];
                filterSpaces();
            }
        }
        if ((oemLegacy || !lstm_choice_mode) && word_res_.ratings != null)
        {
            choices = word_res_.GetBlobChoices(result_it.blob_index_);
        }
        if (choices != null && !choices.Empty())
        {
            choice_it_ = new BLOB_CHOICE_IT(choices);
            choice_it_.MarkCyclePt();
        }
        else
        {
            choice_it_ = null;
        }
        if (LSTM_choices_ != null && LSTM_choices_.Count != 0)
        {
            LSTM_choice_it_ = 0;
        }
    }

    // strcmp(text, " ") == 0
    private static bool IsSpace(byte[] text)
    {
        return text.Length == 1 && text[0] == (byte)' ';
    }

    /// <summary>Mirrors ChoiceIterator::Next. Moves to the next choice for the symbol and returns false if there are none left.</summary>
    public bool Next()
    {
        if (oemLSTM_ && LSTM_choices_ != null && LSTM_choices_.Count != 0)
        {
            if (LSTM_choice_it_ == LSTM_choices_.Count || LSTM_choice_it_ + 1 == LSTM_choices_.Count)
            {
                return false;
            }
            else
            {
                ++LSTM_choice_it_;
                return true;
            }
        }
        else
        {
            if (choice_it_ == null)
            {
                return false;
            }
            choice_it_.Forward();
            return !choice_it_.CycledList();
        }
    }

    /// <summary>Mirrors ChoiceIterator::GetUTF8Text. Returns the UTF-8 encoded text string for the current choice.</summary>
    public byte[]? GetUTF8Text()
    {
        if (oemLSTM_ && LSTM_choices_ != null && LSTM_choices_.Count != 0)
        {
            (byte[] first, float second) choice = LSTM_choices_[LSTM_choice_it_];
            return choice.first;
        }
        else
        {
            if (choice_it_ == null)
            {
                return null;
            }
            int id = choice_it_.Data().unichar_id();
            return word_res_.uch_set!.id_to_unichar_ext(id);
        }
    }

    /// <summary>Mirrors ChoiceIterator::Confidence. Returns the confidence of the current choice depending on the used language data. If only LSTM traineddata is used the value range is 0.0f - 1.0f. All choices for one symbol should roughly add up to 1.0f. If only traineddata of the legacy engine is used, the number should be interpreted as a percent probability. (0.0f-100.0f) In this case probabilities won't add up to 100. Each one stands on its own.</summary>
    public float Confidence()
    {
        float confidence;
        if (oemLSTM_ && LSTM_choices_ != null && LSTM_choices_.Count != 0)
        {
            (byte[] first, float second) choice = LSTM_choices_[LSTM_choice_it_];
            confidence = (float)(100 - rating_coefficient_ * choice.second);
        }
        else
        {
            if (choice_it_ == null)
            {
                return 0.0f;
            }
            confidence = 100 + 5 * choice_it_.Data().certainty();
        }
        return Helpers.ClipToRange(confidence, 0.0f, 100.0f);
    }

    /// <summary>Mirrors ChoiceIterator::Timesteps. Returns the set of timesteps which belong to the current symbol.</summary>
    public List<List<(byte[] first, float second)>>? Timesteps()
    {
        uint offset = (uint)tstep_index_.blob_index_ + (uint)blanks_before_word_;
        if (offset >= word_res_.segmented_timesteps.Count || !oemLSTM_)
        {
            return null;
        }
        return word_res_.segmented_timesteps[(int)offset];
    }

    // ltrresultiterator.cpp: ChoiceIterator::filterSpaces.
    private void filterSpaces()
    {
        if (LSTM_choices_!.Count == 0)
        {
            return;
        }
        int i = 0;
        while (i != LSTM_choices_.Count)
        {
            if (IsSpace(LSTM_choices_[i].first))
            {
                LSTM_choices_.RemoveAt(i);
            }
            else
            {
                ++i;
            }
        }
    }
}
