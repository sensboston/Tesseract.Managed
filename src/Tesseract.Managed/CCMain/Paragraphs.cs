// Port of Tesseract 5.5.5 src/ccmain/paragraphs.h, paragraphs_internal.h and paragraphs.cpp:
// RowInfo, word-feature recognition, paragraph classification, row initialization, and paragraph
// assignment. Debug-only diagnostic dumps and messages are omitted.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.CCMain;

/// <summary>Lightweight paragraph analysis input (paragraphs.h: RowInfo).</summary>
internal sealed class RowInfo
{
    internal string text = string.Empty;
    internal bool ltr;
    internal bool has_leaders;
    internal bool has_drop_cap;
    internal int pix_ldistance;
    internal int pix_rdistance;
    internal float pix_xheight;
    internal int average_interword_space;
    internal int num_words;
    internal TBOX lword_box;
    internal TBOX rword_box;
    internal string lword_text = string.Empty;
    internal string rword_text = string.Empty;
    internal bool lword_indicates_list_item;
    internal bool lword_likely_starts_idea;
    internal bool lword_likely_ends_idea;
    internal bool rword_indicates_list_item;
    internal bool rword_likely_starts_idea;
    internal bool rword_likely_ends_idea;
}

/// <summary>Paragraph detection helpers (paragraphs.cpp).</summary>
internal static partial class Paragraphs
{
    // paragraphs.cpp: IsLatinLetter.
    private static bool IsLatinLetter(int ch)
    {
        return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z');
    }

    // paragraphs.cpp: SkipChars(const char*, const char*).
    private static int SkipChars(string word, int position, string toskip)
    {
        while (position < word.Length && toskip.IndexOf(word[position]) >= 0)
        {
            ++position;
        }
        return position;
    }

    // paragraphs.cpp: SkipChars(const char*, bool (*)(int)).
    private static int SkipChars(string word, int position, Func<int, bool> skip)
    {
        while (position < word.Length && skip(word[position]))
        {
            ++position;
        }
        return position;
    }

    // paragraphs.cpp: SkipOne.
    private static int SkipOne(string word, int position, string toskip)
    {
        if (position < word.Length && toskip.IndexOf(word[position]) >= 0)
        {
            return position + 1;
        }
        return position;
    }

    // paragraphs.cpp: LikelyListNumeral.
    private static bool LikelyListNumeral(string word)
    {
        const string kRomans = "ivxlmdIVXLMD";
        const string kDigits = "012345789";
        const string kOpen = "[{(";
        const string kSep = ":;-.,";
        const string kClose = "]})";

        int num_segments = 0;
        int position = 0;
        while (position < word.Length && num_segments < 3)
        {
            int numeral_start = SkipOne(word, SkipOne(word, position, kOpen), kOpen);
            int numeral_end = SkipChars(word, numeral_start, kRomans);
            if (numeral_end == numeral_start)
            {
                numeral_end = SkipChars(word, numeral_start, kDigits);
                if (numeral_end == numeral_start)
                {
                    numeral_end = SkipChars(word, numeral_start, IsLatinLetter);
                    if (numeral_end - numeral_start != 1)
                    {
                        break;
                    }
                }
            }

            ++num_segments;
            position = SkipChars(word, SkipChars(word, numeral_end, kClose), kSep);
            if (position == numeral_end)
            {
                break;
            }
        }
        return position == word.Length;
    }

    // paragraphs.cpp: LikelyListMark.
    private static bool LikelyListMark(string word)
    {
        const string kListMarks = "0Oo*.,+.";
        return word.Length == 1 && kListMarks.IndexOf(word[0]) >= 0;
    }

    // paragraphs.cpp: AsciiLikelyListItem.
    internal static bool AsciiLikelyListItem(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return LikelyListMark(word) || LikelyListNumeral(word);
    }

    // paragraphs.cpp: IsDigitLike.
    private static bool IsDigitLike(int ch)
    {
        return ch == 'o' || ch == 'O' || ch == 'l' || ch == 'I';
    }

    // paragraphs.cpp: IsOpeningPunct.
    private static bool IsOpeningPunct(int ch)
    {
        return ch == '\'' || ch == '"' || ch == '(' || ch == '{' || ch == '[';
    }

    // paragraphs.cpp: IsTerminalPunct.
    private static bool IsTerminalPunct(int ch)
    {
        return ch == ':' || ch == '\'' || ch == '"' || ch == '.' || ch == '?' || ch == '!' ||
               ch == ']' || ch == '}' || ch == ')';
    }

    // paragraphs.cpp: UnicodeFor.
    private static int UnicodeFor(UNICHARSET? unicharset, WERD_CHOICE? word, uint position)
    {
        if (unicharset == null || word == null || position > word.length())
        {
            return 0;
        }
        return new UNICHAR(unicharset.id_to_unichar(word.unichar_id(position)), -1).first_uni();
    }

    // paragraphs.cpp: UnicodeSpanSkipper.
    private sealed class UnicodeSpanSkipper
    {
        private readonly UNICHARSET unicharset_;
        private readonly WERD_CHOICE word_;
        private readonly uint wordlen_;

        // paragraphs.cpp: UnicodeSpanSkipper::UnicodeSpanSkipper.
        internal UnicodeSpanSkipper(UNICHARSET unicharset, WERD_CHOICE word)
        {
            unicharset_ = unicharset;
            word_ = word;
            wordlen_ = word.length();
        }

