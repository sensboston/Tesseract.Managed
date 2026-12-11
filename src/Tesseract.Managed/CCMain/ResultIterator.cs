// Port of Tesseract 5.5.5 src/ccmain/resultiterator.cpp and include/tesseract/resultiterator.h:
// ResultIterator, the iterator over the recognition results of a page in reading order (right-to-left and
// left-to-right words and symbols, with the Unicode bidi marks).
//
// Not ported, and why:
// - The destructor and the delete calls: the managed objects are collected. The text of upstream is a char * to
//   delete[]; here it is a byte[] (the UTF-8 bytes) or null.
// - TESS_API (export attribute only).
//
// Notes on fidelity:
// - ResultIterator::GetUTF8Text and ResultIterator::BlanksBeforeWord hide the non-virtual methods of
//   LTRResultIterator (the C# modifier new); a call through an LTRResultIterator reference runs the base
//   method, as in C++.
// - The non-virtual calls of upstream (PageIterator::Next, PageIterator::IsAtBeginningOf, PageIterator::RestartRow,
//   LTRResultIterator::Begin) are PageIteratorNext, PageIteratorIsAtBeginningOf, PageIteratorRestartRow and
//   PageIteratorBegin of PageIterator.
// - The protected constructor ResultIterator(const LTRResultIterator &) is protected; StartOfParagraph makes
//   the iterator. The copy constructor is the implicit C++ one.
// - The switch of Next with its fall-through from RIL_SYMBOL to RIL_WORD is two steps (the symbol step sets
//   level to RIL_WORD, then the word step runs).
// - bidi_debug output goes to TessLog.TPrintf (silent unless a sink is installed); the %p of a row is a hash code.
// - std::pair<const char *, float> is a (byte[], float) tuple.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.CCMain;

/// <summary>Iterator over the results of recognition in reading order (resultiterator.h: ResultIterator).</summary>
public class ResultIterator : LTRResultIterator
{
    // resultiterator.cpp: kLRM, kRLM. The Unicode Left-to-Right Mark and Right-to-Left Mark in UTF-8.
    private static readonly byte[] kLRM = new byte[] { 0xE2, 0x80, 0x8E };
    private static readonly byte[] kRLM = new byte[] { 0xE2, 0x80, 0x8F };

    /// <summary>Mirrors ResultIterator::kMinorRunStart, kMinorRunEnd, kComplexWord.</summary>
    public const int kMinorRunStart = -1;
    /// <summary>Mirrors ResultIterator::kMinorRunEnd of upstream.</summary>
    public const int kMinorRunEnd = -2;
    /// <summary>Mirrors ResultIterator::kComplexWord of upstream.</summary>
    public const int kComplexWord = -3;

    // resultiterator.h: ResultIterator::current_paragraph_is_ltr_.
    private bool current_paragraph_is_ltr_;

    // resultiterator.h: ResultIterator::at_beginning_of_minor_run_.
    // Is the currently pointed-at character at the beginning of a minor-direction run?
    private bool at_beginning_of_minor_run_;

    // resultiterator.h: ResultIterator::in_minor_direction_.
    // Is the currently pointed-at character in a minor-direction sequence?
    private bool in_minor_direction_;

    // resultiterator.h: ResultIterator::preserve_interword_spaces_.
    // Should detected inter-word spaces be preserved, or "compressed" to a single space character (default
    // behavior).
    private bool preserve_interword_spaces_;

    /// <summary>Mirrors ResultIterator::ResultIterator(const LTRResultIterator &amp;). We presume the data associated with the given iterator will outlive us. NB: This does something that is non-obvious: it resets to the beginning of the paragraph instead of staying wherever resit might have pointed.</summary>
    protected ResultIterator(LTRResultIterator resit) : base(resit)
    {
        in_minor_direction_ = false;
        at_beginning_of_minor_run_ = false;
        preserve_interword_spaces_ = false;

        BoolParam? p = ParamUtils.FindParam<BoolParam>("preserve_interword_spaces",
                                                       tesseract_.Params.GlobalParams.BoolParams,
                                                       tesseract_.Params.MemberParams.BoolParams);
        if (p != null)
        {
            preserve_interword_spaces_ = p.Value;
        }

        current_paragraph_is_ltr_ = CurrentParagraphIsLtr();
        MoveToLogicalStartOfTextline();
    }

    /// <summary>Mirrors the implicit copy constructor of ResultIterator. ResultIterator is copy constructible! The default copy constructor works just fine for us.</summary>
    public ResultIterator(ResultIterator src) : base(src)
    {
        current_paragraph_is_ltr_ = src.current_paragraph_is_ltr_;
        at_beginning_of_minor_run_ = src.at_beginning_of_minor_run_;
        in_minor_direction_ = src.in_minor_direction_;
        preserve_interword_spaces_ = src.preserve_interword_spaces_;
    }

    /// <summary>Mirrors ResultIterator::StartOfParagraph.</summary>
    public static ResultIterator StartOfParagraph(LTRResultIterator resit)
    {
        return new ResultIterator(resit);
    }

