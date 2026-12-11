// Port of Tesseract 5.5.5 src/textord/tordmain.h and tordmain.cpp: the top level of textord for a
// page of blocks (SetBlobStrokeWidth, find_components, the blob size filters, the noise cleaners
// and the transfer of diacritics to words). The functions that are members of the Textord class
// in textord.h are members of the partial class Textord; the free functions are static members
// of it.
//
// Not ported:
// - The ScrollView drawing of filter_blobs (to_win, create_to_win, plot_graded_blobs,
//   plot_box_list), compiled out with GRAPHICS_DISABLED.
// - The tprintf output of the noise cleaners (testing_on in row_is_noise, textord_noise_debug,
//   the "Input image too large" message goes to the diagnostics sink) has no effect on the result.
//
// Notes on fidelity:
// - Float and double arithmetic follows the C++ expression types: float members multiplied by
//   the double parameters are double expressions narrowed on assignment, int16_t values stay short.
// - std::sort of the heights in NoiseXHeight is StdAlgorithms.Sort (the result of sorting
//   ints does not depend on the algorithm, but the rule is to use the one port).
// - delete of an extracted element is the garbage collector's job.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using CCStructBase = Tesseract.CCStruct.CCStruct;
using Image = Tesseract.CCStruct.Image;
using ROW_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ROW>.Iterator;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;

namespace Tesseract.Textord;

internal sealed partial class Textord
{
    // tordmain.cpp: MAX_NEAREST_DIST. For block skew stats.
    private const int MAX_NEAREST_DIST = 600;

    // tordmain.cpp: kMaxBoxAreaPerPerimeter.
    // Max area of the bounding box of a blob, per unit of outline perimeter,
    // for which SetBlobStrokeWidth computes the distance transform.
    private const int kMaxBoxAreaPerPerimeter = 128;

    // image.h: Image::getDataByte on the line that starts at the word offset row (Leptonica byte order).
    private static int GetByte(uint[] data, int row, int x)
    {
        return (int)((data[row + (x >> 2)] >> (24 - ((x & 3) << 3))) & 0xff);
    }

    /// <summary>The two STATS and the two images of SetBlobStrokeWidth, kept between blobs and pages instead of allocated per blob.</summary>
    internal sealed class StrokeWidthScratch
    {
        internal readonly STATS h_stats = new STATS(0, 1);
        internal readonly STATS v_stats = new STATS(0, 1);
        internal readonly Pix blob_pix = Pix.Create(1, 1, 1);
        internal readonly Pix dist_pix = Pix.Create(1, 1, 8);
    }

    // The memory of SetBlobStrokeWidth, kept between blobs and pages (one Textord per engine).
    private readonly StrokeWidthScratch stroke_scratch_ = new StrokeWidthScratch();

    // tordmain.cpp: SetBlobStrokeWidth.
    //
    // Set the horizontal and vertical stroke widths in the blob.
    internal static void SetBlobStrokeWidth(Image pix, BLOBNBOX blob)
    {
        SetBlobStrokeWidth(pix, blob, new StrokeWidthScratch());
    }

