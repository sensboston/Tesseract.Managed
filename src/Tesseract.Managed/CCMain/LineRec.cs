// Port of Tesseract 5.5.5 src/ccmain/linerec.cpp: Tesseract::GetRectImage, LSTMRecognizeWord and
// SearchWords, the part that the recognition of the LSTM engine uses.
//
// Not ported, and why:
// - TrainLineRecognizer, TrainFromBoxes and GetLineData: they make training data (.lstmf files) from
//   box files and are called only when tessedit_train_line_recognizer is set (training is not
//   ported). ClassifyBlobAsWord does not exist in 5.5.5.
// - The debug printing of SearchWords (stopper_debug_level >= 1: the certainties and best_choice->print()).
//
// Notes on fidelity:
// - kCertaintyScale and kWorstDictCertainty are float constants; kWorstDictCertainty / kCertaintyScale is a
//   float division whose result is widened to the double argument of RecognizeLine, as in C++.
// - Pix operations (clip, rotation, conversion to 8 bit) are those of Leptonica.Managed.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using Tesseract.Lstm;
using DictClass = Tesseract.Dict.Dict;

namespace Tesseract.CCMain;

internal sealed partial class Tesseract
{
    // linerec.cpp: kCertaintyScale. Scale factor to make certainty more comparable to Tesseract.
    private static readonly float kCertaintyScale = 7.0f;

    // linerec.cpp: kWorstDictCertainty. Worst acceptable certainty for a dictionary word.
    private static readonly float kWorstDictCertainty = -25.0f;

    // imagedata.h: kImagePadding. Pad the image of a line by this many pixels on each side.
    private const int kImagePadding = 4;

    // linerec.cpp: Tesseract::GetRectImage.
    // Helper gets the image of a rectangle, using the block.re_rotation() if needed to get to the image,
    // and rotating the result back to horizontal layout. (CJK characters will be on their left sides) The
    // vertical text flag is set in the returned ImageData if the text was originally vertical, which can be
    // used to invoke a different CJK recognition engine. The revised_box is also returned to enable
    // calculation of output bounding boxes.
    internal ImageData? GetRectImage(TBOX box, BLOCK block, int padding, out TBOX revised_box)
    {
        return GetRectImage(box, block.re_rotation(), block.pdblk.bounding_box(), padding, out revised_box);
    }

    // Not in upstream: GetRectImage with the two properties of the block that it reads (re_rotation() and
    // pdblk.bounding_box()) passed in, so that the line recognition threads need no access to the block.
    internal ImageData? GetRectImage(TBOX box, FCOORD block_re_rotation, TBOX block_box, int padding,
                                     out TBOX revised_box)
    {
        TBOX wbox = box;
        wbox.pad(padding, padding);
        revised_box = wbox;
        // Number of clockwise 90 degree rotations needed to get back to tesseract
        // coords from the clipped image.
        int num_rotations = 0;
        if (block_re_rotation.y() > 0.0f)
        {
            num_rotations = 1;
        }
        else if (block_re_rotation.x() < 0.0f)
        {
            num_rotations = 2;
        }
        else if (block_re_rotation.y() < 0.0f)
        {
            num_rotations = 3;
        }
        // Handle two cases automatically: 1 the box came from the block, 2 the box
        // came from a box file, and refers to the image, which the block may not.
        if (block_box.major_overlap(revised_box))
        {
            revised_box.rotate(block_re_rotation);
        }
        // Now revised_box always refers to the image.
        // BestPix is never colormapped, but may be of any depth.
        Pix pix = BestPix()!.Pix!;
        int width = pix.Width;
        int height = pix.Height;
        TBOX image_box = new TBOX(0, 0, (short)width, (short)height);
        // Clip to image bounds;
        revised_box &= image_box;
        if (revised_box.null_box())
        {
            return null;
        }
        Box clip_box = Box.Create(revised_box.left(), height - revised_box.top(), revised_box.width(),
                                  revised_box.height());
        // pixClipRectangle returns NULL when the box does not overlap the image or the result cannot be made.
        Pix? box_pix = LeptCompat.CallOrNull(() => pix.ClipRectangle(clip_box, out _));
        if (box_pix == null)
        {
            return null;
        }
        if (num_rotations > 0)
        {
            Pix rot_pix = box_pix.RotateOrth(num_rotations);
            box_pix = rot_pix;
        }
        // Convert sub-8-bit images to 8 bit.
        int depth = box_pix.Depth;
        if (depth < 8)
        {
            Pix source = box_pix;
            box_pix = LeptCompat.CallOrNull(() => source.ConvertTo8(false));
        }
        if (box_pix == null)
        {
            return null;
        }
        bool vertical_text = false;
        if (num_rotations > 0)
        {
            // Rotated the clipped revised box back to internal coordinates.
            FCOORD rotation = new FCOORD(block_re_rotation.x(), -block_re_rotation.y());
            revised_box.rotate(rotation);
            if (num_rotations != 2)
            {
                vertical_text = true;
            }
        }
        return new ImageData(vertical_text, box_pix);
    }