    /// <summary>Mirrors ResultIterator::ParagraphIsLtr. Return whether the current paragraph's dominant reading direction is left-to-right (as opposed to right-to-left).</summary>
    public bool ParagraphIsLtr()
    {
        return current_paragraph_is_ltr_;
    }

    // resultiterator.cpp: ResultIterator::CurrentParagraphIsLtr.
    // Calculates the current paragraph's dominant writing direction. Typically, members should use
    // current_paragraph_ltr_ instead.
    private bool CurrentParagraphIsLtr()
    {
        if (it_.word() == null)
        {
            return true; // doesn't matter.
        }
        var it = new LTRResultIterator(this);
        if (!it.PageIteratorIsAtBeginningOf(PageIteratorLevel.RIL_PARA))
        {
            it.RestartParagraph();
        }
        // Try to figure out the ltr-ness of the paragraph. The rules below make more sense in the context of a
        // difficult paragraph example. Here we denote {ltr characters, RTL CHARACTERS}:
        //
        //   "don't go in there!" DAIS EH
        //   EHT OTNI DEPMUJ FELSMIH NEHT DNA
        //                  .GNIDLIUB GNINRUB
        //
        // On the first line, the left-most word is LTR and the rightmost word is RTL. Thus, we are better off
        // taking the majority direction for the whole paragraph contents. So instead of "the leftmost word is
        // LTR" indicating an LTR paragraph, we use a heuristic about what RTL paragraphs would not do:
        // Typically an RTL paragraph would *not* start with an LTR word. So our heuristics are as follows:
        //
        // (1) If the first text line has an RTL word in the left-most position it is RTL.
        // (2) If the first text line has an LTR word in the right-most position it is LTR.
        // (3) If neither of the above is true, take the majority count for the paragraph -- if there are more
        //     rtl words, it is RTL. If there are more LTR words, it's LTR.
        bool leftmost_rtl = it.WordDirection() == StrongScriptDirection.DIR_RIGHT_TO_LEFT;
        bool rightmost_ltr = it.WordDirection() == StrongScriptDirection.DIR_LEFT_TO_RIGHT;
        int num_ltr;
        int num_rtl;
        num_rtl = leftmost_rtl ? 1 : 0;
        num_ltr = (it.WordDirection() == StrongScriptDirection.DIR_LEFT_TO_RIGHT) ? 1 : 0;
        for (it.Next(PageIteratorLevel.RIL_WORD);
             !it.Empty(PageIteratorLevel.RIL_WORD) && !it.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE);
             it.Next(PageIteratorLevel.RIL_WORD))
        {
            StrongScriptDirection dir = it.WordDirection();
            rightmost_ltr = (dir == StrongScriptDirection.DIR_LEFT_TO_RIGHT);
            num_rtl += (dir == StrongScriptDirection.DIR_RIGHT_TO_LEFT) ? 1 : 0;
            num_ltr += rightmost_ltr ? 1 : 0;
        }
        if (leftmost_rtl)
        {
            return false;
        }
        if (rightmost_ltr)
        {
            return true;
        }
        // First line is ambiguous. Take statistics on the whole paragraph.
        if (!it.Empty(PageIteratorLevel.RIL_WORD) && !it.IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
        {
            do
            {
                StrongScriptDirection dir = it.WordDirection();
                num_rtl += (dir == StrongScriptDirection.DIR_RIGHT_TO_LEFT) ? 1 : 0;
                num_ltr += (dir == StrongScriptDirection.DIR_LEFT_TO_RIGHT) ? 1 : 0;
            } while (it.Next(PageIteratorLevel.RIL_WORD) && !it.IsAtBeginningOf(PageIteratorLevel.RIL_PARA));
        }
        return num_ltr >= num_rtl;
    }

