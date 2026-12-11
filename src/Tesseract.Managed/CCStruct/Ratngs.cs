// Port of Tesseract 5.5.5 src/ccstruct/ratngs.h and src/ccstruct/ratngs.cpp: PermuterType,
// ScriptPos and the free functions of the file (ScriptPosToString, FindMatchingChoice,
// EqualIgnoringCaseAndTerminalPunct). BLOB_CHOICE is in BLOB_CHOICE.cs, WERD_CHOICE in
// WERD_CHOICE.cs.
//
// Not ported: print_ratings_list (debug printing only).

using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.CCStruct;

/// <summary>Permuter codes used in WERD_CHOICEs, from ccstruct/ratngs.h.</summary>
internal enum PermuterType
{
    NO_PERM = 0, // 0
    PUNC_PERM = 1, // 1
    TOP_CHOICE_PERM = 2, // 2
    LOWER_CASE_PERM = 3, // 3
    UPPER_CASE_PERM = 4, // 4
    NGRAM_PERM = 5, // 5
    NUMBER_PERM = 6, // 6
    USER_PATTERN_PERM = 7, // 7
    SYSTEM_DAWG_PERM = 8, // 8
    DOC_DAWG_PERM = 9, // 9
    USER_DAWG_PERM = 10, // 10
    FREQ_DAWG_PERM = 11, // 11
    COMPOUND_PERM = 12, // 12

    NUM_PERMUTER_TYPES
}

/// <summary>ScriptPos tells whether a character is subscript, superscript or normal (ratngs.h).</summary>
internal enum ScriptPos
{
    SP_NORMAL,
    SP_SUBSCRIPT,
    SP_SUPERSCRIPT,
    SP_DROPCAP
}

/// <summary>The free functions of ratngs.h and ratngs.cpp.</summary>
internal static class Ratngs
{
    // ratngs.cpp: ScriptPosToString.
    internal static string ScriptPosToString(ScriptPos script_pos)
    {
        switch (script_pos)
        {
            case ScriptPos.SP_NORMAL:
                return "NORM";
            case ScriptPos.SP_SUBSCRIPT:
                return "SUB";
            case ScriptPos.SP_SUPERSCRIPT:
                return "SUPER";
            case ScriptPos.SP_DROPCAP:
                return "DROPC";
        }
        return "SP_UNKNOWN";
    }

    // ratngs.cpp: FindMatchingChoice. Helper to find the BLOB_CHOICE in the bc_list that matches
    // the given unichar_id, or null if there is no match.
    internal static BLOB_CHOICE? FindMatchingChoice(int char_id, BLOB_CHOICE_LIST bc_list)
    {
        // Find the corresponding best BLOB_CHOICE.
        var choice_it = new BLOB_CHOICE_IT(bc_list);
        for (choice_it.MarkCyclePt(); !choice_it.CycledList(); choice_it.Forward())
        {
            BLOB_CHOICE choice = choice_it.Data();
            if (choice.unichar_id() == char_id)
            {
                return choice;
            }
        }
        return null;
    }

    // ratngs.cpp: EqualIgnoringCaseAndTerminalPunct.
    internal static bool EqualIgnoringCaseAndTerminalPunct(WERD_CHOICE word1, WERD_CHOICE word2)
    {
        UNICHARSET uchset = word1.unicharset();
        if (!ReferenceEquals(word2.unicharset(), uchset))
        {
            return false;
        }
        word1.punct_stripped(out uint w1start, out uint w1end);
        word2.punct_stripped(out uint w2start, out uint w2end);
        if (w1end - w1start != w2end - w2start)
        {
            return false;
        }
        for (uint i = 0; i < w1end - w1start; i++)
        {
            if (uchset.to_lower(word1.unichar_id(w1start + i)) !=
                uchset.to_lower(word2.unichar_id(w2start + i)))
            {
                return false;
            }
        }
        return true;
    }
}
