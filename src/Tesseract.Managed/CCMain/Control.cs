// Port of Tesseract 5.5.5 src/ccmain/control.cpp, the part that the LSTM build (DISABLED_LEGACY_ENGINE)
// compiles and the recognition of pass 1 runs: recog_all_words (pass 1 and what follows it without the
// legacy passes), SetupAllWordsPassN, SetupWordPassN, ProcessTargetWord, RecogAllWordsPassN,
// classify_word_and_language (with RetryWithLanguage, SelectBestWords, EvaluateWordSpan, WordGap,
// WordsAcceptable), classify_word_pass1 (the LSTM branch) and fix_rep_char.
//
// Not ported, and why:
// - Everything under #ifndef DISABLED_LEGACY_ENGINE: pass 2 and the passes 3-9 (fix_fuzzy_spaces,
//   dictionary_correction_pass, bigram_correction_pass, rejection_passes, font_recognition_pass,
//   blamer_pass, script_pos_pass, output_pass), ReassignDiacritics, the adaptive classifier calls, the
//   classification and seam budgets, classify_word_pass2, match_word_pass_n and the legacy fallback of
//   classify_word_pass1. The functions that only these passes call (docqual.cpp, fixspace.cpp,
//   superscript.cpp, reject.cpp) are not compiled in the LSTM build either. output.cpp is compiled, but
//   output_pass and write_results are not reached from the LSTM build (see CCMain/Output.cs).
// - recog_pseudo_word, recog_interactive (the interactive editor of pgedit.cpp), check_debug_pt,
//   acceptable_word_string and check_abbreviation: only the interactive and legacy code calls them.
// - font_style_pass (ccmain/fontstyle.cpp) runs when lstm_font_attributes is true (CCMain/FontStyle.cs).
// - Debug printing: the classify_debug_level and multilang_debug_level messages, tessedit_dump_choices
//   and the timing message are kept as TessLog output; the blamer debug is not ported.
//
// Notes on fidelity:
// - WordRecognizer, a pointer to a member function, is a delegate that takes the Tesseract it runs on;
//   WERD_RES** is a ref WERD_RES? (the element of lang_words is copied in and written back).
// - Types and the order of operations (float ratings and certainties, double margins) are those of
//   upstream.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

