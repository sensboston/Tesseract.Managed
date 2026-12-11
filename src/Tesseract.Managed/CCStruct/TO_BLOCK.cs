// Port of Tesseract 5.5.5 src/ccstruct/blobbox.h and blobbox.cpp, part 3: TO_BLOCK, the block of
// blobs and rows textord works on, and its list types.
//
// Not ported:
// - TO_BLOCK::print_rows: tprintf debug output.
// - TO_BLOCK::plot_noise_blobs and plot_graded_blobs: ScrollView drawing, compiled out with
//   GRAPHICS_DISABLED.
// - The destructor (~TO_BLOCK calls clear_blobnboxes on the six lists): the managed objects are
//   collected. BLOBNBOX.clear_blobnboxes itself is ported.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - TO_BLOCK_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here.
// - TO_BLOCK::rotate rotates blobs, underlines, noise_blobs, small_blobs and large_blobs, but not
//   small_word_blobs, as upstream does.
// - The size-filter ratios kMinMediumSizeRatio and kMaxMediumSizeRatio are double constants and the
//   products with the float line_size are double expressions.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using TO_ROW_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>;

namespace Tesseract.CCStruct;

/// <summary>A block of blobs and rows under construction (blobbox.h: TO_BLOCK).</summary>
internal sealed class TO_BLOCK : IntrusiveForwardList<TO_BLOCK>.Link
{
    // blobbox.cpp: kMinMediumSizeRatio. Min multiple of linesize for medium-sized blobs in
    // ReFilterBlobs.
    private const double kMinMediumSizeRatio = 0.25;
    // blobbox.cpp: kMaxMediumSizeRatio. Max multiple of linesize for medium-sized blobs in
    // ReFilterBlobs.
    private const double kMaxMediumSizeRatio = 4.0;

    internal BLOBNBOX_LIST blobs = new BLOBNBOX_LIST();             // medium size
    internal BLOBNBOX_LIST underlines = new BLOBNBOX_LIST();        // underline blobs
    internal BLOBNBOX_LIST noise_blobs = new BLOBNBOX_LIST();       // very small
    internal BLOBNBOX_LIST small_blobs = new BLOBNBOX_LIST();       // fairly small
    internal BLOBNBOX_LIST large_blobs = new BLOBNBOX_LIST();       // big blobs
    // Copies of the letters of small words which the layout analysis treats
    // as diacritics of very large text, see
    // StrokeWidth::SaveLetterOfSmallWord. Their boxes are reflected and
    // deskewed like those of the other lists.
    internal BLOBNBOX_LIST small_word_blobs = new BLOBNBOX_LIST();
    internal BLOCK? block;              // real block
    internal PITCH_TYPE pitch_decision; // how strong is decision
    internal float line_spacing;        // estimate
    // line_size is a lower-bound estimate of the font size in pixels of
    // the text in the block (with ascenders and descenders), being a small
    // (1.25) multiple of the median height of filtered blobs.
    // In most cases the font size will be bigger, but it will be closer
    // if the text is allcaps, or in a no-x-height script.
    internal float line_size;       // estimate
    internal float max_blob_size;   // line assignment limit
    internal float baseline_offset; // phase shift
    internal float xheight;         // median blob size
    internal float fixed_pitch;     // pitch or 0
    internal float kern_size;       // average non-space
    internal float space_size;      // average space
    internal int min_space;         // min definite space
    internal int max_nonspace;      // max definite
    internal float fp_space;        // sp if fixed pitch
    internal float fp_nonsp;        // nonsp if fixed pitch
    internal float pr_space;        // sp if prop
    internal float pr_nonsp;        // non sp if prop
    internal TO_ROW? key_row;       // starting row

    private readonly TO_ROW_LIST row_list = new TO_ROW_LIST(); // temporary rows

    // blobbox.h: TO_BLOCK::TO_BLOCK(). Empty.
    internal TO_BLOCK()
    {
        pitch_decision = PITCH_TYPE.PITCH_DUNNO;
        clear();
    }

    // blobbox.cpp: TO_BLOCK::TO_BLOCK(BLOCK *src_block).
    // Constructor to make a TO_BLOCK from a real block.
    internal TO_BLOCK(BLOCK src_block) // real block
    {
        clear();
        block = src_block;
    }

    // blobbox.cpp: TO_BLOCK::clear.
    // Zero out all scalar members.
    internal void clear()
    {
        block = null;
        pitch_decision = PITCH_TYPE.PITCH_DUNNO;
        line_spacing = 0.0f;
        line_size = 0.0f;
        max_blob_size = 0.0f;
        baseline_offset = 0.0f;
        xheight = 0.0f;
        fixed_pitch = 0.0f;
        kern_size = 0.0f;
        space_size = 0.0f;
        min_space = 0;
        max_nonspace = 0;
        fp_space = 0.0f;
        fp_nonsp = 0.0f;
        pr_space = 0.0f;
        pr_nonsp = 0.0f;
        key_row = null;
    }

    // blobbox.h: TO_BLOCK::get_rows. Access function.
    internal TO_ROW_LIST get_rows()
    {
        return row_list;
    }