    // tordmain.cpp: SetBlobStrokeWidth, with the statistics of the previous call.
    internal static void SetBlobStrokeWidth(Image pix, BLOBNBOX blob, StrokeWidthScratch scratch)
    {
        // Cut the blob rectangle into a Pix.
        int pix_height = pix.Pix!.Height;
        TBOX box = blob.bounding_box();
        int width = box.width();
        int height = box.height();
        // The distance transform and the scans below cost the area of the box,
        // not the size of the blob. A thin blob whose box is out of proportion to
        // its outline (eg a ring or a diagonal line across the page) can make that
        // cost the whole page for a handful of pixels, so store zero widths
        // instead, which makes the users fall back on the area/perimeter estimate.
        if (blob.cblob() != null &&
            (long)width * height >
                (long)kMaxBoxAreaPerPerimeter * blob.cblob()!.perimeter())
        {
            blob.set_horz_stroke_width(0.0f);
            blob.set_vert_stroke_width(0.0f);
            return;
        }
        Box blob_pix_box = Box.Create(box.left(), pix_height - box.top(), width, height);
        Pix pix_blob = pix.Pix!.ClipRectangle(blob_pix_box, scratch.blob_pix, out _)!;
        Pix dist_pix = pix_blob.DistanceFunction(4, 8, L.L_BOUNDARY_BG, scratch.dist_pix);
        // Compute the stroke widths.
        uint[] data = dist_pix.Data;
        int wpl = dist_pix.Wpl;
        // Horizontal width of stroke.
        STATS h_stats = scratch.h_stats;
        h_stats.set_range(0, width);
        for (int y = 0; y < height; ++y)
        {
            int row = y * wpl;
            int row_above = row - wpl;
            int row_below = row + wpl;
            int prev_pixel = 0;
            int pixel = GetByte(data, row, 0);
            for (int x = 1; x < width; ++x)
            {
                int next_pixel = GetByte(data, row, x);
                // We are looking for a pixel that is equal to its vertical neighbours,
                // yet greater than its left neighbour.
                if (prev_pixel < pixel && (y == 0 || pixel == GetByte(data, row_above, x - 1)) &&
                    (y == height - 1 || pixel == GetByte(data, row_below, x - 1)))
                {
                    if (pixel > next_pixel)
                    {
                        // Single local max, so an odd width.
                        h_stats.add(pixel * 2 - 1, 1);
                    }
                    else if (pixel == next_pixel && x + 1 < width && pixel > GetByte(data, row, x + 1))
                    {
                        // Double local max, so an even width.
                        h_stats.add(pixel * 2, 1);
                    }
                }
                prev_pixel = pixel;
                pixel = next_pixel;
            }
        }
        // Vertical width of stroke.
        STATS v_stats = scratch.v_stats;
        v_stats.set_range(0, height);
        for (int x = 0; x < width; ++x)
        {
            int prev_pixel = 0;
            int pixel = GetByte(data, 0, x);
            for (int y = 1; y < height; ++y)
            {
                int row = y * wpl;
                int row_above = row - wpl;
                int row_below = row + wpl;
                int next_pixel = GetByte(data, row, x);
                // We are looking for a pixel that is equal to its horizontal neighbours,
                // yet greater than its upper neighbour.
                if (prev_pixel < pixel && (x == 0 || pixel == GetByte(data, row_above, x - 1)) &&
                    (x == width - 1 || pixel == GetByte(data, row_above, x + 1)))
                {
                    if (pixel > next_pixel)
                    {
                        // Single local max, so an odd width.
                        v_stats.add(pixel * 2 - 1, 1);
                    }
                    else if (pixel == next_pixel && y + 1 < height &&
                             pixel > GetByte(data, row_below, x))
                    {
                        // Double local max, so an even width.
                        v_stats.add(pixel * 2, 1);
                    }
                }
                prev_pixel = pixel;
                pixel = next_pixel;
            }
        }
        // Store the horizontal and vertical width in the blob, keeping both
        // widths if there is enough information, otherwise only the one with
        // the most samples.
        // If there are insufficient samples, store zero, rather than using
        // 2*area/perimeter, as the numbers that gives do not match the numbers
        // from the distance method.
        if (h_stats.get_total() >= (width + height) / 4)
        {
            blob.set_horz_stroke_width((float)h_stats.ile(0.5f));
            if (v_stats.get_total() >= (width + height) / 4)
            {
                blob.set_vert_stroke_width((float)v_stats.ile(0.5f));
            }
            else
            {
                blob.set_vert_stroke_width(0.0f);
            }
        }
        else
        {
            if (v_stats.get_total() >= (width + height) / 4 || v_stats.get_total() > h_stats.get_total())
            {
                blob.set_horz_stroke_width(0.0f);
                blob.set_vert_stroke_width((float)v_stats.ile(0.5f));
            }
            else
            {
                blob.set_horz_stroke_width(h_stats.get_total() > 2 ? (float)h_stats.ile(0.5f) : 0.0f);
                blob.set_vert_stroke_width(0.0f);
            }
        }
    }

    // tordmain.cpp: assign_blobs_to_blocks2.
    //
    // Make a list of TO_BLOCKs for portrait and landscape orientation.
    internal static void assign_blobs_to_blocks2(Image pix,
                                                 BLOCK_LIST blocks,           // blocks to process
                                                 TO_BLOCK_LIST port_blocks,   // output list
                                                 StrokeWidthScratch scratch)  // statistics of SetBlobStrokeWidth
    {
        BLOCK_IT block_it = new BLOCK_IT(blocks);
        C_BLOB_IT blob_it = new C_BLOB_IT();       // iterator
        BLOBNBOX_IT port_box_it = new BLOBNBOX_IT(); // iterator
        // destination iterator
        TO_BLOCK_IT port_block_it = new TO_BLOCK_IT(port_blocks);

        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();
            TO_BLOCK port_block = new TO_BLOCK(block);

            // Convert the good outlines to block->blob_list
            port_box_it.SetToList(port_block.blobs);
            blob_it.SetToList(block.blob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                C_BLOB blob = blob_it.Extract()!;
                BLOBNBOX newblob = new BLOBNBOX(blob); // Convert blob to BLOBNBOX.
                newblob.set_owns_cblob(true);
                SetBlobStrokeWidth(pix, newblob, scratch);
                port_box_it.AddAfterThenMove(newblob);
            }

            // Put the rejected outlines in block->noise_blobs, which allows them to
            // be reconsidered and sorted back into rows and recover outlines mistakenly
            // rejected.
            port_box_it.SetToList(port_block.noise_blobs);
            blob_it.SetToList(block.reject_blobs());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                C_BLOB blob = blob_it.Extract()!;
                BLOBNBOX newblob = new BLOBNBOX(blob); // Convert blob to BLOBNBOX.
                newblob.set_owns_cblob(true);
                SetBlobStrokeWidth(pix, newblob, scratch);
                port_box_it.AddAfterThenMove(newblob);
            }