    // resultiterator.cpp: ResultIterator::CalculateBlobOrder.
    // Given an iterator pointing at a word, returns the logical reading order of blob indices for the word.
    internal void CalculateBlobOrder(List<int> blob_indices)
    {
        bool context_is_ltr = current_paragraph_is_ltr_ ^ in_minor_direction_;
        blob_indices.Clear();
        if (Empty(PageIteratorLevel.RIL_WORD))
        {
            return;
        }
        if (context_is_ltr || it_.word()!.UnicharsInReadingOrder())
        {
            // Easy! just return the blobs in order;
            for (int i = 0; i < word_length_; i++)
            {
                blob_indices.Add(i);
            }
            return;
        }

        // The blobs are in left-to-right order, but the current reading context is right-to-left.
        const int U_LTR = (int)UNICHARSET.Direction.U_LEFT_TO_RIGHT;
        const int U_RTL = (int)UNICHARSET.Direction.U_RIGHT_TO_LEFT;
        const int U_EURO_NUM = (int)UNICHARSET.Direction.U_EUROPEAN_NUMBER;
        const int U_EURO_NUM_SEP = (int)UNICHARSET.Direction.U_EUROPEAN_NUMBER_SEPARATOR;
        const int U_EURO_NUM_TERM = (int)UNICHARSET.Direction.U_EUROPEAN_NUMBER_TERMINATOR;
        const int U_COMMON_NUM_SEP = (int)UNICHARSET.Direction.U_COMMON_NUMBER_SEPARATOR;
        const int U_OTHER_NEUTRAL = (int)UNICHARSET.Direction.U_OTHER_NEUTRAL;

        // Step 1: Scan for and mark European Number sequences
        //   [:ET:]*[:EN:]+(([:ES:]|[:CS:])?[:EN:]+)*[:ET:]*
        var letter_types = new List<int>(word_length_);
        for (int i = 0; i < word_length_; i++)
        {
            letter_types.Add((int)it_.word()!.SymbolDirection((uint)i));
        }
        // Convert a single separator sandwiched between two ENs into an EN.
        for (int i = 0; i + 2 < word_length_; i++)
        {
            if (letter_types[i] == U_EURO_NUM && letter_types[i + 2] == U_EURO_NUM &&
                (letter_types[i + 1] == U_EURO_NUM_SEP || letter_types[i + 1] == U_COMMON_NUM_SEP))
            {
                letter_types[i + 1] = U_EURO_NUM;
            }
        }
        // Scan for sequences of European Number Terminators around ENs and convert them to ENs.
        for (int i = 0; i < word_length_; i++)
        {
            if (letter_types[i] == U_EURO_NUM_TERM)
            {
                int j = i + 1;
                while (j < word_length_ && letter_types[j] == U_EURO_NUM_TERM)
                {
                    j++;
                }
                if (j < word_length_ && letter_types[j] == U_EURO_NUM)
                {
                    // The sequence [i..j] should be converted to all European Numbers.
                    for (int k = i; k < j; k++)
                    {
                        letter_types[k] = U_EURO_NUM;
                    }
                }
                j = i - 1;
                while (j > -1 && letter_types[j] == U_EURO_NUM_TERM)
                {
                    j--;
                }
                if (j > -1 && letter_types[j] == U_EURO_NUM)
                {
                    // The sequence [j..i] should be converted to all European Numbers.
                    for (int k = j; k <= i; k++)
                    {
                        letter_types[k] = U_EURO_NUM;
                    }
                }
            }
        }
        // Step 2: Convert all remaining types to either L or R.
        // Sequences ([:L:]|[:EN:])+ (([:CS:]|[:ON:])+ ([:L:]|[:EN:])+)* -> L.
        // All other are R.
        for (int i = 0; i < word_length_;)
        {
            int ti = letter_types[i];
            if (ti == U_LTR || ti == U_EURO_NUM)
            {
                // Left to right sequence; scan to the end of it.
                int last_good = i;
                for (int j = i + 1; j < word_length_; j++)
                {
                    int tj = letter_types[j];
                    if (tj == U_LTR || tj == U_EURO_NUM)
                    {
                        last_good = j;
                    }
                    else if (tj == U_COMMON_NUM_SEP || tj == U_OTHER_NEUTRAL)
                    {
                        // do nothing.
                    }
                    else
                    {
                        break;
                    }
                }
                // [i..last_good] is the L sequence
                for (int k = i; k <= last_good; k++)
                {
                    letter_types[k] = U_LTR;
                }
                i = last_good + 1;
            }
            else
            {
                letter_types[i] = U_RTL;
                i++;
            }
        }

        // At this point, letter_types is entirely U_LTR or U_RTL.
        for (int i = word_length_ - 1; i >= 0;)
        {
            if (letter_types[i] == U_RTL)
            {
                blob_indices.Add(i);
                i--;
            }
            else
            {
                // left to right sequence. scan to the beginning.
                int j = i - 1;
                for (; j >= 0 && letter_types[j] != U_RTL; j--)
                {
                } // pass
                // Now (j, i] is LTR
                for (int k = j + 1; k <= i; k++)
                {
                    blob_indices.Add(k);
                }
                i = j;
            }
        }
        AssertHost(blob_indices.Count == word_length_, "blob_indices->size() == static_cast<size_t>(word_length_)");
    }

    // resultiterator.cpp: PrintScriptDirs (static, file scope). Debug output of the word directions.
    private static void PrintScriptDirs(List<StrongScriptDirection> dirs)
    {
        var text = new StringBuilder();
        foreach (StrongScriptDirection dir in dirs)
        {
            switch (dir)
            {
                case StrongScriptDirection.DIR_NEUTRAL:
                    text.Append("N ");
                    break;
                case StrongScriptDirection.DIR_LEFT_TO_RIGHT:
                    text.Append("L ");
                    break;
                case StrongScriptDirection.DIR_RIGHT_TO_LEFT:
                    text.Append("R ");
                    break;
                case StrongScriptDirection.DIR_MIX:
                    text.Append("Z ");
                    break;
                default:
                    text.Append("? ");
                    break;
            }
        }
        text.Append('\n');
        TessLog.TPrintf(text.ToString());
    }

