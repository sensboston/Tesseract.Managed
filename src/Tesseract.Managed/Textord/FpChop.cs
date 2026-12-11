// Port of Tesseract 5.5.5 src/textord/fpchop.h and fpchop.cpp.
//
// Not ported: plot_row_cells and the tprintf diagnostics, which are debug output or graphics and
// are excluded from the LSTM build. The pinned fpchop.cpp defines one parameter,
// textord_fp_chop_error, with default 2. The parameter catalog registers it per engine.
//
// C_OUTLINE_FRAG_LIST is an ELIST upstream and is an IntrusiveForwardList here. The fragment
// coordinates and direction codes retain their native widths. The underline restoration path
// calls these same chopping helpers so there is only one implementation of fixed chopping.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using WERD_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>.Iterator;
using WERD_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>;
using C_OUTLINE_FRAG_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.C_OUTLINE_FRAG>.Iterator;
using C_OUTLINE_FRAG_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.C_OUTLINE_FRAG>;

namespace Tesseract.Textord;

/// <summary>fpchop.h: a fixed-chop fragment of a compact outline.</summary>
internal sealed class C_OUTLINE_FRAG : IntrusiveForwardList<C_OUTLINE_FRAG>.Link
{
    internal ICOORD start;
    internal ICOORD end;
    internal DIR128[]? steps;
    internal int stepcount;
    internal C_OUTLINE_FRAG? other_end;
    internal short ycoord;

    // fpchop.h: C_OUTLINE_FRAG::C_OUTLINE_FRAG(). Empty constructor.
    internal C_OUTLINE_FRAG()
    {
        steps = null;
        stepcount = 0;
    }

    // fpchop.cpp: C_OUTLINE_FRAG::C_OUTLINE_FRAG(ICOORD, ICOORD, C_OUTLINE *, int16_t, int16_t).
    internal C_OUTLINE_FRAG(ICOORD start_pt, ICOORD end_pt, C_OUTLINE outline,
                            short start_index, short end_index)
    {
        start = start_pt;
        end = end_pt;
        ycoord = start_pt.y();
        stepcount = end_index - start_index;
        if (stepcount < 0)
        {
            stepcount += outline.pathlength();
        }
        if (stepcount <= 0)
        {
            throw new TessErrorException("C_OUTLINE_FRAG requires a positive step count");
        }
        steps = new DIR128[stepcount];
        if (end_index > start_index)
        {
            for (int index = start_index; index < end_index; index++)
            {
                steps[index - start_index] = outline.step_dir(index);
            }
        }
        else
        {
            int length = outline.pathlength();
            int index = start_index;
            for (; index < length; index++)
            {
                steps[index - start_index] = outline.step_dir(index);
            }
            if (end_index > 0)
            {
                for (; index < end_index + length; index++)
                {
                    steps[index - start_index] = outline.step_dir(index - length);
                }
            }
        }
        other_end = null;
        _ = close();
    }

    // fpchop.cpp: C_OUTLINE_FRAG::C_OUTLINE_FRAG(C_OUTLINE_FRAG *, int16_t).
    internal C_OUTLINE_FRAG(C_OUTLINE_FRAG head, short tail_y)
    {
        ycoord = tail_y;
        other_end = head;
        start = head.start;
        end = head.end;
        steps = null;
        stepcount = 0;
    }

    // fpchop.cpp: C_OUTLINE_FRAG::close.
    internal C_OUTLINE? close()
    {
        if (start.x() != end.x())
        {
            throw new TessErrorException("C_OUTLINE_FRAG endpoints must share a vertical cut line");
        }
        short fake_count = unchecked((short)(start.y() - end.y()));
        DIR128 fake_step;
        if (fake_count < 0)
        {
            fake_count = unchecked((short)-fake_count);
            fake_step = new DIR128(32);
        }
        else
        {
            fake_step = new DIR128(96);
        }

        int new_stepcount = stepcount + fake_count;
        if (new_stepcount > C_OUTLINE.kMaxOutlineLength)
        {
            return null;
        }
        DIR128[] new_steps = new DIR128[new_stepcount];
        if (stepcount > 0)
        {
            Array.Copy(steps!, new_steps, stepcount);
        }
        for (int index = 0; index < fake_count; index++)
        {
            new_steps[stepcount + index] = fake_step;
        }
        return new C_OUTLINE(start, new_steps, unchecked((short)new_stepcount));
    }