            port_block_it.AddAfterThenMove(port_block);
        }
    }

    // tordmain.cpp: Textord::find_components.
    //
    // Find the C_OUTLINEs of the connected components in each block, put them
    // in C_BLOBs, and filter them by size, putting the different size
    // grades on different lists in the matching TO_BLOCK in to_blocks.
    internal void find_components(Image pix, BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks)
    {
        int width = pix.Pix!.Width;
        int height = pix.Pix!.Height;
        if (width > short.MaxValue || height > short.MaxValue)
        {
            TessLog.TPrintf("Input image too large! (" + width + ", " + height + ")\n");
            return; // Can't handle it.
        }

        BLOCK_IT block_it = new BLOCK_IT(blocks); // iterator
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();
            if (block.pdblk.poly_block() == null || block.pdblk.poly_block()!.IsText())
            {
                edgblob_.extract_edges(pix, block);
            }
        }

        assign_blobs_to_blocks2(pix, blocks, to_blocks, stroke_scratch_);
        ICOORD page_tr = new ICOORD((short)width, (short)height);
        filter_blobs(page_tr, to_blocks, !textord_test_landscape);
    }

    // tordmain.cpp: Textord::filter_blobs.
    //
    // Sort the blobs into sizes in all the blocks for later work.
    internal void filter_blobs(ICOORD page_tr,          // top right
                               TO_BLOCK_LIST blocks,    // output list
                               bool testing_on)         // for plotting
    {
        TO_BLOCK_IT block_it = new TO_BLOCK_IT(blocks); // destination iterator
        TO_BLOCK block;                                 // created block

        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            block = block_it.Data();
            block.line_size = filter_noise_blobs(block.blobs, block.noise_blobs, block.small_blobs,
                                                 block.large_blobs);
            if (block.line_size == 0)
            {
                block.line_size = 1;
            }
            block.line_spacing =
                (float)(block.line_size *
                        (CCStructBase.kDescenderFraction + CCStructBase.kXHeightFraction +
                         2 * CCStructBase.kAscenderFraction) /
                        CCStructBase.kXHeightFraction);
            block.line_size = (float)(block.line_size * textord_min_linesize.Value);
            block.max_blob_size = (float)(block.line_size * textord_excess_blobsize.Value);
        }
    }

    // tordmain.cpp: Textord::filter_noise_blobs.
    //
    // Move small blobs to a separate list.
    internal float filter_noise_blobs(BLOBNBOX_LIST src_list,     // original list
                                      BLOBNBOX_LIST noise_list,   // noise list
                                      BLOBNBOX_LIST small_list,   // small blobs
                                      BLOBNBOX_LIST large_list)   // large blobs
    {
        short height;                                // height of blob
        short width;                                 // of blob
        BLOBNBOX blob;                               // current blob
        float initial_x;                             // first guess
        BLOBNBOX_IT src_it = new BLOBNBOX_IT(src_list); // iterators
        BLOBNBOX_IT noise_it = new BLOBNBOX_IT(noise_list);
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(small_list);
        BLOBNBOX_IT large_it = new BLOBNBOX_IT(large_list);
        STATS size_stats = new STATS(0, MAX_NEAREST_DIST - 1);
        // blob heights
        float min_y; // size limits
        float max_y;
        float max_x;
        float max_height; // of good blobs

        for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
        {
            blob = src_it.Data();
            if (blob.bounding_box().height() < textord_max_noise_size)
            {
                noise_it.AddAfterThenMove(src_it.Extract()!);
            }
            else if (blob.enclosed_area() >= blob.bounding_box().height() *
                                                 blob.bounding_box().width() *
                                                 textord_noise_area_ratio.Value)
            {
                small_it.AddAfterThenMove(src_it.Extract()!);
            }
        }
        for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
        {
            size_stats.add(src_it.Data().bounding_box().height(), 1);
        }
        initial_x = (float)size_stats.ile(textord_initialx_ile.Value);
        max_y = (float)Math.Ceiling(initial_x *
                                    (CCStructBase.kDescenderFraction + CCStructBase.kXHeightFraction +
                                     2 * CCStructBase.kAscenderFraction) /
                                    CCStructBase.kXHeightFraction);
        min_y = MathF.Floor(initial_x / 2);
        max_x = (float)Math.Ceiling(initial_x * textord_width_limit.Value);
        small_it.MoveToFirst();
        for (small_it.MarkCyclePt(); !small_it.CycledList(); small_it.Forward())
        {
            height = small_it.Data().bounding_box().height();
            if (height > max_y)
            {
                large_it.AddAfterThenMove(small_it.Extract()!);
            }
            else if (height >= min_y)
            {
                src_it.AddAfterThenMove(small_it.Extract()!);
            }
        }
        size_stats.clear();
        for (src_it.MarkCyclePt(); !src_it.CycledList(); src_it.Forward())
        {
            height = src_it.Data().bounding_box().height();
            width = src_it.Data().bounding_box().width();
            if (height < min_y)
            {
                small_it.AddAfterThenMove(src_it.Extract()!);
            }
            else if (height > max_y || width > max_x)
            {
                large_it.AddAfterThenMove(src_it.Extract()!);
            }
            else
            {
                size_stats.add(height, 1);
            }
        }
        max_height = (float)size_stats.ile(textord_initialasc_ile.Value);
        max_height = (float)(max_height * CCStructBase.kXHeightCapRatio);
        if (max_height > initial_x)
        {
            initial_x = max_height;
        }
        return initial_x;
    }

    // tordmain.cpp: Textord::cleanup_nontext_block.
    // Fixes the block so it obeys all the rules:
    // Must have at least one ROW.
    // Must have at least one WERD.
    // WERDs contain a fake blob.
    internal void cleanup_nontext_block(BLOCK block)
    {
        // Non-text blocks must contain at least one row.
        ROW_IT row_it = new ROW_IT(block.row_list());
        if (row_it.Empty())
        {
            TBOX box = block.pdblk.bounding_box();
            float height = box.height();
            int[] xstarts = { box.left(), box.right() };
            double[] coeffs = { 0.0, 0.0, box.bottom() };
            ROW row = new ROW(1, xstarts, coeffs, height / 2.0f, height / 4.0f, height / 4.0f, 0, 1);
            row_it.AddAfterThenMove(row);
        }
        // Each row must contain at least one word.
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            ROW row = row_it.Data();
            WERD_IT w_it = new WERD_IT(row.word_list());
            if (w_it.Empty())
            {
                // Make a fake blob to put in the word.
                TBOX box = block.row_list().Singleton() ? block.pdblk.bounding_box() : row.bounding_box();
                C_BLOB blob = C_BLOB.FakeBlob(box);
                C_BLOB_LIST blobs = new C_BLOB_LIST();
                C_BLOB_IT blob_it = new C_BLOB_IT(blobs);
                blob_it.AddAfterThenMove(blob);
                WERD word = new WERD(blobs, 0, null);
                w_it.AddAfterThenMove(word);
            }
            // Each word must contain a fake blob.
            for (w_it.MarkCyclePt(); !w_it.CycledList(); w_it.Forward())
            {
                WERD word = w_it.Data();
                // Just assert that this is true, as it would be useful to find
                // out why it isn't.
                if (word.cblob_list().Empty())
                {
                    throw new TessErrorException("Textord.cleanup_nontext_block: ASSERT_HOST(!word->cblob_list()->empty()) failed.");
                }
            }
            row.recalc_bounding_box();
        }
    }

    // tordmain.cpp: Textord::cleanup_blocks.
    //
    // Delete empty blocks, rows from the page.
    internal void cleanup_blocks(bool clean_noise, BLOCK_LIST blocks)
    {
        BLOCK_IT block_it = new BLOCK_IT(blocks); // iterator
        ROW_IT row_it = new ROW_IT();             // row iterator

        int num_rows = 0;
        int num_rows_all = 0;
        int num_blocks = 0;
        int num_blocks_all = 0;
        for (block_it.MarkCyclePt(); !block_it.CycledList(); block_it.Forward())
        {
            BLOCK block = block_it.Data();
            if (block.pdblk.poly_block() != null && !block.pdblk.poly_block()!.IsText())
            {
                cleanup_nontext_block(block);
                continue;
            }
            num_rows = 0;
            num_rows_all = 0;
            if (clean_noise)
            {
                row_it.SetToList(block.row_list());
                for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
                {
                    ROW row = row_it.Data();
                    ++num_rows_all;
                    clean_small_noise_from_words(row);
                    if ((textord_noise_rejrows && !row.word_list().Empty() && clean_noise_from_row(row)) ||
                        row.word_list().Empty())
                    {
                        row_it.Extract(); // lose empty row.
                    }
                    else
                    {
                        if (textord_noise_rejwords)
                        {
                            clean_noise_from_words(row_it.Data());
                        }
                        if (textord_blshift_maxshift >= 0)
                        {
                            tweak_row_baseline(row, textord_blshift_maxshift, textord_blshift_xfraction);
                        }
                        ++num_rows;
                    }
                }
            }
            if (block.row_list().Empty())
            {
                block_it.Extract(); // Lose empty text blocks.
            }
            else
            {
                ++num_blocks;
            }
            ++num_blocks_all;
        }
    }

    // tordmain.cpp: NoiseXHeight.
    // Returns the size which the noise tests of a row use as its x-height.
    // A row which was made from text lines with different baselines, like those
    // of two columns with different line spacing in a single block, can get an
    // x-height which is much too small. Many of its characters then look like
    // blobs which are too tall for the row, and the row looks like noise.
    // Blobs of more than twice the x-height must be an exception: if a quarter
    // of the blobs is that tall, the x-height does not fit the row, and the
    // median height of the blobs is used in its place if it is larger.
    private static float NoiseXHeight(ROW row)
    {
        List<int> heights = new List<int>();
        WERD_IT word_it = new WERD_IT(row.word_list());
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            C_BLOB_IT blob_it = new C_BLOB_IT(word_it.Data().cblob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                heights.Add(blob_it.Data().bounding_box().height());
            }
        }
        float x_height = row.x_height();
        if (heights.Count != 0)
        {
            StdAlgorithms.Sort<int>(CollectionsMarshal.AsSpan(heights));
            int upper_quartile = heights[heights.Count * 3 / 4];
            int median = heights[heights.Count / 2];
            if (upper_quartile > 2 * x_height && median > x_height)
            {
                x_height = median;
            }
        }
        return x_height;
    }

    // tordmain.cpp: Textord::clean_noise_from_row.
    //
    // Move blobs of words from rows of garbage into the reject blobs list.
    internal bool clean_noise_from_row(ROW row) // row to clean
    {
        // The row must look like noise with its own x-height. If its blobs give
        // a different size, it must look like noise with that size, too, so the
        // second test can only keep a row which the first test rejects.
        if (!row_is_noise(row, row.x_height()))
        {
            return false;
        }
        float x_height = NoiseXHeight(row);
        return x_height == row.x_height() || row_is_noise(row, x_height);
    }

    // tordmain.cpp: Textord::row_is_noise.
    //
    // Return true if the row looks like garbage when its blobs are compared
    // with the given x-height.
    internal bool row_is_noise(ROW row,        // test for garbage
                               float x_height) // x-height for the tests
    {
        TBOX blob_box;            // bounding box
        C_BLOB blob;              // current blob
        C_OUTLINE outline;        // current outline
        WERD word;                // current word
        int blob_size;            // biggest size
        int trans_count = 0;      // no of transitions
        int trans_threshold;      // noise tolerance
        int dot_count;            // small objects
        int norm_count;           // normal objects
        int super_norm_count;     // real char-like
                                  // words of row
        WERD_IT word_it = new WERD_IT(row.word_list());
        C_BLOB_IT blob_it = new C_BLOB_IT();       // blob iterator
        C_OUTLINE_IT out_it = new C_OUTLINE_IT();  // outline iterator

        dot_count = 0;
        norm_count = 0;
        super_norm_count = 0;
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            word = word_it.Data(); // current word
                                   // blobs in word
            blob_it.SetToList(word.cblob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                if (!word.flag(WERD_FLAGS.W_DONT_CHOP))
                {
                    // get outlines
                    out_it.SetToList(blob.out_list());
                    for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
                    {
                        outline = out_it.Data();
                        blob_box = outline.bounding_box();
                        blob_size = blob_box.width() > blob_box.height() ? blob_box.width() : blob_box.height();
                        if (blob_size < textord_noise_sizelimit.Value * x_height)
                        {
                            dot_count++; // count small outlines
                        }
                        if (!outline.child().Empty() &&
                            blob_box.height() < (1 + textord_noise_syfract.Value) * x_height &&
                            blob_box.height() > (1 - textord_noise_syfract.Value) * x_height &&
                            blob_box.width() < (1 + textord_noise_sxfract.Value) * x_height &&
                            blob_box.width() > (1 - textord_noise_sxfract.Value) * x_height)
                        {
                            super_norm_count++; // count small outlines
                        }
                    }
                }
                else
                {
                    super_norm_count++;
                }
                blob_box = blob.bounding_box();
                blob_size = blob_box.width() > blob_box.height() ? blob_box.width() : blob_box.height();
                if (blob_size >= textord_noise_sizelimit.Value * x_height &&
                    blob_size < x_height * 2)
                {
                    // Avoid an integer division by zero if the parameter is not positive.
                    trans_threshold = textord_noise_sizefraction > 0 ? blob_size / textord_noise_sizefraction.Value
                                                                     : blob_size;
                    trans_count = blob.count_transitions(trans_threshold);
                    if (trans_count < textord_noise_translimit)
                    {
                        norm_count++;
                    }
                }
                else if (blob_box.height() > x_height * 2 &&
                         (!word_it.AtFirst() || !blob_it.AtFirst()))
                {
                    dot_count += 2;
                }
            }
        }
        // TODO: check whether `&& super_norm_count < textord_noise_sncount`should always be added here.
        bool rejected = dot_count > norm_count * textord_noise_normratio.Value &&
                        dot_count > 2;
        return super_norm_count < textord_noise_sncount && rejected;
    }

    // tordmain.cpp: Textord::clean_noise_from_words.
    //
    // Move blobs of words from rows of garbage into the reject blobs list.
    internal void clean_noise_from_words(ROW row) // row to clean
    {
        TBOX blob_box;           // bounding box
        C_BLOB blob;             // current blob
        C_OUTLINE outline;       // current outline
        WERD word;               // current word
        int blob_size;           // biggest size
        int trans_count;         // no of transitions
        int trans_threshold;     // noise tolerance
        int dot_count;           // small objects
        int norm_count;          // normal objects
        int dud_words;           // number discarded
        int ok_words;            // number remaining
        int word_index;          // current word
                                 // words of row
        WERD_IT word_it = new WERD_IT(row.word_list());
        C_BLOB_IT blob_it = new C_BLOB_IT();       // blob iterator
        C_OUTLINE_IT out_it = new C_OUTLINE_IT();  // outline iterator

        ok_words = word_it.Length();
        if (ok_words == 0 || textord_no_rejects)
        {
            return;
        }
        // was it chucked
        sbyte[] word_dud = new sbyte[ok_words];
        dud_words = 0;
        ok_words = 0;
        word_index = 0;
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            word = word_it.Data(); // current word
            dot_count = 0;
            norm_count = 0;
            // blobs in word
            blob_it.SetToList(word.cblob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                if (!word.flag(WERD_FLAGS.W_DONT_CHOP))
                {
                    // get outlines
                    out_it.SetToList(blob.out_list());
                    for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
                    {
                        outline = out_it.Data();
                        blob_box = outline.bounding_box();
                        blob_size = blob_box.width() > blob_box.height() ? blob_box.width() : blob_box.height();
                        if (blob_size < textord_noise_sizelimit.Value * row.x_height())
                        {
                            dot_count++; // count small outlines
                        }
                        if (!outline.child().Empty() &&
                            blob_box.height() < (1 + textord_noise_syfract.Value) * row.x_height() &&
                            blob_box.height() > (1 - textord_noise_syfract.Value) * row.x_height() &&
                            blob_box.width() < (1 + textord_noise_sxfract.Value) * row.x_height() &&
                            blob_box.width() > (1 - textord_noise_sxfract.Value) * row.x_height())
                        {
                            norm_count++; // count small outlines
                        }
                    }
                }
                else
                {
                    norm_count++;
                }
                blob_box = blob.bounding_box();
                blob_size = blob_box.width() > blob_box.height() ? blob_box.width() : blob_box.height();
                if (blob_size >= textord_noise_sizelimit.Value * row.x_height() &&
                    blob_size < row.x_height() * 2)
                {
                    // Avoid an integer division by zero if the parameter is not positive.
                    trans_threshold = textord_noise_sizefraction > 0 ? blob_size / textord_noise_sizefraction.Value
                                                                     : blob_size;
                    trans_count = blob.count_transitions(trans_threshold);
                    if (trans_count < textord_noise_translimit)
                    {
                        norm_count++;
                    }
                }
                else if (blob_box.height() > row.x_height() * 2 &&
                         (!word_it.AtFirst() || !blob_it.AtFirst()))
                {
                    dot_count += 2;
                }
            }
            if (dot_count > 2 && !word.flag(WERD_FLAGS.W_REP_CHAR))
            {
                if (dot_count > norm_count * textord_noise_normratio.Value * 2)
                {
                    word_dud[word_index] = 2;
                }
                else if (dot_count > norm_count * textord_noise_normratio.Value)
                {
                    word_dud[word_index] = 1;
                }
                else
                {
                    word_dud[word_index] = 0;
                }
            }
            else
            {
                word_dud[word_index] = 0;
            }
            if (word_dud[word_index] == 2)
            {
                dud_words++;
            }
            else
            {
                ok_words++;
            }
            word_index++;
        }

        word_index = 0;
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            if (word_dud[word_index] == 2 || (word_dud[word_index] == 1 && dud_words > ok_words))
            {
                word = word_it.Data(); // Current word.
                // Previously we threw away the entire word.
                // Now just aggressively throw all small blobs into the reject list, where
                // the classifier can decide whether they are actually needed.
                word.CleanNoise((float)(textord_noise_sizelimit.Value * row.x_height()));
            }
            word_index++;
        }
    }

    // tordmain.cpp: Textord::clean_small_noise_from_words.
    // Remove outlines that are a tiny fraction in either width or height
    // of the word height.
    internal void clean_small_noise_from_words(ROW row)
    {
        WERD_IT word_it = new WERD_IT(row.word_list());
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            WERD word = word_it.Data();
            int min_size = (int)(textord_noise_hfract.Value * word.bounding_box().height() + 0.5);
            C_BLOB_IT blob_it = new C_BLOB_IT(word.cblob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                C_BLOB blob = blob_it.Data();
                C_OUTLINE_IT out_it = new C_OUTLINE_IT(blob.out_list());
                for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
                {
                    C_OUTLINE outline = out_it.Data();
                    outline.RemoveSmallRecursive(min_size, out_it);
                }
                if (blob.out_list().Empty())
                {
                    blob_it.Extract();
                }
            }
            if (word.cblob_list().Empty())
            {
                if (!word_it.AtLast())
                {
                    // The next word is no longer a fuzzy non space if it was before,
                    // since the word before is about to be deleted.
                    WERD next_word = word_it.DataRelative(1);
                    if (next_word.flag(WERD_FLAGS.W_FUZZY_NON))
                    {
                        next_word.set_flag(WERD_FLAGS.W_FUZZY_NON, false);
                    }
                }
                word_it.Extract();
            }
        }
    }

    // tordmain.cpp: BlockGroup.
    // Local struct to hold a group of blocks.
    private sealed class BlockGroup
    {
        // Union of block bounding boxes.
        internal TBOX bounding_box;

        // Common rotation of the blocks.
        internal FCOORD rotation;

        // Angle of rotation.
        internal float angle;

        // Min xheight of the blocks.
        internal float min_xheight;

        // Collection of borrowed pointers to the blocks in the group.
        internal readonly List<BLOCK> blocks = new List<BLOCK>();

        // tordmain.cpp: BlockGroup::BlockGroup().
        internal BlockGroup()
        {
            rotation = new FCOORD(1.0f, 0.0f);
            angle = 0.0f;
            min_xheight = 1.0f;
        }

        // tordmain.cpp: BlockGroup::BlockGroup(BLOCK *block).
        internal BlockGroup(BLOCK block)
        {
            bounding_box = block.pdblk.bounding_box();
            rotation = block.re_rotation();
            angle = block.re_rotation().angle();
            min_xheight = block.x_height();
            blocks.Add(block);
        }
    }

    // tordmain.cpp: Textord::TransferDiacriticsToBlockGroups.
    // Groups blocks by rotation, then, for each group, makes a WordGrid and calls
    // TransferDiacriticsToWords to copy the diacritic blobs to the most
    // appropriate words in the group of blocks. Source blobs are not touched.
    internal void TransferDiacriticsToBlockGroups(BLOBNBOX_LIST diacritic_blobs, BLOCK_LIST blocks)
    {
        // Angle difference larger than this is too much to consider equal.
        // They should only be in multiples of M_PI/2 anyway.
        const double kMaxAngleDiff = 0.01; // About 0.6 degrees.
        List<BlockGroup> groups = new List<BlockGroup>();
        BLOCK_IT bk_it = new BLOCK_IT(blocks);
        for (bk_it.MarkCyclePt(); !bk_it.CycledList(); bk_it.Forward())
        {
            BLOCK block = bk_it.Data();
            if (block.pdblk.poly_block() != null && !block.pdblk.poly_block()!.IsText())
            {
                continue;
            }
            // Linear search of the groups to find a matching rotation.
            float block_angle = block.re_rotation().angle();
            int best_g = 0;
            float best_angle_diff = float.MaxValue;
            for (int g = 0; g < groups.Count; ++g)
            {
                BlockGroup group = groups[g];
                double angle_diff = Math.Abs(block_angle - group.angle);
                if (angle_diff > Math.PI)
                {
                    angle_diff = Math.Abs(angle_diff - 2.0 * Math.PI);
                }
                if (angle_diff < best_angle_diff)
                {
                    best_angle_diff = (float)angle_diff;
                    best_g = g;
                }
            }
            if (best_angle_diff > kMaxAngleDiff)
            {
                groups.Add(new BlockGroup(block));
            }
            else
            {
                groups[best_g].blocks.Add(block);
                groups[best_g].bounding_box = groups[best_g].bounding_box + block.pdblk.bounding_box();
                float x_height = block.x_height();
                if (x_height < groups[best_g].min_xheight)
                {
                    groups[best_g].min_xheight = x_height;
                }
            }
        }
        // Now process each group of blocks.
        List<WordWithBox> word_ptrs = new List<WordWithBox>();
        foreach (BlockGroup group in groups)
        {
            if (group.bounding_box.null_box())
            {
                continue;
            }
            BBGrid<WordWithBox> word_grid = new BBGrid<WordWithBox>((int)group.min_xheight, group.bounding_box.botleft(),
                                                                     group.bounding_box.topright());
            foreach (BLOCK b in group.blocks)
            {
                ROW_IT row_it = new ROW_IT(b.row_list());
                for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
                {
                    ROW row = row_it.Data();
                    // Put the words of the row into the grid.
                    WERD_IT w_it = new WERD_IT(row.word_list());
                    for (w_it.MarkCyclePt(); !w_it.CycledList(); w_it.Forward())
                    {
                        WERD word = w_it.Data();
                        WordWithBox box_word = new WordWithBox(word);
                        word_grid.InsertBBox(true, true, box_word);
                        // Save the pointer where it will be auto-deleted.
                        word_ptrs.Add(box_word);
                    }
                }
            }
            FCOORD rotation = group.rotation;
            // Make it a forward rotation that will transform blob coords to block.
            rotation.set_y(-rotation.y());
            TransferDiacriticsToWords(diacritic_blobs, rotation, word_grid);
        }
    }

    // tordmain.cpp: Textord::TransferDiacriticsToWords.
    // Places a copy of blobs that are near a word (after applying rotation to the
    // blob) in the most appropriate word, unless there is doubt, in which case a
    // blob can end up in two words. Source blobs are not touched.
    internal void TransferDiacriticsToWords(BLOBNBOX_LIST diacritic_blobs, FCOORD rotation,
                                            BBGrid<WordWithBox> word_grid)
    {
        GridSearch<WordWithBox> ws = new GridSearch<WordWithBox>(word_grid);
        BLOBNBOX_IT b_it = new BLOBNBOX_IT(diacritic_blobs);
        // Apply rotation to each blob before finding the nearest words. The rotation
        // allows us to only consider above/below placement and not left/right on
        // vertical text, because all text is horizontal here.
        for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
        {
            BLOBNBOX blobnbox = b_it.Data();
            TBOX blob_box = blobnbox.bounding_box();
            blob_box.rotate(rotation);
            ws.StartRectSearch(blob_box);
            // Above/below refer to word position relative to diacritic. Since some
            // scripts eg Kannada/Telugu habitually put diacritics below words, and
            // others eg Thai/Vietnamese/Latin put most diacritics above words, try
            // for both if there isn't much in it.
            WordWithBox? best_above_word = null;
            WordWithBox? best_below_word = null;
            int best_above_distance = 0;
            int best_below_distance = 0;
            for (WordWithBox? word = ws.NextRectSearch(); word != null; word = ws.NextRectSearch())
            {
                if (word.word().flag(WERD_FLAGS.W_REP_CHAR))
                {
                    continue;
                }
                TBOX word_box = word.true_bounding_box();
                int x_distance = blob_box.x_gap(word_box);
                int y_distance = blob_box.y_gap(word_box);
                if (x_distance > 0)
                {
                    // Arbitrarily divide x-distance by 2 if there is a major y overlap,
                    // and the word is to the left of the diacritic. If the
                    // diacritic is a dropped broken character between two words, this will
                    // help send all the pieces to a single word, instead of splitting them
                    // over the 2 words.
                    if (word_box.major_y_overlap(blob_box) && blob_box.left() > word_box.right())
                    {
                        x_distance /= 2;
                    }
                    y_distance += x_distance;
                }
                if (word_box.y_middle() > blob_box.y_middle() &&
                    (best_above_word == null || y_distance < best_above_distance))
                {
                    best_above_word = word;
                    best_above_distance = y_distance;
                }
                if (word_box.y_middle() <= blob_box.y_middle() &&
                    (best_below_word == null || y_distance < best_below_distance))
                {
                    best_below_word = word;
                    best_below_distance = y_distance;
                }
            }
            bool above_good = best_above_word != null &&
                              (best_below_word == null ||
                               best_above_distance < best_below_distance + blob_box.height());
            bool below_good = best_below_word != null && !ReferenceEquals(best_below_word, best_above_word) &&
                              (best_above_word == null ||
                               best_below_distance < best_above_distance + blob_box.height());
            if (below_good)
            {
                C_BLOB copied_blob = C_BLOB.deep_copy(blobnbox.cblob()!);
                copied_blob.rotate(rotation);
                // Put the blob into the word's reject blobs list.
                C_BLOB_IT blob_it = new C_BLOB_IT(best_below_word!.RejBlobs());
                blob_it.AddToEnd(copied_blob);
            }
            if (above_good)
            {
                C_BLOB copied_blob = C_BLOB.deep_copy(blobnbox.cblob()!);
                copied_blob.rotate(rotation);
                // Put the blob into the word's reject blobs list.
                C_BLOB_IT blob_it = new C_BLOB_IT(best_above_word!.RejBlobs());
                blob_it.AddToEnd(copied_blob);
            }
        }
    }

    // tordmain.cpp: tweak_row_baseline.
    //
    // Shift baseline to fit the blobs more accurately where they are
    // close enough.
    internal static void tweak_row_baseline(ROW row, double blshift_maxshift, double blshift_xfraction)
    {
        TBOX blob_box;      // bounding box
        C_BLOB blob;        // current blob
        WERD word;          // current word
        int blob_count;     // no of blobs
        int src_index;      // source segment
        int dest_index;     // destination segment
        float ydiff;        // baseline error
        float x_centre;     // centre of blob
                            // words of row
        WERD_IT word_it = new WERD_IT(row.word_list());
        C_BLOB_IT blob_it = new C_BLOB_IT(); // blob iterator

        blob_count = 0;
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            word = word_it.Data(); // current word
                                   // get total blobs
            blob_count += word.cblob_list().Length();
        }
        if (blob_count == 0)
        {
            return;
        }
        // spline segments
        int[] xstarts = new int[blob_count + row.baseline.segments + 1];
        // spline coeffs
        double[] coeffs = new double[(blob_count + row.baseline.segments) * 3];

        src_index = 0;
        dest_index = 0;
        xstarts[0] = row.baseline.xcoords![0];
        for (word_it.MarkCyclePt(); !word_it.CycledList(); word_it.Forward())
        {
            word = word_it.Data(); // current word
                                   // blobs in word
            blob_it.SetToList(word.cblob_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                blob = blob_it.Data();
                blob_box = blob.bounding_box();
                x_centre = (float)((blob_box.left() + blob_box.right()) / 2.0);
                ydiff = blob_box.bottom() - row.base_line(x_centre);
                if (ydiff < 0)
                {
                    ydiff = -ydiff / row.x_height();
                }
                else
                {
                    ydiff = ydiff / row.x_height();
                }
                if (ydiff < blshift_maxshift && blob_box.height() / row.x_height() > blshift_xfraction)
                {
                    if (xstarts[dest_index] >= x_centre)
                    {
                        xstarts[dest_index] = blob_box.left();
                    }
                    coeffs[dest_index * 3] = 0;
                    coeffs[dest_index * 3 + 1] = 0;
                    coeffs[dest_index * 3 + 2] = blob_box.bottom();
                    // shift it
                    dest_index++;
                    xstarts[dest_index] = blob_box.right() + 1;
                }
                else
                {
                    if (xstarts[dest_index] <= x_centre)
                    {
                        while (row.baseline.xcoords![src_index + 1] <= x_centre &&
                               src_index < row.baseline.segments - 1)
                        {
                            if (row.baseline.xcoords[src_index + 1] > xstarts[dest_index])
                            {
                                coeffs[dest_index * 3] = row.baseline.quadratics![src_index].a;
                                coeffs[dest_index * 3 + 1] = row.baseline.quadratics[src_index].b;
                                coeffs[dest_index * 3 + 2] = row.baseline.quadratics[src_index].c;
                                dest_index++;
                                xstarts[dest_index] = row.baseline.xcoords[src_index + 1];
                            }
                            src_index++;
                        }
                        coeffs[dest_index * 3] = row.baseline.quadratics![src_index].a;
                        coeffs[dest_index * 3 + 1] = row.baseline.quadratics[src_index].b;
                        coeffs[dest_index * 3 + 2] = row.baseline.quadratics[src_index].c;
                        dest_index++;
                        xstarts[dest_index] = row.baseline.xcoords[src_index + 1];
                    }
                }
            }
        }
        while (src_index < row.baseline.segments &&
               row.baseline.xcoords![src_index + 1] <= xstarts[dest_index])
        {
            src_index++;
        }
        while (src_index < row.baseline.segments)
        {
            coeffs[dest_index * 3] = row.baseline.quadratics![src_index].a;
            coeffs[dest_index * 3 + 1] = row.baseline.quadratics[src_index].b;
            coeffs[dest_index * 3 + 2] = row.baseline.quadratics[src_index].c;
            dest_index++;
            src_index++;
            xstarts[dest_index] = row.baseline.xcoords![src_index];
        }
        // turn to spline
        row.baseline = new QSPLINE(dest_index, xstarts, coeffs);
    }
}
