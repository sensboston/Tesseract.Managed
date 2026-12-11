// Port of Tesseract 5.5.5 src/textord/imagefind.cpp and imagefind.h.
//
// Not ported (debug and display only):
// - textord_tabfind_show_images and every use of it: the debug pixa (the DebugPixa parameter of
//   FindImages, ConnCompAndRectangularize and FindImagePartitions), the tprintf and Print calls in
//   ExpandImageIntoParts, the ScrollView window at the end of FindImagePartitions.
// - "delete part" on a ColPartition is ColPartition.Destroy (the destructor unlinks the partition
//   from its partners); the other deletes are left to the garbage collector. Pix, Boxa and Pixa destroy calls are dropped for the same reason.
//
// Notes on fidelity:
// - DeleteSmallImages keeps the upstream early return "if (part_grid != nullptr) return;", which
//   makes the function do nothing for every real grid. It is not corrected here.
// - TBOX is a struct: upstream TBOX* parameters are ref parameters, const TBOX& are values.

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using ColPartition_C_IT = Tesseract.CCUtil.ConsList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using ColPartitionGridSearch = Tesseract.Textord.GridSearch<Tesseract.Textord.ColPartition>;

namespace Tesseract.Textord;

/// <summary>Finds image regions in a binary page image.</summary>
internal static class ImageFind
{
    private const double kMinRectangularFraction = 0.125;
    private const double kMaxRectangularFraction = 0.75;
    private const double kMaxRectangularGradient = 0.1;
    private const int kMinImageFindSize = 100;
    private const int kMinWeakTextBlobs = 2;
    private const int kNoisePadding = 4; // imagefind.h: kNoisePadding.

    // imagefind.cpp: HScanForEdge.
    internal static bool HScanForEdge(uint[] data, int wpl, int x_start, int x_end, int min_count,
                                     int mid_width, int max_count, int y_end, int y_step, ref int y_start)
    {
        int mid_rows = 0;
        for (int y = y_start; y != y_end; y += y_step)
        {
            int pix_count = 0;
            int line = wpl * y;
            for (int x = x_start; x < x_end; ++x)
            {
                if ((data[line + (x >> 5)] & (0x80000000u >> (x & 31))) != 0)
                {
                    ++pix_count;
                }
            }
            if (mid_rows == 0 && pix_count < min_count)
            {
                continue;
            }
            if (mid_rows == 0)
            {
                y_start = y;
            }
            if (pix_count > max_count)
            {
                return true;
            }
            ++mid_rows;
            if (mid_rows > mid_width)
            {
                break;
            }
        }
        return false;
    }

    // imagefind.cpp: VScanForEdge.
    internal static bool VScanForEdge(uint[] data, int wpl, int y_start, int y_end, int min_count,
                                     int mid_width, int max_count, int x_end, int x_step, ref int x_start)
    {
        int mid_cols = 0;
        for (int x = x_start; x != x_end; x += x_step)
        {
            int pix_count = 0;
            int line = y_start * wpl;
            for (int y = y_start; y < y_end; ++y, line += wpl)
            {
                if ((data[line + (x >> 5)] & (0x80000000u >> (x & 31))) != 0)
                {
                    ++pix_count;
                }
            }
            if (mid_cols == 0 && pix_count < min_count)
            {
                continue;
            }
            if (mid_cols == 0)
            {
                x_start = x;
            }
            if (pix_count > max_count)
            {
                return true;
            }
            ++mid_cols;
            if (mid_cols > mid_width)
            {
                break;
            }
        }
        return false;
    }

    // imagefind.cpp: pixNearlyRectangular.
    internal static bool pixNearlyRectangular(Image pix, double min_fraction, double max_fraction,
                                             double max_skew_gradient, out int x_start, out int y_start,
                                             out int x_end, out int y_end)
    {
        x_start = 0;
        Pix source = pix.Pix!;
        x_end = source.Width;
        y_start = 0;
        y_end = source.Height;
        uint[] data = source.Data;
        int wpl = source.Wpl;
        bool any_cut;
        bool left_done = false;
        bool right_done = false;
        bool top_done = false;
        bool bottom_done = false;
        do
        {
            any_cut = false;
            int width = x_end - x_start;
            int min_count = (int)(width * min_fraction);
            int max_count = (int)(width * max_fraction);
            int edge_width = (int)(width * max_skew_gradient);
            if (HScanForEdge(data, wpl, x_start, x_end, min_count, edge_width, max_count, y_end, 1, ref y_start) &&
                !top_done)
            {
                top_done = true;
                any_cut = true;
            }
            --y_end;
            if (HScanForEdge(data, wpl, x_start, x_end, min_count, edge_width, max_count, y_start, -1, ref y_end) &&
                !bottom_done)
            {
                bottom_done = true;
                any_cut = true;
            }
            ++y_end;
            int height = y_end - y_start;
            min_count = (int)(height * min_fraction);
            max_count = (int)(height * max_fraction);
            edge_width = (int)(height * max_skew_gradient);
            if (VScanForEdge(data, wpl, y_start, y_end, min_count, edge_width, max_count, x_end, 1, ref x_start) &&
                !left_done)
            {
                left_done = true;
                any_cut = true;
            }
            --x_end;
            if (VScanForEdge(data, wpl, y_start, y_end, min_count, edge_width, max_count, x_start, -1, ref x_end) &&
                !right_done)
            {
                right_done = true;
                any_cut = true;
            }
            ++x_end;
        } while (any_cut);
        return left_done && right_done && top_done && bottom_done;
    }

