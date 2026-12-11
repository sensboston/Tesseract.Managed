// Port of the non-debug behavior in Tesseract 5.5.5 src/textord/underlin.cpp.
//
// Drawing and tprintf diagnostics are excluded. Fixed chopping is shared with fpchop.cpp
// through FpChop so underline restoration and fixed-pitch word creation use one implementation.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using TO_ROW_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>;

namespace Tesseract.Textord;

/// <summary>Finds and restores text blobs that were joined to underline/overline components.</summary>
internal static class Underlin
{
    // underlin.cpp: defaults for textord_underline_offset and textord_fp_chop_error.
    internal const double DefaultUnderlineOffset = 0.1;
    internal const int DefaultFixedPitchChopError = FpChop.DefaultFixedPitchChopError;

    // underlin.cpp: most_overlapping_row.
    internal static TO_ROW? most_overlapping_row(IReadOnlyList<TO_ROW> rows, BLOBNBOX blob)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(blob);
        if (rows.Count == 0)
        {
            return null;
        }

        TBOX blobBox = blob.bounding_box();
        int x = (blobBox.left() + blobBox.right()) / 2;
        int rowIndex = 0;
        int forwards = 0;
        bool cycled = false;
        TO_ROW row = rows[0];
        TO_ROW? bestRow = null;
        float bestOverlap = -int.MaxValue;
        float overlap;

        while (!cycled && row.baseline.y(x) + row.descdrop > blobBox.top())
        {
            bestRow = row;
            bestOverlap = (float)(blobBox.top() - row.baseline.y(x) + row.descdrop);
            AdvanceRow(rows, ref rowIndex, ref forwards, ref cycled);
            row = rows[rowIndex];
        }

