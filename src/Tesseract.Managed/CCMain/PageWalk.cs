// Port of Tesseract 5.5.5 src/ccmain/pagewalk.cpp: Tesseract::process_selected_words.
//
// Not ported: nothing. The LSTM recognition path does not call it (only the interactive editor does);
// it is here because the file is small and part of the milestone.
//
// Notes on fidelity:
// - The member function pointer word_processor is a delegate over the Tesseract and the iterator.

using System;
using Tesseract.CCStruct;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // pagewalk.cpp: Tesseract::process_selected_words.
    // Walk the current block list applying the specified word processor function to each word that
    // overlaps the selection_box.
    internal void process_selected_words(PAGE_RES page_res, // blocks to check
                                         TBOX selection_box, Func<Tesseract, PAGE_RES_IT, bool> word_processor)
    {
        for (PAGE_RES_IT page_res_it = new PAGE_RES_IT(page_res); page_res_it.word() != null; page_res_it.forward())
        {
            WERD word = page_res_it.word()!.word!;
            if (word.bounding_box().overlap(selection_box))
            {
                if (!word_processor(this, page_res_it))
                {
                    return;
                }
            }
        }
    }
}