    // resultiterator.cpp: ResultIterator::CalculateTextlineOrder(bool, const LTRResultIterator &, vector<int> *).
    // Returns word indices as measured from resit->RestartRow() = index 0 for the reading order of words within
    // a textline given an iterator into the middle of the text line. In addition to non-negative word indices,
    // the following negative values may be inserted: kMinorRunStart (start of minor direction text),
    // kMinorRunEnd (end of minor direction text) and kComplexWord (the previous word contains both
    // left-to-right and right-to-left characters and was treated as neutral).
    private void CalculateTextlineOrder(bool paragraph_is_ltr, LTRResultIterator resit, List<int> word_indices)
    {
        var directions = new List<StrongScriptDirection>();
        CalculateTextlineOrder(paragraph_is_ltr, resit, directions, word_indices);
    }

    // resultiterator.cpp: ResultIterator::CalculateTextlineOrder(bool, const LTRResultIterator &,
    // vector<StrongScriptDirection> *, vector<int> *). Same as above, but the caller's ssd gets filled in if
    // ssd != nullptr.
    private void CalculateTextlineOrder(bool paragraph_is_ltr, LTRResultIterator resit,
                                        List<StrongScriptDirection>? dirs_arg, List<int> word_indices)
    {
        var dirs = new List<StrongScriptDirection>();
        List<StrongScriptDirection> directions;
        directions = (dirs_arg != null) ? dirs_arg : dirs;
        directions.Clear();

        // A LTRResultIterator goes strictly left-to-right word order.
        var ltr_it = new LTRResultIterator(resit);
        if (!ltr_it.PageIteratorIsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
        {
            ltr_it.RestartRow();
        }
        if (ltr_it.Empty(PageIteratorLevel.RIL_WORD))
        {
            return;
        }
        do
        {
            directions.Add(ltr_it.WordDirection());
        } while (ltr_it.Next(PageIteratorLevel.RIL_WORD) && !ltr_it.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE));

        word_indices.Clear();
        CalculateTextlineOrder(paragraph_is_ltr, directions, word_indices);
    }

    /// <summary>Mirrors ResultIterator::CalculateTextlineOrder(bool, const vector&lt;StrongScriptDirection&gt; &amp;, vector&lt;int&gt; *). Yields the reading order as a sequence of indices and (optional) meta-marks for a set of words (given left-to-right). The meta marks are passed as negative values: kMinorRunStart (start of minor direction text), kMinorRunEnd (end of minor direction text) and kComplexWord (the next indexed word contains both left-to-right and right-to-left characters and was treated as neutral).</summary>
    public static void CalculateTextlineOrder(bool paragraph_is_ltr, List<StrongScriptDirection> word_dirs,
                                              List<int> reading_order)
    {
        reading_order.Clear();
        if (word_dirs.Count == 0)
        {
            return;
        }

        // Take all of the runs of minor direction words and insert them in reverse order.
        int minor_direction;
        int major_direction;
        int major_step;
        int start;
        int end;
        if (paragraph_is_ltr)
        {
            start = 0;
            end = word_dirs.Count;
            major_step = 1;
            major_direction = (int)StrongScriptDirection.DIR_LEFT_TO_RIGHT;
            minor_direction = (int)StrongScriptDirection.DIR_RIGHT_TO_LEFT;
        }
        else
        {
            start = word_dirs.Count - 1;
            end = -1;
            major_step = -1;
            major_direction = (int)StrongScriptDirection.DIR_RIGHT_TO_LEFT;
            minor_direction = (int)StrongScriptDirection.DIR_LEFT_TO_RIGHT;
            // Special rule: if there are neutral words at the right most side of a line adjacent to a
            // left-to-right word in the middle of the line, we interpret the end of the line as a single LTR
            // sequence.
            if (word_dirs[start] == StrongScriptDirection.DIR_NEUTRAL)
            {
                int neutral_end = start;
                while (neutral_end > 0 && word_dirs[neutral_end] == StrongScriptDirection.DIR_NEUTRAL)
                {
                    neutral_end--;
                }
                if (neutral_end >= 0 && word_dirs[neutral_end] == StrongScriptDirection.DIR_LEFT_TO_RIGHT)
                {
                    // LTR followed by neutrals.
                    // Scan for the beginning of the minor left-to-right run.
                    int left = neutral_end;
                    for (int i = left; i >= 0 && word_dirs[i] != StrongScriptDirection.DIR_RIGHT_TO_LEFT; i--)
                    {
                        if (word_dirs[i] == StrongScriptDirection.DIR_LEFT_TO_RIGHT)
                        {
                            left = i;
                        }
                    }
                    reading_order.Add(kMinorRunStart);
                    for (int i = left; i < word_dirs.Count; i++)
                    {
                        reading_order.Add(i);
                        if (word_dirs[i] == StrongScriptDirection.DIR_MIX)
                        {
                            reading_order.Add(kComplexWord);
                        }
                    }
                    reading_order.Add(kMinorRunEnd);
                    start = left - 1;
                }
            }
        }
        for (int i = start; i != end;)
        {
            if ((int)word_dirs[i] == minor_direction)
            {
                int j = i;
                while (j != end && (int)word_dirs[j] != major_direction)
                {
                    j += major_step;
                }
                if (j == end)
                {
                    j -= major_step;
                }
                while (j != i && (int)word_dirs[j] != minor_direction)
                {
                    j -= major_step;
                }
                //  [j..i] is a minor direction run.
                reading_order.Add(kMinorRunStart);
                for (int k = j; k != i; k -= major_step)
                {
                    reading_order.Add(k);
                }
                reading_order.Add(i);
                reading_order.Add(kMinorRunEnd);
                i = j + major_step;
            }
            else
            {
                reading_order.Add(i);
                if (word_dirs[i] == StrongScriptDirection.DIR_MIX)
                {
                    reading_order.Add(kComplexWord);
                }
                i += major_step;
            }
        }
    }