        // paragraphs.cpp: UnicodeSpanSkipper::SkipPunc.
        internal uint SkipPunc(uint position)
        {
            while (position < wordlen_ && unicharset_.get_ispunctuation(word_.unichar_id(position)))
            {
                ++position;
            }
            return position;
        }

        // paragraphs.cpp: UnicodeSpanSkipper::SkipDigits.
        internal uint SkipDigits(uint position)
        {
            while (position < wordlen_ &&
                   (unicharset_.get_isdigit(word_.unichar_id(position)) ||
                    IsDigitLike(UnicodeFor(unicharset_, word_, position))))
            {
                ++position;
            }
            return position;
        }

        // paragraphs.cpp: UnicodeSpanSkipper::SkipRomans.
        internal uint SkipRomans(uint position)
        {
            const string kRomans = "ivxlmdIVXLMD";
            while (position < wordlen_)
            {
                int ch = UnicodeFor(unicharset_, word_, position);
                if (ch >= 0xF0 || kRomans.IndexOf((char)ch) < 0)
                {
                    break;
                }
                ++position;
            }
            return position;
        }

        // paragraphs.cpp: UnicodeSpanSkipper::SkipAlpha.
        internal uint SkipAlpha(uint position)
        {
            while (position < wordlen_ && unicharset_.get_isalpha(word_.unichar_id(position)))
            {
                ++position;
            }
            return position;
        }
    }

    // paragraphs.cpp: LikelyListMarkUnicode.
    private static bool LikelyListMarkUnicode(int ch)
    {
        if (ch < 0x80)
        {
            return LikelyListMark(((char)ch).ToString());
        }
        switch (ch)
        {
            case 0x00B0:
            case 0x2022:
            case 0x25E6:
            case 0x00B7:
            case 0x25A1:
            case 0x25A0:
            case 0x25AA:
            case 0x2B1D:
            case 0x25BA:
            case 0x25CF:
            case 0x25CB:
                return true;
            default:
                return false;
        }
    }

    // paragraphs.cpp: UniLikelyListItem.
    internal static bool UniLikelyListItem(UNICHARSET unicharset, WERD_CHOICE word)
    {
        if (word.length() == 1 && LikelyListMarkUnicode(UnicodeFor(unicharset, word, 0)))
        {
            return true;
        }

        var skipper = new UnicodeSpanSkipper(unicharset, word);
        int num_segments = 0;
        uint position = 0;
        while (position < word.length() && num_segments < 3)
        {
            uint numeral_start = skipper.SkipPunc(position);
            if (numeral_start > position + 1)
            {
                break;
            }
            uint numeral_end = skipper.SkipRomans(numeral_start);
            if (numeral_end == numeral_start)
            {
                numeral_end = skipper.SkipDigits(numeral_start);
                if (numeral_end == numeral_start)
                {
                    numeral_end = skipper.SkipAlpha(numeral_start);
                    if (numeral_end - numeral_start != 1)
                    {
                        break;
                    }
                }
            }
            ++num_segments;
            position = skipper.SkipPunc(numeral_end);
            if (position == numeral_end)
            {
                break;
            }
        }
        return position == word.length();
    }

    // paragraphs.cpp: LeftWordAttributes.
    internal static void LeftWordAttributes(UNICHARSET? unicharset, WERD_CHOICE? word, string utf8,
                                            out bool is_list, out bool starts_idea, out bool ends_idea)
    {
        is_list = false;
        starts_idea = false;
        ends_idea = false;
        if (utf8.Length == 0 || (word != null && word.empty()))
        {
            ends_idea = true;
            return;
        }
        if (unicharset != null && word != null)
        {
            if (UniLikelyListItem(unicharset, word))
            {
                is_list = true;
                starts_idea = true;
                ends_idea = true;
            }
            if (unicharset.get_isupper(word.unichar_id(0)))
            {
                starts_idea = true;
            }
            if (unicharset.get_ispunctuation(word.unichar_id(0)))
            {
                starts_idea = true;
                ends_idea = true;
            }
        }
        else
        {
            if (AsciiLikelyListItem(utf8))
            {
                is_list = true;
                starts_idea = true;
            }
            int first = utf8[0];
            if (IsOpeningPunct(first) || (first >= 'A' && first <= 'Z'))
            {
                starts_idea = true;
            }
            if (IsTerminalPunct(first))
            {
                ends_idea = true;
            }
        }
    }

    // paragraphs.cpp: RightWordAttributes.
    internal static void RightWordAttributes(UNICHARSET? unicharset, WERD_CHOICE? word, string utf8,
                                             out bool is_list, out bool starts_idea, out bool ends_idea)
    {
        is_list = false;
        starts_idea = false;
        ends_idea = false;
        if (utf8.Length == 0 || (word != null && word.empty()))
        {
            ends_idea = true;
            return;
        }
        if (unicharset != null && word != null)
        {
            if (UniLikelyListItem(unicharset, word))
            {
                is_list = true;
                starts_idea = true;
            }
            int last = (int)word.unichar_id(word.length() - 1);
            if (unicharset.get_ispunctuation(last))
            {
                ends_idea = true;
            }
        }
        else
        {
            if (AsciiLikelyListItem(utf8))
            {
                is_list = true;
                starts_idea = true;
            }
            int last = utf8[utf8.Length - 1];
            if (IsOpeningPunct(last) || IsTerminalPunct(last))
            {
                ends_idea = true;
            }
        }
    }
}
