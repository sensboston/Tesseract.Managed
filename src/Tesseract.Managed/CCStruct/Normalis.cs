// Port of Tesseract 5.5.5 src/ccstruct/normalis.h and src/ccstruct/normalis.cpp: DENORM, the
// normalization constants and the NormalizationMode enum.
//
// Not ported, and why:
// - DENORM::Print: tprintf debug output of the DENORM.
// - The destructor and Clear's delete calls: the managed objects are collected. Clear drops the
//   references to the maps and the rotation.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - The pointers of upstream (block_, rotation_, predecessor_, the maps) are references and
//   nullable values. rotation_ is a nullable FCOORD: SetupNormalization copies it like the
//   "new FCOORD" of upstream. pix_ is a nullable Image reference.
// - operator= (operator_assign) does not copy x_map_ and y_map_: the copy of a non-linear DENORM
//   is linear, as upstream.
// - The members are internal (private upstream) so that the tests can dump them.
// - std::upper_bound of LocalDenormTransform is a binary search with the same steps as libstdc++.
// - The parameters take FCOORD and TPOINT by value and return the result through out: upstream
//   passes pointers that may alias the input; the port copies the input first, as upstream does
//   in every function that reads the input after writing.

using System;
using System.Collections.Generic;
using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>Possible normalization methods (normalis.h: NormalizationMode).</summary>
internal enum NormalizationMode
{
    NM_BASELINE = -3,        // The original BL normalization mode.
    NM_CHAR_ISOTROPIC = -2,  // Character normalization but isotropic.
    NM_CHAR_ANISOTROPIC = -1 // The original CN normalization mode.
}

/// <summary>The denormalization: the parameters of one normalization step (normalis.h: DENORM).</summary>
internal sealed class DENORM
{
    // normalis.h: kBlnCellHeight. Full-height for baseline normalization.
    internal const int kBlnCellHeight = 256;

    // normalis.h: kBlnXHeight. x-height for baseline normalization.
    internal const int kBlnXHeight = 128;

    // normalis.h: kBlnBaselineOffset. Offset for baseline normalization.
    internal const int kBlnBaselineOffset = 64;

    // normalis.cpp: kSloppyTolerance. Tolerance in pixels used for baseline and xheight on
    // non-upper/lower scripts.
    private const int kSloppyTolerance = 4;

    // normalis.cpp: kFinalPixelTolerance. Final tolerance in pixels added to the computed xheight
    // range.
    private const float kFinalPixelTolerance = 0.125f;

    // Best available image.
    internal Image? pix_;
    // True if the source image is white-on-black.
    internal bool inverse_;
    // Block the word came from. If not null, block->re_rotation() takes the
    // "untransformed" coordinates even further back to the original image.
    // Used only on the first DENORM in a chain.
    internal BLOCK? block_;
    // Rotation to apply between translation to the origin and scaling.
    internal FCOORD? rotation_;
    // Previous transformation in a chain.
    internal DENORM? predecessor_;
    // Non-linear transformation maps directly from each integer offset from the
    // origin to the corresponding x-coord. Owned by the DENORM.
    internal float[]? x_map_;
    // Non-linear transformation maps directly from each integer offset from the
    // origin to the corresponding y-coord. Owned by the DENORM.
    internal float[]? y_map_;
    // x-coordinate to be mapped to final_xshift_ in the result.
    internal float x_origin_;
    // y-coordinate to be mapped to final_yshift_ in the result.
    internal float y_origin_;
    // Scale factors for x and y coords. Applied to pre-rotation system.
    internal float x_scale_;
    internal float y_scale_;
    // Destination coords of the x_origin_ and y_origin_.
    internal float final_xshift_;
    internal float final_yshift_;

    // normalis.cpp: DENORM::DENORM().
    internal DENORM()
    {
        Init();
    }

    // normalis.cpp: DENORM::DENORM(const DENORM &src).
    internal DENORM(DENORM src)
    {
        rotation_ = null;
        x_map_ = null;
        y_map_ = null;
        operator_assign(src);
    }

    // normalis.cpp: DENORM::operator=.
    internal DENORM operator_assign(DENORM src)
    {
        Clear();
        inverse_ = src.inverse_;
        predecessor_ = src.predecessor_;
        pix_ = src.pix_;
        block_ = src.block_;
        if (src.rotation_ == null)
        {
            rotation_ = null;
        }
        else
        {
            rotation_ = src.rotation_.Value;
        }
        x_origin_ = src.x_origin_;
        y_origin_ = src.y_origin_;
        x_scale_ = src.x_scale_;
        y_scale_ = src.y_scale_;
        final_xshift_ = src.final_xshift_;
        final_yshift_ = src.final_yshift_;
        return this;
    }