    // resultiterator.cpp: ResultIterator::LTRWordIndex.
    // What is the index of the current word in a strict left-to-right reading of the row?
    private int LTRWordIndex()
    {
        int this_word_index = 0;
        var textline = new LTRResultIterator(this);
        textline.RestartRow();
        while (!textline.PositionedAtSameWord(it_))
        {
            this_word_index++;
            textline.Next(PageIteratorLevel.RIL_WORD);
        }
        return this_word_index;
    }

    // resultiterator.cpp: ResultIterator::MoveToLogicalStartOfWord.
    // Precondition: current_paragraph_is_ltr_ and in_minor_direction_ are set.
    private void MoveToLogicalStartOfWord()
    {
        if (word_length_ == 0)
        {
            BeginWord(0);
            return;
        }
        var blob_order = new List<int>();
        CalculateBlobOrder(blob_order);
        if (blob_order.Count == 0 || blob_order[0] == 0)
        {
            return;
        }
        BeginWord(blob_order[0]);
    }

    // resultiterator.cpp: ResultIterator::IsAtFinalSymbolOfWord.
    // Are we pointing at the final (reading order) symbol of the word?
    private bool IsAtFinalSymbolOfWord()
    {
        if (it_.word() == null)
        {
            return true;
        }
        var blob_order = new List<int>();
        CalculateBlobOrder(blob_order);
        return blob_order.Count == 0 || blob_order[blob_order.Count - 1] == blob_index_;
    }

    // resultiterator.cpp: ResultIterator::IsAtFirstSymbolOfWord.
    // Are we pointing at the first (reading order) symbol of the word?
    private bool IsAtFirstSymbolOfWord()
    {
        if (it_.word() == null)
        {
            return true;
        }
        var blob_order = new List<int>();
        CalculateBlobOrder(blob_order);
        return blob_order.Count == 0 || blob_order[0] == blob_index_;
    }

    // resultiterator.cpp: ResultIterator::AppendSuffixMarks.
    // Append any extra marks that should be appended to this word when printed. Mostly, these are Unicode BiDi
    // control characters.
    private void AppendSuffixMarks(List<byte> text)
    {
        if (it_.word() == null)
        {
            return;
        }
        bool reading_direction_is_ltr = current_paragraph_is_ltr_ ^ in_minor_direction_;
        // scan forward to see what meta-information the word ordering algorithm left us.
        // If this word is at the *end* of a minor run, insert the other direction's mark; else if this was a
        // complex word, insert the current reading order's mark.
        var textline_order = new List<int>();
        CalculateTextlineOrder(current_paragraph_is_ltr_, this, textline_order);
        int this_word_index = LTRWordIndex();
        int i = 0;
        foreach (int word_index in textline_order)
        {
            if (word_index == this_word_index)
            {
                break;
            }
            i++;
        }
        if (i == textline_order.Count)
        {
            return;
        }

        int last_non_word_mark = 0;
        for (i++; i < textline_order.Count && textline_order[i] < 0; i++)
        {
            last_non_word_mark = textline_order[i];
        }
        if (last_non_word_mark == kComplexWord)
        {
            text.AddRange(reading_direction_is_ltr ? kLRM : kRLM);
        }
        else if (last_non_word_mark == kMinorRunEnd)
        {
            if (current_paragraph_is_ltr_)
            {
                text.AddRange(kLRM);
            }
            else
            {
                text.AddRange(kRLM);
            }
        }
    }