    // imagefind.cpp: ConnCompAndRectangularize.
    internal static void ConnCompAndRectangularize(Image pix, out Boxa boxa, out Pixa pixa,
                                                  out Boxa mask_boxa, out Pixa mask_pixa)
    {
        boxa = pix.Pix!.ConnComp(out Pixa components, 8);
        pixa = components;
        mask_boxa = boxa.Copy(L.L_COPY);
        mask_pixa = pixa.Copy(L.L_COPY_CLONE);
        int npixes = pixa.Count;
        for (int i = 0; i < npixes; ++i)
        {
            Pix img_pix = pixa!.GetPix(i, L.L_CLONE);
            if (pixNearlyRectangular(new Image(img_pix), kMinRectangularFraction, kMaxRectangularFraction,
                                     kMaxRectangularGradient, out int x_start, out int y_start,
                                     out int x_end, out int y_end))
            {
                Pix simple_pix = Pix.Create(x_end - x_start, y_end - y_start, 1);
                simple_pix.SetAll();
                pixa.ReplacePix(i, simple_pix, null);
                Box old_box = boxa.GetBox(i, L.L_CLONE);
                Box simple_box = Box.Create(old_box.X + x_start, old_box.Y + y_start,
                                            x_end - x_start, y_end - y_start);
                boxa.ReplaceBox(i, simple_box);
            }
        }
    }

    // imagefind.cpp: FindImages.
    internal static Image FindImages(Image pix)
    {
        int width = pix.Pix!.Width;
        int height = pix.Pix!.Height;
        if (width / 2 < kMinImageFindSize || height / 2 < kMinImageFindSize)
        {
            return new Image(Pix.Create(width, height, 1));
        }
        Pix pixr = pix.Pix!.ReduceRankBinaryCascade(1, 0, 0, 0);
        // pixGenerateHalftoneMask returns NULL on an error, with ht_found still 0.
        bool ht_found = false;
        Pix? pixht2 = LeptCompat.CallOrNull(() => pixr.GenerateHalftoneMask(out _, out ht_found, null));
        if (!ht_found || pixht2 == null)
        {
            return new Image(Pix.Create(width, height, 1));
        }
        Pix pixht = pixht2.ExpandReplicate(2);
        Pix pixt = Pix.SeedfillBinary(null, pixht, pix.Pix!, 8);
        Pix.Or(pixht, pixht, pixt);
        Pix pixfinemask = pixht.ReduceRankBinaryCascade(1, 1, 3, 3);
        Pix.DilateBrick(pixfinemask, pixfinemask, 5, 5);
        Pix pixreduced = pixht.ReduceRankBinaryCascade(1, 1, 1, 1);
        Pix pixreduced2 = pixreduced.ReduceRankBinaryCascade(3, 3, 3, 0);
        Pix.DilateBrick(pixreduced2, pixreduced2, 5, 5);
        Pix pixcoarsemask = pixreduced2.ExpandReplicate(8);
        Pix.And(pixcoarsemask, pixcoarsemask, pixfinemask);
        Pix.DilateBrick(pixcoarsemask, pixcoarsemask, 3, 3);
        Pix pixmask = pixcoarsemask.ExpandReplicate(16);
        Pix.And(pixht, pixht, pixmask);
        Pix result = Pix.Create(width, height, 1);
        Pix.Or(result, result, pixht);
        return new Image(result);
    }

