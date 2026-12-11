// Port of the non-debug behavior in Tesseract 5.5.5 src/textord/blkocc.cpp.
//
// The optional testing_on flag and tprintf/projection diagnostics are deliberately omitted:
// they only draw or print state. The chain-code horizontal projection and underline/overline
// occupancy thresholds are retained. C_BLOB/C_OUTLINE are the managed geometry dependencies
// required by the real algorithm, not bounding-box substitutes.

using System;
using Tesseract.CCStruct;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;

namespace Tesseract.Textord;

/// <summary>Block-occupancy tests for underline and overline blobs.</summary>
internal static class BlkOcc
{
    // blkocc.cpp: default for textord_underline_threshold.
    internal const double DefaultUnderlineThreshold = 0.5;

    // blkocc.cpp: test_underline.
    internal static bool test_underline(bool testing_on, C_BLOB blob, short baseline, short xheight,
                                        double underlineThreshold = DefaultUnderlineThreshold)
    {
        ArgumentNullException.ThrowIfNull(blob);
        _ = testing_on;

        TBOX blobBox = blob.bounding_box();
        short blobWidth = blobBox.width();
        STATS projection = new STATS();
        projection.set_range(blobBox.bottom(), blobBox.top());
        HorizontalCBlobProjection(blob, projection);

        int descenderOccupancy = 0;
        for (int y = blobBox.bottom(); y < baseline; y++)
        {
            if (y <= blobBox.top() && projection.pile_count(y) > descenderOccupancy)
            {
                descenderOccupancy = projection.pile_count(y);
            }
        }

        int xHeightOccupancy = 0;
        for (int y = baseline; y <= baseline + xheight; y++)
        {
            if (y >= blobBox.bottom() && y <= blobBox.top() &&
                projection.pile_count(y) > xHeightOccupancy)
            {
                xHeightOccupancy = projection.pile_count(y);
            }
        }

        int ascenderOccupancy = 0;
        for (int y = baseline + xheight + 1; y <= blobBox.top(); y++)
        {
            if (y >= blobBox.bottom() && projection.pile_count(y) > ascenderOccupancy)
            {
                ascenderOccupancy = projection.pile_count(y);
            }
        }

        if (descenderOccupancy > xHeightOccupancy + xHeightOccupancy &&
            descenderOccupancy > blobWidth * underlineThreshold)
        {
            return true;
        }
        return ascenderOccupancy > xHeightOccupancy + xHeightOccupancy &&
               ascenderOccupancy > blobWidth * underlineThreshold;
    }

    // blkocc.cpp: horizontal_cblob_projection.
    private static void HorizontalCBlobProjection(C_BLOB blob, STATS projection)
    {
        C_OUTLINE_IT iterator = new C_OUTLINE_IT(blob.out_list());
        for (iterator.MarkCyclePt(); !iterator.CycledList(); iterator.Forward())
        {
            HorizontalCOutlineProjection(iterator.Data(), projection);
        }
    }

    // blkocc.cpp: horizontal_coutline_projection.
    private static void HorizontalCOutlineProjection(C_OUTLINE outline, STATS projection)
    {
        ICOORD position = outline.start_pos();
        for (int index = 0; index < outline.pathlength(); index++)
        {
            ICOORD step = outline.step(index);
            if (step.y() > 0)
            {
                projection.add(position.y(), position.x());
            }
            else if (step.y() < 0)
            {
                projection.add(position.y() - 1, -position.x());
            }
            position += step;
        }
        C_OUTLINE_IT childIterator = new C_OUTLINE_IT(outline.child());
        for (childIterator.MarkCyclePt(); !childIterator.CycledList(); childIterator.Forward())
        {
            HorizontalCOutlineProjection(childIterator.Data(), projection);
        }
    }
}