    // blobbox.h: TO_BLOCK::rotate.
    // Rotate all the blobnbox lists and the underlying block. Then update the
    // median size statistic from the blobs list.
    internal void rotate(FCOORD rotation)
    {
        BLOBNBOX_LIST[] blobnbox_list = { blobs, underlines, noise_blobs, small_blobs, large_blobs };
        foreach (BLOBNBOX_LIST list in blobnbox_list)
        {
            BLOBNBOX_IT it = new BLOBNBOX_IT(list);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                it.Data().rotate(rotation);
            }
        }
        // Rotate the block
        AssertHost(block!.pdblk.poly_block() != null, "block->pdblk.poly_block() != nullptr");
        block.rotate(rotation);
        // Update the median size statistic from the blobs list.
        STATS widths = new STATS(0, block.pdblk.bounding_box().width() - 1);
        STATS heights = new STATS(0, block.pdblk.bounding_box().height() - 1);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            widths.add(blob_it.Data().bounding_box().width(), 1);
            heights.add(blob_it.Data().bounding_box().height(), 1);
        }
        block.set_median_size((int)(widths.median() + 0.5), (int)(heights.median() + 0.5));
    }

    // blobbox.cpp: SizeFilterBlobs.
    // Helper function to divide the input blobs over noise, small, medium
    // and large lists. Blobs small in height and (small in width or large in width)
    // go in the noise list. Dash (-) candidates go in the small list, and
    // medium and large are by height.
    // SIDE-EFFECT: reset all blobs to initial state by calling Init().
    private static void SizeFilterBlobs(int min_height, int max_height, BLOBNBOX_LIST src_list,
                                        BLOBNBOX_LIST noise_list, BLOBNBOX_LIST small_list,
                                        BLOBNBOX_LIST medium_list, BLOBNBOX_LIST large_list)
    {
        BLOBNBOX_IT noise_it = new BLOBNBOX_IT(noise_list);
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(small_list);
        BLOBNBOX_IT medium_it = new BLOBNBOX_IT(medium_list);
        BLOBNBOX_IT large_it = new BLOBNBOX_IT(large_list);
        for (BLOBNBOX_IT src_it = new BLOBNBOX_IT(src_list); !src_it.Empty(); src_it.Forward())
        {
            BLOBNBOX blob = src_it.Extract()!;
            blob.ReInit();
            int width = blob.bounding_box().width();
            int height = blob.bounding_box().height();
            if (height < min_height && (width < min_height || width > max_height))
            {
                noise_it.AddAfterThenMove(blob);
            }
            else if (height > max_height)
            {
                large_it.AddAfterThenMove(blob);
            }
            else if (height < min_height)
            {
                small_it.AddAfterThenMove(blob);
            }
            else
            {
                medium_it.AddAfterThenMove(blob);
            }
        }
    }

    // blobbox.cpp: TO_BLOCK::ReSetAndReFilterBlobs.
    // Reorganize the blob lists with a different definition of small, medium
    // and large, compared to the original definition.
    // Height is still the primary filter key, but medium width blobs of small
    // height become small, and very wide blobs of small height stay noise, along
    // with small dot-shaped blobs.
    internal void ReSetAndReFilterBlobs()
    {
        int min_height = Helpers.IntCastRounded(kMinMediumSizeRatio * line_size);
        int max_height = Helpers.IntCastRounded(kMaxMediumSizeRatio * line_size);
        BLOBNBOX_LIST noise_list = new BLOBNBOX_LIST();
        BLOBNBOX_LIST small_list = new BLOBNBOX_LIST();
        BLOBNBOX_LIST medium_list = new BLOBNBOX_LIST();
        BLOBNBOX_LIST large_list = new BLOBNBOX_LIST();
        SizeFilterBlobs(min_height, max_height, blobs, noise_list, small_list, medium_list, large_list);
        SizeFilterBlobs(min_height, max_height, large_blobs, noise_list, small_list, medium_list, large_list);
        SizeFilterBlobs(min_height, max_height, small_blobs, noise_list, small_list, medium_list, large_list);
        SizeFilterBlobs(min_height, max_height, noise_blobs, noise_list, small_list, medium_list, large_list);
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        blob_it.AddListAfter(medium_list);
        blob_it.SetToList(large_blobs);
        blob_it.AddListAfter(large_list);
        blob_it.SetToList(small_blobs);
        blob_it.AddListAfter(small_list);
        blob_it.SetToList(noise_blobs);
        blob_it.AddListAfter(noise_list);
    }

    // blobbox.cpp: TO_BLOCK::DeleteUnownedNoise.
    // Deletes noise blobs from all lists where not owned by a ColPartition.
    internal void DeleteUnownedNoise()
    {
        BLOBNBOX.CleanNeighbours(blobs);
        BLOBNBOX.CleanNeighbours(small_blobs);
        BLOBNBOX.CleanNeighbours(noise_blobs);
        BLOBNBOX.CleanNeighbours(large_blobs);
        BLOBNBOX.DeleteNoiseBlobs(blobs);
        BLOBNBOX.DeleteNoiseBlobs(small_blobs);
        BLOBNBOX.DeleteNoiseBlobs(noise_blobs);
        BLOBNBOX.DeleteNoiseBlobs(large_blobs);
    }

    // blobbox.cpp: TO_BLOCK::ComputeEdgeOffsets.
    // Computes and stores the edge offsets on each blob for use in feature
    // extraction, using greyscale if the supplied grey and thresholds pixes
    // are 8-bit or otherwise (if nullptr or not 8 bit) the original binary
    // edge step outlines.
    // Thresholds must either be the same size as grey or an integer down-scale
    // of grey.
    // See coutln.h for an explanation of edge offsets.
    internal void ComputeEdgeOffsets(Image? thresholds, Image? grey)
    {
        BLOBNBOX.ComputeEdgeOffsets(thresholds, grey, blobs);
        BLOBNBOX.ComputeEdgeOffsets(thresholds, grey, small_blobs);
        BLOBNBOX.ComputeEdgeOffsets(thresholds, grey, noise_blobs);
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("TO_BLOCK: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
