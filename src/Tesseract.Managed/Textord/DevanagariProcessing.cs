// Port of Tesseract 5.5.5 src/textord/devanagari_processing.h and devanagari_processing.cpp (Shobhit Saxena,
// Google, Apache License 2.0): the shiro-rekha splitting of devanagari words, before page segmentation
// (PrepareForPageseg) and before OCR (PrepareForTessOCR).
//
// Not ported, and why:
// - The debug output: the tprintf calls under devanagari_split_debuglevel, the debug image (debug_image_,
//   devanagari_split_debugimage, pixConvertTo32, the pixRenderBoxArb calls), the DebugPixa argument of Split,
//   PrintSegmentationStats and GetBoxForTBOX (used only to draw the debug image). The two parameters
//   devanagari_split_debuglevel and devanagari_split_debugimage control only that output; the port has none.
// - The debug list not_found_blobs of RefreshSegmentationWithNewBlobs: upstream passes it only when the debug
//   image is on, and passes nullptr otherwise. The port always passes null (a list that is passed in takes the
//   blobs of an unmatched word away from the word).
//
// Notes on fidelity:
// - Upstream boxCreate returns NULL for a box that is off the image, and the code that follows handles
//   NULL. The Leptonica.Managed Box.Create throws instead, so the port calls it through LeptCompat.CallOrNull.
// - Upstream boxSetGeometry and pixClearInRect do nothing with a NULL box; the port skips the call.
// - The close operation of PerformClose works on a copy and returns it, because the Image of the port has
//   no setter for its Pix; the result is the same as the in-place upstream operation.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using ROW_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>.Iterator;

namespace Tesseract.Textord;

/// <summary>The histogram of the on-pixels of an image along one axis (devanagari_processing.h: PixelHistogram).</summary>
internal sealed class PixelHistogram
{
    // leptonica: L_CLONE (allocflags.h).
    private const int L_CLONE = 2;

    private int[]? hist_;
    private int length_;

    // devanagari_processing.h: PixelHistogram::PixelHistogram.
    internal PixelHistogram()
    {
        hist_ = null;
        length_ = 0;
    }

    // devanagari_processing.h: PixelHistogram::Clear.
    internal void Clear()
    {
        hist_ = null;
        length_ = 0;
    }

    // devanagari_processing.h: PixelHistogram::hist.
    internal int[]? hist()
    {
        return hist_;
    }

    // devanagari_processing.h: PixelHistogram::length.
    internal int length()
    {
        return length_;
    }

    // devanagari_processing.cpp: PixelHistogram::ConstructVerticalCountHist. The count of the on-pixels of every column.
    internal void ConstructVerticalCountHist(Image pix)
    {
        Clear();
        Pix image = pix.Pix!;
        int width = image.Width;
        int height = image.Height;
        int[] counts = new int[width];
        hist_ = counts;
        length_ = width;
        int wpl = image.Wpl;
        uint[] data = image.Data;
        for (int i = 0; i < width; ++i)
        {
            counts[i] = 0;
        }
        for (int i = 0; i < height; ++i)
        {
            int line_start = i * wpl;
            for (int j = 0; j < width; ++j)
            {
                if (ArrayAccess.GetDataBit(data.AsSpan(line_start), j) != 0)
                {
                    ++counts[j];
                }
            }
        }
    }

    // devanagari_processing.cpp: PixelHistogram::ConstructHorizontalCountHist. The count of the on-pixels of every row.
    internal void ConstructHorizontalCountHist(Image pix)
    {
        Clear();
        Numa counts = pix.Pix!.CountPixelsByRow(null);
        int n = counts.Count;
        int[] rows = new int[n];
        for (int i = 0; i < n; ++i)
        {
            rows[i] = counts.GetIValue(i);
        }
        hist_ = rows;
        length_ = n;
    }

    // devanagari_processing.cpp: PixelHistogram::GetHistogramMaximum. The first global maximum; the frequency of
    // the maximum is returned in count.
    internal int GetHistogramMaximum(out int count)
    {
        int[]? hist = hist_;
        if (hist == null || length_ == 0)
        {
            count = 0;
            return 0;
        }
        int best_value = 0;
        for (int i = 0; i < length_; ++i)
        {
            if (hist[i] > hist[best_value])
            {
                best_value = i;
            }
        }
        count = hist[best_value];
        return best_value;
    }
}

