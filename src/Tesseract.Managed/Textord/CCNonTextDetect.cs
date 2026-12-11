// Port of Tesseract 5.5.5 src/textord/ccnontextdetect.h and ccnontextdetect.cpp:
// CCNonTextDetect, including non-text mask construction and blob removal.
//
// Not ported, and why:
// - The destructor and delete calls: managed objects are collected. remove_cblob is still called
//   because it clears the blob reference before the BLOBNBOX is moved to the dead list.
// - The pixWrite, tprintf and ScrollView output: debug files, logging and graphics are not ported.
// - ImageFind::BoundsWithinRect is not on this branch yet (the M4.3 imagefind work is separate), so
//   its small helper is included here from imagefind.cpp to keep the upstream call and Leptonica
//   operation order without changing the parallel-task files.
//
// The ImageFind::BoundsWithinRect helper below uses the Leptonica.Managed ClipBoxToForeground,
// matching upstream pixClipBoxToForeground. The no-photo, small-photo-region and broad-photo-region
// cases are covered by M4.7's native differential harness.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;

namespace Tesseract.Textord;

/// <summary>Finds likely non-text image areas from connected components (ccnontextdetect.h: CCNonTextDetect).</summary>
internal sealed class CCNonTextDetect : BlobGrid
{
    // ccnontextdetect.cpp: kMaxSmallNeighboursPerPix. Max small neighbours per square grid pixel.
    private const double kMaxSmallNeighboursPerPix = 1.0 / 32;
    // ccnontextdetect.cpp: kMaxLargeOverlapsWithSmall.
    private const int kMaxLargeOverlapsWithSmall = 3;
    // ccnontextdetect.cpp: kMaxMediumOverlapsWithSmall.
    private const int kMaxMediumOverlapsWithSmall = 12;
    // ccnontextdetect.cpp: kMaxLargeOverlapsWithMedium.
    private const int kMaxLargeOverlapsWithMedium = 12;
    // ccnontextdetect.cpp: kOriginalNoiseMultiple.
    private const int kOriginalNoiseMultiple = 8;
    // ccnontextdetect.cpp: kPhotoOffsetFraction.
    private const double kPhotoOffsetFraction = 0.375;
    // ccnontextdetect.cpp: kMinGoodTextPARatio.
    private const double kMinGoodTextPARatio = 1.5;
    // imagefind.h: kNoisePadding.
    private const int kNoisePadding = 4;

    // ccnontextdetect.h: max_noise_count_. Max entry in noise_density_ before a cell is noisy.
    private readonly int max_noise_count_;
    // ccnontextdetect.h: noise_density_. Completed noise map used for secondary noise detection.
    private IntGrid? noise_density_;

    // ccnontextdetect.cpp: CCNonTextDetect::CCNonTextDetect.
    internal CCNonTextDetect(int gridsize, ICOORD bleft, ICOORD tright)
        : base(gridsize, bleft, tright)
    {
        max_noise_count_ = (int)(kMaxSmallNeighboursPerPix * gridsize * gridsize);
        noise_density_ = null;
    }

