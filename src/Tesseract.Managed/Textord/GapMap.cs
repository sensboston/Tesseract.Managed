// Port of Tesseract 5.5.5 src/textord/gap_map.h and gap_map.cpp: GAPMAP, the quantised histogram
// of the wide gaps within the rows of a block (used by the word spacing of tospace.cpp to find
// tables).
//
// Not ported:
// - The tprintf("Table found") output of gapmap_debug: debug printing.
// Everything else is ported.
//
// Notes on fidelity:
// - The four gapmap_* parameters are file-scope parameters upstream; here they are found in the
//   global registry of the engine when the map is built, like the other textord parameters.
// - The members keep the C++ types (int16_t is short, with the narrowing of int expressions on
//   assignment), the loop counters are int like upstream.
// - Out of range map indexes throw IndexOutOfRangeException where upstream would write outside
//   the array (undefined behavior).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;

namespace Tesseract.Textord;

/// <summary>A block gap map (gap_map.h: GAPMAP).</summary>
internal sealed class GAPMAP
{
    private short total_rows;  // in block
    private short min_left;    // Left extreme
    private short max_right;   // Right extreme
    private short bucket_size; // half an x ht
    private short[]? map;      // empty counts
    private short map_max;     // map[0..max_map] defined
    private bool any_tabs;

    // gap_map.cpp: gapmap_debug, gapmap_use_ends, gapmap_no_isolated_quanta, gapmap_big_gaps.
    private readonly BoolParam gapmap_use_ends;
    private readonly BoolParam gapmap_no_isolated_quanta;
    private readonly DoubleParam gapmap_big_gaps;