    // imagefind.cpp: BoundsWithinRect.
    internal static bool BoundsWithinRect(Image pix, ref int x_start, ref int y_start,
                                          ref int x_end, ref int y_end)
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
        if (output_box == null)
        {
            return false;
        }
        x_start = output_box.X;
        y_start = output_box.Y;
        x_end = output_box.X + output_box.Width;
        y_end = output_box.Y + output_box.Height;
        return true;
    }

    // imagefind.cpp: ColorDistanceFromLine.
    internal static double ColorDistanceFromLine(ReadOnlySpan<byte> line1, ReadOnlySpan<byte> line2,
                                                 ReadOnlySpan<byte> point)
    {
        int[] line_vector = new int[4];
        int[] point_vector = new int[4];
        for (int i = 0; i < 4; ++i)
        {
            line_vector[i] = (int)line2[i] - line1[i];
            point_vector[i] = (int)point[i] - line1[i];
        }
        line_vector[3] = 0;
        int[] cross = new int[4];
        cross[0] = line_vector[1] * point_vector[2] - line_vector[2] * point_vector[1];
        cross[1] = line_vector[2] * point_vector[0] - line_vector[0] * point_vector[2];
        cross[2] = line_vector[0] * point_vector[1] - line_vector[1] * point_vector[0];
        cross[3] = 0;
        double cross_sq = 0.0;
        double line_sq = 0.0;
        for (int j = 0; j < 4; ++j)
        {
            cross_sq += (double)cross[j] * cross[j];
            line_sq += (double)line_vector[j] * line_vector[j];
        }
        if (line_sq == 0.0)
        {
            return 0.0;
        }
        return cross_sq / line_sq;
    }

    // imagefind.cpp: BlankImageInBetween.
    internal static bool BlankImageInBetween(TBOX box1, TBOX box2, TBOX im_box,
                                             FCOORD rotation, Image pix)
    {
        TBOX search_box = box1;
        search_box += box2;
        if (box1.x_gap(box2) >= box1.y_gap(box2))
        {
            if (box1.x_gap(box2) <= 0)
            {
                return true;
            }
            search_box.set_left(Math.Min(box1.right(), box2.right()));
            search_box.set_right(Math.Max(box1.left(), box2.left()));
        }
        else
        {
            if (box1.y_gap(box2) <= 0)
            {
                return true;
            }
            search_box.set_top(Math.Max(box1.bottom(), box2.bottom()));
            search_box.set_bottom(Math.Min(box1.top(), box2.top()));
        }
        return CountPixelsInRotatedBox(search_box, im_box, rotation, pix) == 0;
    }

    // imagefind.cpp: CountPixelsInRotatedBox.
    internal static int CountPixelsInRotatedBox(TBOX box, TBOX im_box, FCOORD rotation, Image pix)
    {
        box &= im_box;
        if (box.null_box())
        {
            return 0;
        }
        box.rotate(rotation);
        TBOX rotated_im_box = im_box;
        rotated_im_box.rotate(rotation);
        TBOX rotated_box = box;
        Pix src_pix = pix.Pix!;
        int src_x = box.left() - rotated_im_box.left();
        int src_y = rotated_im_box.top() - box.top();
        if (src_pix.Depth == 1 && rotated_box.width() > 0 && rotated_box.height() > 0)
        {
            // Same result as copying the rectangle into a new 1 bpp pix and counting it, without
            // allocating that pix: the rectangle is clipped to the source like Rasterop does.
            return CountOnPixelsInRect(src_pix, src_x, src_y, rotated_box.width(), rotated_box.height());
        }
        // The rotated box can be empty (width() and height() are 0 for a null box). pixCreate then
        // returns NULL, pixRasterop and pixCountPixels of a NULL pix fail and the result stays 0.
        Pix? rect_pix = LeptCompat.CallOrNull(() => Pix.Create(rotated_box.width(), rotated_box.height(), 1));
        if (rect_pix == null)
        {
            return 0;
        }
        rect_pix.Rasterop(0, 0, box.width(), box.height(), L.PIX_SRC, src_pix, src_x, src_y);
        return rect_pix.CountPixels(null);
    }

    // Counts the ON pixels of the rectangle (x, y, w, h) of a 1 bpp pix, clipped to the pix. This
    // replaces the temporary pix of CountPixelsInRotatedBox (pixCreate + pixRasterop +
    // pixCountPixels) and gives the same count.
    private static int CountOnPixelsInRect(Pix src, int x, int y, int w, int h)
    {
        int src_w;
        int src_h;
        int src_d;
        src.GetDimensions(out src_w, out src_h, out src_d);
        int x0 = Math.Max(x, 0);
        int y0 = Math.Max(y, 0);
        int x1 = Math.Min(x + w, src_w);
        int y1 = Math.Min(y + h, src_h);
        if (x1 <= x0 || y1 <= y0)
        {
            return 0;
        }
        uint[] data = src.Data;
        int wpl = src.Wpl;
        int first_word = x0 >> 5;
        int last_word = (x1 - 1) >> 5;
        uint first_mask = 0xffffffffU >> (x0 & 31);
        uint last_mask = 0xffffffffU << (31 - ((x1 - 1) & 31));
        int sum = 0;
        for (int row = y0; row < y1; ++row)
        {
            int line = row * wpl;
            if (first_word == last_word)
            {
                sum += System.Numerics.BitOperations.PopCount(data[line + first_word] & first_mask & last_mask);
                continue;
            }
            sum += System.Numerics.BitOperations.PopCount(data[line + first_word] & first_mask);
            for (int word = first_word + 1; word < last_word; ++word)
            {
                sum += System.Numerics.BitOperations.PopCount(data[line + word]);
            }
            sum += System.Numerics.BitOperations.PopCount(data[line + last_word] & last_mask);
        }
        return sum;
    }

    // imagefind.cpp: struct MaskComponent. A connected component of the image mask as it is in the
    // mask, which can be much less than the rectangle which is made of it.
    private sealed class MaskComponent
    {
        internal Image pix = new Image(null); // The pixels of the component.
        internal TBOX box;                    // Their bounding box in the coordinates of the partitions.
        internal FCOORD rerotation;           // Rotates these coordinates to match the image.
    }

    // ASSERT_HOST. Throws the same kind of error as the upstream assert.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("ImageFind: ASSERT_HOST failed.");
        }
    }

    // imagefind.cpp: AttemptToShrinkBox.
    // The box given by slice contains some black pixels, but not necessarily over the whole box.
    // Shrink the x bounds of slice, but not the y bounds until there is at least one black pixel in
    // the outermost columns.
    private static void AttemptToShrinkBox(FCOORD rotation, FCOORD rerotation, TBOX im_box, Image pix,
                                           ref TBOX slice)
    {
        TBOX rotated_box = slice;
        rotated_box.rotate(rerotation);
        TBOX rotated_im_box = im_box;
        rotated_im_box.rotate(rerotation);
        int left = rotated_box.left() - rotated_im_box.left();
        int right = rotated_box.right() - rotated_im_box.left();
        int top = rotated_im_box.top() - rotated_box.top();
        int bottom = rotated_im_box.top() - rotated_box.bottom();
        BoundsWithinRect(pix, ref left, ref top, ref right, ref bottom);
        top = rotated_im_box.top() - top;
        bottom = rotated_im_box.top() - bottom;
        left += rotated_im_box.left();
        right += rotated_im_box.left();
        rotated_box.set_to_given_coords(left, bottom, right, top);
        rotated_box.rotate(rotation);
        slice.set_left(rotated_box.left());
        slice.set_right(rotated_box.right());
    }

    // imagefind.cpp: CutChunkFromParts.
    // The meat of cutting a polygonal image around text. Cuts box out of each element of part_list
    // that it overlaps; each modified ColPartition is replaced in place in the list by up to 3 output
    // partitions (above, left, right, below the box, in that order).
    private static void CutChunkFromParts(TBOX box, TBOX im_box, FCOORD rotation, FCOORD rerotation,
                                          Image pix, ColPartition_LIST part_list)
    {
        AssertHost(!part_list.Empty());
        ColPartition_IT part_it = new ColPartition_IT(part_list);
        do
        {
            ColPartition part = part_it.Data();
            TBOX part_box = part.bounding_box();
            if (part_box.overlap(box))
            {
                // This part must be cut and replaced with the remains. There are up to 4 pieces to be
                // made. Start with the first one and use add_before_stay_put. For each piece if it has
                // no black pixels left, just don't make the box.
                // Above box.
                if (box.top() < part_box.top())
                {
                    TBOX slice = part_box;
                    slice.set_bottom(box.top());
                    if (CountPixelsInRotatedBox(slice, im_box, rerotation, pix) > 0)
                    {
                        AttemptToShrinkBox(rotation, rerotation, im_box, pix, ref slice);
                        part_it.AddBeforeStayPut(ColPartition.FakePartition(slice, PolyBlockType.PT_UNKNOWN,
                                                                            BlobRegionType.BRT_POLYIMAGE,
                                                                            BlobTextFlowType.BTFT_NONTEXT));
                    }
                }
                // Left of box.
                if (box.left() > part_box.left())
                {
                    TBOX slice = part_box;
                    slice.set_right(box.left());
                    if (box.top() < part_box.top())
                    {
                        slice.set_top(box.top());
                    }
                    if (box.bottom() > part_box.bottom())
                    {
                        slice.set_bottom(box.bottom());
                    }
                    if (CountPixelsInRotatedBox(slice, im_box, rerotation, pix) > 0)
                    {
                        AttemptToShrinkBox(rotation, rerotation, im_box, pix, ref slice);
                        part_it.AddBeforeStayPut(ColPartition.FakePartition(slice, PolyBlockType.PT_UNKNOWN,
                                                                            BlobRegionType.BRT_POLYIMAGE,
                                                                            BlobTextFlowType.BTFT_NONTEXT));
                    }
                }
                // Right of box.
                if (box.right() < part_box.right())
                {
                    TBOX slice = part_box;
                    slice.set_left(box.right());
                    if (box.top() < part_box.top())
                    {
                        slice.set_top(box.top());
                    }
                    if (box.bottom() > part_box.bottom())
                    {
                        slice.set_bottom(box.bottom());
                    }
                    if (CountPixelsInRotatedBox(slice, im_box, rerotation, pix) > 0)
                    {
                        AttemptToShrinkBox(rotation, rerotation, im_box, pix, ref slice);
                        part_it.AddBeforeStayPut(ColPartition.FakePartition(slice, PolyBlockType.PT_UNKNOWN,
                                                                            BlobRegionType.BRT_POLYIMAGE,
                                                                            BlobTextFlowType.BTFT_NONTEXT));
                    }
                }
                // Below box.
                if (box.bottom() > part_box.bottom())
                {
                    TBOX slice = part_box;
                    slice.set_top(box.bottom());
                    if (CountPixelsInRotatedBox(slice, im_box, rerotation, pix) > 0)
                    {
                        AttemptToShrinkBox(rotation, rerotation, im_box, pix, ref slice);
                        part_it.AddBeforeStayPut(ColPartition.FakePartition(slice, PolyBlockType.PT_UNKNOWN,
                                                                            BlobRegionType.BRT_POLYIMAGE,
                                                                            BlobTextFlowType.BTFT_NONTEXT));
                    }
                }
                part.DeleteBoxes();
                part_it.Extract();
                part.Destroy();
            }
            part_it.Forward();
        } while (!part_it.AtFirst());
    }

    // imagefind.cpp: DivideImageIntoParts.
    // Starts with the bounding box of the image component and cuts it up so that it doesn't intersect
    // text where possible. Strong fully contained horizontal text is marked as text on image, and
    // does not cause a division of the image.
    private static void DivideImageIntoParts(TBOX im_box, FCOORD rotation, FCOORD rerotation, Image pix,
                                             ColPartitionGridSearch rectsearch, ColPartition_LIST part_list)
    {
        // Add the full im_box partition to the list to begin with.
        ColPartition pix_part = ColPartition.FakePartition(im_box, PolyBlockType.PT_UNKNOWN,
                                                           BlobRegionType.BRT_RECTIMAGE,
                                                           BlobTextFlowType.BTFT_NONTEXT);
        ColPartition_IT part_it = new ColPartition_IT(part_list);
        part_it.AddAfterThenMove(pix_part);

        rectsearch.StartRectSearch(im_box);
        ColPartition? part;
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            TBOX part_box = part.bounding_box();
            if (part_box.contains(im_box) && part.flow() >= BlobTextFlowType.BTFT_CHAIN)
            {
                // This image is completely covered by an existing text partition.
                for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
                {
                    ColPartition covered_part = part_it.Extract()!;
                    covered_part.DeleteBoxes();
                    covered_part.Destroy();
                }
            }
            else if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN)
            {
                // Text intersects the box.
                TBOX overlap_box = part_box.intersection(im_box);
                // Intersect it with the image box.
                int black_area = CountPixelsInRotatedBox(overlap_box, im_box, rerotation, pix);
                if (black_area * 2 < part_box.area() || !im_box.contains(part_box))
                {
                    // Eat a piece out of the image. Pad it so that pieces eaten out look decent.
                    int padding = part.blob_type() == BlobRegionType.BRT_VERT_TEXT ? part_box.width() : part_box.height();
                    part_box.set_top(part_box.top() + padding / 2);
                    part_box.set_bottom(part_box.bottom() - padding / 2);
                    CutChunkFromParts(part_box, im_box, rotation, rerotation, pix, part_list);
                }
                else
                {
                    // Strong overlap with the black area, so call it text on image.
                    part.set_flow(BlobTextFlowType.BTFT_TEXT_ON_IMAGE);
                }
            }
            if (part_list.Empty())
            {
                break;
            }
        }
    }

    // imagefind.cpp: ExpandImageLeft.
    // Search for the rightmost text that overlaps vertically and is to the left of the given box, but
    // within the given left limit.
    private static int ExpandImageLeft(TBOX box, int left_limit, ColPartitionGrid part_grid)
    {
        ColPartitionGridSearch search = new ColPartitionGridSearch(part_grid);
        ColPartition? part;
        // Search right to left for any text that overlaps.
        search.StartSideSearch(box.left(), box.bottom(), box.top());
        while ((part = search.NextSideSearch(true)) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
            {
                TBOX part_box = part.bounding_box();
                if (part_box.y_gap(box) < 0)
                {
                    if (part_box.right() > left_limit && part_box.right() < box.left())
                    {
                        left_limit = part_box.right();
                    }
                    break;
                }
            }
        }
        if (part != null)
        {
            // Search for the nearest text up to the one we already found.
            TBOX search_box = new TBOX(unchecked((short)left_limit), box.bottom(), box.left(), box.top());
            search.StartRectSearch(search_box);
            while ((part = search.NextRectSearch()) != null)
            {
                if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
                {
                    TBOX part_box = part.bounding_box();
                    if (part_box.y_gap(box) < 0)
                    {
                        if (part_box.right() > left_limit && part_box.right() < box.left())
                        {
                            left_limit = part_box.right();
                        }
                    }
                }
            }
        }
        return left_limit;
    }

    // imagefind.cpp: ExpandImageRight.
    // Search for the leftmost text that overlaps vertically and is to the right of the given box, but
    // within the given right limit.
    private static int ExpandImageRight(TBOX box, int right_limit, ColPartitionGrid part_grid)
    {
        ColPartitionGridSearch search = new ColPartitionGridSearch(part_grid);
        ColPartition? part;
        // Search left to right for any text that overlaps.
        search.StartSideSearch(box.right(), box.bottom(), box.top());
        while ((part = search.NextSideSearch(false)) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
            {
                TBOX part_box = part.bounding_box();
                if (part_box.y_gap(box) < 0)
                {
                    if (part_box.left() < right_limit && part_box.left() > box.right())
                    {
                        right_limit = part_box.left();
                    }
                    break;
                }
            }
        }
        if (part != null)
        {
            // Search for the nearest text up to the one we already found.
            TBOX search_box = new TBOX(box.left(), box.bottom(), unchecked((short)right_limit), box.top());
            search.StartRectSearch(search_box);
            while ((part = search.NextRectSearch()) != null)
            {
                if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
                {
                    TBOX part_box = part.bounding_box();
                    if (part_box.y_gap(box) < 0)
                    {
                        if (part_box.left() < right_limit && part_box.left() > box.right())
                        {
                            right_limit = part_box.left();
                        }
                    }
                }
            }
        }
        return right_limit;
    }

    // imagefind.cpp: ExpandImageBottom.
    // Search for the topmost text that overlaps horizontally and is below the given box, but within
    // the given bottom limit.
    private static int ExpandImageBottom(TBOX box, int bottom_limit, ColPartitionGrid part_grid)
    {
        ColPartitionGridSearch search = new ColPartitionGridSearch(part_grid);
        ColPartition? part;
        // Search right to left for any text that overlaps.
        search.StartVerticalSearch(box.left(), box.right(), box.bottom());
        while ((part = search.NextVerticalSearch(true)) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
            {
                TBOX part_box = part.bounding_box();
                if (part_box.x_gap(box) < 0)
                {
                    if (part_box.top() > bottom_limit && part_box.top() < box.bottom())
                    {
                        bottom_limit = part_box.top();
                    }
                    break;
                }
            }
        }
        if (part != null)
        {
            // Search for the nearest text up to the one we already found.
            TBOX search_box = new TBOX(box.left(), unchecked((short)bottom_limit), box.right(), box.bottom());
            search.StartRectSearch(search_box);
            while ((part = search.NextRectSearch()) != null)
            {
                if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
                {
                    TBOX part_box = part.bounding_box();
                    if (part_box.x_gap(box) < 0)
                    {
                        if (part_box.top() > bottom_limit && part_box.top() < box.bottom())
                        {
                            bottom_limit = part_box.top();
                        }
                    }
                }
            }
        }
        return bottom_limit;
    }

    // imagefind.cpp: ExpandImageTop.
    // Search for the bottommost text that overlaps horizontally and is above the given box, but
    // within the given top limit.
    private static int ExpandImageTop(TBOX box, int top_limit, ColPartitionGrid part_grid)
    {
        ColPartitionGridSearch search = new ColPartitionGridSearch(part_grid);
        ColPartition? part;
        // Search right to left for any text that overlaps.
        search.StartVerticalSearch(box.left(), box.right(), box.top());
        while ((part = search.NextVerticalSearch(false)) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
            {
                TBOX part_box = part.bounding_box();
                if (part_box.x_gap(box) < 0)
                {
                    if (part_box.bottom() < top_limit && part_box.bottom() > box.top())
                    {
                        top_limit = part_box.bottom();
                    }
                    break;
                }
            }
        }
        if (part != null)
        {
            // Search for the nearest text up to the one we already found.
            TBOX search_box = new TBOX(box.left(), box.top(), box.right(), unchecked((short)top_limit));
            search.StartRectSearch(search_box);
            while ((part = search.NextRectSearch()) != null)
            {
                if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN || part.flow() == BlobTextFlowType.BTFT_CHAIN)
                {
                    TBOX part_box = part.bounding_box();
                    if (part_box.x_gap(box) < 0)
                    {
                        if (part_box.bottom() < top_limit && part_box.bottom() > box.top())
                        {
                            top_limit = part_box.bottom();
                        }
                    }
                }
            }
        }
        return top_limit;
    }

    // imagefind.cpp: ExpandImageDir.
    // Expands the image box in the given direction until it hits text, limiting the expansion to the
    // given limit box, returning the result in the expanded box, and returning the increase in area
    // resulting from the expansion.
    private static int ExpandImageDir(BlobNeighbourDir dir, TBOX im_box, TBOX limit_box,
                                      ColPartitionGrid part_grid, ref TBOX expanded_box)
    {
        expanded_box = im_box;
        switch (dir)
        {
            case BlobNeighbourDir.BND_LEFT:
                expanded_box.set_left(ExpandImageLeft(im_box, limit_box.left(), part_grid));
                break;
            case BlobNeighbourDir.BND_RIGHT:
                expanded_box.set_right(ExpandImageRight(im_box, limit_box.right(), part_grid));
                break;
            case BlobNeighbourDir.BND_ABOVE:
                expanded_box.set_top(ExpandImageTop(im_box, limit_box.top(), part_grid));
                break;
            case BlobNeighbourDir.BND_BELOW:
                expanded_box.set_bottom(ExpandImageBottom(im_box, limit_box.bottom(), part_grid));
                break;
            default:
                return 0;
        }
        return expanded_box.area() - im_box.area();
    }

    // imagefind.cpp: MaximalImageBoundingBox.
    // Expands the image partition into any non-text until it touches text. The expansion proceeds in
    // the order of increasing increase in area as a heuristic to find the best rectangle by expanding
    // in the most constrained direction first.
    private static void MaximalImageBoundingBox(ColPartitionGrid part_grid, ref TBOX im_box)
    {
        bool[] dunnit = new bool[(int)BlobNeighbourDir.BND_COUNT];
        TBOX limit_box = new TBOX(part_grid.bleft().x(), part_grid.bleft().y(), part_grid.tright().x(),
                                  part_grid.tright().y());
        TBOX text_box = im_box;
        for (int iteration = 0; iteration < (int)BlobNeighbourDir.BND_COUNT; ++iteration)
        {
            // Find the direction with least area increase.
            int best_delta = -1;
            BlobNeighbourDir best_dir = BlobNeighbourDir.BND_LEFT;
            TBOX[] expanded_boxes = new TBOX[(int)BlobNeighbourDir.BND_COUNT];
            for (int i = 0; i < expanded_boxes.Length; ++i)
            {
                expanded_boxes[i] = new TBOX();
            }
            for (int dir = 0; dir < (int)BlobNeighbourDir.BND_COUNT; ++dir)
            {
                BlobNeighbourDir bnd = (BlobNeighbourDir)dir;
                if (!dunnit[(int)bnd])
                {
                    // Upstream also declares an unused local "TBOX expanded_box" here.
                    int area_delta = ExpandImageDir(bnd, text_box, limit_box, part_grid, ref expanded_boxes[(int)bnd]);
                    if (best_delta < 0 || area_delta < best_delta)
                    {
                        best_delta = area_delta;
                        best_dir = bnd;
                    }
                }
            }
            // Run the best and remember the direction.
            dunnit[(int)best_dir] = true;
            text_box = expanded_boxes[(int)best_dir];
        }
        im_box = text_box;
    }

    // imagefind.cpp: WeakTextLine.
    // Returns true if part is weak text which can be more than noise: a row of at least
    // kMinWeakTextBlobs blobs which is not a leader.
    private static bool WeakTextLine(ColPartition part)
    {
        BlobRegionType type = part.blob_type();
        BlobTextFlowType flow = part.flow();
        return (type == BlobRegionType.BRT_TEXT || type == BlobRegionType.BRT_VERT_TEXT) &&
               (flow == BlobTextFlowType.BTFT_NEIGHBOURS || flow == BlobTextFlowType.BTFT_CHAIN) &&
               part.boxes_count() >= kMinWeakTextBlobs;
    }

    // imagefind.cpp: TextOffImage.
    // Returns true if part is a weak text line which has no pixel of the image component under it.
    private static bool TextOffImage(ColPartition part, MaskComponent component)
    {
        return WeakTextLine(part) &&
               CountPixelsInRotatedBox(part.bounding_box(), component.box, component.rerotation,
                                       component.pix) == 0;
    }

    // imagefind.cpp: DeletePartition.
    // Helper deletes the given partition but first marks up all the blobs as noise, so they get
    // deleted later, and disowns them. If the initial type of the partition is image, then it
    // actually deletes the blobs, as the partition owns them in that case.
    private static void DeletePartition(ColPartition part)
    {
        BlobRegionType type = part.blob_type();
        if (type == BlobRegionType.BRT_RECTIMAGE || type == BlobRegionType.BRT_POLYIMAGE)
        {
            // The partition owns the boxes of these types, so just delete them.
            part.DeleteBoxes(); // From a previous iteration.
        }
        else
        {
            // Once marked, the blobs will be swept up by TidyBlobs.
            part.set_flow(BlobTextFlowType.BTFT_NONTEXT);
            part.set_blob_type(BlobRegionType.BRT_NOISE);
            part.SetBlobTypes();
            part.DisownBoxes(); // Created before FindImagePartitions.
        }
        part.Destroy();
    }

    // imagefind.cpp: ExpandImageIntoParts.
    // The meat of joining fragmented images and consuming ColPartitions of uncertain type. part_ptr
    // is an input/output BRT_RECTIMAGE ColPartition that is to be expanded to consume overlapping and
    // nearby ColPartitions of uncertain type and other BRT_RECTIMAGE partitions, but NOT to be
    // expanded beyond max_image_box. part_ptr is NOT in the part_grid.
    private static bool ExpandImageIntoParts(TBOX max_image_box, MaskComponent component,
                                             ColPartitionGridSearch rectsearch, ColPartitionGrid part_grid,
                                             ref ColPartition part_ptr)
    {
        ColPartition image_part = part_ptr;
        TBOX im_part_box = image_part.bounding_box();
        rectsearch.StartRectSearch(max_image_box);
        ColPartition? part;
        ColPartition? best_part = null;
        int best_dist = 0;
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN ||
                part.flow() == BlobTextFlowType.BTFT_TEXT_ON_IMAGE ||
                part.blob_type() == BlobRegionType.BRT_POLYIMAGE || TextOffImage(part, component))
            {
                continue;
            }
            TBOX box = part.bounding_box();
            if (max_image_box.contains(box) && part.blob_type() != BlobRegionType.BRT_NOISE)
            {
                if (im_part_box.contains(box))
                {
                    // Eat it completely.
                    rectsearch.RemoveBBox();
                    DeletePartition(part);
                    continue;
                }
                int x_dist = Math.Max(0, box.x_gap(im_part_box));
                int y_dist = Math.Max(0, box.y_gap(im_part_box));
                int dist = x_dist * x_dist + y_dist * y_dist;
                if (dist > box.area() || dist > im_part_box.area())
                {
                    continue; // Not close enough.
                }
                if (best_part == null || dist < best_dist)
                {
                    // We keep the nearest qualifier, which is not necessarily the nearest.
                    best_part = part;
                    best_dist = dist;
                }
            }
        }
        if (best_part != null)
        {
            // It needs expanding. We can do it without touching text.
            TBOX box = best_part.bounding_box();
            im_part_box += box;
            part_ptr = ColPartition.FakePartition(im_part_box, PolyBlockType.PT_UNKNOWN,
                                                  BlobRegionType.BRT_RECTIMAGE, BlobTextFlowType.BTFT_NONTEXT);
            DeletePartition(image_part);
            part_grid.RemoveBBox(best_part);
            DeletePartition(best_part);
            rectsearch.RepositionIterator();
            return true;
        }
        return false;
    }

    // imagefind.cpp: IntersectArea.
    // Helper function to compute the overlap area between the box and the given list of partitions.
    private static int IntersectArea(TBOX box, ColPartition_LIST part_list)
    {
        int intersect_area = 0;
        ColPartition_IT part_it = new ColPartition_IT(part_list);
        // Iterate the parts and subtract intersecting area.
        for (part_it.MarkCyclePt(); !part_it.CycledList(); part_it.Forward())
        {
            ColPartition image_part = part_it.Data();
            TBOX intersect = box.intersection(image_part.bounding_box());
            intersect_area += intersect.area();
        }
        return intersect_area;
    }

    // imagefind.cpp: TestWeakIntersectedPart.
    // part_list is a set of ColPartitions representing a polygonal image, and im_box is the union of
    // the bounding boxes of all the parts in part_list. Tests whether part is to be consumed by the
    // polygonal image. Returns true if part is weak text and more than half of its area is
    // intersected by parts from the part_list, and it is contained within im_box. Text which has no
    // pixel of the image component under it is not consumed.
    private static bool TestWeakIntersectedPart(TBOX im_box, MaskComponent component,
                                                ColPartition_LIST part_list, ColPartition part)
    {
        if (part.flow() < BlobTextFlowType.BTFT_STRONG_CHAIN && !TextOffImage(part, component))
        {
            // A weak partition intersects the box.
            TBOX part_box = part.bounding_box();
            if (im_box.contains(part_box))
            {
                int area = part_box.area();
                int intersect_area = IntersectArea(part_box, part_list);
                if (area < 2 * intersect_area)
                {
                    return true;
                }
            }
        }
        return false;
    }

    // imagefind.cpp: EliminateWeakParts.
    // A rectangular or polygonal image has been completed, in part_list, bounding box in im_box. We
    // want to eliminate weak text or other uncertain partitions (basically anything that is not
    // BRT_STRONG_CHAIN or better) from both the part_grid and the big_parts list that are contained
    // within im_box and overlapped enough by the possibly polygonal image.
    private static void EliminateWeakParts(TBOX im_box, MaskComponent component, ColPartitionGrid part_grid,
                                           ColPartition_LIST big_parts, ColPartition_LIST part_list)
    {
        ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(part_grid);
        ColPartition? part;
        rectsearch.StartRectSearch(im_box);
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            if (TestWeakIntersectedPart(im_box, component, part_list, part))
            {
                BlobRegionType type = part.blob_type();
                if (type == BlobRegionType.BRT_POLYIMAGE || type == BlobRegionType.BRT_RECTIMAGE)
                {
                    rectsearch.RemoveBBox();
                    DeletePartition(part);
                }
                else
                {
                    // The part is mostly covered, so mark it. Non-image partitions are kept hanging
                    // around to mark the image for pass2.
                    part.set_flow(BlobTextFlowType.BTFT_NONTEXT);
                    part.set_blob_type(BlobRegionType.BRT_NOISE);
                    part.SetBlobTypes();
                }
            }
        }
        ColPartition_IT big_it = new ColPartition_IT(big_parts);
        for (big_it.MarkCyclePt(); !big_it.CycledList(); big_it.Forward())
        {
            part = big_it.Data();
            if (TestWeakIntersectedPart(im_box, component, part_list, part))
            {
                // Once marked, the blobs will be swept up by TidyBlobs.
                DeletePartition(big_it.Extract()!);
            }
        }
    }

    // imagefind.cpp: ScanForOverlappingText.
    // Helper scans for good text partitions overlapping the given box. If there are no good text
    // partitions overlapping an expanded box, then the box is expanded, otherwise, the original box
    // is returned. If good text overlaps the box, true is returned.
    private static bool ScanForOverlappingText(ColPartitionGrid part_grid, ref TBOX box)
    {
        ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(part_grid);
        TBOX padded_box = box;
        padded_box.pad(kNoisePadding, kNoisePadding);
        rectsearch.StartRectSearch(padded_box);
        ColPartition? part;
        bool any_text_in_padded_rect = false;
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            if (part.flow() == BlobTextFlowType.BTFT_CHAIN || part.flow() == BlobTextFlowType.BTFT_STRONG_CHAIN)
            {
                // Text intersects the box.
                any_text_in_padded_rect = true;
                TBOX part_box = part.bounding_box();
                if (box.overlap(part_box))
                {
                    return true;
                }
            }
        }
        if (!any_text_in_padded_rect)
        {
            box = padded_box;
        }
        return false;
    }

    // imagefind.cpp: ClearWeakTextFromMask.
    // Clears the boxes of the weak text lines in box from the image_pix. An image has not consumed
    // such text only if the text has no pixel of the image under it, see TextOffImage, and this must
    // still be so when the images are found again in the image_pix. Box coordinates are rotated by
    // rerotate to match the image.
    private static void ClearWeakTextFromMask(FCOORD rerotate, TBOX box, ColPartitionGrid part_grid,
                                              Image image_pix)
    {
        int imageheight = image_pix.Pix!.Height;
        ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(part_grid);
        rectsearch.SetUniqueMode(true);
        rectsearch.StartRectSearch(box);
        ColPartition? part;
        while ((part = rectsearch.NextRectSearch()) != null)
        {
            if (WeakTextLine(part))
            {
                TBOX part_box = part.bounding_box();
                part_box.rotate(rerotate);
                image_pix.Pix!.Rasterop(part_box.left(), imageheight - part_box.top(),
                                        part_box.width(), part_box.height(), L.PIX_CLR, null, 0, 0);
            }
        }
    }

    // imagefind.cpp: MarkAndDeleteImageParts.
    // Renders the boxes of image parts from the supplied list onto the image_pix, except where they
    // interfere with existing strong text in the part_grid, and then deletes them. Box coordinates
    // are rotated by rerotate to match the image.
    private static void MarkAndDeleteImageParts(FCOORD rerotate, ColPartitionGrid part_grid,
                                                ColPartition_LIST image_parts, Image image_pix)
    {
        if (image_pix.Pix == null)
        {
            return;
        }
        int imageheight = image_pix.Pix.Height;
        ColPartition_IT part_it = new ColPartition_IT(image_parts);
        for (; !part_it.Empty(); part_it.Forward())
        {
            ColPartition part = part_it.Extract()!;
            TBOX part_box = part.bounding_box();
            BlobRegionType type = part.blob_type();
            if (!ScanForOverlappingText(part_grid, ref part_box) || type == BlobRegionType.BRT_RECTIMAGE ||
                type == BlobRegionType.BRT_POLYIMAGE)
            {
                // Mark the box on the image. All coords need to be rotated to match the image.
                TBOX mask_box = part_box;
                mask_box.rotate(rerotate);
                int left = mask_box.left();
                int top = mask_box.top();
                image_pix.Pix.Rasterop(left, imageheight - top, mask_box.width(), mask_box.height(),
                                       L.PIX_SET, null, 0, 0);
                if (type == BlobRegionType.BRT_RECTIMAGE || type == BlobRegionType.BRT_POLYIMAGE)
                {
                    ClearWeakTextFromMask(rerotate, part_box, part_grid, image_pix);
                }
            }
            DeletePartition(part);
        }
    }

    // imagefind.cpp: ImageFind::TransferImagePartsToImageMask.
    // Locates all the image partitions in the part_grid, that were found by a previous call to
    // FindImagePartitions, marks them in the image_mask, removes them from the grid, and deletes them.
    // rerotation specifies how to rotate the partition coords to match the image_mask, since this
    // function is used after orientation correction.
    internal static void TransferImagePartsToImageMask(FCOORD rerotation, ColPartitionGrid part_grid,
                                                       Image image_mask)
    {
        // Extract the noise parts from the grid and put them on a temporary list.
        ColPartition_LIST parts_list = new ColPartition_LIST();
        ColPartition_IT part_it = new ColPartition_IT(parts_list);
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(part_grid);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            BlobRegionType type = part.blob_type();
            if (type == BlobRegionType.BRT_NOISE || type == BlobRegionType.BRT_RECTIMAGE ||
                type == BlobRegionType.BRT_POLYIMAGE)
            {
                part_it.AddAfterThenMove(part);
                gsearch.RemoveBBox();
            }
        }
        // Render listed noise partitions to the image mask.
        MarkAndDeleteImageParts(rerotation, part_grid, parts_list, image_mask);
    }

    // imagefind.cpp: DeleteSmallImages.
    // Removes and deletes all image partitions that are too small to be worth keeping. We have to do
    // this as a separate phase after creating the image partitions as the small images are needed to
    // join the larger ones together. Upstream returns at once when part_grid is not null (see the
    // header).
    private static void DeleteSmallImages(ColPartitionGrid? part_grid)
    {
        if (part_grid != null)
        {
            return;
        }
        ColPartitionGridSearch gsearch = new ColPartitionGridSearch(part_grid!);
        gsearch.StartFullSearch();
        ColPartition? part;
        while ((part = gsearch.NextFullSearch()) != null)
        {
            // Only delete rectangular images, since if it became a poly image, it is more evidence
            // that it is somehow important.
            if (part.blob_type() == BlobRegionType.BRT_RECTIMAGE)
            {
                TBOX part_box = part.bounding_box();
                if (part_box.width() < kMinImageFindSize || part_box.height() < kMinImageFindSize)
                {
                    // It is too small to keep. Just make it disappear.
                    gsearch.RemoveBBox();
                    DeletePartition(part);
                }
            }
        }
    }

    // imagefind.cpp: ImageFind::FindImagePartitions.
    // Runs a CC analysis on the image_pix mask image, and creates image partitions from them, cutting
    // out strong text, and merging with nearby image regions such that they don't interfere with
    // text. Rotation and rerotation specify how to rotate image coords to match the blob and
    // partition coords and back again. The input/output part_grid owns all the created partitions,
    // and the partitions own all the fake blobs that belong in the partitions.
    internal static void FindImagePartitions(Image image_pix, FCOORD rotation, FCOORD rerotation,
                                             ColPartitionGrid part_grid, ColPartition_LIST big_parts)
    {
        int imageheight = image_pix.Pix!.Height;
        ConnCompAndRectangularize(image_pix, out Boxa boxa, out Pixa pixa, out Boxa mask_boxa, out Pixa mask_pixa);
        // Iterate the connected components in the image regions mask.
        int nboxes = boxa.Count;
        for (int i = 0; i < nboxes; ++i)
        {
            boxa.GetBoxGeometry(i, out int x, out int y, out int width, out int height);
            Image pix = new Image(pixa.GetPix(i, L.L_CLONE));
            TBOX im_box = new TBOX(unchecked((short)x), unchecked((short)(imageheight - y - height)),
                                   unchecked((short)(x + width)), unchecked((short)(imageheight - y)));
            im_box.rotate(rotation); // Now matches all partitions and blobs.
            // The component as it is in the mask, to test which text is on the image.
            MaskComponent component = new MaskComponent();
            mask_boxa.GetBoxGeometry(i, out x, out y, out width, out height);
            component.pix = new Image(mask_pixa.GetPix(i, L.L_CLONE));
            component.box = new TBOX(unchecked((short)x), unchecked((short)(imageheight - y - height)),
                                     unchecked((short)(x + width)), unchecked((short)(imageheight - y)));
            component.box.rotate(rotation);
            component.rerotation = rerotation;
            ColPartitionGridSearch rectsearch = new ColPartitionGridSearch(part_grid);
            rectsearch.SetUniqueMode(true);
            ColPartition_LIST part_list = new ColPartition_LIST();
            DivideImageIntoParts(im_box, rotation, rerotation, pix, rectsearch, part_list);
            if (!part_list.Empty())
            {
                ColPartition_IT part_it = new ColPartition_IT(part_list);
                if (part_list.Singleton())
                {
                    // We didn't have to chop it into a polygon to fit around text, so try expanding it
                    // to merge fragmented image parts, as long as it doesn't touch strong text.
                    ColPartition part = part_it.Extract()!;
                    TBOX text_box = im_box;
                    MaximalImageBoundingBox(part_grid, ref text_box);
                    while (ExpandImageIntoParts(text_box, component, rectsearch, part_grid, ref part))
                    {
                        ;
                    }
                    part_it.SetToList(part_list);
                    part_it.AddAfterThenMove(part);
                    im_box = part.bounding_box();
                }
                EliminateWeakParts(im_box, component, part_grid, big_parts, part_list);
                // Iterate the part_list and put the parts into the grid.
                for (part_it.MoveToFirst(); !part_it.Empty(); part_it.Forward())
                {
                    ColPartition image_part = part_it.Extract()!;
                    im_box = image_part.bounding_box();
                    part_grid.InsertBBox(true, true, image_part);
                    if (!part_it.AtLast())
                    {
                        ColPartition neighbour = part_it.DataRelative(1);
                        image_part.AddPartner(false, neighbour);
                        neighbour.AddPartner(true, image_part);
                    }
                }
            }
        }
        DeleteSmallImages(part_grid);
    }
}
