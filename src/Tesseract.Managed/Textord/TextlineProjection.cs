// Port of Tesseract 5.5.5 src/textord/textlineprojection.h and textlineprojection.cpp:
// the textline-density projection, its box measurements and blob projection.
//
// Not ported, and why:
// - PlotGradedBlobs and DisplayProjection: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - tprintf, box.print and partition.Print diagnostics: debug output is not ported.
// - The destructor: managed objects are collected; Image.Destroy only drops its Pix reference.
//
// No required Leptonica.Managed operation is missing. ImageFind::BoundsWithinRect is not needed
// here; BoundsWithinBox uses Leptonica.Managed ClipBoxToForeground, the equivalent of the upstream
// pixClipBoxToForeground call. The projection byte access follows image.h getDataByte/setDataByte.

using System;
using System.Runtime.CompilerServices;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;

namespace Tesseract.Textord;

/// <summary>Builds and measures a local textline-density image (textlineprojection.h: TextlineProjection).</summary>
internal sealed class TextlineProjection
{
    // textlineprojection.cpp: kOrientedPadFactor.
    private const int kOrientedPadFactor = 8;
    // textlineprojection.cpp: kDefaultPadFactor.
    private const int kDefaultPadFactor = 2;
    // textlineprojection.cpp: kWrongWayPenalty.
    private const int kWrongWayPenalty = 4;
    // textlineprojection.cpp: kParaPerpDistRatio.
    private const int kParaPerpDistRatio = 4;
    // textlineprojection.cpp: kMinLineSpacingFactor.
    private const int kMinLineSpacingFactor = 4;
    // textlineprojection.cpp: kMaxTabStopOverrun.
    private const int kMaxTabStopOverrun = 6;
    // textlineprojection.cpp: kProjectionMargin.
    private const int kProjectionMargin = 4;

    // textlineprojection.h: scale_factor_. Down-sampling scale used to build the projection image.
    private int scale_factor_;
    // textlineprojection.h: x_origin_. Blob-coordinate x of the projection image origin.
    private int x_origin_;
    // textlineprojection.h: y_origin_. Blob-coordinate y of the projection image origin.
    private int y_origin_;
    // textlineprojection.h: pix_. Projection image. Internal for the differential tests.
    internal Image? pix_;

    // textlineprojection.cpp: TextlineProjection::TextlineProjection.
    internal TextlineProjection(int resolution)
    {
        x_origin_ = 0;
        y_origin_ = 0;
        pix_ = null;
        // The projection map should be about 100 ppi, whatever the input.
        scale_factor_ = Helpers.IntCastRounded(resolution / 100.0);
        if (scale_factor_ < 1)
        {
            scale_factor_ = 1;
        }
    }

    // textlineprojection.cpp: TextlineProjection::ConstructProjection.
    // Builds the projection profile from the blob lists and the full-resolution non-text map.
    internal void ConstructProjection(TO_BLOCK input_block, FCOORD rotation, Image nontext_map)
    {
        pix_?.Destroy();
        TBOX image_box = new TBOX(0, 0, (short)nontext_map.Pix!.Width, (short)nontext_map.Pix.Height);
        // Add a margin so text at the edge of the image has projection pixels on both sides.
        x_origin_ = -kProjectionMargin * scale_factor_;
        y_origin_ = image_box.height() + kProjectionMargin * scale_factor_;
        int width = (image_box.width() + scale_factor_ - 1) / scale_factor_ + 2 * kProjectionMargin;
        int height = (image_box.height() + scale_factor_ - 1) / scale_factor_ + 2 * kProjectionMargin;
        pix_ = new Image(Pix.Create(width, height, 8));
        ProjectBlobs(input_block.blobs, rotation, image_box, nontext_map);
        ProjectBlobs(input_block.large_blobs, rotation, image_box, nontext_map);
        Image final_pix = new Image(pix_!.Pix!.Blockconv(1, 1));
        pix_!.Destroy();
        pix_ = final_pix;
    }