/// <summary>Shiro-rekha (top-line) splitting of devanagari words (devanagari_processing.h: ShiroRekhaSplitter).</summary>
internal sealed class ShiroRekhaSplitter
{
    // devanagari_processing.h: ShiroRekhaSplitter::SplitStrategy.
    internal enum SplitStrategy
    {
        NO_SPLIT = 0, // No splitting is performed for the phase.
        MINIMAL_SPLIT, // Blobs are split minimally.
        MAXIMAL_SPLIT, // Blobs are split maximally.
    }

    // leptonica: L_CLONE (allocflags.h).
    private const int L_CLONE = 2;

    // devanagari_processing.h: ShiroRekhaSplitter::kUnspecifiedXheight.
    internal const int kUnspecifiedXheight = -1;

    private Image? orig_pix_;
    private Image? splitted_image_;
    private SplitStrategy pageseg_split_strategy_;
    private SplitStrategy ocr_split_strategy_;
    private BLOCK_LIST? segmentation_block_list_;
    private int global_xheight_;
    private bool perform_close_;

    // devanagari_processing.cpp: ShiroRekhaSplitter::ShiroRekhaSplitter.
    internal ShiroRekhaSplitter()
    {
        orig_pix_ = null;
        splitted_image_ = null;
        pageseg_split_strategy_ = SplitStrategy.NO_SPLIT;
        ocr_split_strategy_ = SplitStrategy.NO_SPLIT;
        segmentation_block_list_ = null;
        global_xheight_ = kUnspecifiedXheight;
        perform_close_ = false;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::Clear.
    internal void Clear()
    {
        orig_pix_ = null;
        splitted_image_ = null;
        pageseg_split_strategy_ = SplitStrategy.NO_SPLIT;
        ocr_split_strategy_ = SplitStrategy.NO_SPLIT;
        segmentation_block_list_ = null;
        global_xheight_ = kUnspecifiedXheight;
        perform_close_ = false;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::set_orig_pix. On setting the input image, a clone of it is owned
    // by this class.
    internal void set_orig_pix(Image? pix)
    {
        orig_pix_ = pix?.Clone();
    }

    // devanagari_processing.h: ShiroRekhaSplitter::orig_pix.
    internal Image? orig_pix()
    {
        return orig_pix_;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::splitted_image.
    internal Image? splitted_image()
    {
        return splitted_image_;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::ocr_split_strategy.
    internal SplitStrategy ocr_split_strategy()
    {
        return ocr_split_strategy_;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::set_ocr_split_strategy.
    internal void set_ocr_split_strategy(SplitStrategy strategy)
    {
        ocr_split_strategy_ = strategy;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::pageseg_split_strategy.
    internal SplitStrategy pageseg_split_strategy()
    {
        return pageseg_split_strategy_;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::set_pageseg_split_strategy.
    internal void set_pageseg_split_strategy(SplitStrategy strategy)
    {
        pageseg_split_strategy_ = strategy;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::segmentation_block_list.
    internal BLOCK_LIST? segmentation_block_list()
    {
        return segmentation_block_list_;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::set_segmentation_block_list. This only keeps a copy of the block
    // list pointer. At split call, the list object should still be alive.
    internal void set_segmentation_block_list(BLOCK_LIST? block_list)
    {
        segmentation_block_list_ = block_list;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::set_global_xheight.
    internal void set_global_xheight(int xheight)
    {
        global_xheight_ = xheight;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::set_perform_close.
    internal void set_perform_close(bool perform)
    {
        perform_close_ = perform;
    }

    // devanagari_processing.h: ShiroRekhaSplitter::HasDifferentSplitStrategies. Returns true if the split
    // strategies for pageseg and ocr are different.
    internal bool HasDifferentSplitStrategies()
    {
        return pageseg_split_strategy_ != ocr_split_strategy_;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::Split. Top-level method to perform splitting based on the
    // current settings. Returns true if a split was actually performed. If split_for_pageseg is true, the
    // pageseg_split_strategy_ is used for splitting. If false, the ocr_split_strategy_ is used.
    internal bool Split(bool split_for_pageseg)
    {
        SplitStrategy split_strategy = split_for_pageseg ? pageseg_split_strategy_ : ocr_split_strategy_;
        if (split_strategy == SplitStrategy.NO_SPLIT)
        {
            return false; // Nothing to do.
        }
        if (split_strategy != SplitStrategy.MINIMAL_SPLIT && split_strategy != SplitStrategy.MAXIMAL_SPLIT)
        {
            throw new TessErrorException("ShiroRekhaSplitter::Split: ASSERT_HOST(split_strategy == MINIMAL_SPLIT || MAXIMAL_SPLIT) failed.");
        }
        Image? original = orig_pix_;
        if (original == null)
        {
            throw new TessErrorException("ShiroRekhaSplitter::Split: ASSERT_HOST(orig_pix_) failed.");
        }

        // Create a copy of original image to store the splitting output.
        Image splitted = original.Copy();

        // Determine all connected components in the input image. A close operation may be required prior to
        // this, depending on the current settings.
        Image pix_for_ccs = original.Clone();
        if (perform_close_ && global_xheight_ != kUnspecifiedXheight && segmentation_block_list_ == null)
        {
            // A global measure is available for xheight, but no local information exists.
            pix_for_ccs = PerformClose(original.Copy(), global_xheight_);
        }
        // The boxa of pixConnComp is not needed: its boxes are the boxes of the pixa.
        _ = pix_for_ccs.Pix!.ConnComp(out Pixa ccs, 8);

        // Iterate over all connected components. Get their bounding boxes and clip out the image regions
        // corresponding to these boxes from the original image. Conditionally run splitting on each of them.
        Boxa regions_to_clear = Boxa.Create(0);
        int num_ccs = ccs.Count;
        for (int i = 0; i < num_ccs; ++i)
        {
            Box box = ccs.GetBox(i, L_CLONE) ?? throw new TessErrorException("ShiroRekhaSplitter::Split: pixaGetBox failed.");
            Pix? word_pix_image = original.Pix!.ClipRectangle(box, out _);
            if (word_pix_image == null)
            {
                throw new TessErrorException("ShiroRekhaSplitter::Split: ASSERT_HOST(word_pix) failed.");
            }
            Image word_pix = new Image(word_pix_image);
            int xheight = GetXheightForCC(box);
            box.GetGeometry(out int x, out int y, out int w, out int h);

            // If some xheight measure is available, attempt to pre-eliminate small blobs from the shiro-rekha
            // process. This is primarily to save the CCs corresponding to punctuation marks/small dots etc which
            // are part of larger graphemes.
            if (xheight == kUnspecifiedXheight || (w > xheight / 3 && h > xheight / 2))
            {
                SplitWordShiroRekha(split_strategy, word_pix, xheight, x, y, regions_to_clear);
            }
        }

        // Actually clear the boxes now.
        for (int i = 0; i < regions_to_clear.Count; ++i)
        {
            Box box = regions_to_clear.GetBox(i, L_CLONE);
            splitted.Pix!.ClearInRect(box);
        }
        splitted_image_ = splitted;
        return true;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::PerformClose. Method to perform a close operation on the input
    // image. The xheight estimate decides the size of sel used.
    private static Image PerformClose(Image pix, int xheight_estimate)
    {
        // pixCloseBrick(pix, pix, ...) returns an error for a size below 1 (an xheight estimate below 8) and leaves
        // pix as it is; upstream ignores the error code.
        _ = LeptCompat.CallOrError(
            () => Pix.CloseBrick(pix.Pix!, pix.Pix!, xheight_estimate / 8, xheight_estimate / 3));
        return pix;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::GetXheightForCC. This method resolves the cc bbox to a particular
    // row and returns the row's xheight. This uses segmentation_block_list_ if available, else just returns the
    // global_xheight_ estimate currently set in the object.
    internal int GetXheightForCC(Box cc_bbox)
    {
        if (segmentation_block_list_ == null)
        {
            return global_xheight_;
        }
        // Compute the box coordinates in Tesseract's coordinate system.
        cc_bbox.GetGeometry(out int x, out int y, out int w, out int h);
        int page_height = orig_pix_!.Pix!.Height;
        TBOX bbox = new TBOX((short)x, (short)(page_height - y - h - 1), (short)(x + w), (short)(page_height - y - 1));

        // Iterate over all blocks.
        BLOCK_IT block_it = new BLOCK_IT(segmentation_block_list_);
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();

            // Iterate over all rows in the block.
            ROW_IT row_it = new ROW_IT(block.row_list());
            for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
            {
                ROW row = row_it.Data();
                if (!row.bounding_box().major_overlap(bbox))
                {
                    continue;
                }

                // Row could be skewed, warped, etc. Use the position of the box to determine the baseline position
                // of the row for that x-coordinate. Create a square TBOX whose baseline's mid-point lies at this
                // point and side is row's xheight. Take the overlap of this box with the input box and check if it
                // is a 'major overlap'. If so, this box lies in this row. In that case, return the xheight for
                // this row.
                float box_middle = (float)(0.5 * (bbox.left() + bbox.right()));
                int baseline = (int)(row.base_line(box_middle) + 0.5);
                TBOX test_box = new TBOX(
                    (short)(box_middle - row.x_height() / 2),
                    (short)baseline,
                    (short)(box_middle + row.x_height() / 2),
                    (short)(int)(baseline + row.x_height()));

                // Compute overlap. If it is a major overlap, this is the right row.
                if (bbox.major_overlap(test_box))
                {
                    return (int)row.x_height();
                }
            }
        }

        // No row found for this bbox.
        return kUnspecifiedXheight;
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::SplitWordShiroRekha. Returns a list of regions (boxes) which
    // should be cleared in the original image so as to perform shiro-rekha splitting. Pix is assumed to carry one
    // (or less) word only. Xheight measure could be the global estimate, the row estimate, or unspecified. If
    // unspecified, over splitting may occur, since a conservative estimate of stroke width along with an associated
    // multiplier is used in its place. It is advisable to have a specified xheight when splitting for
    // classification/training.
    // A vertical projection histogram of all the on-pixels in the input pix is computed. The maxima of this
    // histogram is regarded as an approximate location of the shiro-rekha. By descending on the maxima's peak on
    // both sides, stroke width of shiro-rekha is estimated.
    // A horizontal projection histogram is computed for a sub-image of the input image, which extends from just
    // below the shiro-rekha down to a certain leeway. The leeway depends on the input xheight, if provided, else a
    // conservative multiplier on approximate stroke width is used (which may lead to over-splitting).
    internal void SplitWordShiroRekha(SplitStrategy split_strategy, Image pix, int xheight, int word_left, int word_top,
                                     Boxa regions_to_clear)
    {
        if (split_strategy == SplitStrategy.NO_SPLIT)
        {
            return;
        }
        int width = pix.Pix!.Width;
        int height = pix.Pix.Height;

        // Statistically determine the yextents of the shiro-rekha.
        GetShiroRekhaYExtents(pix, out int shirorekha_top, out int shirorekha_bottom, out int shirorekha_ylevel);

        // Since the shiro rekha is also a stroke, its width is equal to the stroke width.
        int stroke_width = shirorekha_bottom - shirorekha_top + 1;

        // Some safeguards to protect CCs we do not want to be split. These are particularly useful when the word
        // wasn't eliminated earlier because xheight information was unavailable.
        if (shirorekha_ylevel > height / 2)
        {
            // Shirorekha shouldn't be in the bottom half of the word.
            return;
        }
        if (stroke_width > height / 3)
        {
            // Even the boldest of fonts shouldn't do this.
            return;
        }

        // Clear the ascender and descender regions of the word. Obtain a vertical projection histogram for the
        // resulting image.
        Box? box_to_clear = LeptCompat.CallOrNull(
            () => Box.Create(0, shirorekha_top - stroke_width / 3, width, 5 * stroke_width / 3));
        Image word_in_xheight = pix.Copy();
        if (box_to_clear != null)
        {
            word_in_xheight.Pix!.ClearInRect(box_to_clear);
        }

        // Also clear any pixels which are below shirorekha_bottom + some leeway. The leeway is set to xheight if the
        // information is available, else it is a multiplier applied to the stroke width.
        int leeway_to_keep = stroke_width * 3;
        if (xheight != kUnspecifiedXheight)
        {
            // This is because the xheight-region typically includes the shiro-rekha inside it, i.e., the top of the
            // xheight range corresponds to the top of shiro-rekha.
            leeway_to_keep = xheight - stroke_width;
        }
        int y = shirorekha_bottom + leeway_to_keep;
        if (box_to_clear != null)
        {
            box_to_clear.SetGeometry(-1, y, -1, height - y);
            word_in_xheight.Pix!.ClearInRect(box_to_clear);
        }

        PixelHistogram vert_hist = new PixelHistogram();
        vert_hist.ConstructVerticalCountHist(word_in_xheight);
        int[] hist = vert_hist.hist()!;

        // If the number of black pixel in any column of the image is less than a fraction of the stroke width, treat
        // it as noise / a stray mark. Perform these changes inside the vert_hist data itself, as that is used later
        // on as a bit vector for the final split decision at every column.
        for (int col = 0; col < width; ++col)
        {
            if (hist[col] <= stroke_width / 4)
            {
                hist[col] = 0;
            }
            else
            {
                hist[col] = 1;
            }
        }

        // In order to split the line at any point, we make sure that the width of the gap is at least half the
        // stroke width.
        int i = 0;
        int cur_component_width = 0;
        while (i < width)
        {
            if (hist[i] == 0)
            {
                int j = 0;
                while (i + j < width && hist[i + j] == 0)
                {
                    ++j;
                }
                if (j >= stroke_width / 2 && cur_component_width >= stroke_width / 2)
                {
                    // Perform a shiro-rekha split. The intervening region lies from i to i+j-1.
                    // A minimal single-pixel split makes the estimation of intra- and inter-word spacing easier during
                    // page layout analysis, whereas a maximal split may be needed for OCR, depending on how the
                    // engine was trained.
                    bool minimal_split = split_strategy == SplitStrategy.MINIMAL_SPLIT;
                    int split_width = minimal_split ? 1 : j;
                    int split_left = minimal_split ? i + (j / 2) - (split_width / 2) : i;
                    if (!minimal_split || (i != 0 && i + j != width))
                    {
                        Box? split_box = LeptCompat.CallOrNull(
                            () => Box.Create(word_left + split_left, word_top + shirorekha_top - stroke_width / 3,
                                             split_width, 5 * stroke_width / 3));
                        if (split_box != null)
                        {
                            regions_to_clear.AddBox(split_box, L_CLONE);
                            cur_component_width = 0;
                        }
                    }
                }
                i += j;
            }
            else
            {
                ++i;
                ++cur_component_width;
            }
        }
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::RefreshSegmentationWithNewBlobs. Refreshes the words in the
    // segmentation block list by using blobs in the input blob list. The segmentation block list must be set.
    internal void RefreshSegmentationWithNewBlobs(C_BLOB_LIST new_blobs)
    {
        // The segmentation block list must have been specified.
        if (segmentation_block_list_ == null)
        {
            throw new TessErrorException("ShiroRekhaSplitter::RefreshSegmentationWithNewBlobs: ASSERT_HOST(segmentation_block_list_) failed.");
        }
        // Upstream passes nullptr unless the debug image is on. A list that is passed in takes the blobs of a
        // word that has no match away from it (WERD::ConstructWerdWithNewBlobs appends them to it), so it must
        // be null here.
        OcrBlockFunctions.RefreshWordBlobsFromNewBlobs(segmentation_block_list_, new_blobs, null);
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::GetModeHeight. This method returns the computed mode-height of
    // blobs in the pix. It also prunes very small blobs from calculation. Could be used to provide a global xheight
    // estimate for images which have the same point-size text.
    internal static int GetModeHeight(Image pix)
    {
        Pix image = pix.Pix!;
        Boxa boxa = image.ConnComp(8);
        STATS heights = new STATS(0, image.Height - 1);
        heights.clear();
        for (int i = 0; i < boxa.Count; ++i)
        {
            Box box = boxa.GetBox(i, L_CLONE);
            box.GetGeometry(out _, out _, out int w, out int h);
            if (h >= 3 || w >= 3)
            {
                heights.add(h, 1);
            }
        }
        return heights.mode();
    }

    // devanagari_processing.cpp: ShiroRekhaSplitter::GetShiroRekhaYExtents. This method returns y-extents of the
    // shiro-rekha computed from the input word image.
    internal static void GetShiroRekhaYExtents(Image word_pix, out int shirorekha_top, out int shirorekha_bottom,
                                               out int shirorekha_ylevel)
    {
        // Compute a histogram from projecting the word on a vertical line.
        PixelHistogram hist_horiz = new PixelHistogram();
        hist_horiz.ConstructHorizontalCountHist(word_pix);
        int[] hist = hist_horiz.hist()!;

        // Get the ylevel where the top-line exists. This is basically the global maxima in the horizontal histogram.
        int topline_ylevel = hist_horiz.GetHistogramMaximum(out int topline_onpixel_count);

        // Get the upper and lower extents of the shiro rekha.
        int thresh = (topline_onpixel_count * 70) / 100;
        int ulimit = topline_ylevel;
        int llimit = topline_ylevel;
        while (ulimit > 0 && hist[ulimit] >= thresh)
        {
            --ulimit;
        }
        while (llimit < word_pix.Pix!.Height && hist[llimit] >= thresh)
        {
            ++llimit;
        }
        shirorekha_top = ulimit;
        shirorekha_bottom = llimit;
        shirorekha_ylevel = topline_ylevel;
    }
}