    // resultiterator.cpp: ResultIterator::MoveToLogicalStartOfTextline.
    // Precondition: current_paragraph_is_ltr_ is set.
    private void MoveToLogicalStartOfTextline()
    {
        var word_indices = new List<int>();
        if (!PageIteratorIsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
        {
            RestartRow();
        }
        CalculateTextlineOrder(current_paragraph_is_ltr_, (LTRResultIterator)this, word_indices);
        int i = 0;
        for (; i < word_indices.Count && word_indices[i] < 0; i++)
        {
            if (word_indices[i] == kMinorRunStart)
            {
                in_minor_direction_ = true;
            }
            else if (word_indices[i] == kMinorRunEnd)
            {
                in_minor_direction_ = false;
            }
        }
        if (in_minor_direction_)
        {
            at_beginning_of_minor_run_ = true;
        }
        if (i >= word_indices.Count)
        {
            return;
        }
        int first_word_index = word_indices[i];
        for (int j = 0; j < first_word_index; j++)
        {
            PageIteratorNext(PageIteratorLevel.RIL_WORD);
        }
        MoveToLogicalStartOfWord();
    }

    /// <summary>Mirrors ResultIterator::Begin. Moves the iterator to point to the start of the page to begin an iteration.</summary>
    public override void Begin()
    {
        PageIteratorBegin();
        current_paragraph_is_ltr_ = CurrentParagraphIsLtr();
        in_minor_direction_ = false;
        at_beginning_of_minor_run_ = false;
        MoveToLogicalStartOfTextline();
    }

    /// <summary>Mirrors ResultIterator::Next. Moves to the start of the next object at the given level in the page hierarchy in the appropriate reading order and returns false if the end of the page was reached. NOTE that RIL_SYMBOL will skip non-text blocks, but all other PageIteratorLevel level values will visit each non-text block once.</summary>
    public override bool Next(PageIteratorLevel level)
    {
        if (it_.block() == null)
        {
            return false; // already at end!
        }
        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK: // explicit fall-through
            case PageIteratorLevel.RIL_PARA:  // explicit fall-through
            case PageIteratorLevel.RIL_TEXTLINE:
                if (!PageIteratorNext(level))
                {
                    return false;
                }
                if (PageIteratorIsAtBeginningOf(PageIteratorLevel.RIL_PARA))
                {
                    // if we've advanced to a new paragraph, recalculate current_paragraph_is_ltr_
                    current_paragraph_is_ltr_ = CurrentParagraphIsLtr();
                }
                in_minor_direction_ = false;
                MoveToLogicalStartOfTextline();
                return it_.block() != null;
            case PageIteratorLevel.RIL_SYMBOL:
            {
                var blob_order = new List<int>();
                CalculateBlobOrder(blob_order);
                int next_blob = 0;
                while (next_blob < blob_order.Count && blob_index_ != blob_order[next_blob])
                {
                    next_blob++;
                }
                next_blob++;
                if (next_blob < blob_order.Count)
                {
                    // we're in the same word; simply advance one blob.
                    BeginWord(blob_order[next_blob]);
                    at_beginning_of_minor_run_ = false;
                    return true;
                }
                level = PageIteratorLevel.RIL_WORD; // we've fallen through to the next word.
            }
            // Fall through.
            goto case PageIteratorLevel.RIL_WORD;
            case PageIteratorLevel.RIL_WORD: // explicit fall-through.
            {
                if (it_.word() == null)
                {
                    return Next(PageIteratorLevel.RIL_BLOCK);
                }
                var word_indices = new List<int>();
                int this_word_index = LTRWordIndex();
                CalculateTextlineOrder(current_paragraph_is_ltr_, this, word_indices);
                int final_real_index = word_indices.Count - 1;
                while (final_real_index > 0 && word_indices[final_real_index] < 0)
                {
                    final_real_index--;
                }
                for (int i = 0; i < final_real_index; i++)
                {
                    if (word_indices[i] == this_word_index)
                    {
                        int j = i + 1;
                        for (; j < final_real_index && word_indices[j] < 0; j++)
                        {
                            if (word_indices[j] == kMinorRunStart)
                            {
                                in_minor_direction_ = true;
                            }
                            if (word_indices[j] == kMinorRunEnd)
                            {
                                in_minor_direction_ = false;
                            }
                        }
                        at_beginning_of_minor_run_ = (word_indices[j - 1] == kMinorRunStart);
                        // awesome, we move to word_indices[j]
                        if (BidiDebug(3))
                        {
                            TessLog.TPrintf("Next(RIL_WORD): " + this_word_index + " -> " + word_indices[j] + "\n");
                        }
                        PageIteratorRestartRow();
                        for (int k = 0; k < word_indices[j]; k++)
                        {
                            PageIteratorNext(PageIteratorLevel.RIL_WORD);
                        }
                        MoveToLogicalStartOfWord();
                        return true;
                    }
                }
                if (BidiDebug(3))
                {
                    TessLog.TPrintf("Next(RIL_WORD): " + this_word_index + " -> EOL\n");
                }
                // we're going off the end of the text line.
                return Next(PageIteratorLevel.RIL_TEXTLINE);
            }
        }
        AssertHost(false, "false"); // shouldn't happen.
        return false;
    }

    /// <summary>Mirrors ResultIterator::IsAtBeginningOf. IsAtBeginningOf() returns whether we're at the logical beginning of the given level. (as opposed to ResultIterator's left-to-right top-to-bottom order). Otherwise, this acts the same as PageIterator::IsAtBeginningOf().</summary>
    public override bool IsAtBeginningOf(PageIteratorLevel level)
    {
        if (it_.block() == null)
        {
            return false; // Already at the end!
        }
        if (it_.word() == null)
        {
            return true; // In an image block.
        }
        if (level == PageIteratorLevel.RIL_SYMBOL)
        {
            return true; // Always at beginning of a symbol.
        }

        bool at_word_start = IsAtFirstSymbolOfWord();
        if (level == PageIteratorLevel.RIL_WORD)
        {
            return at_word_start;
        }

        var line_start = new ResultIterator(this);
        // move to the first word in the line...
        line_start.MoveToLogicalStartOfTextline();

        bool at_textline_start = at_word_start && line_start.it_.operator_eq(it_);
        if (level == PageIteratorLevel.RIL_TEXTLINE)
        {
            return at_textline_start;
        }

        // now we move to the left-most word...
        line_start.RestartRow();
        bool at_block_start = at_textline_start && line_start.it_.block() != line_start.it_.prev_block();
        if (level == PageIteratorLevel.RIL_BLOCK)
        {
            return at_block_start;
        }

        bool at_para_start =
            at_block_start || (at_textline_start && line_start.it_.row()!.row!.para() !=
                                                        line_start.it_.prev_row()!.row!.para());
        if (level == PageIteratorLevel.RIL_PARA)
        {
            return at_para_start;
        }

        AssertHost(false, "false"); // shouldn't happen.
        return false;
    }