    // textlineprojection.cpp: TextlineProjection::MoveNonTextlineBlobs.
    // Moves blobs that do not sit well on a horizontal textline to the small_blobs list.
    internal void MoveNonTextlineBlobs(BLOBNBOX_LIST blobs, BLOBNBOX_LIST small_blobs)
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs);
        BLOBNBOX_IT small_it = new BLOBNBOX_IT(small_blobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            BLOBNBOX blob = it.Data();
            TBOX box = blob.bounding_box();
            bool debug = AlignedBlob.WithinTestRegion(2, box.left(), box.bottom());
            if (BoxOutOfHTextline(box, null, debug) && !blob.UniquelyVertical())
            {
                blob.ClearNeighbours();
                small_it.AddToEnd(it.Extract()!);
            }
        }
    }

    // textlineprojection.cpp: TextlineProjection::DistanceOfBoxFromPartition.
    // Uses the partition's median bounds and orientation to compute the curved-space distance.
    internal int DistanceOfBoxFromPartition(TBOX box, ColPartition part, DENORM? denorm, bool debug)
    {
        // Compute a partition box that uses the median top/bottom of the blobs within and median
        // left/right for vertical.
        TBOX part_box = part.bounding_box();
        if (part.IsHorizontalType())
        {
            part_box.set_top(part.median_top());
            part_box.set_bottom(part.median_bottom());
        }
        else
        {
            part_box.set_left(part.median_left());
            part_box.set_right(part.median_right());
        }
        // Now use DistanceOfBoxFromBox to make the actual calculation.
        return DistanceOfBoxFromBox(box, part_box, part.IsHorizontalType(), denorm, debug);
    }

    // textlineprojection.cpp: TextlineProjection::DistanceOfBoxFromBox.
    // Measures box separation in curved projection space and reduces the parallel gap by a factor of four.
    internal int DistanceOfBoxFromBox(TBOX from_box, TBOX to_box, bool horizontal_textline,
                                      DENORM? denorm, bool debug)
    {
        // The parallel_gap is the horizontal gap between a horizontal textline and the box. Analogous for vertical.
        int parallel_gap = 0;
        // start_pt is the box end of the line to be modified for curved space.
        TPOINT start_pt = default;
        // end_pt is the partition end of the line to be modified for curved space.
        TPOINT end_pt = default;
        if (horizontal_textline)
        {
            parallel_gap = from_box.x_gap(to_box) + from_box.width();
            start_pt.x = (short)((from_box.left() + from_box.right()) / 2);
            end_pt.x = start_pt.x;
            if (from_box.top() - to_box.top() >= to_box.bottom() - from_box.bottom())
            {
                start_pt.y = from_box.top();
                end_pt.y = (short)Math.Min(to_box.top(), start_pt.y);
            }
            else
            {
                start_pt.y = from_box.bottom();
                end_pt.y = (short)Math.Max(to_box.bottom(), start_pt.y);
            }
        }
        else
        {
            parallel_gap = from_box.y_gap(to_box) + from_box.height();
            if (from_box.right() - to_box.right() >= to_box.left() - from_box.left())
            {
                start_pt.x = from_box.right();
                end_pt.x = (short)Math.Min(to_box.right(), start_pt.x);
            }
            else
            {
                start_pt.x = from_box.left();
                end_pt.x = (short)Math.Max(to_box.left(), start_pt.x);
            }
            start_pt.y = (short)((from_box.bottom() + from_box.top()) / 2);
            end_pt.y = start_pt.y;
        }
        // The perpendicular gap is the max vertical distance gap out of the box edges. Analogous for vertical.
        int perpendicular_gap = 0;
        // If start_pt == end_pt, the from_box lies within the to_box in the perpendicular direction.
        if (start_pt.x != end_pt.x || start_pt.y != end_pt.y)
        {
            if (denorm != null)
            {
                // Denormalize the start and end.
                denorm.DenormTransform(null, start_pt, out TPOINT denorm_start);
                start_pt = denorm_start;
                denorm.DenormTransform(null, end_pt, out TPOINT denorm_end);
                end_pt = denorm_end;
            }
            if (Math.Abs(start_pt.y - end_pt.y) >= Math.Abs(start_pt.x - end_pt.x))
            {
                perpendicular_gap = VerticalDistance(debug, start_pt.x, start_pt.y, end_pt.y);
            }
            else
            {
                perpendicular_gap = HorizontalDistance(debug, start_pt.x, end_pt.x, start_pt.y);
            }
        }
        // The parallel_gap weighs less than the perpendicular_gap.
        return perpendicular_gap + parallel_gap / kParaPerpDistRatio;
    }

    // textlineprojection.cpp: TextlineProjection::VerticalDistance.
    // Measures vertical separation, penalizing decreases in textline density.
    internal int VerticalDistance(bool debug, int x, int y1, int y2)
    {
        x = ImageXToProjectionX(x);
        y1 = ImageYToProjectionY(y1);
        y2 = ImageYToProjectionY(y2);
        if (y1 == y2)
        {
            return 0;
        }
        Pix pix = pix_!.Pix!;
        int wpl = pix.Wpl;
        int step = y1 < y2 ? 1 : -1;
        int data_offset = y1 * wpl;
        wpl *= step;
        int prev_pixel = GetDataByte(pix.Data, data_offset, x);
        int distance = 0;
        int right_way_steps = 0;
        for (int y = y1; y != y2; y += step)
        {
            data_offset += wpl;
            int pixel = GetDataByte(pix.Data, data_offset, x);
            // The upstream tprintf diagnostic is not ported.
            if (pixel < prev_pixel)
            {
                distance += kWrongWayPenalty;
            }
            else if (pixel > prev_pixel)
            {
                ++right_way_steps;
            }
            else
            {
                ++distance;
            }
            prev_pixel = pixel;
        }
        return distance * scale_factor_ + right_way_steps * scale_factor_ / kWrongWayPenalty;
    }

    // textlineprojection.cpp: TextlineProjection::HorizontalDistance.
    // Measures horizontal separation, penalizing decreases in textline density.
    internal int HorizontalDistance(bool debug, int x1, int x2, int y)
    {
        x1 = ImageXToProjectionX(x1);
        x2 = ImageXToProjectionX(x2);
        y = ImageYToProjectionY(y);
        if (x1 == x2)
        {
            return 0;
        }
        Pix pix = pix_!.Pix!;
        int wpl = pix.Wpl;
        int data_offset = y * wpl;
        int step = x1 < x2 ? 1 : -1;
        int prev_pixel = GetDataByte(pix.Data, data_offset, x1);
        int distance = 0;
        int right_way_steps = 0;
        for (int x = x1; x != x2; x += step)
        {
            int pixel = GetDataByte(pix.Data, data_offset, x + step);
            // The upstream tprintf diagnostic is not ported.
            if (pixel < prev_pixel)
            {
                distance += kWrongWayPenalty;
            }
            else if (pixel > prev_pixel)
            {
                ++right_way_steps;
            }
            else
            {
                ++distance;
            }
            prev_pixel = pixel;
        }
        return distance * scale_factor_ + right_way_steps * scale_factor_ / kWrongWayPenalty;
    }

    // textlineprojection.cpp: TextlineProjection::BoxOutOfHTextline.
    // Returns true when the box appears to be outside a horizontal textline.
    internal bool BoxOutOfHTextline(TBOX box, DENORM? denorm, bool debug)
    {
        // Read the two output gradients after EvaluateBoxInternal, as the upstream pointers are updated in place.
        StrongBox<int> hgrad1 = new StrongBox<int>(0);
        StrongBox<int> hgrad2 = new StrongBox<int>(0);
        EvaluateBoxInternal(box, denorm, debug, hgrad1, hgrad2, null, null);
        int grad1 = hgrad1.Value;
        int grad2 = hgrad2.Value;
        int worst_result = Math.Min(grad1, grad2);
        int total_result = grad1 + grad2;
        if (total_result >= 6)
        {
            return false; // Strongly in textline.
        }
        // Medium strength: if either gradient is negative, it is likely outside the body of the textline.
        if (worst_result < 0)
        {
            return true;
        }
        return false;
    }

    // textlineprojection.cpp: TextlineProjection::EvaluateColPartition.
    // Evaluates a partition in both orientations using its median bounds.
    internal int EvaluateColPartition(ColPartition part, DENORM? denorm, bool debug)
    {
        if (part.IsSingleton())
        {
            return EvaluateBox(part.bounding_box(), denorm, debug);
        }
        // Test vertical orientation.
        TBOX box = part.bounding_box();
        // Use the partition median for left/right.
        box.set_left(part.median_left());
        box.set_right(part.median_right());
        int vresult = EvaluateBox(box, denorm, debug);

        // Test horizontal orientation.
        box = part.bounding_box();
        // Use the partition median for top/bottom.
        box.set_top(part.median_top());
        box.set_bottom(part.median_bottom());
        int hresult = EvaluateBox(box, denorm, debug);
        return hresult >= -vresult ? hresult : vresult;
    }

    // textlineprojection.cpp: TextlineProjection::EvaluateBox.
    // Evaluates the textline gradients at the edges of the box.
    internal int EvaluateBox(TBOX box, DENORM? denorm, bool debug)
    {
        return EvaluateBoxInternal(box, denorm, debug, null, null, null, null);
    }

    // textlineprojection.cpp: TextlineProjection::EvaluateBoxInternal.
    // Returns the box score and optionally writes the unclipped gradients to output holders.
    private int EvaluateBoxInternal(TBOX box, DENORM? denorm, bool debug, StrongBox<int>? hgrad1,
                                    StrongBox<int>? hgrad2, StrongBox<int>? vgrad1, StrongBox<int>? vgrad2)
    {
        int top_gradient = BestMeanGradientInRow(denorm, box.left(), box.right(), box.top(), true);
        int bottom_gradient = -BestMeanGradientInRow(denorm, box.left(), box.right(), box.bottom(), false);
        int left_gradient = BestMeanGradientInColumn(denorm, box.left(), box.bottom(), box.top(), true);
        int right_gradient = -BestMeanGradientInColumn(denorm, box.right(), box.bottom(), box.top(), false);
        int top_clipped = Math.Max(top_gradient, 0);
        int bottom_clipped = Math.Max(bottom_gradient, 0);
        int left_clipped = Math.Max(left_gradient, 0);
        int right_clipped = Math.Max(right_gradient, 0);
        // The upstream tprintf and box.print diagnostics are not ported.
        int result = Math.Max(top_clipped, bottom_clipped) - Math.Max(left_clipped, right_clipped);
        if (hgrad1 != null && hgrad2 != null)
        {
            hgrad1.Value = top_gradient;
            hgrad2.Value = bottom_gradient;
        }
        if (vgrad1 != null && vgrad2 != null)
        {
            vgrad1.Value = left_gradient;
            vgrad2.Value = right_gradient;
        }
        return result;
    }

    // textlineprojection.cpp: TextlineProjection::BestMeanGradientInRow.
    // Returns the best horizontal edge gradient at three offsets from the edge.
    private int BestMeanGradientInRow(DENORM? denorm, short min_x, short max_x, short y, bool best_is_max)
    {
        TPOINT start_pt = new TPOINT(min_x, y);
        TPOINT end_pt = new TPOINT(max_x, y);
        int upper = MeanPixelsInLineSegment(denorm, -2, start_pt, end_pt);
        int lower = MeanPixelsInLineSegment(denorm, 2, start_pt, end_pt);
        int best_gradient = lower - upper;
        upper = MeanPixelsInLineSegment(denorm, -1, start_pt, end_pt);
        lower = MeanPixelsInLineSegment(denorm, 3, start_pt, end_pt);
        int gradient = lower - upper;
        if ((gradient > best_gradient) == best_is_max)
        {
            best_gradient = gradient;
        }
        upper = MeanPixelsInLineSegment(denorm, -3, start_pt, end_pt);
        lower = MeanPixelsInLineSegment(denorm, 1, start_pt, end_pt);
        gradient = lower - upper;
        if ((gradient > best_gradient) == best_is_max)
        {
            best_gradient = gradient;
        }
        return best_gradient;
    }

    // textlineprojection.cpp: TextlineProjection::BestMeanGradientInColumn.
    // Returns the best vertical edge gradient at three offsets from the edge.
    private int BestMeanGradientInColumn(DENORM? denorm, short x, short min_y, short max_y, bool best_is_max)
    {
        TPOINT start_pt = new TPOINT(x, min_y);
        TPOINT end_pt = new TPOINT(x, max_y);
        int left = MeanPixelsInLineSegment(denorm, -2, start_pt, end_pt);
        int right = MeanPixelsInLineSegment(denorm, 2, start_pt, end_pt);
        int best_gradient = right - left;
        left = MeanPixelsInLineSegment(denorm, -1, start_pt, end_pt);
        right = MeanPixelsInLineSegment(denorm, 3, start_pt, end_pt);
        int gradient = right - left;
        if ((gradient > best_gradient) == best_is_max)
        {
            best_gradient = gradient;
        }
        left = MeanPixelsInLineSegment(denorm, -3, start_pt, end_pt);
        right = MeanPixelsInLineSegment(denorm, 1, start_pt, end_pt);
        gradient = right - left;
        if ((gradient > best_gradient) == best_is_max)
        {
            best_gradient = gradient;
        }
        return best_gradient;
    }

    // textlineprojection.cpp: TextlineProjection::MeanPixelsInLineSegment.
    // Returns the mean projection pixel along a line segment shifted by an offset.
    private int MeanPixelsInLineSegment(DENORM? denorm, int offset, TPOINT start_pt, TPOINT end_pt)
    {
        TransformToPixCoords(denorm, ref start_pt);
        TransformToPixCoords(denorm, ref end_pt);
        TruncateToImageBounds(ref start_pt);
        TruncateToImageBounds(ref end_pt);
        Pix pix = pix_!.Pix!;
        int wpl = pix.Wpl;
        uint[] data = pix.Data;
        int total = 0;
        int count = 0;
        int x_delta = end_pt.x - start_pt.x;
        int y_delta = end_pt.y - start_pt.y;
        if (Math.Abs(x_delta) >= Math.Abs(y_delta))
        {
            if (x_delta == 0)
            {
                return 0;
            }
            // Horizontal line. Add the offset vertically.
            int x_step = x_delta > 0 ? 1 : -1;
            // Correct offset for rotation, keeping it anti-clockwise of the delta.
            offset *= x_step;
            start_pt.y = unchecked((short)(start_pt.y + offset));
            end_pt.y = unchecked((short)(end_pt.y + offset));
            TruncateToImageBounds(ref start_pt);
            TruncateToImageBounds(ref end_pt);
            x_delta = end_pt.x - start_pt.x;
            y_delta = end_pt.y - start_pt.y;
            count = x_delta * x_step + 1;
            for (int x = start_pt.x; x != end_pt.x; x += x_step)
            {
                int y = start_pt.y + Helpers.DivRounded(y_delta * (x - start_pt.x), x_delta);
                total += GetDataByte(data, wpl * y, x);
            }
        }
        else
        {
            // Vertical line. Add the offset horizontally.
            int y_step = y_delta > 0 ? 1 : -1;
            // Correct offset for rotation, keeping it anti-clockwise of the delta. Pix has y=0 at the top.
            offset *= -y_step;
            start_pt.x = unchecked((short)(start_pt.x + offset));
            end_pt.x = unchecked((short)(end_pt.x + offset));
            TruncateToImageBounds(ref start_pt);
            TruncateToImageBounds(ref end_pt);
            x_delta = end_pt.x - start_pt.x;
            y_delta = end_pt.y - start_pt.y;
            count = y_delta * y_step + 1;
            for (int y = start_pt.y; y != end_pt.y; y += y_step)
            {
                int x = start_pt.x + Helpers.DivRounded(x_delta * (y - start_pt.y), y_delta);
                total += GetDataByte(data, wpl * y, x);
            }
        }
        return Helpers.DivRounded(total, count);
    }

    // textlineprojection.cpp: BoundsWithinBox (static helper).
    // Shrinks a box to the black pixels inside its original bounds.
    private static TBOX BoundsWithinBox(Image pix, TBOX box)
    {
        int im_height = pix.Pix!.Height;
        // boxCreate returns NULL for a negative size, and pixClipBoxToForeground then clips the whole image.
        Box? input_box = LeptCompat.CallOrNull(
            () => Box.Create(box.left(), im_height - box.top(), box.width(), box.height()));
        // Leptonica reports a box that is not within the image with an error message and an error return value,
        // and pixClipBoxToForeground leaves the output box NULL. Upstream ignores the return value.
        Box? output_box = null;
        _ = LeptCompat.CallOrError(() => pix.Pix!.ClipBoxToForeground(input_box, out _, out output_box));
        TBOX result_box = new TBOX();
        if (output_box != null)
        {
            output_box.GetGeometry(out int x, out int y, out int width, out int height);
            result_box.set_left(x);
            result_box.set_right(x + width);
            result_box.set_top(im_height - y);
            result_box.set_bottom(result_box.top() - height);
        }
        return result_box;
    }

    // textlineprojection.cpp: TruncateBoxToMissNonText (static helper).
    // Splits the box at its middle and removes portions overlapping non-text pixels.
    private static void TruncateBoxToMissNonText(int x_middle, int y_middle, bool split_on_x,
                                                  Image nontext_map, ref TBOX bbox)
    {
        TBOX box1 = bbox;
        TBOX box2 = bbox;
        TBOX im_box = new TBOX();
        if (split_on_x)
        {
            box1.set_right(x_middle);
            im_box = BoundsWithinBox(nontext_map, box1);
            if (!im_box.null_box())
            {
                box1.set_left(im_box.right());
            }
            box2.set_left(x_middle);
            im_box = BoundsWithinBox(nontext_map, box2);
            if (!im_box.null_box())
            {
                box2.set_right(im_box.left());
            }
        }
        else
        {
            box1.set_bottom(y_middle);
            im_box = BoundsWithinBox(nontext_map, box1);
            if (!im_box.null_box())
            {
                box1.set_top(im_box.bottom());
            }
            box2.set_top(y_middle);
            im_box = BoundsWithinBox(nontext_map, box2);
            if (!im_box.null_box())
            {
                box2.set_bottom(im_box.top());
            }
        }
        box1 = box1 + box2;
        bbox = box1;
    }

    // textlineprojection.cpp: TextlineProjection::IncrementRectangle8Bit.
    // Adds one to all projection pixels within the source-image box, saturating at 255.
    private void IncrementRectangle8Bit(TBOX box)
    {
        int scaled_left = ImageXToProjectionX(box.left());
        int scaled_top = ImageYToProjectionY(box.top());
        int scaled_right = ImageXToProjectionX(box.right());
        int scaled_bottom = ImageYToProjectionY(box.bottom());
        Pix pix = pix_!.Pix!;
        int wpl = pix.Wpl;
        uint[] data = pix.Data;
        int data_offset = scaled_top * wpl;
        for (int y = scaled_top; y <= scaled_bottom; ++y)
        {
            for (int x = scaled_left; x <= scaled_right; ++x)
            {
                int pixel = GetDataByte(data, data_offset, x);
                if (pixel < 255)
                {
                    SetDataByte(data, data_offset, x, pixel + 1);
                }
            }
            data_offset += wpl;
        }
    }

    // textlineprojection.cpp: TextlineProjection::ProjectBlobs.
    // Inserts a list of blobs into the projection, spreading boxes and truncating them at non-text pixels.
    private void ProjectBlobs(BLOBNBOX_LIST blobs, FCOORD rotation, TBOX nontext_map_box, Image nontext_map)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            TBOX bbox = blob.bounding_box();
            ICOORD middle = new ICOORD((short)((bbox.left() + bbox.right()) / 2),
                                       (short)((bbox.bottom() + bbox.top()) / 2));
            bool spreading_horizontally = PadBlobBox(blob, ref bbox);
            // Rotate to match the nontext_map.
            bbox.rotate(rotation);
            middle.rotate(rotation);
            if (rotation.x() == 0.0f)
            {
                spreading_horizontally = !spreading_horizontally;
            }
            // Clip to the image before applying the increments.
            TBOX padded_box = bbox;
            bbox = bbox & nontext_map_box; // This is in-place box intersection.
            // Check for image pixels before spreading.
            TruncateBoxToMissNonText(middle.x(), middle.y(), spreading_horizontally, nontext_map, ref bbox);
            if (bbox.area() > 0)
            {
                // Where the box was stopped only by the image edge, continue into the map margin.
                if (bbox.left() == nontext_map_box.left())
                {
                    bbox.set_left(padded_box.left());
                }
                if (bbox.right() == nontext_map_box.right())
                {
                    bbox.set_right(padded_box.right());
                }
                if (bbox.bottom() == nontext_map_box.bottom())
                {
                    bbox.set_bottom(padded_box.bottom());
                }
                if (bbox.top() == nontext_map_box.top())
                {
                    bbox.set_top(padded_box.top());
                }
                IncrementRectangle8Bit(bbox);
            }
        }
    }

    // textlineprojection.cpp: TextlineProjection::PadBlobBox.
    // Pads a blob according to its orientation, neighbour gaps and tab-stop rules.
    private bool PadBlobBox(BLOBNBOX blob, ref TBOX bbox)
    {
        // Determine which direction to spread.
        int pad_limit = scale_factor_ * kMinLineSpacingFactor;
        int xpad = 0;
        int ypad = 0;
        bool padding_horizontally = false;
        if (blob.UniquelyHorizontal())
        {
            xpad = bbox.height() * kOrientedPadFactor;
            padding_horizontally = true;
            // Pad one projection pixel vertically when the text has enough space around it.
            if ((blob.neighbour(BlobNeighbourDir.BND_ABOVE) == null ||
                 bbox.y_gap(blob.neighbour(BlobNeighbourDir.BND_ABOVE)!.bounding_box()) > pad_limit) &&
                (blob.neighbour(BlobNeighbourDir.BND_BELOW) == null ||
                 bbox.y_gap(blob.neighbour(BlobNeighbourDir.BND_BELOW)!.bounding_box()) > pad_limit))
            {
                ypad = scale_factor_;
            }
        }
        else if (blob.UniquelyVertical())
        {
            ypad = bbox.width() * kOrientedPadFactor;
            if ((blob.neighbour(BlobNeighbourDir.BND_LEFT) == null ||
                 bbox.x_gap(blob.neighbour(BlobNeighbourDir.BND_LEFT)!.bounding_box()) > pad_limit) &&
                (blob.neighbour(BlobNeighbourDir.BND_RIGHT) == null ||
                 bbox.x_gap(blob.neighbour(BlobNeighbourDir.BND_RIGHT)!.bounding_box()) > pad_limit))
            {
                xpad = scale_factor_;
            }
        }
        else
        {
            if ((blob.neighbour(BlobNeighbourDir.BND_ABOVE) != null &&
                 blob.neighbour(BlobNeighbourDir.BND_ABOVE)!.neighbour(BlobNeighbourDir.BND_BELOW) == blob) ||
                (blob.neighbour(BlobNeighbourDir.BND_BELOW) != null &&
                 blob.neighbour(BlobNeighbourDir.BND_BELOW)!.neighbour(BlobNeighbourDir.BND_ABOVE) == blob))
            {
                ypad = bbox.width() * kDefaultPadFactor;
            }
            if ((blob.neighbour(BlobNeighbourDir.BND_RIGHT) != null &&
                 blob.neighbour(BlobNeighbourDir.BND_RIGHT)!.neighbour(BlobNeighbourDir.BND_LEFT) == blob) ||
                (blob.neighbour(BlobNeighbourDir.BND_LEFT) != null &&
                 blob.neighbour(BlobNeighbourDir.BND_LEFT)!.neighbour(BlobNeighbourDir.BND_RIGHT) == blob))
            {
                xpad = bbox.height() * kDefaultPadFactor;
                padding_horizontally = true;
            }
        }
        bbox.pad(xpad, ypad);
        pad_limit = scale_factor_ * kMaxTabStopOverrun;
        // Shrink horizontally to avoid stepping more than pad_limit over a tab-stop.
        if (bbox.left() < blob.left_rule() - pad_limit)
        {
            bbox.set_left(blob.left_rule() - pad_limit);
        }
        if (bbox.right() > blob.right_rule() + pad_limit)
        {
            bbox.set_right(blob.right_rule() + pad_limit);
        }
        return padding_horizontally;
    }

    // textlineprojection.cpp: TextlineProjection::TransformToPixCoords.
    // Denormalizes the point if needed, then converts it to projection pixel coordinates.
    private void TransformToPixCoords(DENORM? denorm, ref TPOINT pt)
    {
        if (denorm != null)
        {
            // Denormalize the point.
            denorm.DenormTransform(null, pt, out TPOINT original);
            pt = original;
        }
        pt.x = unchecked((short)ImageXToProjectionX(pt.x));
        pt.y = unchecked((short)ImageYToProjectionY(pt.y));
    }

    // textlineprojection.cpp: TextlineProjection::TruncateToImageBounds.
    // Clips a point to the projection image.
    private void TruncateToImageBounds(ref TPOINT pt)
    {
        pt.x = unchecked((short)Helpers.ClipToRange<int>(pt.x, 0, pix_!.Pix!.Width - 1));
        pt.y = unchecked((short)Helpers.ClipToRange<int>(pt.y, 0, pix_!.Pix!.Height - 1));
    }

    // textlineprojection.cpp: TextlineProjection::ImageXToProjectionX.
    // Converts a Tesseract image x coordinate to a projection image coordinate.
    private int ImageXToProjectionX(int x)
    {
        x = Helpers.ClipToRange((x - x_origin_) / scale_factor_, 0, pix_!.Pix!.Width - 1);
        return x;
    }

    // textlineprojection.cpp: TextlineProjection::ImageYToProjectionY.
    // Converts a Tesseract image y coordinate to a projection image coordinate.
    private int ImageYToProjectionY(int y)
    {
        y = Helpers.ClipToRange((y_origin_ - y) / scale_factor_, 0, pix_!.Pix!.Height - 1);
        return y;
    }

    // image.h: Image::getDataByte.
    private static int GetDataByte(uint[] data, int row_offset, int pixel)
    {
        int word_index = row_offset + (pixel >> 2);
        int shift = 24 - ((pixel & 3) << 3);
        return (int)((data[word_index] >> shift) & 0xff);
    }

    // image.h: Image::setDataByte.
    private static void SetDataByte(uint[] data, int row_offset, int pixel, int value)
    {
        int word_index = row_offset + (pixel >> 2);
        int shift = 24 - ((pixel & 3) << 3);
        uint mask = 0xffu << shift;
        data[word_index] = (data[word_index] & ~mask) | ((uint)value << shift);
    }
}