    // fpchop.cpp: C_OUTLINE_FRAG::operator=.
    // C# assignment operators cannot be overloaded, so this has the name used by the other ports.
    // The native assignment copies the step buffer and endpoints but leaves other_end alone.
    internal C_OUTLINE_FRAG operator_assign(C_OUTLINE_FRAG source)
    {
        stepcount = source.stepcount;
        steps = new DIR128[stepcount];
        if (stepcount > 0)
        {
            Array.Copy(source.steps!, steps, stepcount);
        }
        start = source.start;
        end = source.end;
        ycoord = source.ycoord;
        return this;
    }
}

/// <summary>fpchop.cpp: fixed-pitch character-cell chopping.</summary>
internal static class FpChop
{
    // fpchop.cpp: the default value of textord_fp_chop_error.
    internal const int DefaultFixedPitchChopError = 2;

    // fpchop.cpp: fixed_pitch_words.
    // Make a ROW from a fixed-pitch TO_ROW.
    internal static ROW? fixed_pitch_words(TO_ROW row, IntParam textord_fp_chop_error)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(textord_fp_chop_error);

        bool bol;
        byte blanks;
        byte new_blanks;
        short chop_coord;
        short prev_chop_coord;
        short rep_left;
        int prev_x;
        ROW real_row;
        C_OUTLINE_LIST left_coutlines = new C_OUTLINE_LIST();
        C_OUTLINE_LIST right_coutlines = new C_OUTLINE_LIST();
        C_BLOB_LIST cblobs = new C_BLOB_LIST();
        C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs);
        WERD_LIST words = new WERD_LIST();
        WERD_IT word_it = new WERD_IT(words);
        WERD_IT rep_it = new WERD_IT(row.rep_words);
        WERD? word;
        BLOBNBOX_IT box_it = new BLOBNBOX_IT(row.blob_list());
        ICOORDELT_IT cell_it = new ICOORDELT_IT(row.char_cells);

        prev_x = -short.MaxValue;
        bol = true;
        blanks = 0;
        if (rep_it.Empty())
        {
            rep_left = short.MaxValue;
        }
        else
        {
            rep_left = rep_it.Data().bounding_box().left();
        }
        if (box_it.Empty())
        {
            return null;
        }
        if (cell_it.Empty() || row.char_cells.Singleton())
        {
            return null;
        }
        prev_chop_coord = cell_it.Data().x();
        word = null;
        while (rep_left < cell_it.Data().x())
        {
            word = add_repeated_word(rep_it, ref rep_left, ref prev_chop_coord, ref blanks,
                                     row.fixed_pitch, word_it);
        }
        cell_it.MarkCyclePt();
        if (prev_chop_coord >= cell_it.Data().x())
        {
            cell_it.Forward();
        }
        for (; !cell_it.CycledList(); cell_it.Forward())
        {
            chop_coord = cell_it.Data().x();
            while (!box_it.Empty() && box_it.Data().bounding_box().left() <= chop_coord)
            {
                if (box_it.Data().bounding_box().right() > prev_x)
                {
                    prev_x = box_it.Data().bounding_box().right();
                }
                split_to_blob(box_it.Extract(), chop_coord, textord_fp_chop_error.Value + 0.5f,
                              left_coutlines, right_coutlines);
                box_it.Forward();
                while (!box_it.Empty() && box_it.Data().cblob() == null)
                {
                    _ = box_it.Extract();
                    box_it.Forward();
                }
            }
            if (!right_coutlines.Empty() && left_coutlines.Empty())
            {
                split_to_blob(null, chop_coord, textord_fp_chop_error.Value + 0.5f,
                              left_coutlines, right_coutlines);
            }
            if (!left_coutlines.Empty())
            {
                cblob_it.AddAfterThenMove(new C_BLOB(left_coutlines));
            }
            else
            {
                if (rep_left < chop_coord)
                {
                    if (rep_left > prev_chop_coord)
                    {
                        new_blanks = unchecked((byte)(int)Math.Floor(
                            (rep_left - prev_chop_coord) / row.fixed_pitch + 0.5));
                    }
                    else
                    {
                        new_blanks = 0;
                    }
                }
                else
                {
                    if (chop_coord > prev_chop_coord)
                    {
                        new_blanks = unchecked((byte)(int)Math.Floor(
                            (chop_coord - prev_chop_coord) / row.fixed_pitch + 0.5));
                    }
                    else
                    {
                        new_blanks = 0;
                    }
                }
                if (!cblob_it.Empty())
                {
                    if (blanks < 1 && word != null && !word.flag(WERD_FLAGS.W_REP_CHAR))
                    {
                        blanks = 1;
                    }
                    word = new WERD(cblobs, blanks, null);
                    cblob_it.SetToList(cblobs);
                    word.set_flag(WERD_FLAGS.W_DONT_CHOP, true);
                    word_it.AddAfterThenMove(word);
                    if (bol)
                    {
                        word.set_flag(WERD_FLAGS.W_BOL, true);
                        bol = false;
                    }
                    blanks = new_blanks;
                }
                else
                {
                    blanks = unchecked((byte)(blanks + new_blanks));
                }
                while (rep_left < chop_coord)
                {
                    word = add_repeated_word(rep_it, ref rep_left, ref prev_chop_coord, ref blanks,
                                             row.fixed_pitch, word_it);
                }
            }
            if (prev_chop_coord < chop_coord)
            {
                prev_chop_coord = chop_coord;
            }
        }
        if (!cblob_it.Empty())
        {
            word = new WERD(cblobs, blanks, null);
            word.set_flag(WERD_FLAGS.W_DONT_CHOP, true);
            word_it.AddAfterThenMove(word);
            if (bol)
            {
                word.set_flag(WERD_FLAGS.W_BOL, true);
            }
        }
        if (word == null)
        {
            throw new TessErrorException("fixed_pitch_words requires at least one word");
        }
        while (!rep_it.Empty())
        {
            _ = add_repeated_word(rep_it, ref rep_left, ref prev_chop_coord, ref blanks,
                                  row.fixed_pitch, word_it);
        }
        word_it.Data().set_flag(WERD_FLAGS.W_EOL, true);
        if (prev_chop_coord > prev_x)
        {
            prev_x = prev_chop_coord;
        }
        real_row = new ROW(row, unchecked((short)row.kern_size), unchecked((short)row.space_size));
        word_it.SetToList(real_row.word_list());
        word_it.AddListAfter(words);
        real_row.recalc_bounding_box();
        return real_row;
    }

    // fpchop.cpp: add_repeated_word.
    // Move a repeated character word into the output row at its x position.
    internal static WERD add_repeated_word(WERD_IT rep_it, ref short rep_left,
                                           ref short prev_chop_coord, ref byte blanks,
                                           float pitch, WERD_IT word_it)
    {
        if (rep_left > prev_chop_coord)
        {
            byte new_blanks = unchecked((byte)(int)Math.Floor(
                (rep_left - prev_chop_coord) / pitch + 0.5));
            blanks = unchecked((byte)(blanks + new_blanks));
        }
        WERD word = rep_it.Extract()!;
        prev_chop_coord = word.bounding_box().right();
        word_it.AddAfterThenMove(word);
        word.set_blanks(blanks);
        rep_it.Forward();
        if (rep_it.Empty())
        {
            rep_left = short.MaxValue;
        }
        else
        {
            rep_left = rep_it.Data().bounding_box().left();
        }
        blanks = 0;
        return word;
    }

    // fpchop.cpp: split_to_blob.
    // Split a BLOBNBOX across a vertical chop line and collect the left and right outlines.
    internal static void split_to_blob(BLOBNBOX? blob, short chop_coord, float pitch_error,
                                       C_OUTLINE_LIST left_coutlines, C_OUTLINE_LIST right_coutlines)
    {
        C_BLOB? real_cblob = blob?.remove_cblob();
        if (!right_coutlines.Empty() || real_cblob != null)
        {
            fixed_chop_cblob(real_cblob, chop_coord, pitch_error, left_coutlines, right_coutlines);
        }
    }

    // fpchop.cpp: fixed_chop_cblob.
    // Chop the current blob and the outlines carried from the preceding cell.
    internal static void fixed_chop_cblob(C_BLOB? blob, short chop_coord, float pitch_error,
                                          C_OUTLINE_LIST left_outlines, C_OUTLINE_LIST right_outlines)
    {
        C_OUTLINE_LIST new_outlines = new C_OUTLINE_LIST();
        C_OUTLINE_IT left_it = new C_OUTLINE_IT(left_outlines);
        C_OUTLINE_IT right_it = new C_OUTLINE_IT(right_outlines);
        C_OUTLINE_IT new_it = new C_OUTLINE_IT(new_outlines);

        if (!right_it.Empty())
        {
            while (!right_it.Empty())
            {
                C_OUTLINE old_right = right_it.Extract()!;
                right_it.Forward();
                fixed_split_coutline(old_right, chop_coord, pitch_error, left_it, new_it);
            }
            right_it.AddListBefore(new_outlines);
        }
        if (blob != null)
        {
            C_OUTLINE_IT blob_it = new C_OUTLINE_IT(blob.out_list());
            for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
            {
                fixed_split_coutline(blob_it.Extract()!, chop_coord, pitch_error, left_it, right_it);
            }
        }
    }

    // fpchop.cpp: fixed_split_coutline.
    // Put an outline on one side of the chop line or split it and its children.
    internal static void fixed_split_coutline(C_OUTLINE srcline, short chop_coord, float pitch_error,
                                              C_OUTLINE_IT left_it, C_OUTLINE_IT right_it)
    {
        C_OUTLINE_LIST left_ch = new C_OUTLINE_LIST();
        C_OUTLINE_LIST right_ch = new C_OUTLINE_LIST();
        C_OUTLINE_FRAG_LIST left_frags = new C_OUTLINE_FRAG_LIST();
        C_OUTLINE_FRAG_LIST right_frags = new C_OUTLINE_FRAG_LIST();
        C_OUTLINE_IT left_ch_it = new C_OUTLINE_IT(left_ch);
        C_OUTLINE_IT right_ch_it = new C_OUTLINE_IT(right_ch);
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(srcline.child());
        TBOX srcbox = srcline.bounding_box();

        if (srcbox.left() + srcbox.right() <= chop_coord * 2 &&
            srcbox.right() < chop_coord + pitch_error)
        {
            left_it.AddAfterThenMove(srcline);
        }
        else if (srcbox.left() + srcbox.right() > chop_coord * 2 &&
                 srcbox.left() > chop_coord - pitch_error)
        {
            right_it.AddBeforeStayPut(srcline);
        }
        else
        {
            if (fixed_chop_coutline(srcline, chop_coord, pitch_error, left_frags, right_frags))
            {
                for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
                {
                    C_OUTLINE child = child_it.Extract()!;
                    srcbox = child.bounding_box();
                    if (srcbox.right() < chop_coord)
                    {
                        left_ch_it.AddAfterThenMove(child);
                    }
                    else if (srcbox.left() > chop_coord)
                    {
                        right_ch_it.AddAfterThenMove(child);
                    }
                    else if (!fixed_chop_coutline(child, chop_coord, 0.0f, left_frags, right_frags))
                    {
                        if (srcbox.left() + srcbox.right() <= chop_coord * 2)
                        {
                            left_ch_it.AddAfterThenMove(child);
                        }
                        else
                        {
                            right_ch_it.AddAfterThenMove(child);
                        }
                    }
                }
                close_chopped_cfragments(left_frags, left_ch, pitch_error, left_it);
                close_chopped_cfragments(right_frags, right_ch, pitch_error, right_it);
                if (!left_ch.Empty() || !right_ch.Empty())
                {
                    throw new TessErrorException("fixed_split_coutline left child outlines behind");
                }
            }
            else if (srcbox.left() + srcbox.right() <= chop_coord * 2)
            {
                left_it.AddAfterThenMove(srcline);
            }
            else
            {
                right_it.AddBeforeStayPut(srcline);
            }
        }
    }

    // fpchop.cpp: fixed_chop_coutline.
    // Save the outline fragments on each side of a vertical chop line.
    internal static bool fixed_chop_coutline(C_OUTLINE srcline, short chop_coord, float pitch_error,
                                             C_OUTLINE_FRAG_LIST left_frags,
                                             C_OUTLINE_FRAG_LIST right_frags)
    {
        short left_edge;
        short startindex;
        int length;
        short stepindex;
        short head_index;
        ICOORD head_pos;
        short tail_index;
        ICOORD tail_pos;
        ICOORD pos;
        short first_index = 0;
        ICOORD first_pos = default;

        length = srcline.pathlength();
        pos = srcline.start_pos();
        left_edge = pos.x();
        tail_index = 0;
        tail_pos = pos;
        for (stepindex = 0; stepindex < length; stepindex++)
        {
            if (pos.x() < left_edge)
            {
                left_edge = pos.x();
                tail_index = stepindex;
                tail_pos = pos;
            }
            pos += srcline.step(stepindex);
        }
        if (left_edge >= chop_coord || left_edge >= chop_coord - pitch_error)
        {
            return false;
        }

        startindex = tail_index;
        bool first_frag = true;
        head_index = tail_index;
        head_pos = tail_pos;
        do
        {
            do
            {
                tail_pos += srcline.step(tail_index);
                tail_index++;
                if (tail_index == length)
                {
                    tail_index = 0;
                }
            }
            while (tail_pos.x() != chop_coord && tail_index != startindex);

            if (tail_index == startindex)
            {
                if (first_frag)
                {
                    return false;
                }
                break;
            }
            if (head_index == tail_index)
            {
                throw new TessErrorException("fixed_chop_coutline created an empty fragment");
            }
            if (!first_frag)
            {
                save_chop_cfragment(head_index, head_pos, tail_index, tail_pos, srcline, left_frags);
            }
            else
            {
                first_index = tail_index;
                first_pos = tail_pos;
                first_frag = false;
            }
            while (srcline.step(tail_index).x() == 0)
            {
                tail_pos += srcline.step(tail_index);
                tail_index++;
                if (tail_index == length)
                {
                    tail_index = 0;
                }
            }
            head_index = tail_index;
            head_pos = tail_pos;
            while (srcline.step(tail_index).x() > 0)
            {
                do
                {
                    tail_pos += srcline.step(tail_index);
                    tail_index++;
                    if (tail_index == length)
                    {
                        tail_index = 0;
                    }
                }
                while (tail_pos.x() != chop_coord);
                if (head_index == tail_index)
                {
                    throw new TessErrorException("fixed_chop_coutline created an empty fragment");
                }
                save_chop_cfragment(head_index, head_pos, tail_index, tail_pos, srcline, right_frags);
                while (srcline.step(tail_index).x() == 0)
                {
                    tail_pos += srcline.step(tail_index);
                    tail_index++;
                    if (tail_index == length)
                    {
                        tail_index = 0;
                    }
                }
                head_index = tail_index;
                head_pos = tail_pos;
            }
        }
        while (tail_index != startindex);
        save_chop_cfragment(head_index, head_pos, first_index, first_pos, srcline, left_frags);
        return true;
    }

    // fpchop.cpp: save_chop_cfragment.
    // Store a fragment and its endpoint-only partner in y-coordinate order.
    internal static void save_chop_cfragment(short head_index, ICOORD head_pos, short tail_index,
                                             ICOORD tail_pos, C_OUTLINE srcline,
                                             C_OUTLINE_FRAG_LIST frags)
    {
        if (tail_pos.x() != head_pos.x() || tail_index == head_index)
        {
            throw new TessErrorException("save_chop_cfragment requires distinct endpoints on one cut line");
        }
        short stepcount = unchecked((short)(tail_index - head_index));
        if (stepcount < 0)
        {
            stepcount = unchecked((short)(stepcount + srcline.pathlength()));
        }
        short jump = unchecked((short)(tail_pos.y() - head_pos.y()));
        if (jump < 0)
        {
            jump = unchecked((short)-jump);
        }
        if (jump == stepcount)
        {
            return;
        }
        short tail_y = tail_pos.y();
        C_OUTLINE_FRAG head = new C_OUTLINE_FRAG(head_pos, tail_pos, srcline, head_index, tail_index);
        C_OUTLINE_FRAG tail = new C_OUTLINE_FRAG(head, tail_y);
        head.other_end = tail;
        add_frag_to_list(head, frags);
        add_frag_to_list(tail, frags);
    }

    // fpchop.cpp: add_frag_to_list.
    // Insert a fragment in ascending y-coordinate order.
    internal static void add_frag_to_list(C_OUTLINE_FRAG frag, C_OUTLINE_FRAG_LIST frags)
    {
        C_OUTLINE_FRAG_IT frag_it = new C_OUTLINE_FRAG_IT(frags);
        if (!frags.Empty())
        {
            for (frag_it.MarkCyclePt(); !frag_it.CycledList(); frag_it.Forward())
            {
                C_OUTLINE_FRAG current = frag_it.Data();
                if (current.ycoord > frag.ycoord ||
                    (current.ycoord == frag.ycoord && frag.other_end!.ycoord < frag.ycoord))
                {
                    frag_it.AddBeforeThenMove(frag);
                    return;
                }
            }
        }
        frag_it.AddToEnd(frag);
    }

    // fpchop.cpp: close_chopped_cfragments.
    // Join fragments and attach the child outlines that they enclose.
    internal static void close_chopped_cfragments(C_OUTLINE_FRAG_LIST frags,
                                                  C_OUTLINE_LIST children,
                                                  float pitch_error, C_OUTLINE_IT dest_it)
    {
        C_OUTLINE_FRAG_IT frag_it = new C_OUTLINE_FRAG_IT(frags);
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(children);
        C_OUTLINE_IT olchild_it = new C_OUTLINE_IT();
        while (!frag_it.Empty())
        {
            frag_it.MoveToFirst();
            C_OUTLINE_FRAG bottom_frag = frag_it.Extract()!;
            frag_it.Forward();
            C_OUTLINE_FRAG top_frag = frag_it.Data();
            if ((bottom_frag.steps == null && top_frag.steps == null) ||
                (bottom_frag.steps != null && top_frag.steps != null))
            {
                if (frag_it.DataRelative(1).ycoord == top_frag.ycoord)
                {
                    frag_it.Forward();
                }
            }
            top_frag = frag_it.Extract()!;
            if (!ReferenceEquals(top_frag.other_end, bottom_frag))
            {
                C_OUTLINE? incomplete = join_chopped_fragments(bottom_frag, top_frag);
                if (incomplete != null)
                {
                    throw new TessErrorException("join_chopped_fragments unexpectedly closed an unpaired cut");
                }
            }
            else
            {
                C_OUTLINE? outline = join_chopped_fragments(bottom_frag, top_frag);
                if (outline != null)
                {
                    olchild_it.SetToList(outline.child());
                    for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
                    {
                        C_OUTLINE child = child_it.Data();
                        if (child < outline)
                        {
                            olchild_it.AddToEnd(child_it.Extract()!);
                        }
                    }
                    if (outline.bounding_box().width() > pitch_error)
                    {
                        dest_it.AddAfterThenMove(outline);
                    }
                }
            }
        }
        while (!child_it.Empty())
        {
            dest_it.AddAfterThenMove(child_it.Extract()!);
            child_it.Forward();
        }
    }

    // fpchop.cpp: join_chopped_fragments.
    // Join two endpoint fragments, returning an outline when their cut is closed.
    internal static C_OUTLINE? join_chopped_fragments(C_OUTLINE_FRAG bottom, C_OUTLINE_FRAG top)
    {
        if (ReferenceEquals(bottom.other_end, top))
        {
            C_OUTLINE? outline = bottom.steps == null ? top.close() : bottom.close();
            return outline;
        }
        if (bottom.steps == null)
        {
            if (top.steps == null)
            {
                throw new TessErrorException("join_chopped_fragments expected an edge-step fragment");
            }
            join_segments(bottom.other_end!, top);
        }
        else
        {
            if (top.steps != null)
            {
                throw new TessErrorException("join_chopped_fragments expected an endpoint fragment");
            }
            join_segments(top.other_end!, bottom);
        }
        C_OUTLINE_FRAG top_other = top.other_end!;
        C_OUTLINE_FRAG bottom_other = bottom.other_end!;
        top_other.other_end = bottom_other;
        bottom_other.other_end = top_other;
        return null;
    }

    // fpchop.cpp: join_segments.
    // Append two edge fragments and close the gap between them with vertical steps.
    internal static void join_segments(C_OUTLINE_FRAG bottom, C_OUTLINE_FRAG top)
    {
        if (bottom.end.x() != top.start.x())
        {
            throw new TessErrorException("join_segments fragment endpoints do not share a cut line");
        }
        short fake_count = unchecked((short)(top.start.y() - bottom.end.y()));
        DIR128 fake_step;
        if (fake_count < 0)
        {
            fake_count = unchecked((short)-fake_count);
            fake_step = new DIR128(32);
        }
        else
        {
            fake_step = new DIR128(96);
        }
        int stepcount = bottom.stepcount + fake_count + top.stepcount;
        DIR128[] steps = new DIR128[stepcount];
        if (bottom.stepcount > 0)
        {
            Array.Copy(bottom.steps!, 0, steps, 0, bottom.stepcount);
        }
        for (int index = 0; index < fake_count; index++)
        {
            steps[bottom.stepcount + index] = fake_step;
        }
        if (top.stepcount > 0)
        {
            Array.Copy(top.steps!, 0, steps, bottom.stepcount + fake_count, top.stepcount);
        }
        bottom.steps = steps;
        bottom.stepcount = stepcount;
        bottom.end = top.end;
        bottom.other_end!.end = top.end;
    }
}