    // ccnontextdetect.cpp: CCNonTextDetect::ComputeNonTextMask.
    // Inserts blobs into the grids, computes the noise map and deletes components classified as non-text.
    internal Image ComputeNonTextMask(bool debug, Image photo_map, TO_BLOCK blob_block)
    {
        // Insert the smallest blobs into the grid.
        InsertBlobList(blob_block.small_blobs);
        InsertBlobList(blob_block.noise_blobs);
        // Add the medium blobs that don't have a good strokewidth neighbour.
        // Those that do go into good_grid as an antidote to spreading beyond the real reaches of a noise region.
        BlobGrid good_grid = new BlobGrid(gridsize(), bleft(), tright());
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blob_block.blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            double perimeter_area_ratio = blob.cblob()!.perimeter() / 4.0;
            perimeter_area_ratio *= perimeter_area_ratio / blob.enclosed_area();
            if (blob.GoodTextBlob() == 0 || perimeter_area_ratio < kMinGoodTextPARatio)
            {
                InsertBBox(true, true, blob);
            }
            else
            {
                good_grid.InsertBBox(true, true, blob);
            }
        }
        noise_density_ = ComputeNoiseDensity(debug, photo_map, good_grid);
        good_grid.Clear(); // Not needed any more.
        Image pix = noise_density_!.ThresholdToPix(max_noise_count_);
        // The pixWrite and ScrollView code in this function is debug output and is not ported.
        // Large and medium blobs are not text if they overlap with "a lot" of small blobs.
        MarkAndDeleteNonTextBlobs(blob_block.large_blobs, kMaxLargeOverlapsWithSmall, pix);
        MarkAndDeleteNonTextBlobs(blob_block.blobs, kMaxMediumOverlapsWithSmall, pix);
        // Clear the grid of small blobs and insert the medium blobs.
        Clear();
        InsertBlobList(blob_block.blobs);
        MarkAndDeleteNonTextBlobs(blob_block.large_blobs, kMaxLargeOverlapsWithMedium, pix);
        // Clear again before we start deleting the blobs in the grid.
        Clear();
        MarkAndDeleteNonTextBlobs(blob_block.noise_blobs, -1, pix);
        MarkAndDeleteNonTextBlobs(blob_block.small_blobs, -1, pix);
        MarkAndDeleteNonTextBlobs(blob_block.blobs, -1, pix);
        return pix;
    }

    // ccnontextdetect.cpp: CCNonTextDetect::ComputeNoiseDensity.
    // Sums small elements in each 3 by 3 cell neighbourhood and adjusts the density for photo areas and good blobs.
    private IntGrid ComputeNoiseDensity(bool debug, Image photo_map, BlobGrid good_grid)
    {
        IntGrid noise_counts = CountCellElements();
        IntGrid noise_density = noise_counts.NeighbourhoodSum();
        IntGrid good_counts = good_grid.CountCellElements();
        // Increase noise density in photo areas and trim it where good blobs show the original count was low.
        int height = photo_map.Pix!.Height;
        int photo_offset = Helpers.IntCastRounded(max_noise_count_ * kPhotoOffsetFraction);
        for (int y = 0; y < gridheight(); ++y)
        {
            for (int x = 0; x < gridwidth(); ++x)
            {
                int noise = noise_density.GridCellValue(x, y);
                if (max_noise_count_ < noise + photo_offset && noise <= max_noise_count_)
                {
                    // Test for photo.
                    int left = x * gridsize();
                    int right = left + gridsize();
                    int bottom = height - y * gridsize();
                    int top = bottom - gridsize();
                    if (BoundsWithinRect(photo_map, ref left, ref top, ref right, ref bottom))
                    {
                        noise_density.SetGridCell(x, y, noise + photo_offset);
                    }
                }
                // The upstream tprintf diagnostics for debug are not ported.
                if (noise > max_noise_count_ && good_counts.GridCellValue(x, y) > 0 &&
                    noise_counts.GridCellValue(x, y) * kOriginalNoiseMultiple <= max_noise_count_)
                {
                    noise_density.SetGridCell(x, y, 0);
                }
            }
        }
        return noise_density;
    }

    // ccnontextdetect.cpp: AttemptBoxExpansion (static helper).
    // Expands a box in one direction if that does not enter a zero-density cell, then tries a small round pad.
    private static TBOX AttemptBoxExpansion(TBOX box, IntGrid noise_density, int pad)
    {
        TBOX expanded_box = box;
        expanded_box.set_right(box.right() + pad);
        if (!noise_density.AnyZeroInRect(expanded_box))
        {
            return expanded_box;
        }
        expanded_box = box;
        expanded_box.set_left(box.left() - pad);
        if (!noise_density.AnyZeroInRect(expanded_box))
        {
            return expanded_box;
        }
        expanded_box = box;
        expanded_box.set_top(box.top() + pad);
        if (!noise_density.AnyZeroInRect(expanded_box))
        {
            return expanded_box;
        }
        expanded_box = box;
        expanded_box.set_bottom(box.bottom() + pad);
        if (!noise_density.AnyZeroInRect(expanded_box))
        {
            return expanded_box;
        }
        expanded_box = box;
        expanded_box.pad(kNoisePadding, kNoisePadding);
        if (!noise_density.AnyZeroInRect(expanded_box))
        {
            return expanded_box;
        }
        return box;
    }

    // ccnontextdetect.cpp: CCNonTextDetect::MarkAndDeleteNonTextBlobs.
    // Marks components classified as non-text in the mask and removes them from their source list.
    private void MarkAndDeleteNonTextBlobs(BLOBNBOX_LIST blobs, int max_blob_overlaps, Image nontext_mask)
    {
        // Preserve upstream 5.5.5's coordinate expression verbatim (including bleft().x()).
        int imageheight = tright().y() - bleft().x();
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        BLOBNBOX_LIST dead_blobs = new BLOBNBOX_LIST();
        BLOBNBOX_IT dead_it = new BLOBNBOX_IT(dead_blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX box = blob.bounding_box();
            if (!noise_density_!.RectMostlyOverThreshold(box, max_noise_count_) &&
                (max_blob_overlaps < 0 || !BlobOverlapsTooMuch(blob, max_blob_overlaps)))
            {
                blob.ClearNeighbours();
            }
            else
            {
                if (noise_density_!.AnyZeroInRect(box))
                {
                    // There is a danger that the bounding box may overlap real text, so render the outline.
                    Image blob_pix = blob.cblob()!.render_outline();
                    nontext_mask.Pix!.Rasterop(box.left(), imageheight - box.top(), box.width(), box.height(),
                                               L.PIX_SRC | L.PIX_DST, blob_pix.Pix!, 0, 0);
                    blob_pix.Destroy();
                }
                else
                {
                    if (box.area() < gridsize() * gridsize())
                    {
                        // Join small components to a bigger area without touching a zero-density cell.
                        box = AttemptBoxExpansion(box, noise_density_!, gridsize());
                    }
                    // All overlapped cells are non-zero, so just mark the rectangle.
                    nontext_mask.Pix!.Rasterop(box.left(), imageheight - box.top(), box.width(), box.height(),
                                               L.PIX_SET, null, 0, 0);
                }
                // The upstream ScrollView drawing is debug output and is not ported.
                // remove_cblob clears the blob reference before it is moved to dead_blobs.
                _ = blob.remove_cblob();
                dead_it.AddToEnd(blob_it.Extract()!);
            }
        }
    }

    // ccnontextdetect.cpp: CCNonTextDetect::BlobOverlapsTooMuch.
    // Returns true if the blob overlaps more than max_overlaps blobs in the current grid.
    private bool BlobOverlapsTooMuch(BLOBNBOX blob, int max_overlaps)
    {
        // Search the grid to see what intersects the blob.
        GridSearch<BLOBNBOX> rsearch = new GridSearch<BLOBNBOX>(this);
        TBOX box = blob.bounding_box();
        rsearch.StartRectSearch(box);
        rsearch.SetUniqueMode(true);
        BLOBNBOX? neighbour;
        int overlap_count = 0;
        while (overlap_count <= max_overlaps && (neighbour = rsearch.NextRectSearch()) != null)
        {
            if (box.major_overlap(neighbour.bounding_box()))
            {
                ++overlap_count;
                if (overlap_count > max_overlaps)
                {
                    return true;
                }
            }
        }
        return false;
    }

    // imagefind.cpp: ImageFind::BoundsWithinRect, included here because imagefind is a parallel M4.3 task.
    // Shrinks the rectangle to the foreground pixels and returns false when no foreground pixel exists.
    private static bool BoundsWithinRect(Image pix, ref int x_start, ref int y_start, ref int x_end, ref int y_end)
    {
        // boxCreate returns NULL for a negative size, and pixClipBoxToForeground then clips the whole image.
        int box_x = x_start;
        int box_y = y_start;
        int box_width = x_end - x_start;
        int box_height = y_end - y_start;
        Box? input_box = LeptCompat.CallOrNull(() => Box.Create(box_x, box_y, box_width, box_height));
        // The error code of pixClipBoxToForeground is ignored upstream: output_box stays NULL.
        Box? output_box = null;
        _ = LeptCompat.CallOrError(() => pix.Pix!.ClipBoxToForeground(input_box, out _, out output_box));
        bool result = output_box != null;
        if (result)
        {
            output_box!.GetGeometry(out int x, out int y, out int width, out int height);
            x_start = x;
            y_start = y;
            x_end = x + width;
            y_end = y + height;
        }
        return result;
    }
}