    // normalis.cpp: DENORM::SetupNormalization. Initializes the denorm for a transformation. For
    // details see the large comment in normalis.h.
    // Arguments:
    // block: if not null, then this is the first transformation, and
    //        block->re_rotation() needs to be used after the Denorm
    //        transformation to get back to the image coords.
    // rotation: if not null, apply this rotation after translation to the
    //           origin and scaling. (Usually a classify rotation.)
    // predecessor: if not null, then predecessor has been applied to the
    //              input space and needs to be undone to complete the inverse.
    // The above pointers are not owned by this DENORM and are assumed to live
    // longer than this denorm, except rotation, which is copied on input.
    //
    // x_origin: The x origin which will be mapped to final_xshift in the result.
    // y_origin: The y origin which will be mapped to final_yshift in the result.
    //           Added to result of row->baseline(x) if not null.
    //
    // x_scale: scale factor for the x-coordinate.
    // y_scale: scale factor for the y-coordinate. Ignored if segs is given.
    // Note that these scale factors apply to the same x and y system as the
    // x-origin and y-origin apply, ie after any block rotation, but before
    // the rotation argument is applied.
    //
    // final_xshift: The x component of the final translation.
    // final_yshift: The y component of the final translation.
    internal void SetupNormalization(BLOCK? block, FCOORD? rotation,
                                     DENORM? predecessor, float x_origin, float y_origin,
                                     float x_scale, float y_scale, float final_xshift,
                                     float final_yshift)
    {
        Clear();
        block_ = block;
        if (rotation == null)
        {
            rotation_ = null;
        }
        else
        {
            rotation_ = rotation.Value;
        }
        predecessor_ = predecessor;
        x_origin_ = x_origin;
        y_origin_ = y_origin;
        x_scale_ = x_scale;
        y_scale_ = y_scale;
        final_xshift_ = final_xshift;
        final_yshift_ = final_yshift;
    }

    // normalis.cpp: ComputeRunlengthImage. Helper for SetupNonLinear computes an image of shortest
    // run-lengths from the x/y edges provided.
    // Based on "A nonlinear normalization method for handprinted Kanji character
    // recognition -- line density equalization" by Hiromitsu Yamada et al.
    // The output image contains the min of the x and y run-length (distance
    // between edges) at each coordinate in the image.
    // Note that the input coords are all integer, so all partial pixels are dealt
    // with elsewhere. Although it is nice for outlines to be properly connected
    // and continuous, there is no requirement that they be as such, so they could
    // have been derived from a flaky source, such as greyscale.
    // This function works only within the provided box, and it is assumed that the
    // input x_coords and y_coords have already been translated to have the bottom-
    // left of box as the origin. Although an output, the minruns should have been
    // pre-initialized to be the same size as box. Each element will contain the
    // minimum of x and y run-length as shown above.
    private static void ComputeRunlengthImage(TBOX box,
                                              List<List<int>> x_coords,
                                              List<List<int>> y_coords,
                                              Generic2DArray<int> minruns)
    {
        int width = box.width();
        int height = box.height();
        if (minruns.Dim1 != width)
        {
            throw new TessErrorException("ComputeRunlengthImage: ASSERT_HOST(minruns->dim1() == width) failed.");
        }
        if (minruns.Dim2 != height)
        {
            throw new TessErrorException("ComputeRunlengthImage: ASSERT_HOST(minruns->dim2() == height) failed.");
        }
        // Set a 2-d image array to the run lengths at each pixel.
        for (int ix = 0; ix < width; ++ix)
        {
            int y = 0;
            foreach (int y_coord in y_coords[ix])
            {
                int y_edge = Helpers.ClipToRange(y_coord, 0, height);
                int gap = y_edge - y;
                // Every pixel between the last and current edge get set to the gap.
                while (y < y_edge)
                {
                    minruns[ix, y] = gap;
                    ++y;
                }
            }
            // Pretend there is a bounding box of edges all around the image.
            int gap_end = height - y;
            while (y < height)
            {
                minruns[ix, y] = gap_end;
                ++y;
            }
        }
        // Now set the image pixels the MIN of the x and y runlengths.
        for (int iy = 0; iy < height; ++iy)
        {
            int x = 0;
            foreach (int x_coord in x_coords[iy])
            {
                int x_edge = Helpers.ClipToRange(x_coord, 0, width);
                int gap = x_edge - x;
                while (x < x_edge)
                {
                    if (gap < minruns[x, iy])
                    {
                        minruns[x, iy] = gap;
                    }
                    ++x;
                }
            }
            int gap_end = width - x;
            while (x < width)
            {
                if (gap_end < minruns[x, iy])
                {
                    minruns[x, iy] = gap_end;
                }
                ++x;
            }
        }
    }