    // linerec.cpp: Tesseract::LSTMRecognizeWord.
    // Recognizes a word or group of words, converting to WERD_RES in *words. Analogous to
    // classify_word_pass1, but can handle a group of words as well.
    internal void LSTMRecognizeWord(BLOCK block, ROW? row, WERD_RES word, PointerVector<WERD_RES> words,
                                    WordData? word_data = null)
    {
        // Not in upstream: when the lines of the page are recognized in parallel (ParallelLines.cs), the network and
        // the beam search of this line have already run on a worker thread. What follows is the same as below.
        if (word_data != null && TryTakeParallelLine(word_data, words))
        {
            SearchWords(words);
            return;
        }
        TBOX word_box = LSTMWordBox(row, word);
        ImageData? im_data = GetRectImage(word_box, block, kImagePadding, out word_box);
        if (im_data == null)
        {
            return;
        }

        RecognizeLineImage(lstm_recognizer_!, im_data, word_box, words);
        SearchWords(words);
    }

    // linerec.cpp: Tesseract::LSTMRecognizeWord, the lines before GetRectImage: the box of the word, made as high as
    // the row allows (or the whole image in the single word and raw line modes).
    internal TBOX LSTMWordBox(ROW? row, WERD_RES word)
    {
        TBOX word_box = word.word!.bounding_box();
        // Get the word image - no frills.
        if (tessedit_pageseg_mode.Value == (int)PageSegMode.PSM_SINGLE_WORD ||
            tessedit_pageseg_mode.Value == (int)PageSegMode.PSM_RAW_LINE)
        {
            // In single word mode, use the whole image without any other row/word
            // interpretation.
            word_box = new TBOX(0, 0, (short)ImageWidth(), (short)ImageHeight());
        }
        else
        {
            float baseline = row!.base_line((word_box.left() + word_box.right()) / 2);
            if (baseline + row.descenders() < word_box.bottom())
            {
                word_box.set_bottom((short)(baseline + row.descenders()));
            }
            if (baseline + row.x_height() + row.ascenders() > word_box.top())
            {
                word_box.set_top((short)(baseline + row.x_height() + row.ascenders()));
            }
        }
        return word_box;
    }

    // linerec.cpp: Tesseract::LSTMRecognizeWord, the lines after GetRectImage up to SearchWords: runs the line image
    // through the given recognizer (upstream: lstm_recognizer_, a worker thread has a clone of its own). word_box is the
    // revised box that GetRectImage returned. It reads the parameters of this engine and writes nothing in it.
    internal void RecognizeLineImage(LSTMRecognizer recognizer, ImageData im_data, TBOX word_box,
                                     PointerVector<WERD_RES> words)
    {
        bool do_invert = tessedit_do_invert;
        float threshold = do_invert ? (float)(double)invert_threshold : 0.0f;
        double worst_dict_cert = kWorstDictCertainty / kCertaintyScale;
        recognizer.RecognizeLine(im_data, threshold, classify_debug_level.Value > 0, worst_dict_cert,
                                 word_box, words, lstm_choice_mode.Value, lstm_choice_iterations.Value);
    }

    // linerec.cpp: Tesseract::SearchWords.
    // Apply segmentation search to the given set of words, within the constraints of the existing ratings
    // matrix. If there is already a best_choice on a word leaves it untouched and just sets the
    // done/accepted etc flags.
    internal void SearchWords(PointerVector<WERD_RES> words)
    {
        // Run the segmentation search on the network outputs and make a BoxWord
        // for each of the output words.
        // If we drop a word as junk, then there is always a space in front of the
        // next.
        DictClass stopper_dict = lstm_recognizer_!.GetDict() ?? getDict();
        for (int w = 0; w < words.size(); ++w)
        {
            WERD_RES word = words[w]!;
            if (word.best_choice == null)
            {
                // It is a dud.
                word.SetupFake(lstm_recognizer_.GetUnicharset());
            }
            else
            {
                // Set the best state.
                for (uint i = 0; i < word.best_choice.length(); ++i)
                {
                    int length = (int)word.best_choice.state(i);
                    word.best_state.Add(length);
                }
                word.reject_map.initialise(word.best_choice.length());
                word.tess_failed = false;
                word.tess_accepted = true;
                word.tess_would_adapt = false;
                word.done = true;
                word.tesseract = this;
                float word_certainty = Math.Min(word.space_certainty, word.best_choice.certainty());
                word_certainty *= kCertaintyScale;
                word.best_choice.set_certainty(word_certainty);

                word.tess_accepted = stopper_dict.AcceptableResult(word.best_choice, word.best_choices.Singleton());
            }
        }
    }
}