    // gap_map.cpp: GAPMAP::GAPMAP(TO_BLOCK *block).
    // A block gap map is a quantised histogram of whitespace regions in the block. It is a
    // vertical projection of wide gaps WITHIN lines.
    //
    // The map is held as an array of counts of rows which have a wide gap covering that region of
    // the row. Each bucket in the map represents a width of about half an xheight - (The median
    // of the xhts in the rows is used.)
    //
    // The block is considered RECTANGULAR - delimited by the left and right extremes of the rows
    // in the block. However, ONLY wide gaps WITHIN a row are counted.
    internal GAPMAP(TO_BLOCK block, // block
                    ParamsVectors globalParams)
    {
        gapmap_use_ends = ParamsLookup.FindBool(globalParams, "gapmap_use_ends");
        gapmap_no_isolated_quanta = ParamsLookup.FindBool(globalParams, "gapmap_no_isolated_quanta");
        gapmap_big_gaps = ParamsLookup.FindDouble(globalParams, "gapmap_big_gaps");

        TO_ROW row;                // current row
        BLOBNBOX_IT blob_it;       // iterator
        TBOX blob_box;
        TBOX prev_blob_box;
        short gap_width;
        short start_of_row;
        short end_of_row;
        STATS xht_stats = new STATS(0, 127);
        short min_quantum;
        short max_quantum;
        int i; // wider than map_max, otherwise i <= map_max never fails at INT16_MAX

        // Find left and right extremes and bucket size
        map = null;
        min_left = short.MaxValue;
        max_right = (short)-short.MaxValue;
        total_rows = 0;
        any_tabs = false;

        // row iterator
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (!row.blob_list().Empty())
            {
                total_rows++;
                xht_stats.add((int)Math.Floor(row.xheight + 0.5), 1);
                blob_it = new BLOBNBOX_IT(row.blob_list());
                start_of_row = blob_it.Data().bounding_box().left();
                end_of_row = blob_it.DataRelative(-1).bounding_box().right();
                if (min_left > start_of_row)
                {
                    min_left = start_of_row;
                }
                if (max_right < end_of_row)
                {
                    max_right = end_of_row;
                }
            }
        }
        if ((total_rows < 3) || (min_left >= max_right))
        {
            bucket_size = 0;
            map_max = 0;
            total_rows = 0;
            min_left = max_right = 0;
            return;
        }
        bucket_size = (short)((short)Math.Floor(xht_stats.median() + 0.5) / 2);
        if (bucket_size < 1)
        {
            bucket_size = 1; // avoid a division by zero for a median x-height below 2
        }
        map_max = (short)((max_right - min_left) / bucket_size);
        map = new short[map_max + 1];
        for (i = 0; i <= map_max; i++)
        {
            map[i] = 0;
        }

        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            if (!row.blob_list().Empty())
            {
                blob_it = new BLOBNBOX_IT(row.blob_list());
                blob_it.MarkCyclePt();
                blob_box = BlobBoxFunctions.box_next(blob_it);
                prev_blob_box = blob_box;
                if (gapmap_use_ends.Value)
                {
                    // Leading space
                    gap_width = (short)(blob_box.left() - min_left);
                    if ((gap_width > gapmap_big_gaps.Value * row.xheight) && gap_width > 2)
                    {
                        max_quantum = (short)((blob_box.left() - min_left) / bucket_size);
                        if (max_quantum > map_max)
                        {
                            max_quantum = map_max;
                        }
                        for (i = 0; i <= max_quantum; i++)
                        {
                            map[i]++;
                        }
                    }
                }
                while (!blob_it.CycledList())
                {
                    blob_box = BlobBoxFunctions.box_next(blob_it);
                    gap_width = (short)(blob_box.left() - prev_blob_box.right());
                    if ((gap_width > gapmap_big_gaps.Value * row.xheight) && gap_width > 2)
                    {
                        min_quantum = (short)((prev_blob_box.right() - min_left) / bucket_size);
                        max_quantum = (short)((blob_box.left() - min_left) / bucket_size);
                        if (max_quantum > map_max)
                        {
                            max_quantum = map_max;
                        }
                        for (i = min_quantum; i <= max_quantum; i++)
                        {
                            map[i]++;
                        }
                    }
                    prev_blob_box = blob_box;
                }
                if (gapmap_use_ends.Value)
                {
                    // Trailing space
                    gap_width = (short)(max_right - prev_blob_box.right());
                    if ((gap_width > gapmap_big_gaps.Value * row.xheight) && gap_width > 2)
                    {
                        min_quantum = (short)((prev_blob_box.right() - min_left) / bucket_size);
                        if (min_quantum < 0)
                        {
                            min_quantum = 0;
                        }
                        for (i = min_quantum; i <= map_max; i++)
                        {
                            map[i]++;
                        }
                    }
                }
            }
        }
        for (i = 0; i <= map_max; i++)
        {
            if (map[i] > total_rows / 2)
            {
                // Only look at neighbours which exist: the map may have a single quantum
                // when the block is narrower than one bucket.
                bool prev_is_gap = (i > 0) && (map[i - 1] > total_rows / 2);
                bool next_is_gap = (i < map_max) && (map[i + 1] > total_rows / 2);
                if (gapmap_no_isolated_quanta.Value && !prev_is_gap && !next_is_gap)
                {
                    map[i] = 0; // prevent isolated quantum
                }
                else
                {
                    any_tabs = true;
                }
            }
        }
        // gapmap_debug: tprintf("Table found") is not ported.
    }

    // Not in upstream: the private members, read by the differential test of the gap map.
    internal (short total_rows, short min_left, short max_right, short bucket_size, short map_max,
              bool any_tabs, short[]? map) Snapshot()
    {
        return (total_rows, min_left, max_right, bucket_size, map_max, any_tabs, map);
    }

    // gap_map.cpp: GAPMAP::table_gap.
    // Is there a bucket in the specified range where more than half the rows in the block have a
    // wide gap?
    internal bool table_gap(short left,  // From here
                            short right) // To here
    {
        short min_quantum;
        short max_quantum;
        int i; // wider than map_max, otherwise i <= max_quantum never fails at INT16_MAX
        bool tab_found = false;

        if (!any_tabs)
        {
            return false;
        }

        min_quantum = (short)((left - min_left) / bucket_size);
        max_quantum = (short)((right - min_left) / bucket_size);
        // Clip to the bounds of the array. In some circumstances (big blob followed
        // by small blob) max_quantum can exceed the map_max bounds, but we clip
        // here instead, as it provides better long-term safety.
        if (min_quantum < 0)
        {
            min_quantum = 0;
        }
        if (max_quantum > map_max)
        {
            max_quantum = map_max;
        }
        for (i = min_quantum; (!tab_found && (i <= max_quantum)); i++)
        {
            if (map![i] > total_rows / 2)
            {
                tab_found = true;
            }
        }
        return tab_found;
    }
}
