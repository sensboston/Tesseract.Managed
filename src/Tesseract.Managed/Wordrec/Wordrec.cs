// Port of Tesseract 5.5.5 src/wordrec/wordrec.h, wordrec.cpp and the part of wordrec/tface.cpp
// that the LSTM build compiles (program_editup, end_recog, program_editdown, dict_word): a shell
// with two parameters and the previous word.
//
// Not ported: everything in wordrec.h and tface.cpp under #ifndef DISABLED_LEGACY_ENGINE (the
// chopper, the segmentation search, the language model, pass1/pass2 set-up, cc_recog,
// call_matcher and their parameters). The classification and seam budgets of the legacy
// engine (ResetSeamEvalsBudget and the like) are legacy only too.
//
// Notes on fidelity:
// - One class instead of Wordrec/Classify/Tesseract; this file
//   is the Wordrec part of the partial class Tesseract.
// - Wordrec::prev_word_best_choice_ is a WERD_CHOICE*; PAGE_RES keeps its address, so it is a
//   StrongBox here (PAGE_RES.prev_word_best_choice).

using System.Runtime.CompilerServices;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // wordrec.cpp: the member parameters of Wordrec::Wordrec.
    internal BoolParam wordrec_debug_blamer = null!;
    internal BoolParam wordrec_run_blamer = null!;

    // wordrec.h: Wordrec::prev_word_best_choice_. The best choice of the previous word, used by
    // the language model; the pages keep the address (PAGE_RES::prev_word_best_choice).
    internal readonly StrongBox<WERD_CHOICE?> prev_word_best_choice_ = new StrongBox<WERD_CHOICE?>(null);

    // wordrec.cpp: Wordrec::Wordrec.
    private void InitWordrec(ParamsVectors m)
    {
        wordrec_debug_blamer = ParamsLookup.FindBool(m, "wordrec_debug_blamer");
        wordrec_run_blamer = ParamsLookup.FindBool(m, "wordrec_run_blamer");
        prev_word_best_choice_.Value = null;
    }

    // tface.cpp: Wordrec::program_editup.
    // Initialize all the things in the program that need to be initialized. In the LSTM build
    // only the image file name is set: the classifier and the dictionary of the legacy engine
    // are not loaded (the LSTM recognizer loads its own dictionary).
    internal bool program_editup(string textbase, TessdataManager? init_classifier, TessdataManager? init_dict)
    {
        if (textbase.Length != 0)
        {
            imagefile = textbase;
            dict_.ImageFile = imagefile;
        }
        return true;
    }

    // tface.cpp: Wordrec::end_recog.
    internal int end_recog()
    {
        program_editdown();
        return 0;
    }

    // tface.cpp: Wordrec::program_editdown.
    // This function holds any necessary post processing for the Wise Owl program.
    internal void program_editdown()
    {
        getDict().End();
    }

    // tface.cpp: Wordrec::dict_word.
    // Test the dictionaries, returning NO_PERM (0) if not found, or one of the PermuterType
    // values if found, according to the dictionary.
    internal int dict_word(WERD_CHOICE word)
    {
        return getDict().valid_word(word);
    }
}