    // normalis.cpp: ComputeEdgeDensityProfiles. Converts the run-length image (see above) to the
    // edge density profiles used for scaling.
    // Each profile is the sum of the reciprocals of the pixels in the image in
    // the appropriate row or column, and these are then normalized to sum to 1.
    // On output hx, hy contain an extra element, which will eventually be used
    // to guarantee that the top/right edge of the box (and anything beyond) always
    // gets mapped to the maximum target coordinate.
    private static void ComputeEdgeDensityProfiles(TBOX box, Generic2DArray<int> minruns,
                                                   out float[] hx, out float[] hy)
    {
        int width = box.width();
        int height = box.height();
        hx = new float[width + 1];
        hy = new float[height + 1];
        double total = 0.0;
        for (int iy = 0; iy < height; ++iy)
        {
            for (int ix = 0; ix < width; ++ix)
            {
                int run = minruns[ix, iy];
                if (run == 0)
                {
                    run = 1;
                }
                float density = 1.0f / run;
                hx[ix] += density;
                hy[iy] += density;
            }
            total += hy[iy];
        }
        // Normalize each profile to sum to 1.
        if (total > 0.0)
        {
            for (int ix = 0; ix < width; ++ix)
            {
                hx[ix] = (float)(hx[ix] / total);
            }
            for (int iy = 0; iy < height; ++iy)
            {
                hy[iy] = (float)(hy[iy] / total);
            }
        }
        // There is an extra element in each array, so initialize to 1.
        hx[width] = 1.0f;
        hy[height] = 1.0f;
    }

    // normalis.cpp: DENORM::SetupNonLinear. Sets up the DENORM to execute a non-linear
    // transformation based on preserving an even distribution of stroke edges. The transformation
    // operates only within the given box, scaling input coords within the box
    // non-linearly to a box of target_width by target_height, with all other
    // coords being clipped to the box edge. As with SetupNormalization above,
    // final_xshift and final_yshift are applied after scaling, and the bottom-
    // left of box is used as a pre-scaling origin.
    // x_coords is a collection of the x-coords of vertical edges for each
    // y-coord starting at box.bottom().
    // y_coords is a collection of the y-coords of horizontal edges for each
    // x-coord starting at box.left().
    // Eg x_coords[0] is a collection of the x-coords of edges at y=bottom.
    // Eg x_coords[1] is a collection of the x-coords of edges at y=bottom + 1.
    // The second-level vectors must all be sorted in ascending order.
    internal void SetupNonLinear(DENORM? predecessor, TBOX box, float target_width,
                                 float target_height, float final_xshift, float final_yshift,
                                 List<List<int>> x_coords,
                                 List<List<int>> y_coords)
    {
        Clear();
        predecessor_ = predecessor;
        // x_map_ and y_map_ store a mapping from input x and y coordinate to output
        // x and y coordinate, based on scaling to the supplied target_width and
        // target_height.
        // Set a 2-d image array to the run lengths at each pixel.
        int width = box.width();
        int height = box.height();
        Generic2DArray<int> minruns = new Generic2DArray<int>(width, height, 0);
        ComputeRunlengthImage(box, x_coords, y_coords, minruns);
        // Edge density is the sum of the inverses of the run lengths. Compute
        // edge density projection profiles.
        ComputeEdgeDensityProfiles(box, minruns, out float[] x_map, out float[] y_map);
        x_map_ = x_map;
        y_map_ = y_map;
        // Convert the edge density profiles to the coordinates by multiplying by
        // the desired size and accumulating.
        x_map[width] = target_width;
        for (int x = width - 1; x >= 0; --x)
        {
            x_map[x] = x_map[x + 1] - x_map[x] * target_width;
        }
        y_map[height] = target_height;
        for (int y = height - 1; y >= 0; --y)
        {
            y_map[y] = y_map[y + 1] - y_map[y] * target_height;
        }
        x_origin_ = box.left();
        y_origin_ = box.bottom();
        final_xshift_ = final_xshift;
        final_yshift_ = final_yshift;
    }

