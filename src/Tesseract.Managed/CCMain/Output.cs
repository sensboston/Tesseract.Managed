// Port of Tesseract 5.5.5 (tag 5.5.5, commit 4292f689) src/ccmain/output.cpp and src/ccmain/output.h, the functions
// that are self-contained and do not belong to the legacy output path: determine_newline_type,
// Tesseract::get_rep_char, Tesseract::count_alphas, Tesseract::count_alphanums and
// Tesseract::acceptable_number_string.
//
// Not ported, and why:
// - Tesseract::output_pass and Tesseract::write_results: their only caller is the "write results pass" of
//   Tesseract::recog_all_words, which is inside #ifndef DISABLED_LEGACY_ENGINE (control.cpp). output.cpp itself is
//   compiled in the LSTM build, but nothing in it runs when the engine is the LSTM engine. write_results also needs
//   set_unlv_suspects, check_debug_pt and dict_word (debug only), and the parameters unlv_tilde_crunching,
//   tessedit_write_rep_codes, tessedit_zero_rejection and tessedit_zero_kelvin_rejection of the legacy output.
// - Tesseract::set_unlv_suspects: its only caller is TessBaseAPI::GetUNLVText (and write_results), and GetUNLVText is
//   not ported. It also needs safe_dict_word (reject.cpp) and acceptable_word_string (control.cpp)
//   that are not ported. The counting and number functions above are what it calls inside output.cpp; they are
//   ported with it in mind and tested against the native functions.
// - The commented-out tprintf in determine_newline_type.
//
// Notes on fidelity:
// - determine_newline_type keeps the 16-bit variables end_gap and width of upstream, so a block that is wider than
//   32767 pixels wraps in the same way.
// - The C strings of acceptable_number_string are byte spans. The byte after the end of a span reads as the terminating
//   NUL, the same as the end of a C string, and lengths is read in the same positions as upstream (including the
//   positions beyond the last character).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.CCMain;

/// <summary>The free function of output.cpp and output.h.</summary>
internal static class Output
{
    // output.cpp: CTRL_NEWLINE ('\012'): newline.
    internal const char CTRL_NEWLINE = '\n';

    // output.cpp: CTRL_HARDLINE ('\015'): cr.
    internal const char CTRL_HARDLINE = '\r';

    // output.cpp: determine_newline_type.
    // Find whether we have a wrapping or hard newline. Return false (0) if not at end of line.
    internal static char determine_newline_type(WERD word,        // word to do
                                                BLOCK block,      // current block
                                                WERD? next_word,  // next word
                                                BLOCK? next_block) // block of next word
    {
        short end_gap;  // to right edge
        short width;    // of next word
        TBOX word_box;  // bounding
        TBOX next_box;  // next word
        TBOX block_box; // block bounding

        if (!word.flag(WERD_FLAGS.W_EOL))
        {
            return '\0'; // not end of line
        }
        if (next_word == null || next_block == null || !ReferenceEquals(block, next_block))
        {
            return CTRL_NEWLINE;
        }
        if (next_word.space() > 0)
        {
            return CTRL_HARDLINE; // it is tabbed
        }
        word_box = word.bounding_box();
        next_box = next_word.bounding_box();
        block_box = block.pdblk.bounding_box();
        // gap to eol
        end_gap = unchecked((short)(block_box.right() - word_box.right()));
        end_gap = unchecked((short)(end_gap - (int)block.space()));
        width = unchecked((short)(next_box.right() - next_box.left()));
        return end_gap > width ? CTRL_HARDLINE : CTRL_NEWLINE;
    }
}

internal sealed partial class Tesseract
{
    // tesseractclass.cpp: STRING_MEMBER unrecognised_char. Output char for unidentified blobs.
    internal StringParam unrecognised_char = null!;

    // output.cpp: Tesseract::get_rep_char.
    // Return the first accepted character from the repetition string. This is the character which is repeated - as
    // determined earlier by fix_rep_char().
    internal int get_rep_char(WERD_RES word) // what char is repeated?
    {
        uint i;
        for (i = 0; i < word.reject_map.length() && word.reject_map[i].rejected(); ++i)
        {
        }

        if (i < word.reject_map.length() && word.best_choice != null)
        {
            return word.best_choice.unichar_id(i);
        }
        else
        {
            return word.uch_set!.unichar_to_id(unrecognised_char.Value);
        }
    }

    // output.cpp: Tesseract::count_alphas.
    internal short count_alphas(WERD_CHOICE word)
    {
        int count = 0;
        for (uint i = 0; i < word.length(); ++i)
        {
            if (word.unicharset()!.get_isalpha(word.unichar_id(i)))
            {
                count++;
            }
        }
        return unchecked((short)count);
    }

    // output.cpp: Tesseract::count_alphanums.
    internal short count_alphanums(WERD_CHOICE word)
    {
        int count = 0;
        for (uint i = 0; i < word.length(); ++i)
        {
            if (word.unicharset()!.get_isalpha(word.unichar_id(i)) ||
                word.unicharset()!.get_isdigit(word.unichar_id(i)))
            {
                count++;
            }
        }
        return unchecked((short)count);
    }

    // The byte of a C string at the index; the end of the span is the terminating NUL.
    private static byte CharAt(ReadOnlySpan<byte> text, int index)
    {
        return index < text.Length ? text[index] : (byte)0;
    }

    // output.cpp: Tesseract::acceptable_number_string.
    // s is the UTF-8 text of a word and lengths the length of each of its characters, as unichar_string() and
    // unichar_lengths() of a WERD_CHOICE give them.
    internal bool acceptable_number_string(ReadOnlySpan<byte> s, ReadOnlySpan<byte> lengths)
    {
        bool prev_digit = false;
        int si = 0;
        int li = 0;

        if (CharAt(lengths, li) == 1 && CharAt(s, si) == (byte)'(')
        {
            si++;
        }

        if (CharAt(lengths, li) == 1 &&
            (CharAt(s, si) == (byte)'$' || CharAt(s, si) == (byte)'.' || CharAt(s, si) == (byte)'+' ||
             CharAt(s, si) == (byte)'-'))
        {
            si++;
        }

        for (; CharAt(s, si) != 0; si += CharAt(lengths, li++))
        {
            if (unicharset.get_isdigit(s.Slice(si), CharAt(lengths, li)))
            {
                prev_digit = true;
            }
            else if (prev_digit && (CharAt(lengths, li) == 1 &&
                                    (CharAt(s, si) == (byte)'.' || CharAt(s, si) == (byte)',' ||
                                     CharAt(s, si) == (byte)'-')))
            {
                prev_digit = false;
            }
            else if (prev_digit && CharAt(lengths, li) == 1 && CharAt(s, si + CharAt(lengths, li)) == 0 &&
                     (CharAt(s, si) == (byte)'%' || CharAt(s, si) == (byte)')'))
            {
                return true;
            }
            else if (prev_digit && CharAt(lengths, li) == 1 && CharAt(s, si) == (byte)'%' &&
                     (CharAt(lengths, li + 1) == 1 && CharAt(s, si + CharAt(lengths, li)) == (byte)')') &&
                     CharAt(s, si + CharAt(lengths, li) + CharAt(lengths, li + 1)) == 0)
            {
                return true;
            }
            else
            {
                return false;
            }
        }
        return true;
    }
}
