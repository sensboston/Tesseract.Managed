// Port of Tesseract 5.5.5 src/ccmain/paragraphs.cpp: InitializeRowInfo and the MutableIterator detector.
// Paragraph debug output is omitted. Row extraction, paragraph hypotheses, and row assignment are retained.

using System;
using System.Collections.Generic;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ParagraphModel = Tesseract.CCStruct.ParagraphModel;
using PARA_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.PARA>;

namespace Tesseract.CCMain;

internal static partial class Paragraphs
{
    // paragraphs.cpp: InitializeTextAndBoxesPreRecognition.
    private static void InitializeTextAndBoxesPreRecognition(MutableIterator iterator, RowInfo info)
    {
        var fake_text = new StringBuilder();
        var page_iterator = new PageIterator(iterator);
        if (!page_iterator.Empty(PageIteratorLevel.RIL_WORD))
        {
            bool first_word = true;
            do
            {
                fake_text.Append('x');
                if (first_word)
                {
                    info.lword_text += "x";
                }
                info.rword_text += "x";
                if (page_iterator.IsAtFinalElement(PageIteratorLevel.RIL_WORD, PageIteratorLevel.RIL_SYMBOL) &&
                    !page_iterator.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_SYMBOL))
                {
                    fake_text.Append(' ');
                    info.rword_text = string.Empty;
                    first_word = false;
                }
            } while (!page_iterator.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_SYMBOL) &&
                     page_iterator.Next(PageIteratorLevel.RIL_SYMBOL));
        }
        if (fake_text.Length == 0)
        {
            return;
        }
        int left_spaces = info.pix_ldistance / info.average_interword_space;
        for (int i = 0; i < left_spaces; ++i)
        {
            info.text += ' ';
        }
        info.text += fake_text.ToString();

        PAGE_RES_IT page_res_it = new PAGE_RES_IT(iterator.PageResIt());
        WERD_RES? word_res = page_res_it.restart_row();
        ROW_RES? current_row = page_res_it.row();
        WERD_RES? left_word = null;
        WERD_RES? right_word = null;
        info.num_words = 0;
        do
        {
            if (word_res != null)
            {
                if (left_word == null)
                {
                    left_word = word_res;
                }
                if (!ReferenceEquals(right_word, word_res))
                {
                    ++info.num_words;
                }
                right_word = word_res;
            }
            word_res = page_res_it.forward();
        } while (ReferenceEquals(page_res_it.row(), current_row));
        if (left_word != null)
        {
            info.lword_box = left_word.word!.bounding_box();
        }
        if (right_word != null)
        {
            info.rword_box = right_word.word!.bounding_box();
        }
    }

    // paragraphs.cpp: InitializeRowInfo.
    private static void InitializeRowInfo(bool after_recognition, MutableIterator iterator, RowInfo info)
    {
        ROW_RES? row_result = iterator.PageResIt().row();
        if (row_result?.row != null)
        {
            ROW row = row_result.row;
            info.pix_ldistance = row.lmargin();
            info.pix_rdistance = row.rmargin();
            info.average_interword_space = row.space() > 0
                ? row.space()
                : System.Math.Max((int)row.x_height(), 1);
            info.pix_xheight = row.x_height();
            info.has_leaders = false;
            info.has_drop_cap = row.has_drop_cap();
            info.ltr = true;
        }
        else
        {
            info.pix_ldistance = 0;
            info.pix_rdistance = 0;
            info.average_interword_space = 1;
            info.pix_xheight = 1.0f;
            info.has_leaders = false;
            info.has_drop_cap = false;
            info.ltr = true;
        }
        info.num_words = 0;
        info.lword_indicates_list_item = false;
        info.lword_likely_starts_idea = false;
        info.lword_likely_ends_idea = false;
        info.rword_indicates_list_item = false;
        info.rword_likely_starts_idea = false;
        info.rword_likely_ends_idea = false;
        info.has_leaders = false;
        info.ltr = true;
        if (!after_recognition)
        {
            InitializeTextAndBoxesPreRecognition(iterator, info);
            return;
        }
        info.text = string.Empty;
        byte[]? text = iterator.GetUTF8Text(PageIteratorLevel.RIL_TEXTLINE);
        if (text == null)
        {
            return;
        }
        int text_length = Array.IndexOf(text, (byte)0);
        if (text_length < 0)
        {
            text_length = text.Length;
        }
        int trailing_whitespace_index = text_length;
        while (trailing_whitespace_index > 0 && IsAsciiWhitespace(text[trailing_whitespace_index - 1]))
        {
            --trailing_whitespace_index;
        }
        if (trailing_whitespace_index > 0)
        {
            int left_spaces = info.pix_ldistance / info.average_interword_space;
            for (int i = 0; i < left_spaces; ++i)
            {
                info.text += ' ';
            }
            info.text += Encoding.UTF8.GetString(text, 0, trailing_whitespace_index);
        }
        if (info.text.Length == 0)
        {
            return;
        }

        var page_res_it = new PAGE_RES_IT(iterator.PageResIt());
        var words = new List<WERD_RES>();
        WERD_RES? current_word = page_res_it.restart_row();
        ROW_RES? current_row = page_res_it.row();
        int num_leaders = 0;
        int left_to_right = 0;
        int right_to_left = 0;
        do
        {
            if (current_word?.best_choice != null && current_word.best_choice.unichar_string().Length > 0)
            {
                words.Add(current_word);
                left_to_right += current_word.AnyLtrCharsInWord() ? 1 : 0;
                right_to_left += current_word.AnyRtlCharsInWord() ? 1 : 0;
                if (current_word.word != null && current_word.word.flag(WERD_FLAGS.W_REP_CHAR))
                {
                    ++num_leaders;
                }
            }
            current_word = page_res_it.forward();
        } while (ReferenceEquals(page_res_it.row(), current_row));
        info.ltr = left_to_right >= right_to_left;
        info.has_leaders = num_leaders > 3;
        info.num_words = words.Count;
        if (words.Count != 0)
        {
            WERD_RES left_word = words[0];
            WERD_RES right_word = words[words.Count - 1];
            info.lword_text = DecodeCString(left_word.best_choice!.unichar_string());
            info.rword_text = DecodeCString(right_word.best_choice!.unichar_string());
            info.lword_box = left_word.word!.bounding_box();
            info.rword_box = right_word.word!.bounding_box();
            LeftWordAttributes(left_word.uch_set, left_word.best_choice, info.lword_text,
                out info.lword_indicates_list_item, out info.lword_likely_starts_idea,
                out info.lword_likely_ends_idea);
            RightWordAttributes(right_word.uch_set, right_word.best_choice, info.rword_text,
                out info.rword_indicates_list_item, out info.rword_likely_starts_idea,
                out info.rword_likely_ends_idea);
        }
    }

    // paragraphs.cpp: ASCII isspace check used by InitializeRowInfo.
    private static bool IsAsciiWhitespace(byte value)
    {
        return value == 0x20 || (value >= 0x09 && value <= 0x0D);
    }

    // paragraphs.cpp: std::string construction from WERD_CHOICE::unichar_string().c_str().
    private static string DecodeCString(byte[] value)
    {
        int length = Array.IndexOf(value, (byte)0);
        if (length < 0)
        {
            length = value.Length;
        }
        return Encoding.UTF8.GetString(value, 0, length);
    }

    // paragraphs.cpp: DetectParagraphs(int, bool, const MutableIterator*, vector<ParagraphModel*>*).
    internal static void DetectParagraphs(int debug_level, bool after_text_recognition,
                                         MutableIterator block_start, List<ParagraphModel> models)
    {
        if (block_start.Empty(PageIteratorLevel.RIL_TEXTLINE))
        {
            return;
        }
        BLOCK? block = block_start.PageResIt().block()?.block;
        if (block == null)
        {
            return;
        }
        block.para_list().Clear();
        bool image_block = block.pdblk.poly_block() != null && !block.pdblk.poly_block()!.IsText();
        var row = new MutableIterator(block_start);
        if (row.Empty(PageIteratorLevel.RIL_TEXTLINE))
        {
            return;
        }
        var row_infos = new List<RowInfo>();
        do
        {
            ROW_RES? row_result = row.PageResIt().row();
            if (row_result?.row != null)
            {
                row_result.row.set_para(null);
                var info = new RowInfo();
                InitializeRowInfo(after_text_recognition, row, info);
                row_infos.Add(info);
            }
        } while (!row.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_TEXTLINE) &&
                 row.Next(PageIteratorLevel.RIL_TEXTLINE));

        if (row_infos.Count != 0)
        {
            int min_left = row_infos[0].pix_ldistance;
            int min_right = row_infos[0].pix_rdistance;
            for (int i = 1; i < row_infos.Count; ++i)
            {
                if (row_infos[i].pix_ldistance < min_left)
                {
                    min_left = row_infos[i].pix_ldistance;
                }
                if (row_infos[i].pix_rdistance < min_right)
                {
                    min_right = row_infos[i].pix_rdistance;
                }
            }
            if (min_left > 0 || min_right > 0)
            {
                foreach (RowInfo row_info in row_infos)
                {
                    row_info.pix_ldistance -= min_left;
                    row_info.pix_rdistance -= min_right;
                }
            }
        }

        var row_owners = new List<PARA?>();
        if (image_block)
        {
            for (int i = 0; i < row_infos.Count; ++i)
            {
                row_owners.Add(null);
            }
        }
        if (!image_block)
        {
            DetectParagraphs(debug_level, row_infos, row_owners, block.para_list(), models);
        }
        else
        {
            CanonicalizeDetectionResults(row_owners, block.para_list());
        }
        row = new MutableIterator(block_start);
        foreach (PARA? row_owner in row_owners)
        {
            while (row.PageResIt().row() == null)
            {
                row.Next(PageIteratorLevel.RIL_TEXTLINE);
            }
            row.PageResIt().row()!.row!.set_para(row_owner);
            row.Next(PageIteratorLevel.RIL_TEXTLINE);
        }
    }
}