    // normalis.cpp: DENORM::LocalNormTransform(const TPOINT &, TPOINT *). Transforms the given
    // coords one step forward to normalized space, without using any block rotation or
    // predecessor.
    internal void LocalNormTransform(TPOINT pt, out TPOINT transformed)
    {
        FCOORD src_pt = new FCOORD(pt.x, pt.y);
        LocalNormTransform(src_pt, out FCOORD float_result);
        transformed = default;
        transformed.x = unchecked((short)Helpers.IntCastRounded(float_result.x()));
        transformed.y = unchecked((short)Helpers.IntCastRounded(float_result.y()));
    }

    // normalis.cpp: DENORM::LocalNormTransform(const FCOORD &, FCOORD *).
    internal void LocalNormTransform(FCOORD pt, out FCOORD transformed)
    {
        FCOORD translated = new FCOORD(pt.x() - x_origin_, pt.y() - y_origin_);
        if (x_map_ != null && y_map_ != null)
        {
            int x = Helpers.ClipToRange(Helpers.IntCastRounded(translated.x()), 0, x_map_.Length - 1);
            translated.set_x(x_map_[x]);
            int y = Helpers.ClipToRange(Helpers.IntCastRounded(translated.y()), 0, y_map_.Length - 1);
            translated.set_y(y_map_[y]);
        }
        else
        {
            translated.set_x(translated.x() * x_scale_);
            translated.set_y(translated.y() * y_scale_);
            if (rotation_ != null)
            {
                translated.rotate(rotation_.Value);
            }
        }
        transformed = default;
        transformed.set_x(translated.x() + final_xshift_);
        transformed.set_y(translated.y() + final_yshift_);
    }

    // normalis.cpp: DENORM::NormTransform(const DENORM *, const TPOINT &, TPOINT *). Transforms the
    // given coords forward to normalized space using the full transformation sequence defined by
    // the block rotation, the predecessors, deepest first, and finally this. If first_norm is not
    // null, then the first and deepest transformation used is first_norm, ending with this, and
    // the block rotation will not be applied.
    internal void NormTransform(DENORM? first_norm, TPOINT pt, out TPOINT transformed)
    {
        FCOORD src_pt = new FCOORD(pt.x, pt.y);
        NormTransform(first_norm, src_pt, out FCOORD float_result);
        transformed = default;
        transformed.x = unchecked((short)Helpers.IntCastRounded(float_result.x()));
        transformed.y = unchecked((short)Helpers.IntCastRounded(float_result.y()));
    }

    // normalis.cpp: DENORM::NormTransform(const DENORM *, const FCOORD &, FCOORD *).
    internal void NormTransform(DENORM? first_norm, FCOORD pt, out FCOORD transformed)
    {
        FCOORD src_pt = pt;
        if (first_norm != this)
        {
            if (predecessor_ != null)
            {
                predecessor_.NormTransform(first_norm, pt, out src_pt);
            }
            else if (block_ != null)
            {
                FCOORD fwd_rotation = new FCOORD(block_.re_rotation().x(), -block_.re_rotation().y());
                src_pt.rotate(fwd_rotation);
            }
        }
        LocalNormTransform(src_pt, out transformed);
    }

    // normalis.cpp: DENORM::LocalDenormTransform(const TPOINT &, TPOINT *). Transforms the given
    // coords one step back to source space, without using to any block rotation or predecessor.
    internal void LocalDenormTransform(TPOINT pt, out TPOINT original)
    {
        FCOORD src_pt = new FCOORD(pt.x, pt.y);
        LocalDenormTransform(src_pt, out FCOORD float_result);
        original = default;
        original.x = unchecked((short)Helpers.IntCastRounded(float_result.x()));
        original.y = unchecked((short)Helpers.IntCastRounded(float_result.y()));
    }

    // libstdc++ std::upper_bound for a sorted float range: the index of the first element that is
    // greater than value.
    private static int UpperBound(float[] values, float value)
    {
        int first = 0;
        int len = values.Length;
        while (len > 0)
        {
            int half = len >> 1;
            int middle = first + half;
            if (value < values[middle])
            {
                len = half;
            }
            else
            {
                first = middle + 1;
                len = len - half - 1;
            }
        }
        return first;
    }