        while (!cycled && row.baseline.y(x) + row.xheight + row.ascrise >= blobBox.bottom())
        {
            overlap = (float)(row.baseline.y(x) + row.xheight + row.ascrise);
            if (blobBox.top() < overlap)
            {
                overlap = blobBox.top();
            }
            if (blobBox.bottom() > row.baseline.y(x) + row.descdrop)
            {
                overlap -= blobBox.bottom();
            }
            else
            {
                overlap = (float)(overlap - (row.baseline.y(x) + row.descdrop));
            }
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                bestRow = row;
            }
            AdvanceRow(rows, ref rowIndex, ref forwards, ref cycled);
            row = rows[rowIndex];
        }

        if (bestOverlap < 0 &&
            row.baseline.y(x) + row.xheight + row.ascrise - blobBox.bottom() > bestOverlap)
        {
            bestRow = row;
        }
        return bestRow;
    }

    private static void AdvanceRow(IReadOnlyList<TO_ROW> rows, ref int rowIndex, ref int forwards,
                                   ref bool cycled)
    {
        rowIndex++;
        if (rowIndex == rows.Count)
        {
            rowIndex = 0;
        }
        forwards++;
        cycled = forwards >= rows.Count;
    }

    // underlin.cpp: find_underlined_blobs.
    internal static void find_underlined_blobs(BLOBNBOX underline, QSPLINE baseline, float xheight,
                                                float baselineOffset, List<ICOORDELT> chopCells)
    {
        ArgumentNullException.ThrowIfNull(underline);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(chopCells);
        TBOX blobBox = underline.bounding_box();
        STATS upperProjection = new STATS(blobBox.left(), blobBox.right());
        STATS middleProjection = new STATS(blobBox.left(), blobBox.right());
        STATS lowerProjection = new STATS(blobBox.left(), blobBox.right());
        C_BLOB? cblob = underline.cblob();
        if (cblob == null)
        {
            throw new InvalidOperationException("find_underlined_blobs requires an outline-backed BLOBNBOX.");
        }

        C_OUTLINE_IT outlineIterator = new C_OUTLINE_IT(cblob.out_list());
        for (outlineIterator.MarkCyclePt(); !outlineIterator.CycledList(); outlineIterator.Forward())
        {
            vertical_cunderline_projection(outlineIterator.Data(), baseline, xheight, baselineOffset,
                                           lowerProjection, middleProjection, upperProjection);
        }

        // Keep x wider than TDimension so an outline whose right edge is short.MaxValue cannot
        // wrap and restart the scan, matching the upstream int loop.
        for (int x = blobBox.left(); x < blobBox.right(); x++)
        {
            if (middleProjection.pile_count(x) > 0)
            {
                int end = x + 1;
                while (end < blobBox.right() && middleProjection.pile_count(end) > 0)
                {
                    end++;
                }
                chopCells.Add(new ICOORDELT(unchecked((short)x), unchecked((short)end)));
                x = end;
            }
        }
    }

    // underlin.cpp: vertical_cunderline_projection.
    internal static void vertical_cunderline_projection(C_OUTLINE outline, QSPLINE baseline,
                                                         float xheight, float baselineOffset,
                                                         STATS lowerProjection, STATS middleProjection,
                                                         STATS upperProjection)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(lowerProjection);
        ArgumentNullException.ThrowIfNull(middleProjection);
        ArgumentNullException.ThrowIfNull(upperProjection);

        ICOORD position = outline.start_pos();
        for (int index = 0; index < outline.pathlength(); index++)
        {
            ICOORD step = outline.step(index);
            short lowerY;
            short upperY;
            if (step.x() > 0)
            {
                lowerY = unchecked((short)(int)Math.Floor(baseline.y(position.x()) + baselineOffset + 0.5));
                upperY = unchecked((short)(int)Math.Floor(baseline.y(position.x()) + baselineOffset + xheight + 0.5));
                if (position.y() >= lowerY)
                {
                    lowerProjection.add(position.x(), -lowerY);
                    if (position.y() >= upperY)
                    {
                        middleProjection.add(position.x(), lowerY - upperY);
                        upperProjection.add(position.x(), upperY - position.y());
                    }
                    else
                    {
                        middleProjection.add(position.x(), lowerY - position.y());
                    }
                }
                else
                {
                    lowerProjection.add(position.x(), -position.y());
                }
            }
            else if (step.x() < 0)
            {
                lowerY = unchecked((short)(int)Math.Floor(baseline.y(position.x() - 1) + baselineOffset + 0.5));
                upperY = unchecked((short)(int)Math.Floor(baseline.y(position.x() - 1) + baselineOffset + xheight + 0.5));
                if (position.y() >= lowerY)
                {
                    lowerProjection.add(position.x() - 1, lowerY);
                    if (position.y() >= upperY)
                    {
                        middleProjection.add(position.x() - 1, upperY - lowerY);
                        upperProjection.add(position.x() - 1, position.y() - upperY);
                    }
                    else
                    {
                        middleProjection.add(position.x() - 1, position.y() - lowerY);
                    }
                }
                else
                {
                    lowerProjection.add(position.x() - 1, position.y());
                }
            }
            position += step;
        }

        C_OUTLINE_IT childIterator = new C_OUTLINE_IT(outline.child());
        for (childIterator.MarkCyclePt(); !childIterator.CycledList(); childIterator.Forward())
        {
            vertical_cunderline_projection(childIterator.Data(), baseline, xheight, baselineOffset,
                                           lowerProjection, middleProjection, upperProjection);
        }
    }

    private static List<TO_ROW> SnapshotRows(TO_ROW_LIST rows)
    {
        List<TO_ROW> result = new List<TO_ROW>(rows.Length());
        TO_ROW_IT iterator = new TO_ROW_IT(rows);
        for (iterator.MarkCyclePt(); !iterator.CycledList(); iterator.Forward())
        {
            result.Add(iterator.Data());
        }
        return result;
    }

    // underlin.cpp: restore_underlined_blobs.
    internal static void restore_underlined_blobs(TO_BLOCK block,
                                                   double underlineOffset = DefaultUnderlineOffset,
                                                   int fixedPitchChopError = DefaultFixedPitchChopError)
    {
        ArgumentNullException.ThrowIfNull(block);
        List<TO_ROW> rows = SnapshotRows(block.get_rows());
        if (rows.Count == 0)
        {
            return;
        }

        BLOBNBOX_LIST residualUnderlines = new BLOBNBOX_LIST();
        BLOBNBOX_IT residualIterator = new BLOBNBOX_IT(residualUnderlines);
        BLOBNBOX_IT underlineIterator = new BLOBNBOX_IT(block.underlines);
        C_OUTLINE_LIST leftOutlines = new C_OUTLINE_LIST();
        C_OUTLINE_LIST rightOutlines = new C_OUTLINE_LIST();
        for (underlineIterator.MarkCyclePt(); !underlineIterator.CycledList(); underlineIterator.Forward())
        {
            BLOBNBOX underline = underlineIterator.Extract()!;
            TBOX blobBox = underline.bounding_box();
            TO_ROW? row = most_overlapping_row(rows, underline);
            if (row == null)
            {
                // Match the upstream early return: this extracted item is not reinserted.
                return;
            }

            List<ICOORDELT> chopCells = new List<ICOORDELT>();
            find_underlined_blobs(underline, row.baseline, row.xheight,
                                  (float)(row.xheight * underlineOffset), chopCells);
            BLOBNBOX? currentUnderline = underline;
            foreach (ICOORDELT cell in chopCells)
            {
                short chop = cell.x();
                if (cell.y() - chop > fixedPitchChopError + 1)
                {
                    FpChop.split_to_blob(currentUnderline, chop, fixedPitchChopError + 0.5f,
                                          leftOutlines, rightOutlines);
                    if (!leftOutlines.Empty())
                    {
                        residualIterator.AddAfterThenMove(new BLOBNBOX(new C_BLOB(leftOutlines)));
                    }
                    chop = cell.y();
                    FpChop.split_to_blob(null, chop, fixedPitchChopError + 0.5f,
                                          leftOutlines, rightOutlines);
                    if (!leftOutlines.Empty())
                    {
                        row.insert_blob(new BLOBNBOX(new C_BLOB(leftOutlines)));
                    }
                    currentUnderline = null;
                }
            }

            if (!rightOutlines.Empty())
            {
                FpChop.split_to_blob(null, blobBox.right(), fixedPitchChopError + 0.5f,
                                      leftOutlines, rightOutlines);
                if (!leftOutlines.Empty())
                {
                    residualIterator.AddAfterThenMove(new BLOBNBOX(new C_BLOB(leftOutlines)));
                }
            }
            // The native implementation deletes currentUnderline whether or not it was split.
            currentUnderline = null;
        }

        if (!residualIterator.Empty())
        {
            BLOBNBOX_IT insertIterator = new BLOBNBOX_IT(block.underlines);
            residualIterator.MoveToFirst();
            for (residualIterator.MarkCyclePt(); !residualIterator.CycledList(); residualIterator.Forward())
            {
                insertIterator.AddAfterThenMove(residualIterator.Extract()!);
            }
        }
    }
}