using Tesseract.Textord;
using DictClass = Tesseract.Dict.Dict;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // control.cpp: kBackUpConfigFile.
    private const string kBackUpConfigFile = "tempconfigdata.config";

    // tesseractclass.h: Tesseract::backup_config_file_.
    private string? backup_config_file_;

    // tesseractclass.h: WordRecognizer. Definition of a Tesseract WordRecognizer. The WordData provides the
    // context of row/block, in_word holds an initialized, possibly pre-classified word, that the
    // recognizer may or may not consume (but if so it sets in_word = null) and produces one or more output
    // words in out_words, which may be the consumed in_word, or may be generated independently. This api
    // allows both a conventional tesseract classifier to work, or a line-level classifier that generates
    // multiple words from a merged input. The first argument is the Tesseract the member function runs on.
    internal delegate void WordRecognizer(Tesseract self, WordData word_data, ref WERD_RES? in_word,
                                          PointerVector<WERD_RES> out_words);

    // control.cpp: Tesseract::ProcessTargetWord.
    // Helper function to check for a target word and handle it appropriately. Inspired by Jetsoft's
    // requirement to process only single words on pass2 and beyond.
    //   If word_config is not null:
    //     If the word_box and target_word_box overlap, read the word_config file
    //     else reset to previous config data.
    //     return true.
    //   else
    //     If the word_box and target_word_box overlap or pass <= 1, return true.
    // Note that this function uses a fixed temporary file for storing the previous configs, so it is
    // neither thread-safe, nor process-safe, but the assumption is that it will only be used for one debug
    // window at a time. Since this function is used for debugging (and not to change OCR results) set only
    // debug params from the word config file.
    internal bool ProcessTargetWord(TBOX word_box, TBOX target_word_box, string? word_config, int pass)
    {
        if (word_config != null)
        {
            if (word_box.major_overlap(target_word_box))
            {
                if (backup_config_file_ == null)
                {
                    backup_config_file_ = kBackUpConfigFile;
                    try
                    {
                        string dumped = ParamUtils.PrintParamsToString(Params.GlobalParams, Params.MemberParams);
                        System.IO.File.WriteAllBytes(backup_config_file_, System.Text.Encoding.UTF8.GetBytes(dumped));
                    }
                    catch (System.IO.IOException)
                    {
                        TessLog.TPrintf("Error, failed to open file \"" + backup_config_file_ + "\"\n");
                    }
                    catch (UnauthorizedAccessException)
                    {
                        TessLog.TPrintf("Error, failed to open file \"" + backup_config_file_ + "\"\n");
                    }
                    ParamUtils.ReadParamsFile(word_config, SetParamConstraint.DebugOnly, Params.GlobalParams,
                                              Params.MemberParams);
                }
            }
            else
            {
                if (backup_config_file_ != null)
                {
                    ParamUtils.ReadParamsFile(backup_config_file_, SetParamConstraint.DebugOnly, Params.GlobalParams,
                                              Params.MemberParams);
                    backup_config_file_ = null;
                }
            }
        }
        else if (pass > 1 && !word_box.major_overlap(target_word_box))
        {
            return false;
        }
        return true;
    }

    // control.cpp: Tesseract::SetupAllWordsPassN.
    // If tesseract is to be run, sets the words up ready for it.
    internal void SetupAllWordsPassN(int pass_n, TBOX? target_word_box, string? word_config, PAGE_RES page_res,
                                     List<WordData> words)
    {
        // Prepare all the words.
        PAGE_RES_IT page_res_it = new PAGE_RES_IT(page_res);
        for (page_res_it.restart_page(); page_res_it.word() != null; page_res_it.forward())
        {
            if (target_word_box == null ||
                ProcessTargetWord(page_res_it.word()!.word!.bounding_box(), target_word_box.Value, word_config, 1))
            {
                words.Add(new WordData(page_res_it));
            }
        }
        // Setup all the words for recognition with polygonal approximation.
        for (int w = 0; w < words.Count; ++w)
        {
            SetupWordPassN(pass_n, words[w]);
            if (w > 0)
            {
                words[w].prev_word = words[w - 1];
            }
        }
    }

    // control.cpp: Tesseract::SetupWordPassN.
    // Sets up the single word ready for whichever engine is to be run.
    internal void SetupWordPassN(int pass_n, WordData word)
    {
        if (pass_n == 1 || !word.word!.done)
        {
            if (pass_n == 1)
            {
                word.word!.SetupForRecognition(unicharset, this, BestPix(), tessedit_ocr_engine_mode.Value, null,
                                               classify_bln_numeric_mode, textord_use_cjk_fp_model,
                                               poly_allow_detailed_fx, word.row, word.block);
            }
            else if (pass_n == 2)
            {
                // TODO(rays) Should we do this on pass1 too?
                word.word!.caps_height = 0.0f;
                if (word.word.x_height == 0.0f)
                {
                    word.word.x_height = word.row!.x_height();
                }
            }
            word.lang_words.truncate(0);
            for (int s = 0; s <= sub_langs_.Count; ++s)
            {
                // The sub_langs_.size() entry is for the master language.
                Tesseract lang_t = s < sub_langs_.Count ? sub_langs_[s] : this;
                WERD_RES word_res = new WERD_RES();
                word_res.InitForRetryRecognition(word.word!);
                word.lang_words.push_back(word_res);
                // LSTM doesn't get setup for pass2.
                if (pass_n == 1 || lang_t.tessedit_ocr_engine_mode.Value != (int)OcrEngineMode.OEM_LSTM_ONLY)
                {
                    word_res.SetupForRecognition(lang_t.unicharset, lang_t, BestPix(),
                                                 lang_t.tessedit_ocr_engine_mode.Value, null,
                                                 lang_t.classify_bln_numeric_mode, lang_t.textord_use_cjk_fp_model,
                                                 lang_t.poly_allow_detailed_fx, word.row, word.block);
                }
            }
        }
    }

    // control.cpp: Tesseract::RecogAllWordsPassN.
    // Runs word recognition on all the words.
    internal bool RecogAllWordsPassN(int pass_n, ETEXT_DESC? monitor, PAGE_RES_IT pr_it, List<WordData> words)
    {
        // TODO(rays) Before this loop can be parallelized (it would yield a massive speed-up) all remaining
        // member globals need to be converted to local/heap (eg set_pass1 and set_pass2) and an
        // intermediate adaption pass needs to be added. The results will be significantly different with
        // adaption on, and deterioration will need investigation.
        pr_it.restart_page();
        // Not in upstream: with lstm_parallel_lines above 1 the network and the beam search of the lines run on worker
        // threads while this loop (unchanged) takes their results in order, see ParallelLines.cs.
        LstmLineScheduler? scheduler = StartParallelLines(pass_n, words);
        try
        {
            for (int w = 0; w < words.Count; ++w)
            {
                scheduler?.Position(w, most_recently_used_);
                WordData word = words[w];
                if (w > 0)
                {
                    word.prev_word = words[w - 1];
                }
                if (monitor != null)
                {
                    monitor.ocr_alive = 1;
                    if (pass_n == 1)
                    {
                        monitor.progress = (short)(70 * w / words.Count);
                    }
                    else
                    {
                        monitor.progress = (short)(70 + 30 * w / words.Count);
                    }
                    if (monitor.progress_callback2 != null)
                    {
                        TBOX box = pr_it.word()!.word!.bounding_box();
                        monitor.progress_callback2(monitor, box.left(), box.right(), box.top(), box.bottom());
                    }
                    if (monitor.deadline_exceeded() ||
                        (monitor.cancel != null && monitor.cancel(monitor.cancel_this, words.Count)))
                    {
                        // Timeout. Fake out the rest of the words.
                        for (; w < words.Count; ++w)
                        {
                            words[w].word!.SetupFake(unicharset);
                        }
                        return false;
                    }
                }
                if (word.word!.tess_failed)
                {
                    int s;
                    for (s = 0; s < word.lang_words.size() && word.lang_words[s]!.tess_failed; ++s)
                    {
                    }
                    // If all are failed, skip it. Image words are skipped by this test.
                    if (s > word.lang_words.size())
                    {
                        continue;
                    }
                }
                // Sync pr_it with the WordData.
                while (pr_it.word() != null && !ReferenceEquals(pr_it.word(), word.word))
                {
                    pr_it.forward();
                }
                PageResConstants.AssertHost(pr_it.word() != null, "pr_it->word() != nullptr");
                classify_word_and_language(pass_n, pr_it, word);
                if (tessedit_dump_choices || debug_noise_removal.Value != 0)
                {
                    TessLog.TPrintf("Pass" + pass_n + ": " + System.Text.Encoding.UTF8.GetString(word.word.best_choice!.unichar_string()) +
                                    " [" + word.word.best_choice.debug_string() + "]\n");
                }
                pr_it.forward();
            }
            return true;
        }
        finally
        {
            scheduler?.Finish();
        }
    }

    // control.cpp: Tesseract::recog_all_words.
    // Walk the page_res, recognizing all the words. If monitor is not null, it is used as a progress
    // monitor/timeout/cancel. If dopasses is 0, all recognition passes are run, 1 just pass 1, 2 passes2 and
    // higher. If target_word_box is not null, special things are done to words that overlap that box: if
    // word_config is not null, the word config file is read for just the target word(s), otherwise, on pass
    // 2 and beyond ONLY the target words are processed (Jetsoft modification.) Returns false if we
    // cancelled prematurely.
    internal bool recog_all_words(PAGE_RES page_res, ETEXT_DESC? monitor, TBOX? target_word_box,
                                  string? word_config, int dopasses)
    {
        PAGE_RES_IT page_res_it = new PAGE_RES_IT(page_res);

        if (tessedit_minimal_rej_pass1)
        {
            tessedit_test_adaption.SetValue(true);
            tessedit_minimal_rejection.SetValue(true);
        }

        if (dopasses == 0 || dopasses == 1)
        {
            page_res_it.restart_page();
            // ****************** Pass 1 *******************

            // Set up all words ready for recognition, so that if parallelism is on
            // all the input and output classes are ready to run the classifier.
            List<WordData> words = new List<WordData>();
            SetupAllWordsPassN(1, target_word_box, word_config, page_res, words);

            stats_.word_count = words.Count;

            stats_.dict_words = 0;
            stats_.doc_blob_quality = 0;
            stats_.doc_outline_errs = 0;
            stats_.doc_char_quality = 0;
            stats_.good_char_count = 0;
            stats_.doc_good_char_quality = 0;

            most_recently_used_ = this;
            // Run pass 1 word recognition.
            if (!RecogAllWordsPassN(1, monitor, page_res_it, words))
            {
                return false;
            }
            // Pass 1 post-processing.
            for (page_res_it.restart_page(); page_res_it.word() != null; page_res_it.forward())
            {
                if (page_res_it.word()!.word!.flag(WERD_FLAGS.W_REP_CHAR))
                {
                    fix_rep_char(page_res_it);
                    continue;
                }

                // Count dict words.
                if (page_res_it.word()!.best_choice!.permuter() == (byte)PermuterType.USER_DAWG_PERM)
                {
                    ++stats_.dict_words;
                }

                // Update misadaption log (we only need to do it on pass 1, since
                // adaption only happens on this pass).
                if (page_res_it.word()!.blamer_bundle != null &&
                    page_res_it.word()!.blamer_bundle!.misadaption_debug().Length > 0)
                {
                    page_res.misadaption_log.Add(page_res_it.word()!.blamer_bundle!.misadaption_debug());
                }
            }
        }

        if (dopasses == 1)
        {
            return true;
        }

        // The words which LSTM recognized have no font. Estimate bold and italic
        // for them from the image.
        if (lstm_font_attributes && AnyLSTMLang())
        {
            font_style_pass(page_res);
        }

        // Write results pass.
        // This is now redundant, but retained commented so show how to obtain
        // bounding boxes and style information.

        PageSegMode pageseg_mode = (PageSegMode)tessedit_pageseg_mode.Value;
        textord_.CleanupSingleRowResult(pageseg_mode, page_res);

        // Remove empty words, as these mess up the result iterators.
        for (page_res_it.restart_page(); page_res_it.word() != null; page_res_it.forward())
        {
            WERD_RES word = page_res_it.word()!;
            POLY_BLOCK? pb = page_res_it.block()!.block != null
                                 ? page_res_it.block()!.block!.pdblk.poly_block()
                                 : null;
            if (word.best_choice == null || word.best_choice.empty() ||
                (word.best_choice.IsAllSpaces() && (pb == null || pb.IsText())))
            {
                page_res_it.DeleteCurrentWord();
            }
        }

        if (monitor != null)
        {
            monitor.progress = 100;
        }
        return true;
    }

    // control.cpp: WordGap.
    // Helper finds the gap between the index word and the next.
    private static void WordGap(PointerVector<WERD_RES> words, int index, out int right, out int next_left)
    {
        right = -int.MaxValue;
        next_left = int.MaxValue;
        if (index < words.size())
        {
            right = words[index]!.word!.bounding_box().right();
            if (index + 1 < words.size())
            {
                next_left = words[index + 1]!.word!.bounding_box().left();
            }
        }
    }

    // control.cpp: EvaluateWordSpan.
    // Factored helper computes the rating, certainty, badness and validity of the permuter of the words in
    // [first_index, end_index), and whether any of them is a fake because the classification budget was
    // used up.
    private static void EvaluateWordSpan(PointerVector<WERD_RES> words, int first_index, int end_index,
                                         ref float rating, ref float certainty, ref bool bad,
                                         ref bool valid_permuter, ref bool budget_skipped)
    {
        if (end_index <= first_index)
        {
            bad = true;
            valid_permuter = false;
        }
        for (int index = first_index; index < end_index && index < words.size(); ++index)
        {
            WERD_CHOICE? choice = words[index]!.best_choice;
            if (choice == null)
            {
                bad = true;
            }
            else
            {
                rating += choice.rating();
                certainty = Math.Min(certainty, choice.certainty());
                if (!DictClass.valid_word_permuter(choice.permuter(), false))
                {
                    valid_permuter = false;
                }
            }
            if (words[index]!.budget_skipped)
            {
                budget_skipped = true;
            }
        }
    }

    // control.cpp: SelectBestWords.
    // Helper chooses the best combination of words, transferring good ones from new_words to best_words. To
    // win, a new word must have (better rating and certainty) or (better permuter status and rating within
    // rating ratio and certainty within certainty margin) than current best. A real result always wins
    // against a fake result of a language which has used up its classification budget, so such a fake is
    // only kept if no language could recognize the word. All the new_words are consumed (moved to
    // best_words or deleted.) The return value is the number of new_words used minus the number of
    // best_words that remain in the output.
    private static int SelectBestWords(double rating_ratio, double certainty_margin, bool debug,
                                       PointerVector<WERD_RES> new_words, PointerVector<WERD_RES> best_words)
    {
        // Process the smallest groups of words that have an overlapping word
        // boundary at the end.
        List<WERD_RES?> out_words = new List<WERD_RES?>();
        // Index into each word vector (best, new).
        int b = 0;
        int n = 0;
        int num_best = 0;
        int num_new = 0;
        while (b < best_words.size() || n < new_words.size())
        {
            // Start of the current run in each.
            int start_b = b;
            int start_n = n;
            while (b < best_words.size() || n < new_words.size())
            {
                WordGap(best_words, b, out int b_right, out int next_b_left);
                WordGap(new_words, n, out int n_right, out int next_n_left);
                if (Math.Max(b_right, n_right) < Math.Min(next_b_left, next_n_left))
                {
                    // The word breaks overlap. [start_b,b] and [start_n, n] match.
                    break;
                }
                // Keep searching for the matching word break.
                if ((b_right < n_right && b < best_words.size()) || n == new_words.size())
                {
                    ++b;
                }
                else
                {
                    ++n;
                }
            }
            // Rating of the current run in each.
            float b_rating = 0.0f;
            float n_rating = 0.0f;
            // Certainty of the current run in each.
            float b_certainty = 0.0f;
            float n_certainty = 0.0f;
            // True if any word is missing its best choice.
            bool b_bad = false;
            bool n_bad = false;
            // True if all words have a valid permuter.
            bool b_valid_permuter = true;
            bool n_valid_permuter = true;
            // True if any word is a fake because the classification budget was used up.
            bool b_budget_skipped = false;
            bool n_budget_skipped = false;
            int end_b = b < best_words.size() ? b + 1 : b;
            int end_n = n < new_words.size() ? n + 1 : n;
            EvaluateWordSpan(best_words, start_b, end_b, ref b_rating, ref b_certainty, ref b_bad,
                             ref b_valid_permuter, ref b_budget_skipped);
            EvaluateWordSpan(new_words, start_n, end_n, ref n_rating, ref n_certainty, ref n_bad,
                             ref n_valid_permuter, ref n_budget_skipped);
            bool new_better = false;
            if (!n_bad && (b_bad || (b_budget_skipped && !n_budget_skipped) ||
                           (b_budget_skipped == n_budget_skipped &&
                            ((n_certainty > b_certainty && n_rating < b_rating) ||
                             (!b_valid_permuter && n_valid_permuter && n_rating < b_rating * rating_ratio &&
                              n_certainty > b_certainty - certainty_margin)))))
            {
                // New is better.
                for (int i = start_n; i < end_n; ++i)
                {
                    out_words.Add(new_words[i]);
                    new_words[i] = null;
                    ++num_new;
                }
                new_better = true;
            }
            else if (!b_bad)
            {
                // Current best is better.
                for (int i = start_b; i < end_b; ++i)
                {
                    out_words.Add(best_words[i]);
                    best_words[i] = null;
                    ++num_best;
                }
            }
            if (debug)
            {
                TessLog.TPrintf((end_n - start_n) + " new words " + (new_better ? "better" : "worse") + " than " +
                                (end_b - start_b) + " old words\n");
            }
            // Move on to the next group.
            b = end_b;
            n = end_n;
        }
        // Transfer from out_words to best_words.
        best_words.clear();
        foreach (WERD_RES? out_word in out_words)
        {
            best_words.push_back(out_word);
        }
        return num_new - num_best;
    }

    // control.cpp: Tesseract::RetryWithLanguage.
    // Helper to recognize the word using the given (language-specific) tesseract. Returns positive if
    // this recognizer found more new best words than the number kept from best_words.
    internal int RetryWithLanguage(WordData word_data, WordRecognizer recognizer, bool debug,
                                   ref WERD_RES? in_word, PointerVector<WERD_RES> best_words)
    {
        if (debug)
        {
            TessLog.TPrintf("Trying word using lang " + lang + ", oem " + tessedit_ocr_engine_mode.Value + "\n");
        }
        // Run the recognizer on the word.
        PointerVector<WERD_RES> new_words = new PointerVector<WERD_RES>();
        recognizer(this, word_data, ref in_word, new_words);
        if (new_words.empty())
        {
            // Transfer input word to new_words, as the classifier must have put
            // the result back in the input.
            new_words.push_back(in_word);
            in_word = null;
        }
        // Initial version is a bit of a hack based on better certainty and rating
        // or a dictionary vs non-dictionary word.
        return SelectBestWords(classify_max_rating_ratio, classify_max_certainty_margin, debug, new_words,
                               best_words);
    }

    // control.cpp: WordsAcceptable.
    // Helper returns true if all the words are acceptable.
    private static bool WordsAcceptable(PointerVector<WERD_RES> words)
    {
        for (int w = 0; w < words.size(); ++w)
        {
            if (words[w]!.tess_failed || !words[w]!.tess_accepted)
            {
                return false;
            }
        }
        return true;
    }

    // control.cpp: Tesseract::classify_word_and_language.
    // Generic function for classifying a word. Can be used either for pass1 or pass2 according to the
    // function passed to recognizer. word_data holds the word to be recognized, and its block and row, and
    // pr_it points to the word as well, in case we are running LSTM and it wants to output multiple words.
    // Recognizes in the current language, and if successful that is all. If recognition was not
    // successful, tries all available languages until it gets a successful result or runs out of
    // languages. Keeps the best result.
    internal void classify_word_and_language(int pass_n, PAGE_RES_IT pr_it, WordData word_data)
    {
        // DISABLED_LEGACY_ENGINE: there is only pass 1.
        WordRecognizer recognizer = static (Tesseract self, WordData wd, ref WERD_RES? in_word,
                                            PointerVector<WERD_RES> out_words) =>
            self.classify_word_pass1(wd, ref in_word, out_words);

        // Best result so far.
        PointerVector<WERD_RES> best_words = new PointerVector<WERD_RES>();
        // Points to the best result. May be word or in lang_words.
        WERD_RES word = word_data.word!;
        long total_time = 0;
        bool timing_debug = tessedit_timing_debug;
        if (timing_debug)
        {
            total_time = Stopwatch.GetTimestamp();
        }
        bool debug = classify_debug_level.Value > 0 || multilang_debug_level.Value > 0;
        if (debug)
        {
            TessLog.TPrintf((word.done ? "Already done" : "Processing") + " word with lang " + most_recently_used_.lang +
                            " at:");
        }
        if (word.done)
        {
            // If done on pass1, leave it as-is.
            if (!word.tess_failed)
            {
                most_recently_used_ = (Tesseract)word.tesseract!;
            }
            return;
        }
        int sub = sub_langs_.Count;
        if (!ReferenceEquals(most_recently_used_, this))
        {
            // Get the index of the most_recently_used_.
            for (sub = 0; sub < sub_langs_.Count && !ReferenceEquals(most_recently_used_, sub_langs_[sub]); ++sub)
            {
            }
        }
        // The languages to try, each with its index in lang_words: the most
        // recently used language first, then all the other languages.
        List<(Tesseract Lang, int Index)> langs = new List<(Tesseract, int)>();
        langs.Add((most_recently_used_, sub));
        if (!ReferenceEquals(most_recently_used_, this))
        {
            langs.Add((this, sub_langs_.Count));
        }
        for (int i = 0; i < sub_langs_.Count; ++i)
        {
            if (!ReferenceEquals(most_recently_used_, sub_langs_[i]))
            {
                langs.Add((sub_langs_[i], i));
            }
        }
        Tesseract best_lang_tess = most_recently_used_;
        for (int i = 0; i < langs.Count; ++i)
        {
            // The first language is always tried. The other languages are only tried
            // to see if they are any better as long as the result is not acceptable.
            if (i > 0 && WordsAcceptable(best_words))
            {
                break;
            }
            WERD_RES? lang_word = word_data.lang_words[langs[i].Index];
            int result = langs[i].Lang.RetryWithLanguage(word_data, recognizer, debug, ref lang_word, best_words);
            word_data.lang_words[langs[i].Index] = lang_word;
            if (result > 0)
            {
                best_lang_tess = langs[i].Lang;
            }
        }
        most_recently_used_ = best_lang_tess;
        if (!best_words.empty())
        {
            if (best_words.size() == 1 && !best_words[0]!.combination)
            {
                // Move the best single result to the main word.
                word_data.word!.ConsumeWordResults(best_words[0]!);
            }
            else
            {
                // Words came from LSTM, and must be moved to the PAGE_RES properly.
                word_data.word = best_words.back();
                pr_it.ReplaceCurrentWord(best_words);
            }
            PageResConstants.AssertHost(word_data.word!.box_word != null, "word_data->word->box_word != nullptr");
        }
        else
        {
            TessLog.TPrintf("no best words!!\n");
        }
        if (timing_debug)
        {
            total_time = Stopwatch.GetTimestamp() - total_time;
            TessLog.TPrintf(System.Text.Encoding.UTF8.GetString(word_data.word!.best_choice!.unichar_string()) +
                            " (ocr took " + (1000 * total_time / Stopwatch.Frequency) + " ms)\n");
        }
    }

    // control.cpp: Tesseract::classify_word_pass1.
    // Baseline normalize the word and pass it to Tess. In the LSTM build only the LSTM branch exists.
    internal void classify_word_pass1(WordData word_data, ref WERD_RES? in_word, PointerVector<WERD_RES> out_words)
    {
        ROW? row = word_data.row;
        BLOCK? block = word_data.block;
        prev_word_best_choice_.Value =
            word_data.prev_word != null ? word_data.prev_word.word!.best_choice : null;
        if (tessedit_ocr_engine_mode.Value == (int)OcrEngineMode.OEM_LSTM_ONLY)
        {
            if (!in_word!.odd_size || tessedit_ocr_engine_mode.Value == (int)OcrEngineMode.OEM_LSTM_ONLY)
            {
                LSTMRecognizeWord(block!, row, in_word, out_words, word_data);
                if (!out_words.empty())
                {
                    return; // Successful lstm recognition.
                }
            }
            if (tessedit_ocr_engine_mode.Value == (int)OcrEngineMode.OEM_LSTM_ONLY)
            {
                // No fallback allowed, so use a fake.
                in_word.SetupFake(lstm_recognizer_!.GetUnicharset());
                return;
            }
        }
        // upstream: with DISABLED_LEGACY_ENGINE no other branch exists for tessedit_ocr_engine_mode; a value that is not
        // OEM_LSTM_ONLY (set by a variable after the load) leaves the word without a best_choice, and recog_all_words then
        // dereferences it (segmentation fault).
        throw new TessErrorException("Tesseract::classify_word_pass1: tessedit_ocr_engine_mode " +
                                     tessedit_ocr_engine_mode.Value + " has no engine in this build.");
    }

    // control.cpp: FindBestMatchingChoice.
    // Helper to return the best rated BLOB_CHOICE in the whole word that matches the given char_id, or
    // null if none can be found.
    private static BLOB_CHOICE? FindBestMatchingChoice(int char_id, WERD_RES word_res)
    {
        // Find the corresponding best BLOB_CHOICE from any position in the word_res.
        BLOB_CHOICE? best_choice = null;
        for (uint i = 0; i < word_res.best_choice!.length(); ++i)
        {
            BLOB_CHOICE? choice = Ratngs.FindMatchingChoice(char_id, word_res.GetBlobChoices((int)i));
            if (choice != null)
            {
                if (best_choice == null || choice.rating() < best_choice.rating())
                {
                    best_choice = choice;
                }
            }
        }
        return best_choice;
    }

    // control.cpp: CorrectRepcharChoices.
    // Helper to insert blob_choice in each location in the leader word if there is no matching
    // BLOB_CHOICE there already, and correct any incorrect results in the best_choice.
    private static void CorrectRepcharChoices(BLOB_CHOICE blob_choice, WERD_RES word_res)
    {
        WERD_CHOICE word = word_res.best_choice!;
        for (uint i = 0; i < word_res.best_choice!.length(); ++i)
        {
            BLOB_CHOICE? choice = Ratngs.FindMatchingChoice(blob_choice.unichar_id(), word_res.GetBlobChoices((int)i));
            if (choice == null)
            {
                BLOB_CHOICE_IT choice_it = new BLOB_CHOICE_IT(word_res.GetBlobChoices((int)i));
                choice_it.AddBeforeStayPut(new BLOB_CHOICE(blob_choice));
            }
        }
        // Correct any incorrect results in word.
        for (uint i = 0; i < word.length(); ++i)
        {
            if (word.unichar_id(i) != blob_choice.unichar_id())
            {
                word.set_unichar_id(blob_choice.unichar_id(), i);
            }
        }
    }

    // control.cpp: Tesseract::fix_rep_char.
    // The word is a repeated char. (Leader.) Find the repeated char character. Create the appropriate
    // single-word or multi-word sequence according to the size of spaces in between blobs, and correct the
    // classifications where some of the characters disagree with the majority.
    internal void fix_rep_char(PAGE_RES_IT page_res_it)
    {
        WERD_RES word_res = page_res_it.word()!;
        WERD_CHOICE word = word_res.best_choice!;

        // Find the frequency of each unique character in the word.
        SortHelper<int> rep_ch = new SortHelper<int>((int)word.length());
        for (uint i = 0; i < word.length(); ++i)
        {
            rep_ch.Add(word.unichar_id(i), 1);
        }

        // Find the most frequent result.
        int max_count = rep_ch.MaxCount(out int maxch_id); // most common char
        // Find the best exemplar of a classifier result for maxch_id.
        BLOB_CHOICE? best_choice = FindBestMatchingChoice(maxch_id, word_res);
        if (best_choice == null)
        {
            TessLog.TPrintf("Failed to find a choice for " + word_res.uch_set!.debug_str(maxch_id) + ", occurring " +
                            max_count + " times\n");
            return;
        }
        word_res.done = true;

        // Just correct existing classification.
        CorrectRepcharChoices(best_choice, word_res);
        word_res.reject_map.initialise(word.length());
    }
}