    // normalis.cpp: DENORM::LocalDenormTransform(const FCOORD &, FCOORD *).
    internal void LocalDenormTransform(FCOORD pt, out FCOORD original)
    {
        FCOORD rotated = new FCOORD(pt.x() - final_xshift_, pt.y() - final_yshift_);
        original = default;
        if (x_map_ != null && y_map_ != null)
        {
            int pos = UpperBound(x_map_, rotated.x());
            if (pos > 0)
            {
                --pos;
            }
            long x = pos;
            original.set_x((float)x + x_origin_);
            pos = UpperBound(y_map_, rotated.y());
            if (pos > 0)
            {
                --pos;
            }
            long y = pos;
            original.set_y((float)y + y_origin_);
        }
        else
        {
            if (rotation_ != null)
            {
                FCOORD inverse_rotation = new FCOORD(rotation_.Value.x(), -rotation_.Value.y());
                rotated.rotate(inverse_rotation);
            }
            original.set_x(rotated.x() / x_scale_ + x_origin_);
            float y_scale = y_scale_;
            original.set_y(rotated.y() / y_scale + y_origin_);
        }
    }

    // normalis.cpp: DENORM::DenormTransform(const DENORM *, const TPOINT &, TPOINT *). Transforms
    // the given coords all the way back to source image space using the full transformation
    // sequence defined by this and its predecessors recursively, shallowest first, and finally any
    // block re_rotation. If last_denorm is not null, then the last transformation used will be
    // last_denorm, and the block re_rotation will never be executed.
    internal void DenormTransform(DENORM? last_denorm, TPOINT pt, out TPOINT original)
    {
        FCOORD src_pt = new FCOORD(pt.x, pt.y);
        DenormTransform(last_denorm, src_pt, out FCOORD float_result);
        original = default;
        original.x = unchecked((short)Helpers.IntCastRounded(float_result.x()));
        original.y = unchecked((short)Helpers.IntCastRounded(float_result.y()));
    }

    // normalis.cpp: DENORM::DenormTransform(const DENORM *, const FCOORD &, FCOORD *).
    internal void DenormTransform(DENORM? last_denorm, FCOORD pt, out FCOORD original)
    {
        LocalDenormTransform(pt, out original);
        if (last_denorm != this)
        {
            if (predecessor_ != null)
            {
                predecessor_.DenormTransform(last_denorm, original, out original);
            }
            else if (block_ != null)
            {
                original.rotate(block_.re_rotation());
            }
        }
    }

    // normalis.cpp: DENORM::LocalNormBlob. Normalize a blob using blob transformations. Less
    // accurate, but more accurately copies the old way.
    internal void LocalNormBlob(TBLOB blob)
    {
        ICOORD translation = new ICOORD(unchecked((short)-Helpers.IntCastRounded(x_origin_)),
                                        unchecked((short)-Helpers.IntCastRounded(y_origin_)));
        blob.Move(translation);
        if (y_scale_ != 1.0f)
        {
            blob.Scale(y_scale_);
        }
        if (rotation_ != null)
        {
            blob.Rotate(rotation_.Value);
        }
        translation.set_x(unchecked((short)Helpers.IntCastRounded(final_xshift_)));
        translation.set_y(unchecked((short)Helpers.IntCastRounded(final_yshift_)));
        blob.Move(translation);
    }