    /// <summary>Mirrors ResultIterator::IsAtFinalElement. Implement PageIterator's IsAtFinalElement correctly in a BiDi context. For instance, IsAtFinalElement(RIL_PARA, RIL_WORD) returns whether we point at the last word in a paragraph. NOTE! This is an exact copy of PageIterator::IsAtFinalElement with the change that the variable next is now a ResultIterator instead of a PageIterator.</summary>
    public override bool IsAtFinalElement(PageIteratorLevel level, PageIteratorLevel element)
    {
        if (Empty(element))
        {
            return true; // Already at the end!
        }
        // The result is true if we step forward by element and find we are at the end of the page or at
        // beginning of *all* levels in: [level, element). When there is more than one level difference between
        // element and level, we could for instance move forward one symbol and still be at the first word on a
        // line, so we also have to be at the first symbol in a word.
        var next = new ResultIterator(this);
        next.Next(element);
        if (next.Empty(element))
        {
            return true; // Reached the end of the page.
        }
        while (element > level)
        {
            element = (PageIteratorLevel)((int)element - 1);
            if (!next.IsAtBeginningOf(element))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Mirrors ResultIterator::BlanksBeforeWord. Returns the number of blanks before the current word.</summary>
    public new int BlanksBeforeWord()
    {
        if (CurrentParagraphIsLtr())
        {
            return base.BlanksBeforeWord();
        }
        return IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE) ? 0 : 1;
    }

    /// <summary>Mirrors ResultIterator::GetUTF8Text. Returns the UTF-8 encoded text string for the current object at the given level, or null.</summary>
    public new byte[]? GetUTF8Text(PageIteratorLevel level)
    {
        if (it_.word() == null)
        {
            return null; // Already at the end!
        }
        var text = new List<byte>();
        switch (level)
        {
            case PageIteratorLevel.RIL_BLOCK:
            {
                var pp = new ResultIterator(this);
                do
                {
                    pp.AppendUTF8ParagraphText(text);
                } while (pp.Next(PageIteratorLevel.RIL_PARA) && pp.it_.block() == it_.block());
            }
            break;
            case PageIteratorLevel.RIL_PARA:
                AppendUTF8ParagraphText(text);
                break;
            case PageIteratorLevel.RIL_TEXTLINE:
            {
                var it = new ResultIterator(this);
                it.MoveToLogicalStartOfTextline();
                it.IterateAndAppendUTF8TextlineText(text);
            }
            break;
            case PageIteratorLevel.RIL_WORD:
                if (it_.word()!.best_choice == null)
                {
                    return null;
                }
                AppendUTF8WordText(text);
                break;
            case PageIteratorLevel.RIL_SYMBOL:
            {
                if (it_.word()!.best_choice == null)
                {
                    return null;
                }
                bool reading_direction_is_ltr = current_paragraph_is_ltr_ ^ in_minor_direction_;
                if (at_beginning_of_minor_run_)
                {
                    text.AddRange(reading_direction_is_ltr ? kLRM : kRLM);
                }
                byte[]? utf8 = it_.word()!.BestUTF8((uint)blob_index_, false);
                if (utf8 == null)
                {
                    return null;
                }
                text.AddRange(utf8);
                if (IsAtFinalSymbolOfWord())
                {
                    AppendSuffixMarks(text);
                }
            }
            break;
        }
        return text.ToArray();
    }

    /// <summary>Mirrors ResultIterator::GetRawLSTMTimesteps. Returns the LSTM choices for every LSTM timestep for the current word.</summary>
    public List<List<List<(byte[] first, float second)>>>? GetRawLSTMTimesteps()
    {
        if (it_.word() != null)
        {
            return it_.word()!.segmented_timesteps;
        }
        else
        {
            return null;
        }
    }

    /// <summary>Mirrors ResultIterator::GetBestLSTMSymbolChoices.</summary>
    public List<List<(byte[] first, float second)>>? GetBestLSTMSymbolChoices()
    {
        if (it_.word() != null)
        {
            return it_.word()!.CTC_symbol_choices;
        }
        else
        {
            return null;
        }
    }

    // resultiterator.cpp: ResultIterator::AppendUTF8WordText.
    // Appends the current word in reading order to the given buffer.
    private void AppendUTF8WordText(List<byte> text)
    {
        if (it_.word() == null)
        {
            return;
        }
        if (it_.word()!.best_choice == null)
        {
            return; // No recognition results available
        }
        bool reading_direction_is_ltr = current_paragraph_is_ltr_ ^ in_minor_direction_;
        if (at_beginning_of_minor_run_)
        {
            text.AddRange(reading_direction_is_ltr ? kLRM : kRLM);
        }

        var blob_order = new List<int>();
        CalculateBlobOrder(blob_order);
        foreach (int i in blob_order)
        {
            text.AddRange(it_.word()!.BestUTF8((uint)i, false)!);
        }
        AppendSuffixMarks(text);
    }

    // resultiterator.cpp: ResultIterator::IterateAndAppendUTF8TextlineText.
    // Appends the text of the current text line, *assuming this iterator is positioned at the beginning of the
    // text line*. This function updates the iterator to point to the first position past the text line. Each
    // textline is terminated in a single newline character. If the textline ends a paragraph, it gets a second
    // terminal newline.
    private void IterateAndAppendUTF8TextlineText(List<byte> text)
    {
        if (Empty(PageIteratorLevel.RIL_WORD))
        {
            Next(PageIteratorLevel.RIL_WORD);
            return;
        }
        if (BidiDebug(1))
        {
            var textline_order = new List<int>();
            var dirs = new List<StrongScriptDirection>();
            CalculateTextlineOrder(current_paragraph_is_ltr_, this, dirs, textline_order);
            TessLog.TPrintf("Strong Script dirs     [" + RuntimeHelpers.GetHashCode(it_.row()) + "/P=" +
                            (current_paragraph_is_ltr_ ? "ltr" : "rtl") + "]: ");
            PrintScriptDirs(dirs);
            TessLog.TPrintf("Logical textline order [" + RuntimeHelpers.GetHashCode(it_.row()) + "/P=" +
                            (current_paragraph_is_ltr_ ? "ltr" : "rtl") + "]: ");
            foreach (int i in textline_order)
            {
                TessLog.TPrintf(i + " ");
            }
            TessLog.TPrintf("\n");
        }

        int words_appended = 0;
        do
        {
            WERD_RES? word = it_.word();
            if (word == null || word.best_choice == null)
            {
                // Skip a word without recognition results. It gets neither text nor spaces.
                continue;
            }
            int numSpaces = preserve_interword_spaces_ ? word.word!.space() : (words_appended > 0 ? 1 : 0);
            for (int i = 0; i < numSpaces; ++i)
            {
                text.Add((byte)' ');
            }
            AppendUTF8WordText(text);
            words_appended++;
            if (BidiDebug(2))
            {
                TessLog.TPrintf("Num spaces=" + numSpaces + ", text=" + Encoding.UTF8.GetString(text.ToArray()) + "\n");
            }
        } while (Next(PageIteratorLevel.RIL_WORD) && !IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE));
        if (BidiDebug(1))
        {
            TessLog.TPrintf(words_appended + " words printed\n");
        }
        text.AddRange(line_separator_);
        // If we just finished a paragraph, add an extra newline.
        if (IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
        {
            text.AddRange(paragraph_separator_);
        }
    }

    // resultiterator.cpp: ResultIterator::AppendUTF8ParagraphText.
    // Appends the text of the current paragraph in reading order to the given buffer. Each textline is
    // terminated in a single newline character, and the paragraph gets an extra newline at the end.
    private void AppendUTF8ParagraphText(List<byte> text)
    {
        var it = new ResultIterator(this);
        it.RestartParagraph();
        it.MoveToLogicalStartOfTextline();
        if (it.Empty(PageIteratorLevel.RIL_WORD))
        {
            return;
        }
        do
        {
            it.IterateAndAppendUTF8TextlineText(text);
        } while (it.it_.block() != null && !it.IsAtBeginningOf(PageIteratorLevel.RIL_PARA));
    }

    // resultiterator.cpp: ResultIterator::BidiDebug.
    // Returns whether the bidi_debug flag is set to at least min_level.
    private bool BidiDebug(int min_level)
    {
        int debug_level = 1;
        IntParam? p = ParamUtils.FindParam<IntParam>("bidi_debug", tesseract_.Params.GlobalParams.IntParams,
                                                     tesseract_.Params.MemberParams.IntParams);
        if (p != null)
        {
            debug_level = p.Value;
        }
        return debug_level >= min_level;
    }
}

/// <summary>An iterator that gives access to Tesseract internals (mutableiterator.h: MutableIterator).</summary>
public sealed class MutableIterator : ResultIterator
{
    // mutableiterator.h: MutableIterator::MutableIterator.
    // See argument descriptions in ResultIterator().
    internal MutableIterator(PAGE_RES? page_res, Tesseract tesseract, int scale, int scaled_yres, int rect_left,
                             int rect_top, int rect_width, int rect_height)
        : base(new LTRResultIterator(page_res, tesseract, scale, scaled_yres, rect_left, rect_top, rect_width,
                                     rect_height))
    {
    }

    // mutableiterator.h: MutableIterator::MutableIterator(const MutableIterator&).
    internal MutableIterator(MutableIterator source)
        : base(source)
    {
    }

    // mutableiterator.h: MutableIterator::PageResIt.
    // Return access to Tesseract internals.
    internal PAGE_RES_IT PageResIt()
    {
        return it_;
    }
}