    // normalis.cpp: DENORM::XHeightRange. Fills in the x-height range accepted by the given
    // unichar_id, given its bounding box in the usual baseline-normalized coordinates, with some
    // initial crude x-height estimate (such as word size) and this denoting the transformation
    // that was used. Also returns the amount the character must have shifted up or down.
    internal void XHeightRange(int unichar_id, UNICHARSET unicharset, TBOX bbox, out float min_xht,
                               out float max_xht, out float yshift)
    {
        // Default return -- accept anything.
        yshift = 0.0f;
        min_xht = 0.0f;
        max_xht = float.MaxValue;

        if (!unicharset.top_bottom_useful())
        {
            return;
        }

        // Clip the top and bottom to the limit of normalized feature space.
        int top = Helpers.ClipToRange(bbox.top() + 0, 0, kBlnCellHeight - 1);
        int bottom = Helpers.ClipToRange(bbox.bottom() + 0, 0, kBlnCellHeight - 1);
        // A tolerance of yscale corresponds to 1 pixel in the image.
        double tolerance = y_scale();
        // If the script doesn't have upper and lower-case characters, widen the
        // tolerance to allow sloppy baseline/x-height estimates.
        if (!unicharset.script_has_upper_lower())
        {
            tolerance = y_scale() * kSloppyTolerance;
        }

        unicharset.get_top_bottom(unichar_id, out int min_bottom, out int max_bottom, out int min_top,
                                  out int max_top);

        // Calculate the scale factor we'll use to get to image y-pixels
        double midx = (bbox.left() + bbox.right()) / 2.0;
        double ydiff = (bbox.top() - bbox.bottom()) + 2.0;
        FCOORD mid_bot = new FCOORD((float)midx, bbox.bottom());
        FCOORD mid_high = new FCOORD((float)midx, (float)(bbox.bottom() + ydiff));
        DenormTransform(null, mid_bot, out FCOORD tmid_bot);
        DenormTransform(null, mid_high, out FCOORD tmid_high);

        // bln_y_measure * yscale = image_y_measure
        double yscale = tmid_high.pt_to_pt_dist(tmid_bot) / ydiff;

        // Calculate y-shift
        int bln_yshift = 0;
        int bottom_shift = 0;
        int top_shift = 0;
        if (bottom < min_bottom - tolerance)
        {
            bottom_shift = bottom - min_bottom;
        }
        else if (bottom > max_bottom + tolerance)
        {
            bottom_shift = bottom - max_bottom;
        }
        if (top < min_top - tolerance)
        {
            top_shift = top - min_top;
        }
        else if (top > max_top + tolerance)
        {
            top_shift = top - max_top;
        }
        if ((top_shift >= 0 && bottom_shift > 0) || (top_shift < 0 && bottom_shift < 0))
        {
            bln_yshift = (top_shift + bottom_shift) / 2;
        }
        yshift = (float)(bln_yshift * yscale);

        // To help very high cap/xheight ratio fonts accept the correct x-height,
        // and to allow the large caps in small caps to accept the xheight of the
        // small caps, add kBlnBaselineOffset to chars with a maximum max, and have
        // a top already at a significantly high position.
        if (max_top == kBlnCellHeight - 1 && top > kBlnCellHeight - kBlnBaselineOffset / 2)
        {
            max_top += kBlnBaselineOffset;
        }
        top -= bln_yshift;
        int height = top - kBlnBaselineOffset;
        double min_height = min_top - kBlnBaselineOffset - tolerance;
        double max_height = max_top - kBlnBaselineOffset + tolerance;

        // We shouldn't try calculations if the characters are very short (for example
        // for punctuation).
        if (min_height > kBlnXHeight / 8 && height > 0)
        {
            float result = (float)(height * kBlnXHeight * yscale / min_height);
            max_xht = result + kFinalPixelTolerance;
            result = (float)(height * kBlnXHeight * yscale / max_height);
            min_xht = result - kFinalPixelTolerance;
        }
    }

    // normalis.h: DENORM::pix.
    internal Image? pix()
    {
        return pix_;
    }

    // normalis.h: DENORM::set_pix.
    internal void set_pix(Image? pix)
    {
        pix_ = pix;
    }

    // normalis.h: DENORM::inverse.
    internal bool inverse()
    {
        return inverse_;
    }

    // normalis.h: DENORM::set_inverse.
    internal void set_inverse(bool value)
    {
        inverse_ = value;
    }

    // normalis.h: DENORM::RootDenorm.
    internal DENORM RootDenorm()
    {
        if (predecessor_ != null)
        {
            return predecessor_.RootDenorm();
        }
        return this;
    }

    // normalis.h: DENORM::predecessor.
    internal DENORM? predecessor()
    {
        return predecessor_;
    }

    // normalis.h: DENORM::x_scale. Accessors - perhaps should not be needed.
    internal float x_scale()
    {
        return x_scale_;
    }

    // normalis.h: DENORM::y_scale.
    internal float y_scale()
    {
        return y_scale_;
    }

    // normalis.h: DENORM::block.
    internal BLOCK? block()
    {
        return block_;
    }

    // normalis.h: DENORM::set_block.
    internal void set_block(BLOCK? block)
    {
        block_ = block;
    }

    // normalis.cpp: DENORM::Clear. Free allocated memory and clear pointers.
    private void Clear()
    {
        x_map_ = null;
        y_map_ = null;
        rotation_ = null;
    }

    // normalis.cpp: DENORM::Init. Setup default values.
    private void Init()
    {
        inverse_ = false;
        pix_ = null;
        block_ = null;
        rotation_ = null;
        predecessor_ = null;
        x_map_ = null;
        y_map_ = null;
        x_origin_ = 0.0f;
        y_origin_ = 0.0f;
        x_scale_ = 1.0f;
        y_scale_ = 1.0f;
        final_xshift_ = 0.0f;
        final_yshift_ = (float)kBlnBaselineOffset;
    }
}
